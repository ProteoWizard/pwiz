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
    /// The replicates of a replicate comparison graph gathered into groups by a replicate value,
    /// such as an annotation or the sample type, as Skyline's Group By does. Each group's bar is
    /// the mean of its replicates, with their standard deviation as its error.
    /// </summary>
    public class ReplicateGrouping
    {
        public ReplicateGrouping(SrmDocument document, ReplicateValue groupBy)
        {
            GroupBy = groupBy;
            var chromatograms = document.Settings.MeasuredResults?.Chromatograms ?? new List<ChromatogramSet>();
            var annotationCalculator = new AnnotationCalculator(document);
            var groups = Enumerable.Range(0, chromatograms.Count)
                .GroupBy(index => groupBy.GetValue(annotationCalculator, chromatograms[index])).ToList();
            // With more than two groups, replicates with no value are left out, as Skyline does
            if (groups.Count > 2)
                groups = groups.Where(group => group.Key != null).ToList();
            Names = ImmutableList.ValueOf(groups.Select(group => group.Key?.ToString() ?? string.Empty));
            ReplicateIndexes = ImmutableList.ValueOf(groups.Select(group => ImmutableList.ValueOf(group)));
        }

        public ReplicateValue GroupBy { get; }

        /// <summary>The axis title: the name of the value the replicates are grouped by.</summary>
        public string AxisTitle => GroupBy.Title;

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
        /// The grouping a persisted Group By setting names, or null when it names nothing the
        /// document can group by, so the graph shows each replicate.
        /// </summary>
        public static ReplicateGrouping FromPersistedString(SrmDocument document, string persistedString)
        {
            if (string.IsNullOrEmpty(persistedString) || !document.Settings.HasResults)
                return null;
            var groupBy = ReplicateValue.GetGroupableReplicateValues(document)
                .FirstOrDefault(value => value.ToPersistedString() == persistedString);
            return groupBy == null ? null : new ReplicateGrouping(document, groupBy);
        }
    }
}
