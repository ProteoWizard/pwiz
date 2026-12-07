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
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Themes;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The values of the Peptide Comparison graphs (peak areas and retention times) in one replicate or all,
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

        /// <summary>The order of the peptides along the X axis.</summary>
        public PeptideOrder Order { get; set; }

        /// <summary>Whether to show only the peptides of the selected protein, when one is selected.</summary>
        public bool ProteinOnly { get; set; }

        /// <summary>
        /// Which replicates the values come from: the one chosen, the mean of all of them, or each
        /// peptide's best, as Skyline's Replicates choice gives them.
        /// </summary>
        public PeptideReplicates Replicates { get; set; }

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
            var normalizationMethod = ReplicatePeakAreas.GetNormalizationMethod(normalizeOption, Document);
            AreaTitle = ReplicatePeakAreas.GetYAxisTitle(normalizationMethod);
            var calculator = new NormalizedValueCalculator(Document);

            var prefixes = new UniquePrefixGenerator(Document.Molecules.Select(peptide =>
                new UniquePrefixGenerator.TargetLabel(peptide.ModifiedTarget.DisplayName, peptide.IsProteomic)), MIN_LABEL_LENGTH);
            var labelTypes = Document.MoleculeTransitionGroups.Select(group => group.TransitionGroup.LabelType)
                .Distinct().OrderBy(labelType => labelType.SortOrder).ToList();
            var entries = new List<Entry>();
            var selection = GraphSelection.Create(Document, selectedPath);
            // The protein of the selection, when the graph shows only its peptides
            var scopeProtein = ProteinOnly && selectedPath != null && selectedPath.Length > (int)SrmDocument.Level.MoleculeGroups
                ? Document.FindNode(selectedPath.GetPathTo((int)SrmDocument.Level.MoleculeGroups)) as PeptideGroupDocNode
                : null;

            foreach (var protein in Document.MoleculeGroups)
            {
                if (scopeProtein != null && !ReferenceEquals(protein, scopeProtein))
                    continue;
                foreach (var peptide in protein.Molecules)
                {
                    var charges = peptide.TransitionGroups.Select(group => group.TransitionGroup.PrecursorAdduct).Distinct().ToList();
                    foreach (var charge in charges)
                    {
                        var groups = peptide.TransitionGroups.Where(group => Equals(group.TransitionGroup.PrecursorAdduct, charge)).ToList();
                        var entry = new Entry
                        {
                            Label = prefixes.GetUniquePrefix(peptide.ModifiedTarget.DisplayName, peptide.IsProteomic) +
                                    (charges.Count > 1 ? Transition.GetChargeIndicator(charge) : string.Empty),
                            Path = new IdentityPath(protein.PeptideGroup, peptide.Peptide),
                            IsSelected = selection != null && ReferenceEquals(selection.Peptide, peptide) &&
                                         (selection.Precursor == null || Equals(selection.Precursor.TransitionGroup.PrecursorAdduct, charge)),
                            SortKey = SortKey(groups),
                        };
                        if (Order == PeptideOrder.Time)
                            entry.Label += string.Format(CultureInfo.CurrentCulture, @" ({0:F01})", entry.SortKey ?? 0);
                        var replicateIndexes = GetReplicateIndexes(peptide, replicateIndex);
                        foreach (var labelType in labelTypes)
                        {
                            var group = groups.FirstOrDefault(g => Equals(g.TransitionGroup.LabelType, labelType));
                            var datas = new List<TransitionGroupChromInfoData>();
                            if (group != null)
                            {
                                var datasByReplicate = TransitionGroupChromInfoData.GetTransitionGroupChromInfoDatas(measuredResults, peptide, group);
                                datas.AddRange(replicateIndexes.SelectMany(index => datasByReplicate[index])
                                    .Where(data => data.OptimizationStep == 0));
                            }
                            var areas = datas.Select(data => calculator.GetTransitionGroupDataValue(normalizeOption, data)).ToList();
                            var massErrors = datas.Select(data => (double?)data.ChromInfo.MassError).ToList();
                            entry.Areas.Add(Mean(areas));
                            entry.AreaErrors.Add(StandardDeviation(areas));
                            entry.RetentionTimes.Add(RetentionTimeRange.Mean(datas.Select(data => data.GetRetentionTimes())));
                            entry.MassErrors.Add(Mean(massErrors));
                            entry.MassErrorErrors.Add(StandardDeviation(massErrors));
                        }
                        entries.Add(entry);
                    }
                }
            }

            // Sorted as Skyline sorts them: the largest areas first, the earliest times and the
            // lowest mass errors first; in document order where they are equal
            if (Order == PeptideOrder.Area)
                entries = entries.OrderByDescending(entry => entry.SortKey ?? 0).ToList();
            else if (Order != PeptideOrder.Document)
                entries = entries.OrderBy(entry => entry.SortKey ?? 0).ToList();
            SelectedIndex = entries.FindIndex(entry => entry.IsSelected);
            var positions = entries.Select(entry => new PeptidePosition(entry.Label, entry.Path)).ToList();
            var colors = ColorScheme.CurrentColorScheme.PrecursorColors;
            Positions = ImmutableList.ValueOf(positions);
            Series = ImmutableList.ValueOf(labelTypes.Select((labelType, i) =>
                new PeptideSeries(labelType.Title, colors[labelType.SortOrder % colors.Count],
                    entries.Select(entry => entry.Areas[i]), entries.Select(entry => entry.RetentionTimes[i]),
                    entries.Select(entry => entry.MassErrors[i]))
                {
                    AreaErrors = ImmutableList.ValueOf(entries.Select(entry => entry.AreaErrors[i])),
                    MassErrorErrors = ImmutableList.ValueOf(entries.Select(entry => entry.MassErrorErrors[i])),
                    IsRatioStandard = NormalizationMethod.RatioToLabel.Matches(normalizationMethod, labelType),
                }));
            Status = GraphStatus.Ok;
        }

        /// <summary>
        /// What a peptide and charge is sorted by, from its measurements in every replicate: the
        /// mean retention time of its precursors, or the mean area or mass error of the first of them.
        /// </summary>
        private double? SortKey(IList<TransitionGroupDocNode> groups)
        {
            switch (Order)
            {
                case PeptideOrder.Time:
                    return Mean(groups.Select(group => Mean(group.ChromInfos.Select(info => (double?)info.RetentionTime))));
                case PeptideOrder.Area:
                    return Mean(groups.First().ChromInfos.Select(info => (double?)info.Area));
                case PeptideOrder.MassError:
                    return Mean(groups.First().ChromInfos.Select(info => (double?)info.MassError));
                default:
                    return null;
            }
        }

        // The replicates a peptide's values come from: none when it has no best one
        private IEnumerable<int> GetReplicateIndexes(PeptideDocNode peptide, int replicateIndex)
        {
            switch (Replicates)
            {
                case PeptideReplicates.All:
                    return Enumerable.Range(0, Document.Settings.MeasuredResults.Chromatograms.Count);
                case PeptideReplicates.Best:
                    return peptide.BestResult < 0 ? Enumerable.Empty<int>() : new[] { peptide.BestResult };
                default:
                    return new[] { replicateIndex };
            }
        }

        // The spread of the values, when there are two or more
        private static double? StandardDeviation(IEnumerable<double?> values)
        {
            var present = values.OfType<double>().ToList();
            if (present.Count < 2)
                return null;
            return ReplicateGrouping.StandardDeviation(present);
        }

        /// <summary>A peptide and charge, and its values in each series, before they are sorted.</summary>
        private class Entry
        {
            public string Label { get; set; }
            public IdentityPath Path { get; set; }
            public bool IsSelected { get; set; }
            public double? SortKey { get; set; }
            public List<double?> Areas { get; } = new List<double?>();
            public List<double?> AreaErrors { get; } = new List<double?>();
            public List<RetentionTimeRange> RetentionTimes { get; } = new List<RetentionTimeRange>();
            public List<double?> MassErrors { get; } = new List<double?>();
            public List<double?> MassErrorErrors { get; } = new List<double?>();
        }

        private static double? Mean(IEnumerable<double?> values)
        {
            var present = values.OfType<double>().ToList();
            if (present.Count == 0)
                return null;
            return present.Average();
        }
    }

    /// <summary>The orders Skyline offers for the peptides of a Peptide Comparison graph.</summary>
    public enum PeptideOrder
    {
        Document,
        Time,
        Area,
        MassError
    }

    /// <summary>The replicates Skyline's Peptide Comparison graphs offer to take values from.</summary>
    public enum PeptideReplicates
    {
        Single,
        All,
        Best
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

        /// <summary>The standard deviation of each area, from the files and replicates it is the mean of.</summary>
        public ImmutableList<double?> AreaErrors { get; set; }
        /// <summary>The standard deviation of each mass error.</summary>
        public ImmutableList<double?> MassErrorErrors { get; set; }

        /// <summary>
        /// Whether the areas are normalized as ratios to this label type, whose ratios to itself say
        /// nothing, so that a graph of areas leaves it out, as Skyline does.
        /// </summary>
        public bool IsRatioStandard { get; set; }
    }
}
