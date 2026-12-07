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
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The replicates of a replicate comparison graph in the order Skyline's Order chooses, and
    /// gathered into groups by a replicate value, such as an annotation or the sample type, as
    /// Skyline's Group By does. Each group's bar is the mean of its replicates, with their
    /// standard deviation as its error.
    /// </summary>
    public class ReplicateGrouping
    {
        /// <param name="document">The document whose replicates are shown</param>
        /// <param name="groupBy">The value to group the replicates by, or null to show each one</param>
        /// <param name="orderBy">The value to order the replicates by, or null for no value</param>
        /// <param name="byAcquiredTime">Whether to order them by when their first file was acquired</param>
        public ReplicateGrouping(SrmDocument document, ReplicateValue groupBy, ReplicateValue orderBy = null,
                                 bool byAcquiredTime = false)
        {
            GroupBy = groupBy;
            OrderBy = orderBy;
            var chromatograms = document.Settings.MeasuredResults?.Chromatograms ?? new List<ChromatogramSet>();
            var annotationCalculator = new AnnotationCalculator(document);
            // Ordered as Skyline orders them, each sort stable, and grouped in that order
            IEnumerable<int> indexes = Enumerable.Range(0, chromatograms.Count);
            if (byAcquiredTime)
                indexes = indexes.OrderBy(index => chromatograms[index].MSDataFileInfos.FirstOrDefault()?.RunStartTime ?? DateTime.MaxValue);
            if (orderBy != null)
                indexes = indexes.OrderBy(index => orderBy.GetValue(annotationCalculator, chromatograms[index]), CollectionUtil.ColumnValueComparer);
            var ordered = indexes.ToList();
            if (groupBy == null)
            {
                Names = ImmutableList.ValueOf(ordered.Select(index => chromatograms[index].Name));
                ReplicateIndexes = ImmutableList.ValueOf(ordered.Select(index => ImmutableList.Singleton(index)));
                return;
            }
            var groups = ordered.GroupBy(index => groupBy.GetValue(annotationCalculator, chromatograms[index])).ToList();
            // With more than two groups, replicates with no value are left out, as Skyline does
            if (groups.Count > 2)
                groups = groups.Where(group => group.Key != null).ToList();
            Names = ImmutableList.ValueOf(groups.Select(group => group.Key?.ToString() ?? string.Empty));
            ReplicateIndexes = ImmutableList.ValueOf(groups.Select(group => ImmutableList.ValueOf(group)));
        }

        /// <summary>The value the replicates are grouped by, or null when each is shown alone.</summary>
        public ReplicateValue GroupBy { get; }

        /// <summary>The value the replicates are ordered by, or null.</summary>
        public ReplicateValue OrderBy { get; }

        /// <summary>The axis title: the name of the value the replicates are grouped by, or null.</summary>
        public string AxisTitle => GroupBy?.Title;

        public ImmutableList<string> Names { get; }
        public ImmutableList<ImmutableList<int>> ReplicateIndexes { get; }

        /// <summary>The group of a replicate, or -1 when it is in none.</summary>
        public int GroupOf(int replicateIndex)
        {
            for (int iGroup = 0; iGroup < ReplicateIndexes.Count; iGroup++)
            {
                if (ReplicateIndexes[iGroup].Contains(replicateIndex))
                    return iGroup;
            }
            return -1;
        }

        /// <summary>
        /// The series with a value per group, in place of one per replicate: the mean of the
        /// replicates that have one, and their standard deviation as its error.
        /// </summary>
        public ReplicateSeries Group(ReplicateSeries series)
        {
            var means = new List<double?>();
            var errors = new List<double?>();
            foreach (var indexes in ReplicateIndexes)
            {
                var values = indexes.Select(index => series.Values[index]).OfType<double>().ToList();
                means.Add(values.Count == 0 ? (double?)null : values.Average());
                errors.Add(values.Count < 2 ? (double?)null : StandardDeviation(values));
            }
            return new ReplicateSeries(series.Label, series.Color, series.IdentityPath, series.IsSelected, means, errors);
        }

        /// <summary>
        /// The series with the coefficient of variation of each group's replicates, in percent or
        /// as a decimal, as Skyline's CV Values shows it, or none for a group of fewer than two.
        /// </summary>
        public ReplicateSeries GroupCv(ReplicateSeries series, bool asDecimal)
        {
            var cvs = ReplicateIndexes.Select(indexes =>
            {
                var values = indexes.Select(index => series.Values[index]).OfType<double>().ToList();
                if (values.Count < 2)
                    return (double?)null;
                double cv = StandardDeviation(values) / values.Average();
                return asDecimal ? cv : cv * 100;
            });
            return new ReplicateSeries(series.Label, series.Color, series.IdentityPath, series.IsSelected, cvs);
        }

        /// <summary>
        /// The series with a peak per group, in place of one per replicate: each of its times the
        /// mean of the replicates that have a peak, as Skyline shows them.
        /// </summary>
        public RetentionTimeSeries Group(RetentionTimeSeries series)
        {
            var ranges = ReplicateIndexes.Select(indexes =>
            {
                var present = indexes.Select(index => series.Ranges[index]).Where(range => range != null).ToList();
                if (present.Count == 0)
                    return null;
                return new RetentionTimeRange(present.Average(r => r.Start), present.Average(r => r.End),
                                              present.Average(r => r.RetentionTime), present.Average(r => r.Fwhm));
            });
            return new RetentionTimeSeries(series.Label, series.Color, series.IdentityPath, series.IsSelected, ranges);
        }

        internal static double StandardDeviation(IList<double> values)
        {
            double mean = values.Average();
            return Math.Sqrt(values.Sum(value => (value - mean) * (value - mean)) / (values.Count - 1));
        }

        /// <summary>
        /// The grouping and order that persisted Group By and Order settings name, or null when
        /// they name neither, so the graph shows each replicate in document order.
        /// </summary>
        public static ReplicateGrouping FromPersistedStrings(SrmDocument document, string groupByPersisted,
                                                             string orderByPersisted, bool byAcquiredTime)
        {
            if (!document.Settings.HasResults)
                return null;
            var values = ReplicateValue.GetGroupableReplicateValues(document).ToList();
            var groupBy = Find(values, groupByPersisted);
            var orderBy = Find(values, orderByPersisted);
            if (groupBy == null && orderBy == null && !byAcquiredTime)
                return null;
            return new ReplicateGrouping(document, groupBy, orderBy, byAcquiredTime);
        }

        private static ReplicateValue Find(IEnumerable<ReplicateValue> values, string persistedString) =>
            string.IsNullOrEmpty(persistedString) ? null : values.FirstOrDefault(value => value.ToPersistedString() == persistedString);
    }
}
