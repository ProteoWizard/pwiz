/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Themes;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The curves of the chromatogram graph for a selected node in one replicate, read from the
    /// results cache, with no drawing in it, so any user interface can draw them: one curve per
    /// transition of a precursor, or one summed curve per precursor of a peptide with several, and
    /// the integrated peak's boundaries. A replicate of several files shows its first file.
    /// </summary>
    public class ReplicateChromatograms
    {
        public enum GraphStatus
        {
            Ok,
            NoResults,
            NoSelection,
            NotInCache
        }

        public ReplicateChromatograms(SrmDocument document)
        {
            Document = document;
            Status = GraphStatus.NoSelection;
            Curves = ImmutableList<ChromatogramCurve>.EMPTY;
        }

        public SrmDocument Document { get; }

        public GraphStatus Status { get; private set; }

        /// <summary>The name of the replicate shown.</summary>
        public string ReplicateName { get; private set; }

        /// <summary>The data file the curves were extracted from.</summary>
        public MsDataFileUri FilePath { get; private set; }

        public ImmutableList<ChromatogramCurve> Curves { get; private set; }

        /// <summary>
        /// Where the integrated peak starts and ends, over all the precursors shown, or null when
        /// none was integrated in this replicate.
        /// </summary>
        public double? PeakStartTime { get; private set; }
        public double? PeakEndTime { get; private set; }

        /// <summary>The retention time of the peak's apex, or null.</summary>
        public double? PeakApexTime { get; private set; }

        /// <summary>
        /// Fills in the curves for the selected node in the replicate. A transition shows the
        /// transitions of its precursor with it picked out, a precursor its transitions, and a
        /// peptide its precursor's transitions, or a summed curve per precursor when it has several.
        /// </summary>
        public void Calculate(IdentityPath selectedPath, int replicateIndex)
        {
            Curves = ImmutableList<ChromatogramCurve>.EMPTY;
            PeakStartTime = PeakEndTime = PeakApexTime = null;
            FilePath = null;
            var measuredResults = Document.Settings.MeasuredResults;
            if (measuredResults == null || replicateIndex < 0 || replicateIndex >= measuredResults.Chromatograms.Count)
            {
                Status = GraphStatus.NoResults;
                return;
            }
            var chromatogramSet = measuredResults.Chromatograms[replicateIndex];
            ReplicateName = chromatogramSet.Name;
            if (selectedPath == null || selectedPath.Length < 2 || Document.FindNode(selectedPath) == null)
            {
                Status = GraphStatus.NoSelection;
                return;
            }

            var peptidePath = selectedPath.GetPathTo((int)SrmDocument.Level.Molecules);
            var peptide = (PeptideDocNode)Document.FindNode(peptidePath);
            TransitionDocNode selectedTransition = null;
            TransitionGroupDocNode precursor = null;
            if (selectedPath.Length > (int)SrmDocument.Level.TransitionGroups)
            {
                precursor = (TransitionGroupDocNode)Document.FindNode(selectedPath.GetPathTo((int)SrmDocument.Level.TransitionGroups));
                if (selectedPath.Length > (int)SrmDocument.Level.Transitions)
                    selectedTransition = (TransitionDocNode)Document.FindNode(selectedPath);
            }
            else if (peptide.TransitionGroupCount == 1)
            {
                precursor = peptide.TransitionGroups.First();
            }

            float tolerance = (float)Document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            var precursors = precursor != null ? new[] { precursor } : peptide.TransitionGroups.ToArray();
            var curves = new List<ChromatogramCurve>();
            int countLabelTypes = Document.Settings.PeptideSettings.Modifications.CountLabelTypes;
            foreach (var group in precursors)
            {
                if (!measuredResults.TryLoadChromatogram(chromatogramSet, peptide, group, tolerance, out var groupInfos))
                    continue;
                // Each precursor's chromatograms from the same file as the first
                var groupInfo = FilePath == null
                    ? groupInfos[0]
                    : groupInfos.FirstOrDefault(info => Equals(info.FilePath, FilePath));
                if (groupInfo == null)
                    continue;
                FilePath = groupInfo.FilePath;
                var fileId = chromatogramSet.FindFile(groupInfo);
                AddPeak(group.GetChromInfo(replicateIndex, fileId));

                var groupPath = new IdentityPath(peptidePath, group.Id);
                if (precursor != null)
                    curves.AddRange(GetTransitionCurves(group, groupPath, groupInfo, tolerance, selectedTransition));
                else
                {
                    var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
                    var color = colors[GraphNodeStyle.GetColorIndex(peptide, group, countLabelTypes) % colors.Count];
                    var summed = GetSummedCurve(group, groupPath, groupInfo, tolerance, color);
                    if (summed != null)
                        curves.Add(summed);
                }
            }
            if (FilePath == null)
            {
                Status = GraphStatus.NotInCache;
                return;
            }
            Curves = ImmutableList.ValueOf(curves);
            Status = GraphStatus.Ok;
        }

        private static IEnumerable<ChromatogramCurve> GetTransitionCurves(TransitionGroupDocNode group, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, TransitionDocNode selectedTransition)
        {
            var colors = ColorScheme.CurrentColorScheme.TransitionColors;
            int iColor = 0;
            foreach (var transition in group.Transitions)
            {
                var color = colors[iColor++ % colors.Count];
                var timeIntensities = groupInfo.GetTransitionInfo(transition, tolerance, TransformChrom.raw)?.TimeIntensities;
                if (timeIntensities == null)
                    continue;
                bool isSelected = ReferenceEquals(transition, selectedTransition);
                yield return new ChromatogramCurve(GraphNodeStyle.GetTitle(transition),
                    isSelected ? ColorScheme.ChromGraphItemSelected : color,
                    new IdentityPath(groupPath, transition.Id), isSelected, timeIntensities);
            }
        }

        private static ChromatogramCurve GetSummedCurve(TransitionGroupDocNode group, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, Color color)
        {
            TimeIntensities sum = null;
            foreach (var transition in group.Transitions)
            {
                var timeIntensities = groupInfo.GetTransitionInfo(transition, tolerance, TransformChrom.raw)?.TimeIntensities;
                if (timeIntensities == null)
                    continue;
                sum = sum == null ? timeIntensities : sum.MergeTimesAndAddIntensities(timeIntensities);
            }
            return sum == null ? null : new ChromatogramCurve(GraphNodeStyle.GetTitle(group), color, groupPath, false, sum);
        }

        private void AddPeak(TransitionGroupChromInfo chromInfo)
        {
            if (chromInfo?.StartRetentionTime == null || chromInfo.EndRetentionTime == null)
                return;
            PeakStartTime = PeakStartTime.HasValue
                ? System.Math.Min(PeakStartTime.Value, chromInfo.StartRetentionTime.Value)
                : chromInfo.StartRetentionTime.Value;
            PeakEndTime = PeakEndTime.HasValue
                ? System.Math.Max(PeakEndTime.Value, chromInfo.EndRetentionTime.Value)
                : chromInfo.EndRetentionTime.Value;
            PeakApexTime ??= chromInfo.RetentionTime;
        }
    }

    /// <summary>One chromatogram: intensity against retention time.</summary>
    public class ChromatogramCurve
    {
        public ChromatogramCurve(string label, Color color, IdentityPath identityPath, bool isSelected, TimeIntensities timeIntensities)
        {
            Label = label;
            Color = color;
            IdentityPath = identityPath;
            IsSelected = isSelected;
            Times = ImmutableList.ValueOf(timeIntensities.Times);
            Intensities = ImmutableList.ValueOf(timeIntensities.Intensities);
        }

        public string Label { get; }
        public Color Color { get; }
        public IdentityPath IdentityPath { get; }
        public bool IsSelected { get; }
        public ImmutableList<float> Times { get; }
        public ImmutableList<float> Intensities { get; }
    }
}
