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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Themes;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The values of the Peptide Comparison graphs (peak areas and retention times) in one replicate,
    /// with no drawing in it, so any user interface can draw them: a position for each peptide and
    /// charge in the document, as Skyline shows them with its "Total" display, and a series for each
    /// isotope label type, holding the precursor's total area and its peak's start, end and apex.
    /// </summary>
    public class PeptideComparison
    {
        // As Skyline labels them: the shortest prefix of the sequence that tells peptides apart, at least this long
        private const int MIN_LABEL_LENGTH = 3;

        public enum GraphStatus
        {
            Ok,
            NoResults
        }

        public PeptideComparison(SrmDocument document)
        {
            Document = document;
            Status = GraphStatus.NoResults;
            Positions = ImmutableList<PeptidePosition>.EMPTY;
            Series = ImmutableList<PeptideSeries>.EMPTY;
            SelectedIndex = -1;
        }

        public SrmDocument Document { get; }

        /// <summary>How the areas are normalized: the document's default when not set.</summary>
        public NormalizeOption NormalizeOption { get; set; }

        /// <summary>What the areas are, as the value axis names them.</summary>
        public string AreaTitle { get; private set; }

        public GraphStatus Status { get; private set; }
        public string ReplicateName { get; private set; }
        public ImmutableList<PeptidePosition> Positions { get; private set; }
        public ImmutableList<PeptideSeries> Series { get; private set; }

        /// <summary>The position of the selected peptide and charge, or -1.</summary>
        public int SelectedIndex { get; private set; }

        /// <summary>Fills in the values in the replicate, picking out the position of the selection.</summary>
        public void Calculate(int replicateIndex, IdentityPath selectedPath)
        {
            Positions = ImmutableList<PeptidePosition>.EMPTY;
            Series = ImmutableList<PeptideSeries>.EMPTY;
            SelectedIndex = -1;
            var measuredResults = Document.Settings.MeasuredResults;
            if (measuredResults == null || replicateIndex < 0 || replicateIndex >= measuredResults.Chromatograms.Count)
            {
                Status = GraphStatus.NoResults;
                return;
            }
            ReplicateName = measuredResults.Chromatograms[replicateIndex].Name;
            var normalizeOption = ReplicatePeakAreas.GetEffectiveNormalizeOption(NormalizeOption, Document);
            AreaTitle = ReplicatePeakAreas.GetYAxisTitle(normalizeOption);
            var calculator = new NormalizedValueCalculator(Document);

            var prefixes = new UniquePrefixGenerator(Document.Molecules.Select(peptide =>
                new UniquePrefixGenerator.TargetLabel(peptide.ModifiedTarget.DisplayName, peptide.IsProteomic)), MIN_LABEL_LENGTH);
            var labelTypes = Document.MoleculeTransitionGroups.Select(group => group.TransitionGroup.LabelType)
                .Distinct().OrderBy(labelType => labelType.SortOrder).ToList();
            var areas = labelTypes.Select(_ => new List<double?>()).ToList();
            var retentionTimes = labelTypes.Select(_ => new List<RetentionTimeRange>()).ToList();
            var massErrors = labelTypes.Select(_ => new List<double?>()).ToList();
            var positions = new List<PeptidePosition>();
            var selection = GraphSelection.Create(Document, selectedPath);

            foreach (var protein in Document.MoleculeGroups)
            {
                foreach (var peptide in protein.Molecules)
                {
                    var charges = peptide.TransitionGroups.Select(group => group.TransitionGroup.PrecursorAdduct).Distinct().ToList();
                    foreach (var charge in charges)
                    {
                        var groups = peptide.TransitionGroups.Where(group => Equals(group.TransitionGroup.PrecursorAdduct, charge)).ToList();
                        string label = prefixes.GetUniquePrefix(peptide.ModifiedTarget.DisplayName, peptide.IsProteomic) +
                                       (charges.Count > 1 ? Transition.GetChargeIndicator(charge) : string.Empty);
                        var peptidePath = new IdentityPath(protein.PeptideGroup, peptide.Peptide);
                        if (selection != null && ReferenceEquals(selection.Peptide, peptide) &&
                            (selection.Precursor == null || Equals(selection.Precursor.TransitionGroup.PrecursorAdduct, charge)))
                        {
                            if (SelectedIndex < 0)
                                SelectedIndex = positions.Count;
                        }
                        positions.Add(new PeptidePosition(label, peptidePath));
                        for (int iType = 0; iType < labelTypes.Count; iType++)
                        {
                            var group = groups.FirstOrDefault(g => Equals(g.TransitionGroup.LabelType, labelTypes[iType]));
                            var datas = group == null
                                ? new List<TransitionGroupChromInfoData>()
                                : TransitionGroupChromInfoData.GetTransitionGroupChromInfoDatas(measuredResults, peptide, group)[replicateIndex]
                                    .Where(data => data.OptimizationStep == 0).ToList();
                            areas[iType].Add(Mean(datas.Select(data => calculator.GetTransitionGroupDataValue(normalizeOption, data))));
                            retentionTimes[iType].Add(RetentionTimeRange.Mean(datas.Select(data => data.GetRetentionTimes())));
                            massErrors[iType].Add(Mean(datas.Select(data => (double?)data.ChromInfo.MassError)));
                        }
                    }
                }
            }

            var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
            Positions = ImmutableList.ValueOf(positions);
            Series = ImmutableList.ValueOf(labelTypes.Select((labelType, i) =>
                new PeptideSeries(labelType.Title, colors[labelType.SortOrder % colors.Count], areas[i], retentionTimes[i], massErrors[i])
                {
                    IsRatioStandard = NormalizationMethod.RatioToLabel.Matches(normalizeOption.NormalizationMethod, labelType),
                }));
            Status = GraphStatus.Ok;
        }

        private static double? Mean(IEnumerable<double?> values)
        {
            var present = values.OfType<double>().ToList();
            if (present.Count == 0)
                return null;
            return present.Average();
        }
    }

    /// <summary>A peptide and charge along the X axis.</summary>
    public class PeptidePosition
    {
        public PeptidePosition(string label, IdentityPath peptidePath)
        {
            Label = label;
            PeptidePath = peptidePath;
        }

        public string Label { get; }
        public IdentityPath PeptidePath { get; }
    }

    /// <summary>The values of one isotope label type, one or none per position.</summary>
    public class PeptideSeries
    {
        public PeptideSeries(string label, Color color, IEnumerable<double?> areas, IEnumerable<RetentionTimeRange> retentionTimes,
            IEnumerable<double?> massErrors)
        {
            Label = label;
            Color = color;
            Areas = ImmutableList.ValueOf(areas);
            RetentionTimes = ImmutableList.ValueOf(retentionTimes);
            MassErrors = ImmutableList.ValueOf(massErrors);
        }

        public string Label { get; }
        public Color Color { get; }
        public ImmutableList<double?> Areas { get; }
        public ImmutableList<RetentionTimeRange> RetentionTimes { get; }
        /// <summary>The mean mass error in ppm, measured only from full-scan data.</summary>
        public ImmutableList<double?> MassErrors { get; }

        /// <summary>
        /// Whether the areas are normalized as ratios to this label type, whose ratios to itself say
        /// nothing, so that a graph of areas leaves it out, as Skyline does.
        /// </summary>
        public bool IsRatioStandard { get; set; }
    }
}
