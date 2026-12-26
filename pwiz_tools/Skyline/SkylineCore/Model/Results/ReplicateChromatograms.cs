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

using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Common.PeakFinding;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.Themes;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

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
            Panes = ImmutableList<ChromatogramPane>.EMPTY;
        }

        public SrmDocument Document { get; }

        /// <summary>
        /// How each transition's points are shown, as GraphChromatogram.Transform: raw, interpolated, smoothed or
        /// as a derivative. Summed step totals are always interpolated.
        /// </summary>
        public TransformChrom Transform { get; set; } = TransformChrom.raw;

        /// <summary>Whether transitions that are not used for quantification are left out.</summary>
        public bool QuantitativeOnly { get; set; }

        public GraphStatus Status { get; private set; }

        /// <summary>The name of the replicate shown.</summary>
        public string ReplicateName { get; private set; }

        /// <summary>The data file the curves were extracted from.</summary>
        public MsDataFileUri FilePath { get; private set; }

        /// <summary>The curves of all the panes, the top pane's first.</summary>
        public ImmutableList<ChromatogramCurve> Curves { get; private set; }

        /// <summary>
        /// As Skyline's View > Transitions > Split Graph: whether the curves of a precursor's MS1 transitions and
        /// of its product transitions are drawn in panes of their own, or, for a peptide whose precursors differ
        /// in charge, label type or spectrum filter, each precursor's transitions in a pane of its own.
        /// </summary>
        public bool SplitGraph { get; set; }

        /// <summary>
        /// The panes of the graph, top to bottom, each with its curves and the peak of its precursors: one pane,
        /// unless <see cref="SplitGraph"/> divides the curves among several. None when the status is not Ok.
        /// </summary>
        public ImmutableList<ChromatogramPane> Panes { get; private set; }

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

        /// <summary>The predicted and identification times to mark for the precursors shown, or null for none.</summary>
        public RetentionTimeIndicators RetentionTimes { get; private set; }

        /// <summary>Which of a precursor's transitions show: all, the MS1 or product ones, or their sum.</summary>
        public TransitionDisplay Transitions { get; set; }

        /// <summary>
        /// The whole-file chromatogram shown in place of the selection's, as Skyline's TIC and Base Peak display
        /// types: the total ion current or base peak chromatogram stored in the results cache. Null, or a document
        /// whose results stored none, shows the selection's chromatograms.
        /// </summary>
        public ChromExtractor? AllIonsExtractor { get; set; }

        /// <summary>The trace shown when <see cref="AllIonsExtractor"/> is <see cref="ChromExtractor.qc"/>, as a pump's pressure.</summary>
        public string QcTraceName { get; set; }

        /// <summary>What the curves measure and in what units, when it is not intensity, or null.</summary>
        public string ValueTitle { get; private set; }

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
            Panes = ImmutableList<ChromatogramPane>.EMPTY;
            PeakStartTime = PeakEndTime = PeakApexTime = null;
            RetentionTimes = null;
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
            // As GraphChromatogram: with Split Graph, precursors whose panes differ each show their transitions in a
            // pane of their own, and those that share a pane show their totals; without it, several precursors show
            // their totals together
            var groupPaneKeys = precursors.Select(GetPaneKey).ToArray();
            int countDistinctPaneKeys = groupPaneKeys.Distinct().Count();
            bool groupsInSeparatePanes = SplitGraph && countDistinctPaneKeys > 1;
            bool multipleGroupsPerPane = SplitGraph
                ? countDistinctPaneKeys != groupPaneKeys.Length
                : precursors.Length > 1;
            var panes = new List<PaneBuilder>();
            var precursorPaths = new List<IdentityPath>();
            bool isSrm = false;
            int countLabelTypes = Document.Settings.PeptideSettings.Modifications.CountLabelTypes;
            for (int iGroup = 0; iGroup < precursors.Length; iGroup++)
            {
                var group = precursors[iGroup];
                if (!measuredResults.TryLoadChromatogram(chromatogramSet, peptide, group, tolerance, out var groupInfos))
                    continue;
                // Each precursor's chromatograms from the same file as the first
                var groupInfo = FilePath == null
                    ? groupInfos[0]
                    : groupInfos.FirstOrDefault(info => Equals(info.FilePath, FilePath));
                if (groupInfo == null)
                    continue;
                FilePath = groupInfo.FilePath;
                isSrm = groupInfo.CachedFile.IsSrm;
                var fileId = chromatogramSet.FindFile(groupInfo);
                var groupChromInfo = group.GetChromInfo(replicateIndex, fileId);
                AddPeak(groupChromInfo);

                var groupPath = selection.GetPrecursorPath(group);
                precursorPaths.Add(groupPath);
                var groupPaneKey = SplitGraph ? groupPaneKeys[iGroup] : DEFAULT_PANE;
                var transitions = Transitions.GetTransitions(Document.Settings, group);
                IEnumerable<ChromatogramCurve> curves;
                if (selectedTransition != null && Transitions == TransitionDisplay.Single)
                {
                    curves = AnnotatePeaks(GetStepCurves(selectedTransition, groupPath, groupInfo, tolerance, chromatogramSet.OptimizationFunction),
                        group, groupInfo, replicateIndex, fileId, chromatogramSet.OptimizationFunction?.StepCount ?? 0);
                }
                else if (precursor != null && Transitions == TransitionDisplay.Single && chromatogramSet.OptimizationFunction != null)
                {
                    curves = GetStepTotalCurves(group, groupPath, groupInfo, tolerance, chromatogramSet.OptimizationFunction,
                        replicateIndex, fileId);
                }
                else if (!multipleGroupsPerPane && Transitions != TransitionDisplay.Total)
                {
                    if (SplitGraph && !groupsInSeparatePanes)
                    {
                        AddSplitTransitionCurves(panes, group, groupPath, groupInfo, tolerance, selectedTransition, groupChromInfo,
                            replicateIndex, fileId);
                        continue;
                    }
                    curves = AnnotatePeaks(GetTransitionCurves(transitions, groupPath, groupInfo, tolerance, selectedTransition,
                        GetColorOffset(group, Transitions)), group, groupInfo, replicateIndex, fileId, 0);
                }
                else
                {
                    var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
                    var color = colors[GraphNodeStyle.GetColorIndex(peptide, group, countLabelTypes) % colors.Count];
                    var summed = GetSummedCurve(group, transitions, groupPath, groupInfo, tolerance, color);
                    curves = summed != null ? new[] { summed } : Array.Empty<ChromatogramCurve>();
                }
                AddToPane(panes, groupPaneKey, curves, groupPath, groupChromInfo);
            }
            if (FilePath == null)
            {
                Status = GraphStatus.NotInCache;
                return;
            }
            if (panes.Count == 0)
                panes.Add(new PaneBuilder(DEFAULT_PANE));
            Panes = ImmutableList.ValueOf(panes.Select(pane => pane.ToPane()));
            Curves = ImmutableList.ValueOf(Panes.SelectMany(pane => pane.Curves));
            PrecursorPaths = ImmutableList.ValueOf(precursorPaths);
            RetentionTimes = GetRetentionTimes(chromatogramSet, isSrm);
            Status = GraphStatus.Ok;
        }

        /// <summary>
        /// Labels the peaks of the curves of a precursor's transitions, or of the steps of one, that share a pane, and
        /// shades the integrated peak of the curve picked out.
        /// </summary>
        private List<ChromatogramCurve> AnnotatePeaks(IEnumerable<ChromatogramCurve> transitionCurves, TransitionGroupDocNode group,
            ChromatogramGroupInfo groupInfo, int replicateIndex, ChromFileInfoId fileId, int stepCount)
        {
            var curves = transitionCurves.ToList();
            if (curves.Count == 0)
                return curves;
            var transitions = curves.Select(curve => (TransitionDocNode) group.FindNode(curve.IdentityPath.Child)).ToList();
            var chromatograms = curves.Select(curve => curve.Chromatogram).ToList();
            var annotations = new ChromatogramPeakAnnotations(Document.Settings, group, replicateIndex, fileId,
                groupInfo.NumPeaks, transitions, stepCount, chromatograms);
            for (int i = 0; i < curves.Count; i++)
            {
                var curve = curves[i];
                curve.IsQuantitative = transitions[i].IsQuantitative(Document.Settings);
                if (curve.Chromatogram == null)
                    continue;
                var labels = new List<ChromatogramPeakLabel>();
                if (i == annotations.BestPeakIndex)
                {
                    var peak = annotations.BestPeak;
                    // The integrated peak's dot-product is of interest only beside another peak's
                    AddPeakLabel(labels, curve, peak.StartRetentionTime, peak.EndRetentionTime, peak.MassError,
                        annotations.DotProducts != null ? annotations.BestDotProduct : 0, annotations, null);
                    curve.OriginalPeakBounds = GetOriginalPeakBounds(curve.Chromatogram, peak);
                }
                var flags = annotations.GetAnnotationFlags(i);
                for (int peakIndex = 0; peakIndex < flags.Length; peakIndex++)
                {
                    if (!flags[peakIndex])
                        continue;
                    var peak = curve.Chromatogram.GetPeak(peakIndex);
                    AddPeakLabel(labels, curve, peak.StartTime, peak.EndTime, peak.MassError,
                        annotations.DotProducts?[peakIndex] ?? 0, annotations, peakIndex);
                }
                curve.PeakLabels = ImmutableList.ValueOf(labels);
                if (curve.IsSelected)
                {
                    curve.RawTimePeak = annotations.QuantitativePeak ?? annotations.NonQuantitativePeak;
                    curve.ShadedPoints = ChromatogramPeakAnnotations.GetShadedPoints(curve.Chromatogram, annotations.BestPeak);
                    if (curve.ShadedPoints != null)
                    {
                        curve.BackgroundLevel = ChromatogramPeakAnnotations.GetBackgroundLevel(Document.Settings,
                            curve.Chromatogram, annotations.BestPeak);
                    }
                }
            }
            if (QuantitativeOnly)
                curves.RemoveAll(curve => !curve.IsQuantitative);
            return curves;
        }

        /// <summary>
        /// The boundaries of the peak chosen when the chromatogram was extracted, where the user has since given the
        /// peak others, or null.
        /// </summary>
        private static PeakBounds GetOriginalPeakBounds(ChromatogramInfo chromatogram, TransitionChromInfo peak)
        {
            if (!peak.IsUserModified || chromatogram.BestPeakIndex < 0)
                return null;
            var originalPeak = chromatogram.GetPeak(chromatogram.BestPeakIndex);
            if (originalPeak.StartTime == peak.StartRetentionTime && originalPeak.EndTime == peak.EndRetentionTime)
                return null;
            return new PeakBounds(originalPeak.StartTime, originalPeak.EndTime);
        }

        private static void AddPeakLabel(List<ChromatogramPeakLabel> labels, ChromatogramCurve curve, double startTime, double endTime,
            float? massError, double dotProduct, ChromatogramPeakAnnotations annotations, int? peakIndex)
        {
            int index = ChromatogramPeakAnnotations.FindMaxIndex(curve.Times, curve.Intensities, startTime, endTime);
            if (index < 0)
                return;
            labels.Add(new ChromatogramPeakLabel(curve.Times[index], curve.Intensities[index], massError, dotProduct,
                annotations.IsIsotopeDotProduct,
                peakIndex.HasValue ? IonMobilityFilter.EMPTY : curve.Chromatogram.GetIonMobilityFilter(), peakIndex));
        }

        /// <summary>
        /// The time to pick a labeled peak of a curve by. Where an optimized parameter was measured at several steps,
        /// the peak is picked at its time in the middle step.
        /// </summary>
        public double GetPickTime(ChromatogramCurve curve, ChromatogramPeakLabel label)
        {
            if ((curve.OptimizationStep ?? 0) == 0 || !label.PeakIndex.HasValue)
                return label.Time;
            var mainCurve = Curves.FirstOrDefault(c => c.OptimizationStep == 0 && Equals(c.IdentityPath, curve.IdentityPath));
            return mainCurve?.Chromatogram?.GetPeak(label.PeakIndex.Value).RetentionTime ?? label.Time;
        }

        private RetentionTimeIndicators GetRetentionTimes(ChromatogramSet chromatogramSet, bool isSrm)
        {
            var peptides = PrecursorPaths.Select(path => (PeptideDocNode) Document.FindNode(path.Parent)).ToList();
            var precursors = PrecursorPaths.Select(path => (TransitionGroupDocNode) Document.FindNode(path)).ToList();
            var retentionTimes = new RetentionTimeIndicators(Document, chromatogramSet, FilePath, peptides, precursors);
            retentionTimes.FindPredictedTime();
            retentionTimes.FindIdTimes(isSrm);
            return retentionTimes;
        }

        // As GraphHelper's PaneKey: a pane of a precursor's charge, label type and spectrum filter, or of the MS1 or
        // product transitions of one precursor, ordered as Skyline orders its panes
        private static readonly Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> DEFAULT_PANE =
            Tuple.Create(Adduct.EMPTY, (IsotopeLabelType)null, (SpectrumClassFilter?)null, (bool?)null);
        private static readonly Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> PRECURSORS_PANE =
            Tuple.Create(Adduct.EMPTY, (IsotopeLabelType)null, (SpectrumClassFilter?)null, (bool?)false);
        private static readonly Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> PRODUCTS_PANE =
            Tuple.Create(Adduct.EMPTY, (IsotopeLabelType)null, (SpectrumClassFilter?)null, (bool?)true);

        private static Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> GetPaneKey(TransitionGroupDocNode group)
        {
            return Tuple.Create(group.TransitionGroup.PrecursorAdduct.Unlabeled, group.TransitionGroup.LabelType,
                (SpectrumClassFilter?)group.SpectrumClassFilter, (bool?)false);
        }

        /// <summary>
        /// As GraphChromatogram with Split Graph and a single precursor: its MS1 transitions in one pane and its
        /// product transitions in another, as far as the Transitions choice shows them.
        /// </summary>
        private void AddSplitTransitionCurves(List<PaneBuilder> panes, TransitionGroupDocNode group, IdentityPath groupPath,
            ChromatogramGroupInfo groupInfo, float tolerance, TransitionDocNode selectedTransition, TransitionGroupChromInfo groupChromInfo,
            int replicateIndex, ChromFileInfoId fileId)
        {
            var display = Transitions;
            if ((display == TransitionDisplay.Precursors || display == TransitionDisplay.Products) &&
                !TransitionDisplayExtensions.IsMultipleIonSources(Document.Settings.TransitionSettings.FullScan, group))
            {
                display = TransitionDisplay.All;
            }
            var precursorTransitions = group.GetMsTransitions(true).ToList();
            if (display != TransitionDisplay.Products)
            {
                AddToPane(panes, PRECURSORS_PANE,
                    AnnotatePeaks(GetTransitionCurves(precursorTransitions, groupPath, groupInfo, tolerance, selectedTransition, 0),
                        group, groupInfo, replicateIndex, fileId, 0),
                    groupPath, groupChromInfo);
            }
            if (display != TransitionDisplay.Precursors)
            {
                // The product ions keep the colors they have beside the precursor ions
                AddToPane(panes, PRODUCTS_PANE,
                    AnnotatePeaks(GetTransitionCurves(group.GetMsMsTransitions(true), groupPath, groupInfo, tolerance, selectedTransition,
                        precursorTransitions.Count), group, groupInfo, replicateIndex, fileId, 0),
                    groupPath, groupChromInfo);
            }
        }

        /// <summary>
        /// As GraphChromatogram: where product ions are shown apart from the precursor ions, their colors follow on
        /// from the precursor ions', so a product ion has the same color wherever it is shown.
        /// </summary>
        private int GetColorOffset(TransitionGroupDocNode group, TransitionDisplay display)
        {
            if (display != TransitionDisplay.Products ||
                !TransitionDisplayExtensions.IsMultipleIonSources(Document.Settings.TransitionSettings.FullScan, group))
            {
                return 0;
            }
            return group.GetMsTransitions(true).Count();
        }

        // Adds the curves to the pane of the key, which is made, in its place among the others, for the first of them
        private static void AddToPane(List<PaneBuilder> panes, Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> key,
            IEnumerable<ChromatogramCurve> curves, IdentityPath groupPath, TransitionGroupChromInfo groupChromInfo)
        {
            var curveList = curves.ToList();
            if (curveList.Count == 0)
                return;
            var pane = panes.FirstOrDefault(p => Equals(p.Key, key));
            if (pane == null)
            {
                pane = new PaneBuilder(key);
                int index = panes.FindIndex(p => Comparer.Default.Compare(p.Key, key) > 0);
                panes.Insert(index < 0 ? panes.Count : index, pane);
            }
            pane.Add(curveList, groupPath, groupChromInfo);
        }

        // The panes the curves are divided among: just one, with them all, for a graph that is not split
        private void SetSinglePane()
        {
            Panes = ImmutableList.Singleton(new ChromatogramPane(Curves, PrecursorPaths, PeakStartTime, PeakEndTime, PeakApexTime));
        }

        /// <summary>A pane as its curves are added, with the peak of the precursors they belong to.</summary>
        private sealed class PaneBuilder
        {
            private readonly List<ChromatogramCurve> _curves = new List<ChromatogramCurve>();
            private readonly List<IdentityPath> _precursorPaths = new List<IdentityPath>();
            private double? _peakStartTime;
            private double? _peakEndTime;
            private double? _peakApexTime;

            public PaneBuilder(Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> key)
            {
                Key = key;
            }

            public Tuple<Adduct, IsotopeLabelType, SpectrumClassFilter?, bool?> Key { get; }

            public void Add(IEnumerable<ChromatogramCurve> curves, IdentityPath groupPath, TransitionGroupChromInfo groupChromInfo)
            {
                _curves.AddRange(curves);
                if (_precursorPaths.Contains(groupPath))
                    return;
                _precursorPaths.Add(groupPath);
                if (groupChromInfo?.StartRetentionTime == null || groupChromInfo.EndRetentionTime == null)
                    return;
                _peakStartTime = System.Math.Min(_peakStartTime ?? double.MaxValue, groupChromInfo.StartRetentionTime.Value);
                _peakEndTime = System.Math.Max(_peakEndTime ?? double.MinValue, groupChromInfo.EndRetentionTime.Value);
                _peakApexTime ??= groupChromInfo.RetentionTime;
            }

            public ChromatogramPane ToPane() =>
                new ChromatogramPane(_curves, _precursorPaths, _peakStartTime, _peakEndTime, _peakApexTime);
        }

        /// <summary>
        /// As <see cref="Calculate(IdentityPath,int)"/> for the first of the selected nodes, unless a protein or more
        /// than one peptide is among them: then, as Skyline's chromatogram graph does, one curve per peptide, the sum
        /// of all its transitions, for the peptides with the tallest peaks.
        /// </summary>
        public void Calculate(IList<IdentityPath> selection, int replicateIndex)
        {
            ValueTitle = null;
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
            Panes = ImmutableList<ChromatogramPane>.EMPTY;
            PeakStartTime = PeakEndTime = PeakApexTime = null;
            RetentionTimes = null;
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
            SetSinglePane();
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
            Panes = ImmutableList<ChromatogramPane>.EMPTY;
            PeakStartTime = PeakEndTime = PeakApexTime = null;
            RetentionTimes = null;
            FilePath = null;
            var measuredResults = Document.Settings.MeasuredResults;
            if (measuredResults == null || replicateIndex < 0 || replicateIndex >= measuredResults.Chromatograms.Count)
            {
                Status = GraphStatus.NoResults;
                return;
            }
            var chromatogramSet = measuredResults.Chromatograms[replicateIndex];
            ReplicateName = chromatogramSet.Name;
            measuredResults.TryLoadAllIonsChromatogram(chromatogramSet, extractor, true, out var groupInfos);
            var groupInfo = extractor == ChromExtractor.qc
                ? groupInfos.FirstOrDefault(chromInfo => chromInfo.QcTraceName == QcTraceName)
                : groupInfos.FirstOrDefault();
            var info = groupInfo?.GetTransitionInfo(null, 0, TransformChrom.raw);
            if (info == null)
            {
                Status = GraphStatus.NotInCache;
                return;
            }
            info.Transform(Transform);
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
            ValueTitle = groupInfo.QcTraceTypeWithUnits;
            string label = extractor == ChromExtractor.qc ? QcTraceName : extractor == ChromExtractor.base_peak
                ? string.Format(CultureInfo.CurrentCulture, @"{0} - base peak", fileName)
                : string.Format(CultureInfo.CurrentCulture, @"{0} - TIC", fileName);
            var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
            Curves = ImmutableList.Singleton(new ChromatogramCurve(label, colors[(int)extractor % colors.Count],
                selectedPath, true, info.TimeIntensities));
            SetSinglePane();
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
            ChromatogramGroupInfo groupInfo, float tolerance, TransitionDocNode selectedTransition, int colorOffset)
        {
            var colors = ColorScheme.CurrentColorScheme.TransitionColors;
            int iColor = colorOffset;
            foreach (var transition in transitions)
            {
                var color = colors[iColor++ % colors.Count];
                var chromatogramInfo = groupInfo.GetTransitionInfo(transition, tolerance, Transform);
                var timeIntensities = chromatogramInfo?.TimeIntensities;
                if (timeIntensities == null)
                    continue;
                bool isSelected = ReferenceEquals(transition, selectedTransition);
                yield return new ChromatogramCurve(GraphNodeStyle.GetTitle(transition),
                    isSelected ? ColorScheme.ChromGraphItemSelected : color,
                    new IdentityPath(groupPath, transition.Id), isSelected, timeIntensities)
                {
                    Chromatogram = chromatogramInfo,
                    ScanName = TransitionFullScanInfo.GetName(transition)
                };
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
                var chromatogramInfo = groupInfo.GetTransitionInfo(transition, tolerance, Transform);
                if (chromatogramInfo?.TimeIntensities != null)
                {
                    yield return new ChromatogramCurve(title, ColorScheme.ChromGraphItemSelected, path, true, chromatogramInfo.TimeIntensities)
                    {
                        Chromatogram = chromatogramInfo,
                        ScanName = TransitionFullScanInfo.GetName(transition)
                    };
                }
                yield break;
            }
            var steps = groupInfo.GetAllTransitionInfo(transition, tolerance, regression, Transform);
            for (int step = -regression.StepCount; step <= regression.StepCount; step++)
            {
                var chromatogramInfo = steps.GetChromatogramForStep(step);
                var curve = StepCurve(title, path, step, regression.StepCount, chromatogramInfo?.TimeIntensities);
                curve.Chromatogram = chromatogramInfo;
                curve.ScanName = TransitionFullScanInfo.GetName(transition);
                curve.OptimizationStep = step;
                yield return curve;
            }
        }

        /// <summary>
        /// The scan measured nearest a time on a curve, with the other transitions shown beside it, as clicking the
        /// chromatogram there shows it. Null for a curve that is not of one transition, as a sum of several is not.
        /// </summary>
        public ChromatogramScan FindScan(ChromatogramCurve curve, double time, string documentFilePath)
        {
            if (curve.Chromatogram == null || curve.Times.Count == 0)
                return null;
            // The transitions of a single precursor are all shown, whichever pane they are in
            var curves = PrecursorPaths.Count == 1 ? Curves : Panes.First(pane => pane.Curves.Contains(curve)).Curves;
            if (curve.OptimizationStep.HasValue)
                curves = ImmutableList.Singleton(curve);
            var transitions = curves.Where(c => c.Chromatogram != null)
                .Select(c => TransitionFullScanInfo.Create(c.IdentityPath.Child, c.ScanName, c.Chromatogram, c.Color)).ToList();
            int transitionIndex = transitions.FindIndex(transition => ReferenceEquals(transition.Id, curve.IdentityPath.Child));
            if (curve.OptimizationStep.HasValue)
                transitions.AddRange(GetOtherTransitionsAtStep(curve));
            double measuredTime = time;
            if (curve.Chromatogram.TimeIntervals == null)
            {
                var interpolated = curve.Chromatogram.GetInterpolatedTimeIntensities();
                measuredTime = interpolated.Times[interpolated.IndexOfNearestTime((float)time)];
            }
            var scanProvider = new ScanProvider(documentFilePath, FilePath, curve.Chromatogram.Source, curve.Chromatogram.Times,
                transitions.ToArray(), Document.Settings.MeasuredResults);
            return new ChromatogramScan(scanProvider, transitionIndex,
                MsDataFileScanHelper.FindScanIndex(curve.Chromatogram, measuredTime), curve.OptimizationStep);
        }

        private IEnumerable<TransitionFullScanInfo> GetOtherTransitionsAtStep(ChromatogramCurve curve)
        {
            var measuredResults = Document.Settings.MeasuredResults;
            if (!measuredResults.TryGetChromatogramSet(ReplicateName, out var chromatogramSet, out _))
                return Enumerable.Empty<TransitionFullScanInfo>();
            var group = (TransitionGroupDocNode)Document.FindNode(curve.IdentityPath.Parent);
            var transition = (TransitionDocNode)Document.FindNode(curve.IdentityPath);
            return TransitionFullScanInfo.GetOtherTransitionsAtStep(curve.Chromatogram.GroupInfo, group, transition,
                (float)Document.Settings.TransitionSettings.Instrument.MzMatchTolerance, chromatogramSet.OptimizationFunction,
                curve.OptimizationStep.Value, curve.Color);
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
            bool anyQuantitative = group.Transitions.Any(transition => transition.IsQuantitative(Document.Settings));
            foreach (var transition in transitions)
            {
                if (anyQuantitative && !transition.IsQuantitative(Document.Settings))
                    continue;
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

    /// <summary>One pane of the chromatogram graph: its curves, and the integrated peak of the precursors they show.</summary>
    public class ChromatogramPane
    {
        public ChromatogramPane(IEnumerable<ChromatogramCurve> curves, IEnumerable<IdentityPath> precursorPaths,
            double? peakStartTime, double? peakEndTime, double? peakApexTime)
        {
            Curves = ImmutableList.ValueOf(curves);
            PrecursorPaths = ImmutableList.ValueOf(precursorPaths);
            PeakStartTime = peakStartTime;
            PeakEndTime = peakEndTime;
            PeakApexTime = peakApexTime;
        }

        public ImmutableList<ChromatogramCurve> Curves { get; }

        /// <summary>The precursors whose chromatograms the pane shows, none when its curves are of peptides.</summary>
        public ImmutableList<IdentityPath> PrecursorPaths { get; }

        /// <summary>Where the integrated peak of the pane's precursors starts and ends, or null when none was integrated.</summary>
        public double? PeakStartTime { get; }
        public double? PeakEndTime { get; }

        /// <summary>The retention time of the peak's apex, or null.</summary>
        public double? PeakApexTime { get; }
    }

    /// <summary>A peak labeled on a curve, at the most intense point of the curve within it.</summary>
    public class ChromatogramPeakLabel
    {
        public ChromatogramPeakLabel(double time, double intensity, float? massError, double dotProduct, bool isIsotopeDotProduct,
            IonMobilityFilter ionMobilityFilter, int? peakIndex)
        {
            Time = time;
            Intensity = intensity;
            MassError = massError;
            DotProduct = dotProduct;
            IsIsotopeDotProduct = isIsotopeDotProduct;
            IonMobilityFilter = ionMobilityFilter;
            PeakIndex = peakIndex;
        }

        public double Time { get; }
        public double Intensity { get; }
        public float? MassError { get; }

        /// <summary>The dot-product to show with the peak, or 0 for none.</summary>
        public double DotProduct { get; }
        public bool IsIsotopeDotProduct { get; }
        public IonMobilityFilter IonMobilityFilter { get; }

        /// <summary>Which of the peaks found in the chromatogram this is, or null for the integrated peak.</summary>
        public int? PeakIndex { get; }

        public bool IsIntegrated => !PeakIndex.HasValue;

        /// <summary>The label's text, with the mass error when the user chose to see it.</summary>
        public string GetText()
        {
            return ChromatogramPeakAnnotations.FormatPeakLabel(Time, Settings.Default.ShowMassError ? MassError : null,
                DotProduct, IsIsotopeDotProduct, IonMobilityFilter);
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

        /// <summary>The chromatogram the curve shows, or null when it is a sum of several.</summary>
        public ChromatogramInfo Chromatogram { get; set; }

        /// <summary>The name of the curve's transition in a full-scan graph.</summary>
        public string ScanName { get; set; }

        /// <summary>The step of the optimized parameter the curve was measured at, or null when it is not one of several.</summary>
        public int? OptimizationStep { get; set; }

        /// <summary>The peaks labeled on this curve, the integrated peak first when it is one of them.</summary>
        public ImmutableList<ChromatogramPeakLabel> PeakLabels { get; set; } = ImmutableList<ChromatogramPeakLabel>.EMPTY;

        /// <summary>The points of the integrated peak whose area is shaded, or null for none.</summary>
        public TimeIntensities ShadedPoints { get; set; }

        /// <summary>The intensity up to which the shaded peak is background, or null when none is subtracted.</summary>
        public float? BackgroundLevel { get; set; }

        /// <summary>Whether the transition is used for quantification, true for a curve of several.</summary>
        public bool IsQuantitative { get; set; } = true;

        /// <summary>
        /// The boundaries of the peak chosen when the chromatogram was extracted, for the curve labeled with the
        /// integrated peak where the user has moved it, else null.
        /// </summary>
        public PeakBounds OriginalPeakBounds { get; set; }

        /// <summary>The integrated peak whose measured points can be marked, for the curve picked out, else null.</summary>
        public RetentionTimeValues RawTimePeak { get; set; }
    }

    /// <summary>
    /// A scan a chromatogram was extracted from, and what a full-scan graph needs to show it.
    /// </summary>
    public class ChromatogramScan
    {
        public ChromatogramScan(IScanProvider scanProvider, int transitionIndex, int scanIndex, int? optimizationStep)
        {
            ScanProvider = scanProvider;
            TransitionIndex = transitionIndex;
            ScanIndex = scanIndex;
            OptimizationStep = optimizationStep;
        }

        public IScanProvider ScanProvider { get; }

        /// <summary>The transition whose chromatogram was clicked, among those of the scan provider.</summary>
        public int TransitionIndex { get; }

        /// <summary>The scan's place in the chromatogram, or -1 when the results do not say which scans they came from.</summary>
        public int ScanIndex { get; }

        public int? OptimizationStep { get; }
    }
}
