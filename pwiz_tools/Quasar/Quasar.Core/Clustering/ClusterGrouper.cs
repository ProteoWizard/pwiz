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
using System.Linq;

namespace pwiz.Quasar.Core.Clustering
{
    /// <summary>Which accepted clusters of a window may share a group spectrum after the window fit.</summary>
    public enum PostGroupRule
    {
        /// <summary>No group spectra.</summary>
        off,

        /// <summary>
        /// Two clusters whose apexes are within <see cref="PostGroupSettings.Width"/> peak widths (FWHM); the
        /// default.
        /// </summary>
        apex,

        /// <summary>
        /// Two clusters within that distance whose summed anchor traces co-elute: their Pearson correlation
        /// over the union of their boundaries beats all but <see cref="PostGroupSettings.NullQuantile"/> of
        /// the window's pairs with the second cluster moved a peak width later.
        /// </summary>
        coelution
    }

    /// <summary>How groups form from the pairs of clusters <see cref="PostGroupRule"/> lets join.</summary>
    public enum PostGroupForm
    {
        /// <summary>
        /// Each cluster with every cluster it may join: one group per cluster with a partner, overlapping, led by
        /// that cluster (a pseudo-spectrum pooled with its neighbors).
        /// </summary>
        neighborhood,

        /// <summary>
        /// A partition: the most intense cluster not yet in a group leads one, with every cluster not yet in a
        /// group that it may join.
        /// </summary>
        seeded
    }

    /// <summary>How a window's accepted clusters are pooled into extra group spectra after the window fit.</summary>
    public sealed class PostGroupSettings
    {
        /// <summary>
        /// The rule by default: on Astral runs, group spectra of the clusters within 1 FWHM gave 15 to 16% more
        /// peptides at an unchanged entrapment FDP.
        /// </summary>
        public const PostGroupRule DEFAULT_RULE = PostGroupRule.apex;

        /// <summary>The farthest two clusters' apexes may be, in run FWHMs, by default.</summary>
        public const double DEFAULT_WIDTH = 1.0;

        /// <summary>The share of pairs moved a peak width apart that the co-elution threshold lets join, by default.</summary>
        public const double DEFAULT_NULL_QUANTILE = 0.05;

        public PostGroupRule Rule { get; set; } = DEFAULT_RULE;

        public PostGroupForm Form { get; set; } = PostGroupForm.neighborhood;

        /// <summary>The farthest two clusters' apexes may be to join, in multiples of the run's FWHM.</summary>
        public double Width { get; set; } = DEFAULT_WIDTH;

        /// <summary>
        /// For <see cref="PostGroupRule.coelution"/>: the share of a window's pairs moved a peak width apart whose
        /// correlation would still pass; the threshold is their 1 - q quantile.
        /// </summary>
        public double NullQuantile { get; set; } = DEFAULT_NULL_QUANTILE;

        public bool IsOn
        {
            get { return Rule != PostGroupRule.off; }
        }
    }

    /// <summary>
    /// Accepted clusters of one window pooled into one extra pseudo-spectrum (<see cref="ClusterGrouper"/>): every
    /// part keeps its own spectrum, and the group's is the union of their members.
    /// </summary>
    public sealed class ClusterGroup
    {
        public ClusterGroup(Cluster lead, IReadOnlyList<Cluster> parts)
        {
            Lead = lead;
            Parts = parts;
        }

        /// <summary>The cluster the group is named after and whose apex it takes.</summary>
        public Cluster Lead { get; }

        /// <summary>Every cluster of the group, the lead first, then by apex.</summary>
        public IReadOnlyList<Cluster> Parts { get; }

        /// <summary>
        /// The union of the parts' members, by m/z: a trace that is a member of several parts appears once, with
        /// the sum of its apex rates in them (ions per second) - what a search pooling the parts' spectra, peaks at
        /// identical m/z summed, sees. <paramref name="excludeTraceId"/> leaves out one trace (a tier 2 precursor).
        /// Also returns, per peak, the number of parts it is a member of.
        /// </summary>
        public (double[] Mzs, double[] Rates, int[] PartCounts) Union(int? excludeTraceId = null)
        {
            var peaks = new Dictionary<int, (double Mz, double Rate, int Parts)>();
            foreach (var part in Parts)
            {
                var shape = part.Template.Shape;
                foreach (var member in part.Members)
                {
                    int id = member.Trace.Id;
                    if (id == excludeTraceId)
                        continue;
                    double rate = member.ApexRate(shape);
                    peaks[id] = peaks.TryGetValue(id, out var peak)
                        ? (peak.Mz, peak.Rate + rate, peak.Parts + 1)
                        : (member.Trace.Mz, rate, 1);
                }
            }

            var ordered = peaks.Values.OrderBy(p => p.Mz).ToArray();
            return (ordered.Select(p => p.Mz).ToArray(), ordered.Select(p => p.Rate).ToArray(),
                ordered.Select(p => p.Parts).ToArray());
        }
    }

    /// <summary>
    /// Pools a window's accepted clusters after the window fit (<see cref="PostGroupSettings"/>). Grouping
    /// templates before the fit gives each group one profile, and weak members of its parts no longer pass; pooling
    /// after it keeps each template's own profile and members, and adds the pooled spectrum beside the parts'.
    /// </summary>
    public sealed class ClusterGrouper
    {
        private readonly PostGroupSettings _settings;
        private readonly double _fwhm;
        private readonly double _cycleTime;

        /// <param name="settings">The rule, form and width.</param>
        /// <param name="fwhm">The run's peak width at half height, in minutes.</param>
        /// <param name="cycleTime">The time between scans of a window, in minutes.</param>
        public ClusterGrouper(PostGroupSettings settings, double fwhm, double cycleTime)
        {
            _settings = settings;
            _fwhm = fwhm;
            _cycleTime = cycleTime;
        }

        /// <summary>Pairs of clusters close enough to test in the last window.</summary>
        public int PairCount { get; private set; }

        /// <summary>Of those, the pairs that may join.</summary>
        public int Joinable { get; private set; }

        /// <summary>
        /// The correlation a pair needed to join in the last window (<see cref="PostGroupRule.coelution"/>); NaN for
        /// the apex rule or a window without pairs.
        /// </summary>
        public double Threshold { get; private set; }

        /// <summary>The scans the null moves the second cluster of a pair: one peak width, at least one scan.</summary>
        public int ShiftScans
        {
            get { return Math.Max(1, (int)Math.Round(_fwhm / _cycleTime)); }
        }

        /// <summary>
        /// The groups of two or more of <paramref name="clusters"/> (one window's accepted clusters, with their
        /// boundaries <paramref name="bounds"/> in minutes), in the order of their lead's apex.
        /// </summary>
        public List<ClusterGroup> Group(double[] rt, IReadOnlyList<Cluster> clusters, IReadOnlyList<(double Start, double End)> bounds)
        {
            int count = clusters.Count;
            var modes = clusters.Select(c => c.Template.Shape.Mode).ToArray();
            var order = Enumerable.Range(0, count).OrderBy(k => modes[k]).ToArray();
            double radius = _settings.Width * _fwhm;
            var pairs = new List<(int I, int J, double R, double Null)>();
            for (int a = 0; a < order.Length; a++)
            {
                for (int b = a + 1; b < order.Length; b++)
                {
                    int i = order[a];
                    int j = order[b];
                    if (modes[j] - modes[i] > radius)
                        break;
                    if (_settings.Rule == PostGroupRule.coelution)
                    {
                        pairs.Add((i, j, CoElution(rt, clusters[i], bounds[i], clusters[j], bounds[j], 0),
                            CoElution(rt, clusters[i], bounds[i], clusters[j], bounds[j], ShiftScans)));
                    }
                    else
                    {
                        pairs.Add((i, j, double.NaN, double.NaN));
                    }
                }
            }

            PairCount = pairs.Count;
            Threshold = double.NaN;
            var partners = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
            IEnumerable<(int I, int J, double R, double Null)> joinable = pairs;
            if (_settings.Rule == PostGroupRule.coelution)
            {
                var nulls = pairs.Select(p => p.Null).Where(r => !double.IsNaN(r)).ToList();
                Threshold = nulls.Count > 0 ? TemplateGrouper.Quantile(nulls, 1.0 - _settings.NullQuantile) : double.NaN;
                double threshold = nulls.Count > 0 ? Threshold : double.NegativeInfinity;
                joinable = pairs.Where(p => p.R > threshold);
            }

            Joinable = 0;
            foreach (var (i, j, _, _) in joinable)
            {
                partners[i].Add(j);
                partners[j].Add(i);
                Joinable++;
            }

            var groups = _settings.Form == PostGroupForm.seeded
                ? Seeded(clusters, partners)
                : Neighborhoods(partners);
            return groups.Select(g => new ClusterGroup(clusters[g.Lead],
                    new[] { g.Lead }.Concat(g.Others.OrderBy(k => modes[k])).Select(k => clusters[k]).ToList()))
                .OrderBy(g => g.Lead.Template.Shape.Mode)
                .ToList();
        }

        /// <summary>
        /// The Pearson correlation of the two clusters' summed anchor traces (anchors that are members of both are
        /// left out of each) over the union of their boundaries, with <paramref name="b"/> and its boundaries moved
        /// <paramref name="shiftScans"/> scans later; NaN when either has no anchor of its own or the segment is
        /// shorter than three scans or flat.
        /// </summary>
        internal static double CoElution(double[] rt, Cluster a, (double Start, double End) boundsA, Cluster b,
            (double Start, double End) boundsB, int shiftScans)
        {
            var idsA = new HashSet<int>(a.Members.Select(m => m.Trace.Id));
            var idsB = new HashSet<int>(b.Members.Select(m => m.Trace.Id));
            var anchorsA = a.Members.Where(m => m.Trace.IsAnchor && !idsB.Contains(m.Trace.Id)).Select(m => m.Trace).ToList();
            var anchorsB = b.Members.Where(m => m.Trace.IsAnchor && !idsA.Contains(m.Trace.Id)).Select(m => m.Trace).ToList();
            if (anchorsA.Count == 0 || anchorsB.Count == 0)
                return double.NaN;
            int start = Math.Min(LowerBound(rt, boundsA.Start), LowerBound(rt, boundsB.Start) + shiftScans);
            int end = Math.Max(UpperBound(rt, boundsA.End), UpperBound(rt, boundsB.End) + shiftScans);
            start = Math.Max(0, start);
            end = Math.Min(rt.Length - 1, end);
            int n = end - start + 1;
            if (n < 3)
                return double.NaN;
            var x = new double[n];
            var y = new double[n];
            for (int k = 0; k < n; k++)
            {
                int scan = start + k;
                foreach (var trace in anchorsA)
                    x[k] += trace[scan];
                foreach (var trace in anchorsB)
                    y[k] += trace[scan - shiftScans];
            }

            return Pearson(x, y);
        }

        /// <summary>One group per cluster with a partner: the cluster and all its partners.</summary>
        private static IEnumerable<(int Lead, List<int> Others)> Neighborhoods(List<int>[] partners)
        {
            return Enumerable.Range(0, partners.Length)
                .Where(k => partners[k].Count > 0)
                .Select(k => (k, partners[k]));
        }

        /// <summary>
        /// The most intense cluster not yet grouped, with its partners not yet grouped, until none is left; groups of
        /// one are dropped.
        /// </summary>
        private static IEnumerable<(int Lead, List<int> Others)> Seeded(IReadOnlyList<Cluster> clusters, List<int>[] partners)
        {
            var intensity = clusters.Select(Intensity).ToArray();
            var grouped = new bool[clusters.Count];
            var groups = new List<(int, List<int>)>();
            foreach (int seed in Enumerable.Range(0, clusters.Count).OrderByDescending(k => intensity[k]).ThenBy(k => k))
            {
                if (grouped[seed])
                    continue;
                grouped[seed] = true;
                var others = partners[seed].Where(k => !grouped[k]).ToList();
                foreach (int k in others)
                    grouped[k] = true;
                if (others.Count > 0)
                    groups.Add((seed, others));
            }

            return groups;
        }

        /// <summary>The sum of a cluster's members' apex rates.</summary>
        internal static double Intensity(Cluster cluster)
        {
            var shape = cluster.Template.Shape;
            return cluster.Members.Sum(m => m.ApexRate(shape));
        }

        private static double Pearson(double[] x, double[] y)
        {
            double meanX = x.Average();
            double meanY = y.Average();
            double sxy = 0.0, sxx = 0.0, syy = 0.0;
            for (int k = 0; k < x.Length; k++)
            {
                double dx = x[k] - meanX;
                double dy = y[k] - meanY;
                sxy += dx * dy;
                sxx += dx * dx;
                syy += dy * dy;
            }

            return sxx > 0.0 && syy > 0.0 ? sxy / Math.Sqrt(sxx * syy) : double.NaN;
        }

        /// <summary>The first index whose time is at or after <paramref name="x"/>.</summary>
        private static int LowerBound(double[] values, double x)
        {
            int lo = 0, hi = values.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (values[mid] < x)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }

        /// <summary>The last index whose time is at or before <paramref name="x"/>.</summary>
        private static int UpperBound(double[] values, double x)
        {
            int lo = 0, hi = values.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (values[mid] <= x)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo - 1;
        }
    }
}
