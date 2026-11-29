/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.Globalization;
using System.Linq;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Core.Clustering
{
    /// <summary>
    /// Groups a window's anchor templates by their whole elution
    /// (<see cref="WindowClusterSettings.GroupTemplates"/>): most templates are single isotope envelopes,
    /// different fragments of one peptide, and as separate columns of the window fit they compete for
    /// its traces. Two templates are joinable when one shared profile explains both templates' anchor
    /// points, over their union, as well as the two profiles do: a likelihood-ratio statistic under the
    /// noise model, scaled by the pair's own overdispersion. The threshold is calibrated in each window
    /// against a null: every pair is also tested with the second template and its anchors moved a peak
    /// width later, and a pair is joinable only below the <see cref="WindowClusterSettings.GroupNullQuantile"/>
    /// quantile of those statistics (and below a cap, the membership threshold times
    /// <see cref="WindowClusterSettings.GroupThresholdFactor"/>). Groups form by complete linkage
    /// over the joinable pairs, closest first, so templates
    /// shifted step by step do not chain into one group; single linkage
    /// (<see cref="WindowClusterSettings.GroupLinkage"/>) lets them chain within a peak width. Each group gets
    /// one profile: the run's shape at its members' amplitude-weighted apex, with every member's anchors and
    /// the members as its parts.
    /// </summary>
    /// <remarks>
    /// On Astral HeLa windows 80 to 84, judged at the membership threshold alone, 1,192 of 2,076 pairs (57%)
    /// were still joinable a peak width apart: weak single-anchor templates cannot tell a shift of a peak
    /// width, so a fixed chi-square threshold would chain distinct peptides into groups.
    /// </remarks>
    internal sealed class TemplateGrouper
    {
        private readonly WindowClusterer _clusterer;
        private readonly WindowClusterSettings _settings;
        private readonly EmgShape _typicalShape;

        /// <summary>The window's noise model with its exposures moved <see cref="_shiftedBy"/> scans later, for the null.</summary>
        private NoiseModel _shiftedNoise;
        private int _shiftedBy;

        public TemplateGrouper(WindowClusterer clusterer, WindowClusterSettings settings)
        {
            _clusterer = clusterer;
            _settings = settings;
            _typicalShape = new EmgShape(0.0, settings.Prior.Sigma, settings.Prior.Tau);
        }

        /// <summary>Pairs of templates close enough to test (modes within a peak width), in the last grouping.</summary>
        public int PairCount { get; private set; }

        /// <summary>Of those, the joinable pairs.</summary>
        public int Joinable { get; private set; }

        /// <summary>Of those pairs moved a peak width apart, the ones that would still have been joinable.</summary>
        public int NullJoined { get; private set; }

        /// <summary>Of the joinable pairs, the ones the linkage left in different groups.</summary>
        public int Apart { get; private set; }

        /// <summary>
        /// The statistic below which a pair was joinable in the last grouping: the cap
        /// (<see cref="WindowClusterSettings.GroupThresholdFactor"/> times the membership threshold), or the
        /// <see cref="WindowClusterSettings.GroupNullQuantile"/> quantile of the pairs moved a peak width apart
        /// when that is lower.
        /// </summary>
        public double Threshold { get; private set; }

        /// <summary>The counts of the last grouping, as text for the window's profile.</summary>
        public string Summary
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture,
                    @"{0} pairs, {1} joinable below {2:F2}, {3} joinable a peak width apart, {4} joinable left apart",
                    PairCount, Joinable, Threshold, NullJoined, Apart);
            }
        }

        /// <summary>The joinable pairs of the last grouping (template indexes, lower first) and their statistics.</summary>
        internal IReadOnlyDictionary<(int, int), double> JoinableStatistics { get; private set; }

        /// <summary>
        /// The groups of <paramref name="templates"/>, numbered from <paramref name="firstId"/> in the order
        /// of their first member. <paramref name="values"/> holds each trace's points (null for traces that
        /// are not anchors) and <paramref name="traceIndex"/> maps a trace id to its index there. A template
        /// alone in its group is kept as it is.
        /// </summary>
        public List<ElutionTemplate> Group(double[] rt, IReadOnlyList<double[]> values,
            IReadOnlyDictionary<int, int> traceIndex, IReadOnlyList<ElutionTemplate> templates, int firstId)
        {
            var anchors = templates.Select(t => t.AnchorTraceIds.Select(id => traceIndex[id]).ToArray()).ToArray();
            var weights = templates.Select((t, k) => Strength(rt, values, anchors[k], t.Shape)).ToArray();
            double radius = 2.0 * _settings.ApexTolerance;
            int shiftScans = Math.Max(1, (int)Math.Round(radius / _settings.CycleTime));
            var order = Enumerable.Range(0, templates.Count).OrderBy(k => templates[k].Shape.Mode).ToArray();
            var statistics = new Dictionary<(int, int), double>();
            var pairs = new List<(int I, int J, double Statistic)>();
            var nulls = new List<double>();
            for (int a = 0; a < order.Length; a++)
            {
                for (int b = a + 1; b < order.Length; b++)
                {
                    int i = order[a];
                    int j = order[b];
                    if (templates[j].Shape.Mode - templates[i].Shape.Mode > radius)
                        break;
                    pairs.Add((Math.Min(i, j), Math.Max(i, j), JoinStatistic(rt, values, anchors[i], templates[i].Shape,
                        weights[i], anchors[j], templates[j].Shape, weights[j], 0)));
                    nulls.Add(JoinStatistic(rt, values, anchors[i], templates[i].Shape, weights[i],
                        anchors[j], templates[j].Shape, weights[j], shiftScans));
                }
            }

            // Joinable: below the cap (the membership threshold by default) and below the statistic that only
            // the null quantile of the pairs moved a peak width apart reach; at 1 every shifted pair may join.
            double cap = _settings.GroupThresholdFactor * _settings.MembershipThreshold;
            double nullThreshold = _settings.GroupNullQuantile < 1.0
                ? Quantile(nulls, _settings.GroupNullQuantile)
                : double.PositiveInfinity;
            Threshold = Math.Min(cap, nullThreshold);
            PairCount = pairs.Count;
            NullJoined = nulls.Count(d => d < Threshold);
            foreach (var (i, j, statistic) in pairs.Where(p => p.Statistic < Threshold))
                statistics[(i, j)] = statistic;
            Joinable = statistics.Count;
            JoinableStatistics = statistics;
            var groups = _settings.GroupLinkage == TemplateLinkage.single
                ? SingleLinkage(templates.Count, statistics, templates.Select(t => t.Shape.Mode).ToArray(), radius)
                : CompleteLinkage(templates.Count, statistics);
            var groupOf = new int[templates.Count];
            for (int n = 0; n < groups.Count; n++)
            {
                foreach (int k in groups[n])
                    groupOf[k] = n;
            }
            Apart = statistics.Keys.Count(p => groupOf[p.Item1] != groupOf[p.Item2]);
            return groups.Select((members, n) => ToTemplate(firstId + n, members, templates, weights)).ToList();
        }

        /// <summary>
        /// Complete-linkage groups of <paramref name="count"/> items: the joinable pairs, closest first, merge
        /// two groups only when every pair across them is joinable. Groups are listed by their first member,
        /// members in order.
        /// </summary>
        internal static List<List<int>> CompleteLinkage(int count, IReadOnlyDictionary<(int, int), double> joinable)
        {
            return Link(count, joinable,
                (a, b) => a.All(x => b.All(y => joinable.ContainsKey((Math.Min(x, y), Math.Max(x, y))))));
        }

        /// <summary>
        /// Single-linkage groups of <paramref name="count"/> items: the joinable pairs, closest first, merge
        /// two groups whenever the merged group's <paramref name="modes"/> span at most
        /// <paramref name="maxSpan"/>, so templates may join step by step but never spread beyond it.
        /// </summary>
        internal static List<List<int>> SingleLinkage(int count, IReadOnlyDictionary<(int, int), double> joinable,
            double[] modes, double maxSpan)
        {
            return Link(count, joinable,
                (a, b) => a.Concat(b).Max(k => modes[k]) - a.Concat(b).Min(k => modes[k]) <= maxSpan);
        }

        /// <summary>
        /// Groups of <paramref name="count"/> items: the joinable pairs, closest first, merge their two groups
        /// when <paramref name="canMerge"/> allows it. Groups are listed by their first member, members in order.
        /// </summary>
        private static List<List<int>> Link(int count, IReadOnlyDictionary<(int, int), double> joinable,
            Func<List<int>, List<int>, bool> canMerge)
        {
            var groupOf = Enumerable.Range(0, count).ToArray();
            var members = Enumerable.Range(0, count).Select(k => new List<int> { k }).ToArray();
            foreach (var pair in joinable.OrderBy(p => p.Value).ThenBy(p => p.Key.Item1).ThenBy(p => p.Key.Item2))
            {
                int gi = groupOf[pair.Key.Item1];
                int gj = groupOf[pair.Key.Item2];
                if (gi == gj)
                    continue;
                if (!canMerge(members[gi], members[gj]))
                    continue;
                int keep = Math.Min(gi, gj);
                int drop = Math.Max(gi, gj);
                foreach (int k in members[drop])
                    groupOf[k] = keep;
                members[keep].AddRange(members[drop]);
                members[drop].Clear();
            }

            return members.Where(m => m.Count > 0).Select(m => m.OrderBy(k => k).ToList()).OrderBy(m => m[0]).ToList();
        }

        /// <summary>
        /// The likelihood-ratio statistic for one shared profile against two: how much worse the run's shape
        /// at the pair's amplitude-weighted apex fits both templates' anchors than each template fits its own,
        /// over the union of the three profiles' segments, divided by the separate fits' chi-square per degree
        /// of freedom when that exceeds 1. The second template and its anchors are first moved
        /// <paramref name="shiftScans"/> scans later, for the null; each moved point keeps the
        /// exposure of the scan it was measured in.
        /// </summary>
        internal double JoinStatistic(double[] rt, IReadOnlyList<double[]> values, int[] anchorsA, EmgShape shapeA,
            double weightA, int[] anchorsB, EmgShape shapeB, double weightB, int shiftScans)
        {
            if (shiftScans != 0)
                shapeB = shapeB.WithModeAt(shapeB.Mode + shiftScans * _settings.CycleTime);
            double total = weightA + weightB;
            double mode = total > 0.0
                ? (weightA * shapeA.Mode + weightB * shapeB.Mode) / total
                : 0.5 * (shapeA.Mode + shapeB.Mode);
            var shared = _typicalShape.WithModeAt(mode);
            var (startA, endA) = _clusterer.Segment(shapeA, rt);
            var (startB, endB) = _clusterer.Segment(shapeB, rt);
            var (startS, endS) = _clusterer.Segment(shared, rt);
            int start = Math.Min(startA, Math.Min(startB, startS));
            int end = Math.Max(endA, Math.Max(endB, endS));
            int n = end - start + 1;
            if (n <= 3)
                return double.PositiveInfinity;

            double separate = 0.0;
            double together = 0.0;
            int freedom = 0;
            var noise = _clusterer.Noise;
            foreach (int t in anchorsA)
            {
                separate += ChiSquare(rt, values[t], start, end, shapeA, noise);
                together += ChiSquare(rt, values[t], start, end, shared, noise);
                freedom += n - 3;
            }

            var noiseB = ShiftedNoise(shiftScans);
            foreach (int t in anchorsB)
            {
                var shifted = Shift(values[t], shiftScans);
                separate += ChiSquare(rt, shifted, start, end, shapeB, noiseB);
                together += ChiSquare(rt, shifted, start, end, shared, noiseB);
                freedom += n - 3;
            }

            double dispersion = freedom > 0 ? Math.Max(1.0, separate / freedom) : 1.0;
            return (together - separate) / dispersion;
        }

        /// <summary>The <paramref name="q"/> quantile of <paramref name="values"/> (the order statistic below it); infinity for none.</summary>
        internal static double Quantile(List<double> values, double q)
        {
            if (values.Count == 0)
                return double.PositiveInfinity;
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, (int)Math.Floor(q * (sorted.Length - 1))))];
        }

        /// <summary>The template's anchors' total area under its own profile, which weighs its apex in a group.</summary>
        private double Strength(double[] rt, IReadOnlyList<double[]> values, int[] anchors, EmgShape shape)
        {
            var (start, end) = _clusterer.Segment(shape, rt);
            double strength = 0.0;
            foreach (int t in anchors)
            {
                var fit = TemplateFit.Fit(rt, values[t], start, end, new[] { shape }, _clusterer.Noise, null, 0);
                strength += Math.Max(0.0, fit.Amplitudes[0]);
            }

            return strength;
        }

        private static double ChiSquare(double[] rt, double[] values, int start, int end, EmgShape shape, NoiseModel noise)
        {
            return TemplateFit.Fit(rt, values, start, end, new[] { shape }, noise, null, 0).ChiSquare;
        }

        /// <summary>
        /// The window's noise model for traces moved <paramref name="scans"/> scans later
        /// (<see cref="Shift"/>): the point now at scan i was counted at scan i - scans, so it keeps
        /// that scan's exposure; a scan nothing moves into keeps its own.
        /// </summary>
        private NoiseModel ShiftedNoise(int scans)
        {
            var noise = _clusterer.Noise;
            var exposure = noise.Exposure;
            if (scans == 0 || exposure == null)
                return noise;
            if (_shiftedNoise == null || _shiftedBy != scans)
            {
                var shifted = new double[exposure.Count];
                for (int i = 0; i < shifted.Length; i++)
                    shifted[i] = i - scans >= 0 && i - scans < shifted.Length ? exposure[i - scans] : exposure[i];
                _shiftedNoise = noise.WithExposure(shifted);
                _shiftedBy = scans;
            }

            return _shiftedNoise;
        }

        /// <summary>The trace moved <paramref name="scans"/> scans later; zero where nothing moves in.</summary>
        private static double[] Shift(double[] values, int scans)
        {
            if (scans == 0)
                return values;
            var shifted = new double[values.Length];
            for (int i = Math.Max(0, scans); i < values.Length && i - scans < values.Length; i++)
                shifted[i] = values[i - scans];
            return shifted;
        }

        /// <summary>One group as a template: a lone member as it is, otherwise the run's shape at the weighted apex.</summary>
        private ElutionTemplate ToTemplate(int id, List<int> members, IReadOnlyList<ElutionTemplate> templates, double[] weights)
        {
            if (members.Count == 1)
            {
                var only = templates[members[0]];
                return new ElutionTemplate(id, only.Shape, only.AnchorTraceIds, only.Source);
            }

            double total = members.Sum(k => weights[k]);
            double mode = total > 0.0
                ? members.Sum(k => weights[k] * templates[k].Shape.Mode) / total
                : members.Average(k => templates[k].Shape.Mode);
            var anchorIds = members.SelectMany(k => templates[k].AnchorTraceIds).Distinct().ToList();
            var parts = members.Select(k => templates[k]).ToList();
            return new ElutionTemplate(id, _typicalShape.WithModeAt(mode), anchorIds, templates[members[0]].Source, parts);
        }
    }
}
