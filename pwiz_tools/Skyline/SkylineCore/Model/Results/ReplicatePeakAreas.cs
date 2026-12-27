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
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Themes;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The bars of the Peak Areas - Replicate Comparison graph for a selected node, with no
    /// drawing in it, so any user interface can draw them: one series per transition of a
    /// precursor, stacked, or one per precursor of a peptide, side by side.
    /// </summary>
    public class ReplicatePeakAreas
    {
        public enum GraphStatus
        {
            Ok,
            NoResults,
            NoSelection
        }

        public ReplicatePeakAreas(SrmDocument document)
        {
            Document = document;
            NormalizeOption = NormalizeOption.DEFAULT;
            Status = GraphStatus.NoSelection;
            ReplicateNames = ImmutableList<string>.EMPTY;
            Series = ImmutableList<ReplicateSeries>.EMPTY;
        }

        public SrmDocument Document { get; }

        /// <summary>
        /// How peak areas are normalized. The options that scale the bars after they are
        /// measured, maximum and total, give the areas themselves for the graph to scale, and
        /// calibrated concentrations show the default normalization for now.
        /// </summary>
        public NormalizeOption NormalizeOption { get; set; }

        /// <summary>Leave out the transitions that are not quantitative.</summary>
        public bool QuantitativeOnly { get; set; }

        /// <summary>Which of a precursor's transitions show: all, the MS1 or product ones, or their total.</summary>
        public TransitionDisplay Transitions { get; set; }

        public GraphStatus Status { get; private set; }
        public ImmutableList<string> ReplicateNames { get; private set; }
        public ImmutableList<ReplicateSeries> Series { get; private set; }

        /// <summary>True when the series stack on each other: the transitions of one precursor.</summary>
        public bool IsStacked { get; private set; }

        /// <summary>True when each series is the area of a whole peptide, as when a protein or several peptides are selected.</summary>
        public bool ShowsPeptides { get; private set; }

        /// <summary>The title of the value axis, which names the normalization.</summary>
        public string YAxisTitle { get; private set; }

        /// <summary>
        /// What a precursor's transitions are expected to measure, as Skyline shows it beside the
        /// replicates: its library spectrum, or for full-scan MS1 its isotope distribution.
        /// </summary>
        public ExpectedSource Expected { get; private set; }

        /// <summary>The expected value of each series, when there is an expectation.</summary>
        public ImmutableList<double> ExpectedValues { get; private set; }

        /// <summary>
        /// How well each replicate matches the expectation: its dot product with the library
        /// spectrum or the isotope distribution, or null where it has none.
        /// </summary>
        public ImmutableList<double?> DotProducts { get; private set; }

        /// <summary>The name of the dot product, as Skyline labels it: dotp or idotp.</summary>
        public string DotProductLabel => Expected == ExpectedSource.IsotopeDistribution ? @"idotp" : @"dotp";

        /// <summary>
        /// Fills in the series for the selected node. A transition shows the transitions of its
        /// precursor with it picked out, a precursor its transitions, and a peptide its precursor,
        /// or its precursors side by side when it has more than one.
        /// </summary>
        public void Calculate(IdentityPath selectedPath)
        {
            Series = ImmutableList<ReplicateSeries>.EMPTY;
            IsStacked = false;
            ShowsPeptides = false;
            Expected = ExpectedSource.None;
            ExpectedValues = ImmutableList<double>.EMPTY;
            DotProducts = ImmutableList<double?>.EMPTY;
            var measuredResults = Document.Settings.MeasuredResults;
            if (measuredResults == null)
            {
                Status = GraphStatus.NoResults;
                return;
            }
            ReplicateNames = ImmutableList.ValueOf(measuredResults.Chromatograms.Select(chrom => chrom.Name));
            var normalizeOption = GetEffectiveNormalizeOption();
            YAxisTitle = GetYAxisTitle(GetNormalizationMethod(normalizeOption, Document));
            var selection = GraphSelection.Create(Document, selectedPath);
            if (selection == null)
            {
                Status = GraphStatus.NoSelection;
                return;
            }

            var calculator = new NormalizedValueCalculator(Document);
            var peptide = selection.Peptide;
            var precursor = selection.Precursor;
            var selectedTransition = selection.SelectedTransition;
            // The default is the molecule's own method, or the document's, as Skyline titles it
            var normalizationMethod = calculator.NormalizationMethodForMolecule(peptide, normalizeOption);
            YAxisTitle = GetYAxisTitle(normalizationMethod);
            var series = new List<ReplicateSeries>();
            int stepCount = measuredResults.Chromatograms.Max(chrom => chrom.OptimizationFunction?.StepCount ?? -1);
            if (precursor != null && Transitions == TransitionDisplay.Single && stepCount >= 0)
            {
                // A replicate that optimized a parameter: the areas at each step side by side, as Skyline shows them
                series.AddRange(GetStepSeries(selection, calculator, normalizeOption, precursor, selectedTransition, stepCount));
            }
            else if (precursor != null && Transitions == TransitionDisplay.Total)
            {
                // The precursor's own area, as Skyline totals its transitions
                series.Add(GetPrecursorSeries(selection, calculator, normalizeOption, precursor));
                if (NormalizationMethod.RatioToLabel.Matches(normalizationMethod, precursor.LabelType))
                    YAxisTitle = Resources.AreaReplicateGraphPane_UpdateGraph_Peak_Area;
            }
            else if (precursor != null)
            {
                var precursorPath = selection.GetPrecursorPath(precursor);
                var colors = ColorScheme.CurrentColorScheme.TransitionColors;
                // The products shown by themselves keep the colors they have beside the precursor's isotope peaks
                int iColor = Transitions == TransitionDisplay.Products ? precursor.Transitions.Count(transition => transition.IsMs1) : 0;
                var transitions = Transitions.GetTransitions(Document.Settings, precursor)
                    .Where(transition => !QuantitativeOnly || transition.IsQuantitative(Document.Settings)).ToList();
                foreach (var transition in transitions)
                {
                    bool isSelected = ReferenceEquals(transition, selectedTransition);
                    var color = isSelected ? ColorScheme.ChromGraphItemSelected : colors[iColor % colors.Count];
                    iColor++;
                    var values = TransitionChromInfoData.GetTransitionChromInfoDatas(measuredResults, peptide, precursor, transition)
                        .Select(datas => Mean(datas.Where(data => data.OptimizationStep == 0)
                                                   .Select(data => calculator.GetTransitionDataValue(normalizeOption, data))));
                    series.Add(new ReplicateSeries(GraphNodeStyle.GetTitle(transition), color,
                                                   new IdentityPath(precursorPath, transition.Id), isSelected, values));
                }
                // Ratios do not add up, so they stand side by side, as Skyline draws them
                IsStacked = !(normalizationMethod is NormalizationMethod.RatioToLabel);
                // The standard's own areas are not ratios
                if (NormalizationMethod.RatioToLabel.Matches(normalizationMethod, precursor.LabelType))
                    YAxisTitle = Resources.AreaReplicateGraphPane_UpdateGraph_Peak_Area;
                // Ratios have nothing to expect
                if (IsStacked)
                    CalculateExpected(precursor, transitions, measuredResults.Chromatograms.Count);
            }
            else
            {
                foreach (var group in peptide.TransitionGroups)
                {
                    // The standard's ratio to itself says nothing, so Skyline leaves it out
                    if (NormalizationMethod.RatioToLabel.Matches(normalizationMethod, group.LabelType))
                        continue;
                    series.Add(GetPrecursorSeries(selection, calculator, normalizeOption, group));
                }
            }
            Series = ImmutableList.ValueOf(series);
            Status = GraphStatus.Ok;
        }

        /// <summary>
        /// Fills in one series for each peptide: the sum of its precursors' areas, or the mean of their ratios to the
        /// standard. Shows the peptides with the largest areas when there are too many.
        /// </summary>
        public void CalculatePeptides(IEnumerable<IdentityPath> peptidePaths)
        {
            Calculate(null);
            if (Status == GraphStatus.NoResults)
                return;
            ShowsPeptides = true;
            Status = GraphStatus.Ok;
            var normalizeOption = GetEffectiveNormalizeOption();
            var calculator = new NormalizedValueCalculator(Document);
            var series = new List<ReplicateSeries>();
            foreach (var path in peptidePaths)
            {
                if (!(Document.FindNode(path) is PeptideDocNode peptide))
                    continue;
                var normalizationMethod = calculator.NormalizationMethodForMolecule(peptide, normalizeOption);
                var selection = GraphSelection.Create(Document, path);
                var precursors = peptide.TransitionGroups
                    .Where(group => !NormalizationMethod.RatioToLabel.Matches(normalizationMethod, group.LabelType))
                    .Select(group => GetPrecursorSeries(selection, calculator, normalizeOption, group)).ToList();
                bool isRatio = normalizationMethod is NormalizationMethod.RatioToLabel;
                var values = Enumerable.Range(0, ReplicateNames.Count).Select(i =>
                {
                    var present = precursors.Select(precursor => precursor.Values[i]).OfType<double>().ToList();
                    if (present.Count == 0)
                        return (double?)null;
                    return isRatio ? present.Average() : present.Sum();
                });
                series.Add(new ReplicateSeries(peptide.ModifiedSequenceDisplay, peptide.Color, path, false, values));
            }
            Series = ImmutableList.ValueOf(series.OrderByDescending(s => s.Values.Max() ?? 0).Take(GraphSelection.MAX_PEPTIDES_DISPLAYED));
        }

        /// <summary>
        /// The areas of the selected transition, or else of the precursor, at each optimization step, one series a
        /// step, the middle one named for the node and picked out, the others "Step n", as Skyline names them.
        /// </summary>
        private IEnumerable<ReplicateSeries> GetStepSeries(GraphSelection selection, NormalizedValueCalculator calculator,
            NormalizeOption normalizeOption, TransitionGroupDocNode precursor, TransitionDocNode selectedTransition, int stepCount)
        {
            var measuredResults = Document.Settings.MeasuredResults;
            var peptide = selection.Peptide;
            var precursorPath = selection.GetPrecursorPath(precursor);
            var identityPath = selectedTransition != null ? new IdentityPath(precursorPath, selectedTransition.Id) : precursorPath;
            string title = selectedTransition != null ? GraphNodeStyle.GetTitle(selectedTransition) : GraphNodeStyle.GetTitle(precursor);
            var colors = ColorScheme.CurrentColorScheme.TransitionColors;
            for (int step = -stepCount; step <= stepCount; step++)
            {
                int stepNow = step;
                var values = selectedTransition != null
                    ? TransitionChromInfoData.GetTransitionChromInfoDatas(measuredResults, peptide, precursor, selectedTransition)
                        .Select(datas => Mean(datas.Where(data => data.OptimizationStep == stepNow)
                            .Select(data => calculator.GetTransitionDataValue(normalizeOption, data))))
                    : TransitionGroupChromInfoData.GetTransitionGroupChromInfoDatas(measuredResults, peptide, precursor)
                        .Select(datas => Mean(datas.Where(data => data.OptimizationStep == stepNow)
                            .Select(data => calculator.GetTransitionGroupDataValue(normalizeOption, data))));
                bool isCenter = step == 0;
                yield return new ReplicateSeries(isCenter ? title : StepTitle(step),
                    isCenter ? ColorScheme.ChromGraphItemSelected : colors[(step + stepCount) % colors.Count],
                    identityPath, isCenter, values.ToList());
            }
        }

        /// <summary>An optimization step's name, as Skyline's graphs give it.</summary>
        public static string StepTitle(int step) => string.Format(CultureInfo.CurrentCulture, @"Step {0}", step);

        /// <summary>A precursor's own areas, one series, in its color among the peptide's precursors.</summary>
        private ReplicateSeries GetPrecursorSeries(GraphSelection selection, NormalizedValueCalculator calculator,
                                                   NormalizeOption normalizeOption, TransitionGroupDocNode group)
        {
            var peptide = selection.Peptide;
            var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
            int countLabelTypes = Document.Settings.PeptideSettings.Modifications.CountLabelTypes;
            var color = colors[GraphNodeStyle.GetColorIndex(peptide, group, countLabelTypes) % colors.Count];
            var values = TransitionGroupChromInfoData.GetTransitionGroupChromInfoDatas(Document.Settings.MeasuredResults, peptide, group)
                .Select(datas => Mean(datas.Where(data => data.OptimizationStep == 0)
                                           .Select(data => calculator.GetTransitionGroupDataValue(normalizeOption, data))));
            return new ReplicateSeries(GraphNodeStyle.GetTitle(group), color, selection.GetPrecursorPath(group), false, values);
        }

        /// <summary>
        /// The expectation Skyline shows for a precursor: the isotope distribution when only its
        /// full-scan MS1 transitions are shown, or else its library spectrum.
        /// </summary>
        private void CalculateExpected(TransitionGroupDocNode precursor, IList<TransitionDocNode> transitions, int replicateCount)
        {
            bool showsMs1 = transitions.Any(transition => transition.IsMs1);
            bool showsMsMs = transitions.Any(transition => !transition.IsMs1);
            if (Document.Settings.TransitionSettings.FullScan.IsEnabledMs && showsMs1)
            {
                if (showsMsMs || !precursor.HasIsotopeDist)
                    return;
                Expected = ExpectedSource.IsotopeDistribution;
                ExpectedValues = ImmutableList.ValueOf(transitions.Select(transition =>
                    transition.HasDistInfo ? (double)transition.IsotopeDistInfo.Proportion : 0));
                DotProducts = ImmutableList.ValueOf(Enumerable.Range(0, replicateCount)
                    .Select(i => DotProduct(precursor.GetIsotopeDotProduct(i))));
            }
            else if (precursor.HasLibInfo)
            {
                Expected = ExpectedSource.Library;
                ExpectedValues = ImmutableList.ValueOf(transitions.Select(transition =>
                    transition.HasLibInfo ? (double)transition.LibInfo.Intensity : 0));
                DotProducts = ImmutableList.ValueOf(Enumerable.Range(0, replicateCount)
                    .Select(i => DotProduct(precursor.GetLibraryDotProduct(i))));
            }
        }

        private static double? DotProduct(float? value) =>
            value.HasValue && !float.IsNaN(value.Value) ? value.Value : (double?)null;

        // Percent of the maximum or the total scales the areas themselves, as Skyline measures them
        private NormalizeOption GetEffectiveNormalizeOption() =>
            IsPercentage(NormalizeOption) ? NormalizeOption.NONE : GetEffectiveNormalizeOption(NormalizeOption, Document);

        /// <summary>True for the options a graph applies by scaling its bars: percent of the maximum or the total.</summary>
        public static bool IsPercentage(NormalizeOption normalizeOption) =>
            Equals(normalizeOption, NormalizeOption.MAXIMUM) || Equals(normalizeOption, NormalizeOption.TOTAL);

        /// <summary>
        /// The normalization a peak area graph of the document shows for a chosen one: the default for
        /// a choice the document cannot show, or one that is not a method, such as percent of maximum.
        /// </summary>
        internal static NormalizeOption GetEffectiveNormalizeOption(NormalizeOption normalizeOption, SrmDocument document)
        {
            normalizeOption = (normalizeOption ?? NormalizeOption.DEFAULT).Constrain(document.Settings);
            return normalizeOption.NormalizationMethod == null ? NormalizeOption.DEFAULT : normalizeOption;
        }

        /// <summary>
        /// The method of a normalization for a graph of the whole document: the default is the
        /// document's quantification method.
        /// </summary>
        internal static NormalizationMethod GetNormalizationMethod(NormalizeOption normalizeOption, SrmDocument document) =>
            normalizeOption.NormalizationMethod ?? document.Settings.PeptideSettings.Quantification.NormalizationMethod;

        internal static string GetYAxisTitle(NormalizationMethod normalizationMethod)
        {
            if (normalizationMethod == null)
                return Resources.AreaReplicateGraphPane_UpdateGraph_Peak_Area;
            return normalizationMethod.GetAxisTitle(Resources.AreaReplicateGraphPane_UpdateGraph_Peak_Area);
        }

        // A replicate with several files shows the mean of their areas, as Skyline's default
        private static double? Mean(IEnumerable<double?> values)
        {
            var present = values.OfType<double>().ToList();
            if (present.Count == 0)
                return null;
            return present.Average();
        }
    }

    /// <summary>What a precursor's transitions are expected to measure, if anything.</summary>
    public enum ExpectedSource
    {
        None,
        Library,
        IsotopeDistribution
    }

    /// <summary>One series of bars, a value or none for each replicate.</summary>
    public class ReplicateSeries
    {
        public ReplicateSeries(string label, Color color, IdentityPath identityPath, bool isSelected, IEnumerable<double?> values,
                               IEnumerable<double?> errors = null)
        {
            Label = label;
            Color = color;
            IdentityPath = identityPath;
            IsSelected = isSelected;
            Values = ImmutableList.ValueOf(values);
            Errors = errors == null ? null : ImmutableList.ValueOf(errors);
        }

        public string Label { get; }
        public Color Color { get; }
        public IdentityPath IdentityPath { get; }
        public bool IsSelected { get; }
        public ImmutableList<double?> Values { get; }

        /// <summary>The error of each value, when the values are means of grouped replicates, or null.</summary>
        public ImmutableList<double?> Errors { get; }
    }
}
