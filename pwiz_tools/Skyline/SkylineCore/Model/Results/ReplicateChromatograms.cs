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
using System.Globalization;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Themes;
using pwiz.Skyline.Properties;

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

        /// <summary>
        /// How each transition's points are shown, as GraphChromatogram.Transform: raw, interpolated, smoothed or
        /// as a derivative. Summed step totals are always interpolated.
        /// </summary>
        public TransformChrom Transform { get; set; } = TransformChrom.raw;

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

        /// <summary>
        /// True when the curves are one summed curve per peptide, for a selected protein or several selected
        /// peptides, with no peak boundaries drawn: each curve is labeled at its own peak.
        /// </summary>
        public bool ShowsPeptides { get; private set; }

        /// <summary>The precursors whose chromatograms the curves show, none when the curves are of peptides.</summary>
        public ImmutableList<IdentityPath> PrecursorPaths { get; private set; } = ImmutableList<IdentityPath>.EMPTY;

        /// <summary>The retention time of the peak's apex, or null.</summary>
        public double? PeakApexTime { get; private set; }

        /// <summary>Which of a precursor's transitions show: all, the MS1 or product ones, or their sum.</summary>
        public TransitionDisplay Transitions { get; set; }

        /// <summary>
        /// The whole-file chromatogram shown in place of the selection's, as Skyline's TIC and Base Peak display
        /// types: the total ion current or base peak chromatogram stored in the results cache. Null, or a document
        /// whose results stored none, shows the selection's chromatograms.
        /// </summary>
        public ChromExtractor? AllIonsExtractor { get; set; }

        /// <summary>
        /// Fills in the curves for the selected node in the replicate. A transition shows the
        /// transitions of its precursor with it picked out, a precursor its transitions, and a
        /// peptide its precursor's transitions, or a summed curve per precursor when it has several.
        /// </summary>
        public void Calculate(IdentityPath selectedPath, int replicateIndex)
        {
            ShowsPeptides = false;
            Curves = ImmutableList<ChromatogramCurve>.EMPTY;
            PrecursorPaths = ImmutableList<IdentityPath>.EMPTY;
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
            var selection = GraphSelection.Create(Document, selectedPath);
            if (selection == null)
            {
                Status = GraphStatus.NoSelection;
                return;
            }

            var peptide = selection.Peptide;
            var precursor = selection.Precursor;
            var selectedTransition = selection.SelectedTransition;
            float tolerance = (float)Document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            var precursors = precursor != null ? new[] { precursor } : peptide.TransitionGroups.ToArray();
            var curves = new List<ChromatogramCurve>();
            var precursorPaths = new List<IdentityPath>();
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

                var groupPath = selection.GetPrecursorPath(group);
                precursorPaths.Add(groupPath);
                var transitions = Transitions.GetTransitions(Document.Settings, group);
                if (selectedTransition != null && Transitions == TransitionDisplay.Single)
                    curves.AddRange(GetStepCurves(selectedTransition, groupPath, groupInfo, tolerance, chromatogramSet.OptimizationFunction));
                else if (precursor != null && Transitions == TransitionDisplay.Single && chromatogramSet.OptimizationFunction != null)
                    curves.AddRange(GetStepTotalCurves(group, groupPath, groupInfo, tolerance, chromatogramSet.OptimizationFunction,
                        replicateIndex, fileId));
                else if (precursor != null && Transitions != TransitionDisplay.Total)
                    curves.AddRange(GetTransitionCurves(transitions, groupPath, groupInfo, tolerance, selectedTransition));
                else
                {
                    var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
                    var color = colors[GraphNodeStyle.GetColorIndex(peptide, group, countLabelTypes) % colors.Count];
                    var summed = GetSummedCurve(group, transitions, groupPath, groupInfo, tolerance, color);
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
            PrecursorPaths = ImmutableList.ValueOf(precursorPaths);
            Status = GraphStatus.Ok;
        }

        /// <summary>
        /// As <see cref="Calculate(IdentityPath,int)"/> for the first of the selected nodes, unless a protein or more
        /// than one peptide is among them: then, as Skyline's chromatogram graph does, one curve per peptide, the sum
        /// of all its transitions, for the peptides with the tallest peaks.
        /// </summary>
        public void Calculate(IList<IdentityPath> selection, int replicateIndex)
        {
            if (AllIonsExtractor.HasValue && Document.Settings.HasResults && Document.Settings.MeasuredResults.HasAllIonsChromatograms)
            {
                CalculateAllIons(AllIonsExtractor.Value, selection.FirstOrDefault(), replicateIndex);
                return;
            }
            var peptidePaths = GetPeptidePaths(selection);
            if (peptidePaths == null)
                Calculate(selection.FirstOrDefault(), replicateIndex);
            else
                CalculatePeptides(peptidePaths, replicateIndex);
        }

        /// <summary>
        /// The peptides to show summed, as PeptidesAndTransitionGroups.Get finds them: all of a selected protein's,
        /// and the peptide of any other node selected. Null when only one peptide and no protein is selected.
        /// </summary>
        private IList<IdentityPath> GetPeptidePaths(IList<IdentityPath> selection)
        {
            if (!Settings.Default.AllowMultiplePeptideSelection)
                return null;
            bool proteinSelected = false;
            var peptidePaths = new List<IdentityPath>();
            var seen = new HashSet<IdentityPath>();
            foreach (var path in selection.Where(path => path != null && !path.IsRoot))
            {
                if (path.Length == 1)
                {
                    if (!(Document.FindNode(path) is PeptideGroupDocNode protein))
                        continue;
                    proteinSelected = true;
                    foreach (var peptide in protein.Molecules)
                    {
                        var peptidePath = new IdentityPath(path, peptide.Id);
                        if (seen.Add(peptidePath))
                            peptidePaths.Add(peptidePath);
                    }
                }
                else
                {
                    var peptidePath = path.GetPathTo((int) SrmDocument.Level.Molecules);
                    if (seen.Add(peptidePath))
                        peptidePaths.Add(peptidePath);
                }
            }
            return proteinSelected || peptidePaths.Count > 1 ? peptidePaths : null;
        }

        private void CalculatePeptides(IList<IdentityPath> peptidePaths, int replicateIndex)
        {
            ShowsPeptides = true;
            Curves = ImmutableList<ChromatogramCurve>.EMPTY;
            PrecursorPaths = ImmutableList<IdentityPath>.EMPTY;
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
            float tolerance = (float)Document.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            var peptides = peptidePaths.Select(path => Document.FindNode(path) as PeptideDocNode).ToArray();
            var uniqueNames = new UniquePrefixGenerator(peptides.Where(peptide => peptide != null).Select(peptide =>
                new UniquePrefixGenerator.TargetLabel(peptide.ModifiedTarget.DisplayName, peptide.IsProteomic)), 3);

            var summedPeptides = new List<SummedPeptide>();
            for (int i = 0; i < peptides.Length; i++)
            {
                var peptide = peptides[i];
                if (peptide == null)
                    continue;
                TimeIntensities sum = null;
                TransitionChromInfo bestPeak = null;
                foreach (var group in peptide.TransitionGroups)
                {
                    if (!measuredResults.TryLoadChromatogram(chromatogramSet, peptide, group, tolerance, out var groupInfos))
                        continue;
                    var groupInfo = groupInfos[0];
                    FilePath ??= groupInfo.FilePath;
                    var fileId = chromatogramSet.FindFile(groupInfo);
                    foreach (var transition in group.Transitions)
                    {
                        var timeIntensities = groupInfo.GetTransitionInfo(transition, tolerance, Transform)?.TimeIntensities;
                        if (timeIntensities == null)
                            continue;
                        sum = sum == null ? timeIntensities : sum.MergeTimesAndAddIntensities(timeIntensities);
                        // The peak of the transition that is tallest in the document
                        var chromInfo = transition.GetSafeChromInfo(replicateIndex)
                            .FirstOrDefault(info => ReferenceEquals(info.FileId, fileId) && info.OptimizationStep == 0);
                        if (chromInfo != null && (bestPeak == null || chromInfo.Height > bestPeak.Height))
                            bestPeak = chromInfo;
                    }
                }
                if (sum != null && bestPeak != null)
                    summedPeptides.Add(new SummedPeptide(peptide, peptidePaths[i], sum, bestPeak));
            }
            if (FilePath == null)
            {
                Status = GraphStatus.NotInCache;
                return;
            }

            // The tallest peaks only, the smallest drawn first, so the tallest are on top
            var curves = new List<ChromatogramCurve>();
            foreach (var summed in summedPeptides.OrderByDescending(summed => summed.BestPeak.Height)
                         .Take(MAX_PEPTIDES_DISPLAYED).Reverse())
            {
                var times = summed.Sum.Times;
                double start = System.Math.Max(summed.BestPeak.StartRetentionTime, times[0]);
                double end = System.Math.Min(summed.BestPeak.EndRetentionTime, times[times.Count - 1]);
                double? labelTime = null;
                if (end > start)
                {
                    PeakStartTime = PeakStartTime.HasValue ? System.Math.Min(PeakStartTime.Value, start) : start;
                    PeakEndTime = PeakEndTime.HasValue ? System.Math.Max(PeakEndTime.Value, end) : end;
                    labelTime = ApexTime(summed.Sum, start, end);
                }
                var label = uniqueNames.GetUniquePrefix(summed.Peptide.ModifiedTarget.DisplayName, summed.Peptide.IsProteomic);
                curves.Add(new ChromatogramCurve(label, summed.Peptide.Color, summed.Path, false, summed.Sum)
                {
                    LabelTime = labelTime
                });
            }
            Curves = ImmutableList.ValueOf(curves);
            Status = GraphStatus.Ok;
        }

        /// <summary>
        /// As GraphChromatogram's all ions summary: the replicate's first file's TIC or base peak chromatogram, one
        /// curve named for the file, and the peak of the selected transition, or of the tallest transition of the
        /// selected precursor, or of a peptide's only precursor.
        /// </summary>
        private void CalculateAllIons(ChromExtractor extractor, IdentityPath selectedPath, int replicateIndex)
        {
            ShowsPeptides = false;
            Curves = ImmutableList<ChromatogramCurve>.EMPTY;
            PrecursorPaths = ImmutableList<IdentityPath>.EMPTY;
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
            var info = measuredResults.TryLoadAllIonsChromatogram(chromatogramSet, extractor, true, out var groupInfos)
                ? groupInfos[0].GetTransitionInfo(null, 0, TransformChrom.raw)
                : null;
            if (info == null)
            {
                Status = GraphStatus.NotInCache;
                return;
            }
            info.Transform(Transform);
            var groupInfo = groupInfos[0];
            FilePath = groupInfo.FilePath;
            var fileId = chromatogramSet.FindFile(groupInfo);

            var selection = selectedPath == null ? null : GraphSelection.Create(Document, selectedPath);
            var group = selection?.Precursor;
            if (group == null && selection?.Peptide.TransitionGroupCount == 1)
                group = selection.Peptide.TransitionGroups.First();
            if (group != null)
            {
                TransitionChromInfo peak = null;
                foreach (var transition in group.Transitions)
                {
                    var chromInfo = transition.GetSafeChromInfo(replicateIndex)
                        .FirstOrDefault(chrom => ReferenceEquals(chrom.FileId, fileId) && chrom.OptimizationStep == 0);
                    if (chromInfo == null)
                        continue;
                    if (selection.SelectedTransition != null)
                    {
                        if (ReferenceEquals(transition, selection.SelectedTransition))
                            peak = chromInfo;
                    }
                    else if (peak == null || chromInfo.Height > peak.Height)
                    {
                        peak = chromInfo;
                    }
                }
                if (peak != null)
                {
                    PeakStartTime = peak.StartRetentionTime;
                    PeakEndTime = peak.EndRetentionTime;
                    PeakApexTime = peak.RetentionTime;
                }
            }

            string fileName = FilePath.GetSampleOrFileName();
            string label = extractor == ChromExtractor.base_peak
                ? string.Format(CultureInfo.CurrentCulture, @"{0} - base peak", fileName)
                : string.Format(CultureInfo.CurrentCulture, @"{0} - TIC", fileName);
            var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
            Curves = ImmutableList.Singleton(new ChromatogramCurve(label, colors[(int)extractor % colors.Count],
                selectedPath, true, info.TimeIntensities));
            Status = GraphStatus.Ok;
        }

        // As Skyline's: at most this many peptides are summed into one graph
        private const int MAX_PEPTIDES_DISPLAYED = 100;

        private static double? ApexTime(TimeIntensities timeIntensities, double start, double end)
        {
            double? apex = null;
            float max = float.MinValue;
            for (int i = 0; i < timeIntensities.NumPoints; i++)
            {
                double time = timeIntensities.Times[i];
                if (time < start || time > end || timeIntensities.Intensities[i] <= max)
                    continue;
                max = timeIntensities.Intensities[i];
                apex = time;
            }
            return apex;
        }

        private sealed class SummedPeptide
        {
            public SummedPeptide(PeptideDocNode peptide, IdentityPath path, TimeIntensities sum, TransitionChromInfo bestPeak)
            {
                Peptide = peptide;
                Path = path;
                Sum = sum;
                BestPeak = bestPeak;
            }

            public PeptideDocNode Peptide { get; }
            public IdentityPath Path { get; }
            public TimeIntensities Sum { get; }
            public TransitionChromInfo BestPeak { get; }
        }

        private IEnumerable<ChromatogramCurve> GetTransitionCurves(IEnumerable<TransitionDocNode> transitions, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, TransitionDocNode selectedTransition)
        {
            var colors = ColorScheme.CurrentColorScheme.TransitionColors;
            int iColor = 0;
            foreach (var transition in transitions)
            {
                var color = colors[iColor++ % colors.Count];
                var timeIntensities = groupInfo.GetTransitionInfo(transition, tolerance, Transform)?.TimeIntensities;
                if (timeIntensities == null)
                    continue;
                bool isSelected = ReferenceEquals(transition, selectedTransition);
                yield return new ChromatogramCurve(GraphNodeStyle.GetTitle(transition),
                    isSelected ? ColorScheme.ChromGraphItemSelected : color,
                    new IdentityPath(groupPath, transition.Id), isSelected, timeIntensities);
            }
        }

        /// <summary>
        /// The selected transition alone, as Skyline shows it for Transitions > Single: in a replicate that optimized
        /// a parameter, a curve for each step, the middle step picked out, else the transition's one curve.
        /// </summary>
        private IEnumerable<ChromatogramCurve> GetStepCurves(TransitionDocNode transition, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, OptimizableRegression regression)
        {
            var path = new IdentityPath(groupPath, transition.Id);
            string title = GraphNodeStyle.GetTitle(transition);
            if (regression == null)
            {
                var timeIntensities = groupInfo.GetTransitionInfo(transition, tolerance, Transform)?.TimeIntensities;
                if (timeIntensities != null)
                    yield return new ChromatogramCurve(title, ColorScheme.ChromGraphItemSelected, path, true, timeIntensities);
                yield break;
            }
            var steps = groupInfo.GetAllTransitionInfo(transition, tolerance, regression, Transform);
            for (int step = -regression.StepCount; step <= regression.StepCount; step++)
                yield return StepCurve(title, path, step, regression.StepCount, steps.GetChromatogramForStep(step)?.TimeIntensities);
        }

        /// <summary>
        /// The precursor's transitions summed at each step of the parameter its replicate optimized, as Skyline
        /// shows them for Transitions > Single with a precursor selected: a curve a step, the middle one picked out.
        /// </summary>
        private static IEnumerable<ChromatogramCurve> GetStepTotalCurves(TransitionGroupDocNode group, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, OptimizableRegression regression, int replicateIndex, ChromFileInfoId fileId)
        {
            var transitionSteps = group.Transitions
                .Select(transition => groupInfo.GetAllTransitionInfo(transition, tolerance, regression, TransformChrom.raw))
                .Where(steps => steps != null).ToList();
            string title = GraphNodeStyle.GetTitle(group);
            for (int step = -regression.StepCount; step <= regression.StepCount; step++)
            {
                // A step none of whose transitions has a result in the document, such as one whose collision energy
                // would not be positive, is left empty, as Skyline leaves it
                int stepNow = step;
                if (!group.Transitions.Any(transition => transition.GetSafeChromInfo(replicateIndex)
                        .Any(info => ReferenceEquals(info.FileId, fileId) && info.OptimizationStep == stepNow)))
                {
                    yield return StepCurve(title, groupPath, step, regression.StepCount, null);
                    continue;
                }
                // Summed and put on the precursor's interpolated times, as Skyline totals the steps
                var infos = transitionSteps.Select(steps => steps.GetChromatogramForStep(stepNow))
                    .Where(info => info != null).ToList();
                TimeIntensities sum = null;
                if (infos.Count > 0)
                {
                    var total = infos[0];
                    total.SumIntensities(infos);
                    total.Transform(TransformChrom.interpolated);
                    sum = total.TimeIntensities;
                }
                yield return StepCurve(title, groupPath, step, regression.StepCount, sum);
            }
        }

        // Every step has its curve, empty where nothing was measured at it, so the steps line up with the areas
        private static ChromatogramCurve StepCurve(string title, IdentityPath path, int step, int stepCount, TimeIntensities timeIntensities)
        {
            bool isCenter = step == 0;
            var colors = ColorScheme.CurrentColorScheme.TransitionColors;
            return new ChromatogramCurve(isCenter ? title : ReplicatePeakAreas.StepTitle(step),
                isCenter ? ColorScheme.ChromGraphItemSelected : colors[(step + stepCount) % colors.Count],
                path, isCenter, timeIntensities ?? TimeIntensities.EMPTY);
        }

        private ChromatogramCurve GetSummedCurve(TransitionGroupDocNode group, IEnumerable<TransitionDocNode> transitions, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, Color color)
        {
            TimeIntensities sum = null;
            foreach (var transition in transitions)
            {
                var timeIntensities = groupInfo.GetTransitionInfo(transition, tolerance, Transform)?.TimeIntensities;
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

        /// <summary>Where to label the curve with its <see cref="Label"/> at its peak, or null for no label on the graph.</summary>
        public double? LabelTime { get; set; }
    }
}
