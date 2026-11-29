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
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using pwiz.Osprey.Chromatography;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Core.Clustering
{
    /// <summary>The templates and clusters of one isolation window.</summary>
    public sealed class WindowClusterResult
    {
        public WindowClusterResult(IReadOnlyList<ElutionTemplate> templates, IReadOnlyList<Cluster> clusters,
            string profile)
        {
            Templates = templates;
            Clusters = clusters;
            Profile = profile;
        }

        /// <summary>Where the time went, stage by stage, with the counts each stage produced (diagnostic text).</summary>
        public string Profile { get; }

        /// <summary>Every template, known ones included, in the order they were made.</summary>
        public IReadOnlyList<ElutionTemplate> Templates { get; }

        /// <summary>One cluster per template found here (not per known template), accepted or not.</summary>
        public IReadOnlyList<Cluster> Clusters { get; }
    }

    /// <summary>
    /// Template-first clustering of one isolation window (spec Stages 2c to 3d):
    /// <list type="number">
    /// <item>Anchor components: peaks on each anchor trace, found with the Mexican hat at the run's
    /// scale and kept when a template of the run's typical shape explains them (2c).</item>
    /// <item>Grouping: the most intense unused component seeds a template; components whose apex
    /// is within tolerance and whose trace the template explains join; the template is refitted
    /// to all its anchors (the pooled fit) and the members rechecked (2d).</item>
    /// <item>The window fit: every trace is fitted locally to the templates that overlap each
    /// template's support, which gives membership, amplitudes and shared fractions (3a, 3b).</item>
    /// <item>The residual pass: anchors are searched again in what the templates leave
    /// unexplained, for peptides hidden under stronger ones (3c).</item>
    /// <item>Acceptance by anchor and member counts (3d).</item>
    /// </list>
    /// Known templates (Osprey's precursors) take part in every fit but never become clusters.
    /// A clusterer serves one window: every fit it makes weights the traces, ion rates, by the
    /// counting noise of that window's scans (<see cref="Noise"/>).
    /// </summary>
    public sealed class WindowClusterer
    {
        private readonly WindowClusterSettings _settings;
        private readonly EmgShape _typicalShape;

        /// <param name="settings">The run's settings, shared by every window.</param>
        /// <param name="exposure">
        /// Each scan's exposure (injection time, s) on the window's scan axis, so every fit counts the
        /// ions behind each rate; null for traces whose every scan has exposure 1.
        /// </param>
        public WindowClusterer(WindowClusterSettings settings, double[] exposure = null)
        {
            _settings = settings;
            _typicalShape = new EmgShape(0.0, settings.Prior.Sigma, settings.Prior.Tau);
            Noise = settings.Noise.WithExposure(exposure);
        }

        /// <summary>
        /// The run's noise model with this window's exposures: the variances of every fit on the
        /// window's scan axis, here and in <see cref="KnownTemplates"/> and <see cref="TemplateGrouper"/>.
        /// </summary>
        public NoiseModel Noise { get; }

        /// <summary>Receives each stage's profile entry as soon as the stage finishes (diagnostics).</summary>
        public Action<string> Progress { get; set; }

        /// <summary>
        /// Clusters the <paramref name="traces"/> of one window, all on the scan axis
        /// <paramref name="rt"/>. <paramref name="knownShapes"/> are the elution profiles of
        /// precursors already identified (empty in <c>--features all</c> mode).
        /// </summary>
        public WindowClusterResult Run(double[] rt, IReadOnlyList<Trace> traces, IReadOnlyList<EmgShape> knownShapes)
        {
            var templates = knownShapes
                .Select((shape, i) => new ElutionTemplate(i, shape, Array.Empty<int>(), TemplateSource.known))
                .ToList();
            var profile = new StringBuilder();
            var watch = Stopwatch.StartNew();
            // Only anchors are searched for peaks and grouped before the final fit.
            var data = new FitData(traces.Select(t => t.IsAnchor ? t.Dense() : null).ToArray(), null);
            var traceIndex = new Dictionary<int, int>();
            for (int t = 0; t < traces.Count; t++)
                traceIndex[traces[t].Id] = t;
            for (int pass = 0; pass <= _settings.MaxResidualPasses; pass++)
            {
                if (templates.Count > 0)
                {
                    data = Residuals(rt, traces, new WindowLayout(this, rt, templates));
                    Report(profile, $@"residuals {Lap(watch)}; ");
                }

                var components = FindAnchorComponents(rt, traces, data);
                Report(profile, $@"pass {pass}: {components.Count} components {Lap(watch)}, ");
                var source = pass == 0 ? TemplateSource.anchors : TemplateSource.residual_pass;
                var added = GroupAnchors(rt, traces, data, components, templates.Count, source);
                Report(profile, $@"{added.Count} templates {Lap(watch)}; ");
                if (pass == 0 && _settings.GroupTemplates)
                {
                    var grouper = new TemplateGrouper(this, _settings);
                    added = grouper.Group(rt, data.Values, traceIndex, added, templates.Count);
                    Report(profile, $@"{added.Count} groups ({grouper.Summary}) {Lap(watch)}; ");
                }

                // Signal whose apex is within the tolerance of an existing template is co-eluting
                // with it and shares it (spec 2d). A residual there is model mismatch, not a new
                // elution profile, and a near-copy of a template would split its members.
                if (pass > 0)
                {
                    var existing = OccupiedModes(templates);
                    added = added.Where(t => !AnyWithin(existing, t.Shape.Mode, _settings.ApexTolerance))
                        .Select((t, i) => new ElutionTemplate(templates.Count + i, t.Shape, t.AnchorTraceIds, t.Source))
                        .ToList();
                    Report(profile, $@"{added.Count} kept; ");
                }

                if (added.Count == 0)
                    break;
                templates.AddRange(added);
            }

            var clusters = BuildClusters(rt, traces, new WindowLayout(this, rt, templates));
            Report(profile, $@"final fit {Lap(watch)}");
            return new WindowClusterResult(templates, clusters, profile.ToString());
        }

        /// <summary>
        /// The modes, sorted, near which the residual pass makes no new template: each template's, and for a
        /// group (<see cref="TemplateGrouper"/>) also each template it was grouped from. The group's one profile
        /// sits at its members' weighted apex, so it leaves residual signal at an offset member's apex, and a
        /// new template there would split the group again.
        /// </summary>
        internal static double[] OccupiedModes(IEnumerable<ElutionTemplate> templates)
        {
            return templates.SelectMany(t => t.Parts.Select(p => p.Shape.Mode).Append(t.Shape.Mode))
                .OrderBy(m => m).ToArray();
        }

        /// <summary>Whether sorted <paramref name="values"/> has one within <paramref name="tolerance"/> of <paramref name="x"/>.</summary>
        private static bool AnyWithin(double[] values, double x, double tolerance)
        {
            int i = LowerBound(values, x - tolerance);
            return i < values.Length && values[i] <= x + tolerance;
        }

        private void Report(StringBuilder profile, string entry)
        {
            profile.Append(entry);
            Progress?.Invoke(entry);
        }

        /// <summary>Seconds since the last lap, as text, restarting the watch.</summary>
        private static string Lap(Stopwatch watch)
        {
            string text = watch.Elapsed.TotalSeconds.ToString(@"F1", CultureInfo.InvariantCulture) + @"s";
            watch.Restart();
            return text;
        }

        /// <summary>
        /// The scan range a template is fitted over: where it is at least
        /// <see cref="TemplateFit.SUPPORT_FRACTION"/> of its peak, padded for the baseline.
        /// </summary>
        public (int Start, int End) Segment(EmgShape shape, double[] rt)
        {
            var (left, right) = shape.HeightCrossings(TemplateFit.SUPPORT_FRACTION);
            int start = LowerBound(rt, left) - _settings.SegmentPadding;
            int end = LowerBound(rt, right) - 1 + _settings.SegmentPadding;
            return (Math.Max(0, start), Math.Min(rt.Length - 1, end));
        }

        /// <summary>Peaks on the anchor traces that a template of the run's typical shape explains.</summary>
        private List<AnchorComponent> FindAnchorComponents(double[] rt, IReadOnlyList<Trace> traces, FitData data)
        {
            var values = data.Values;
            double scale = _settings.CwtScaleScans;
            int radius = Math.Min((int)Math.Ceiling(5.0 * scale), rt.Length / 2);
            var kernel = CwtPeakDetector.MexicanHatKernel(scale, radius);
            var components = new List<AnchorComponent>();
            for (int t = 0; t < traces.Count; t++)
            {
                if (!traces[t].IsAnchor || values[t].All(v => v <= 0.0))
                    continue;

                var cwt = CwtPeakDetector.Convolve(values[t], kernel);
                foreach (var peak in CwtPeakDetector.FindPeaks(cwt, values[t], rt, 0.0))
                {
                    var provisional = _typicalShape.WithModeAt(rt[peak.ApexIndex]);
                    var (start, end) = Segment(provisional, rt);
                    var fit = TemplateFit.Fit(rt, values[t], start, end, new[] { provisional }, Noise,
                        data.ExplainedOf(t));
                    if (fit.IsMember(0, _settings.MembershipThreshold, _settings.MinSupportPoints))
                    {
                        components.Add(new AnchorComponent(t, rt[peak.ApexIndex], SubScanApex(rt, cwt, peak.ApexIndex),
                            fit.Amplitudes[0]));
                    }
                }
            }

            return components;
        }

        /// <summary>
        /// The apex between scans: the vertex of the parabola through the CWT response at the peak's
        /// scan <paramref name="i"/> and its two neighbors, kept within half a scan of it.
        /// </summary>
        internal static double SubScanApex(double[] rt, double[] cwt, int i)
        {
            if (i <= 0 || i >= cwt.Length - 1)
                return rt[i];
            double curvature = cwt[i - 1] - 2.0 * cwt[i] + cwt[i + 1];
            if (curvature >= 0.0)
                return rt[i];
            double offset = Math.Max(-0.5, Math.Min(0.5, 0.5 * (cwt[i - 1] - cwt[i + 1]) / curvature));
            return offset >= 0.0
                ? rt[i] + offset * (rt[i + 1] - rt[i])
                : rt[i] + offset * (rt[i] - rt[i - 1]);
        }

        /// <summary>Greedy most-intense-first grouping of anchor components into templates (spec 2d).</summary>
        private List<ElutionTemplate> GroupAnchors(double[] rt, IReadOnlyList<Trace> traces, FitData data,
            List<AnchorComponent> components, int firstId, TemplateSource source)
        {
            var order = Enumerable.Range(0, components.Count)
                .OrderByDescending(i => components[i].Amplitude)
                .ToArray();
            var byApex = new ApexIndex(components);
            var used = new bool[components.Count];
            var templates = new List<ElutionTemplate>();
            foreach (int seed in order)
            {
                if (used[seed])
                    continue;
                used[seed] = true;
                var members = new List<int> { seed };
                // Without the refit the template keeps the run's shape, so it is placed where the
                // anchor peaks between scans rather than at its highest scan.
                var shape = _typicalShape.WithModeAt(_settings.RefitTemplates
                    ? components[seed].ApexTime
                    : components[seed].RefinedApex);
                for (int round = 0; round < _settings.MaxGroupingRounds; round++)
                {
                    // Refit only when the membership changed: the same members give the same
                    // shape. A lone anchor keeps the run's typical shape, which one trace of a few
                    // points cannot improve on.
                    bool added = AddExplainedComponents(rt, data, components, byApex, used, members, shape);
                    if (!added && round > 0)
                        break;
                    if (members.Count < 2)
                        break;
                    var refit = _settings.RefitTemplates
                        ? Refit(rt, data, components, members, shape)
                        : AtPooledApex(components, members);
                    if (refit != null)
                        shape = refit;
                    if (!ReleaseUnexplained(rt, data, components, used, members, shape) && !added)
                        break;
                }

                var anchorIds = members.Select(c => traces[components[c].TraceIndex].Id).ToList();
                templates.Add(new ElutionTemplate(firstId + templates.Count, shape, anchorIds, source));
            }

            return templates;
        }

        /// <summary>Adds unused components near the template's apex whose trace it explains.</summary>
        private bool AddExplainedComponents(double[] rt, FitData data, List<AnchorComponent> components,
            ApexIndex byApex, bool[] used, List<int> members, EmgShape shape)
        {
            bool added = false;
            double mode = shape.Mode;
            var (start, end) = Segment(shape, rt);
            var candidates = byApex.Within(mode - _settings.ApexTolerance, mode + _settings.ApexTolerance)
                .OrderByDescending(c => components[c].Amplitude);
            foreach (int candidate in candidates)
            {
                var component = components[candidate];
                if (used[candidate] || members.Any(c => components[c].TraceIndex == component.TraceIndex))
                    continue;

                if (Explains(rt, data, component.TraceIndex, start, end, shape))
                {
                    members.Add(candidate);
                    used[candidate] = true;
                    added = true;
                }
            }

            return added;
        }

        /// <summary>Releases members, other than the seed, that the refitted template no longer explains.</summary>
        private bool ReleaseUnexplained(double[] rt, FitData data, List<AnchorComponent> components,
            bool[] used, List<int> members, EmgShape shape)
        {
            var (start, end) = Segment(shape, rt);
            var released = members.Skip(1)
                .Where(c => !Explains(rt, data, components[c].TraceIndex, start, end, shape))
                .ToList();
            foreach (int c in released)
            {
                members.Remove(c);
                used[c] = false;
            }

            return released.Count > 0;
        }

        /// <summary>The pooled fit of the template to all its members' traces, or null if it fails.</summary>
        private EmgShape Refit(double[] rt, FitData data, List<AnchorComponent> components, List<int> members,
            EmgShape shape)
        {
            var (start, end) = Segment(shape, rt);
            var traceIndices = members.Select(c => components[c].TraceIndex).ToList();
            var memberTraces = traceIndices.Select(t => data.Values[t]).ToList();
            var memberExplained = traceIndices.Select(data.ExplainedOf).ToList();
            return PooledEmgFit.Fit(rt, memberTraces, start, end, Noise, _settings.Prior, shape,
                memberExplained)?.Shape;
        }

        /// <summary>
        /// The run's typical shape at the members' amplitude-weighted apex: the template when
        /// templates are not refitted (<see cref="WindowClusterSettings.RefitTemplates"/>).
        /// </summary>
        private EmgShape AtPooledApex(List<AnchorComponent> components, List<int> members)
        {
            double weight = 0.0;
            double sum = 0.0;
            foreach (int c in members)
            {
                weight += components[c].Amplitude;
                sum += components[c].Amplitude * components[c].RefinedApex;
            }

            return _typicalShape.WithModeAt(sum / weight);
        }

        private bool Explains(double[] rt, FitData data, int traceIndex, int start, int end, EmgShape shape)
        {
            return TemplateFit.Fit(rt, data.Values[traceIndex], start, end, new[] { shape }, Noise,
                    data.ExplainedOf(traceIndex))
                .IsMember(0, _settings.MembershipThreshold, _settings.MinSupportPoints);
        }

        /// <summary>
        /// Each trace minus what every template's local fit explains (spec 3c), with what was taken
        /// out kept for the variances.
        /// </summary>
        private FitData Residuals(double[] rt, IReadOnlyList<Trace> traces, WindowLayout layout)
        {
            // Only anchors are searched for new peaks and grouped, so only their residuals are
            // needed; the centroid traces (most of a window) keep their values and are fitted once,
            // in the final fit.
            var residuals = new double[traces.Count][];
            var explained = new double[traces.Count][];
            for (int t = 0; t < traces.Count; t++)
            {
                if (!traces[t].IsAnchor)
                    continue;

                var values = traces[t].Dense();
                var model = new double[values.Length];
                foreach (var (k, fit) in layout.LocalFits(values))
                {
                    if (fit.Amplitude <= 0.0)
                        continue;
                    var (start, end) = layout.Segments[k];
                    for (int i = start; i <= end; i++)
                        model[i] += fit.Amplitude * layout.Density(k, i);
                }

                residuals[t] = values.Select((v, i) => v - model[i]).ToArray();
                explained[t] = model;
            }

            return new FitData(residuals, explained);
        }

        /// <summary>Members of every template found here, with shared fractions, and acceptance (3b, 3d).</summary>
        private List<Cluster> BuildClusters(double[] rt, IReadOnlyList<Trace> traces, WindowLayout layout)
        {
            var templates = layout.Templates;
            var members = templates.Select(_ => new List<ClusterMember>()).ToArray();
            foreach (var trace in traces)
            {
                var fits = layout.LocalFits(trace.Dense()).Where(f => f.Fit.IsMember).ToList();
                double memberTotal = fits.Sum(f => f.Fit.Amplitude);
                foreach (var (k, fit) in fits)
                    members[k].Add(new ClusterMember(trace, fit.Amplitude, fit.DeltaChiSquare, fit.Amplitude / memberTotal));
            }

            var clusters = new List<Cluster>();
            for (int k = 0; k < templates.Count; k++)
            {
                if (templates[k].Source == TemplateSource.known)
                    continue;
                var ordered = members[k].OrderByDescending(m => m.Amplitude).ToList();
                var rejection = ClusterRejection.none;
                if (ordered.Count(m => m.Trace.IsAnchor) < _settings.MinAnchors)
                    rejection = ClusterRejection.no_anchor_member;
                else if (ordered.Count < _settings.MinMembers)
                    rejection = ClusterRejection.too_few_members;
                clusters.Add(new Cluster(templates[k], ordered, rejection));
            }

            return clusters;
        }

        /// <summary>The index of the first element of sorted <paramref name="values"/> not less than <paramref name="x"/>.</summary>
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

        /// <summary>
        /// The values the anchor search and grouping fit: the traces themselves, or their residuals
        /// with the signal the templates already explain (null before any template exists).
        /// </summary>
        private sealed class FitData
        {
            private readonly double[][] _explained;

            public FitData(double[][] values, double[][] explained)
            {
                Values = values;
                _explained = explained;
            }

            public double[][] Values { get; }

            public double[] ExplainedOf(int traceIndex)
            {
                return _explained?[traceIndex];
            }
        }

        /// <summary>Anchor components sorted by apex time, for finding those near a template's apex.</summary>
        private sealed class ApexIndex
        {
            private readonly int[] _order;
            private readonly double[] _apexTimes;

            public ApexIndex(List<AnchorComponent> components)
            {
                _order = Enumerable.Range(0, components.Count).OrderBy(i => components[i].ApexTime).ToArray();
                _apexTimes = _order.Select(i => components[i].ApexTime).ToArray();
            }

            /// <summary>The components whose apex lies in [<paramref name="from"/>, <paramref name="to"/>].</summary>
            public IEnumerable<int> Within(double from, double to)
            {
                for (int i = LowerBound(_apexTimes, from); i < _apexTimes.Length && _apexTimes[i] <= to; i++)
                    yield return _order[i];
            }
        }

        /// <summary>A peak on one anchor trace (spec 2c).</summary>
        private sealed class AnchorComponent
        {
            public AnchorComponent(int traceIndex, double apexTime, double refinedApex, double amplitude)
            {
                TraceIndex = traceIndex;
                ApexTime = apexTime;
                RefinedApex = refinedApex;
                Amplitude = amplitude;
            }

            public int TraceIndex { get; }

            /// <summary>The time of the peak's scan.</summary>
            public double ApexTime { get; }

            /// <summary>The apex between scans, from the CWT response around the peak's scan.</summary>
            public double RefinedApex { get; }

            /// <summary>The area a template of typical shape gives the peak; orders the seeding.</summary>
            public double Amplitude { get; }
        }

        /// <summary>One template's local fit of one trace.</summary>
        internal sealed class LocalFit
        {
            public LocalFit(double amplitude, double deltaChiSquare, bool isMember)
            {
                Amplitude = amplitude;
                DeltaChiSquare = deltaChiSquare;
                IsMember = isMember;
            }

            public double Amplitude { get; }
            public double DeltaChiSquare { get; }
            public bool IsMember { get; }
        }

        /// <summary>
        /// The templates of a window with each one's segment and the templates overlapping it, so
        /// every trace's local fits are the same small problems.
        /// </summary>
        internal sealed class WindowLayout
        {
            private readonly WindowClusterer _clusterer;
            private readonly double[] _rt;
            private readonly int[] _byStart;
            private readonly int[] _starts;
            private readonly int _maxLength;
            private readonly (int Start, int End)[] _supports;
            private readonly (double Left, double Right)[] _supportTimes;
            private readonly int[] _sampleStarts;
            private readonly double[][] _samples;

            public WindowLayout(WindowClusterer clusterer, double[] rt, IReadOnlyList<ElutionTemplate> templates)
            {
                _clusterer = clusterer;
                _rt = rt;
                Templates = templates;
                Segments = templates.Select(t => clusterer.Segment(t.Shape, rt)).ToArray();
                _supportTimes = templates.Select(t => t.Shape.HeightCrossings(TemplateFit.SUPPORT_FRACTION)).ToArray();
                _supports = _supportTimes.Select(s =>
                    (WindowClusterer.LowerBound(rt, s.Left), WindowClusterer.LowerBound(rt, s.Right) - 1)).ToArray();
                _byStart = Enumerable.Range(0, templates.Count).OrderBy(k => Segments[k].Start).ToArray();
                _starts = _byStart.Select(k => Segments[k].Start).ToArray();
                _maxLength = Segments.Length == 0 ? 0 : Segments.Max(s => s.End - s.Start);

                // The shapes are fixed from here on, so each template is sampled once, over every scan
                // a fit can ask it for: its own segment and the segments of the templates overlapping
                // it. Evaluating the EMG (an exponential and an error function per point) in every
                // trace's every fit was most of the cost of the final fit.
                _sampleStarts = new int[templates.Count];
                _samples = new double[templates.Count][];
                for (int k = 0; k < templates.Count; k++)
                {
                    var (from, to) = Segments[k];
                    foreach (int j in Overlapping(Segments[k].Start, Segments[k].End))
                    {
                        from = Math.Min(from, Segments[j].Start);
                        to = Math.Max(to, Segments[j].End);
                    }

                    _sampleStarts[k] = from;
                    _samples[k] = TemplateFit.Sample(templates[k].Shape, rt, from, to);
                }
            }

            public IReadOnlyList<ElutionTemplate> Templates { get; }

            public (int Start, int End)[] Segments { get; }

            /// <summary>Template <paramref name="k"/>'s unit-area density at <paramref name="scan"/>, a scan of its segment.</summary>
            public double Density(int k, int scan)
            {
                return _samples[k][scan - _sampleStarts[k]];
            }

            /// <summary>
            /// The local fits of the trace, by forward selection: the templates where it has signal
            /// are tried in order of how well each alone explains it, and each joins only if it
            /// still explains the trace beside those already chosen. Fitting all of them at once
            /// failed in dense windows: a template a scan or two from another is nearly the same
            /// curve over a fragment's few points, either one absorbs the signal when the other is
            /// dropped, and neither passed the likelihood-ratio test (on Astral HeLa window 81, most
            /// templates ended with no members and most of a peptide's fragments with no template).
            /// Only the templates overlapping the trace's non-zero runs are considered, so a short
            /// centroid trace costs a few fits however many templates the window has.
            /// </summary>
            public List<(int Template, LocalFit Fit)> LocalFits(double[] values)
            {
                var settings = _clusterer._settings;
                double threshold = settings.MembershipThreshold;
                // Every candidate is ranked, not only those that pass alone: a template's segment
                // can hold a neighbor's peak that nothing in a fit alone models, and the template
                // then passes only once that neighbor is chosen.
                var ranked = new List<(int Template, double DeltaChiSquare)>();
                foreach (int k in TemplatesWithSignal(values))
                {
                    if (Correlation(values, k) < settings.PrescreenCorrelation)
                        continue;
                    var alone = FitWith(values, k, Array.Empty<int>());
                    ranked.Add((k, alone.Amplitudes[0] > 0.0 ? alone.DeltaChiSquare[0] : 0.0));
                }

                var selected = new List<int>();
                foreach (var (k, _) in ranked.OrderByDescending(r => r.DeltaChiSquare))
                {
                    if (FitWith(values, k, selected).IsMember(0, threshold, settings.MinSupportPoints))
                        selected.Add(k);
                }

                // Each chosen template against all the others chosen, the later ones included.
                var fits = new List<(int Template, LocalFit Fit)>();
                foreach (int k in selected)
                {
                    var fit = FitWith(values, k, selected);
                    fits.Add((k, new LocalFit(fit.Amplitudes[0], fit.DeltaChiSquare[0], fit.IsMember(0, threshold, settings.MinSupportPoints))));
                }
                return fits;
            }

            /// <summary>The fit over template <paramref name="k"/>'s segment of it with those of <paramref name="others"/> that overlap it.</summary>
            private TemplateFitResult FitWith(double[] values, int k, IReadOnlyList<int> others)
            {
                var (start, end) = Segments[k];
                var fitted = WithOverlapping(k, others);
                var columns = new double[fitted.Count][];
                var supportPoints = new int[fitted.Count];
                for (int c = 0; c < fitted.Count; c++)
                {
                    int j = fitted[c];
                    columns[c] = new double[end - start + 1];
                    Array.Copy(_samples[j], start - _sampleStarts[j], columns[c], 0, columns[c].Length);
                    supportPoints[c] = TemplateFit.CountWithin(_rt, start, end, _supportTimes[j].Left, _supportTimes[j].Right);
                }

                return TemplateFit.FitSampled(_rt, values, start, end, columns, supportPoints,
                    _clusterer.Noise, null, 1);
            }

            /// <summary>
            /// The Pearson correlation of the trace with template <paramref name="k"/> over the
            /// template's segment, or 0 when either is flat there.
            /// </summary>
            private double Correlation(double[] values, int k)
            {
                if (double.IsNegativeInfinity(_clusterer._settings.PrescreenCorrelation))
                    return 0.0;
                var (start, end) = Segments[k];
                int n = end - start + 1;
                double sumX = 0.0;
                double sumY = 0.0;
                double sumXx = 0.0;
                double sumYy = 0.0;
                double sumXy = 0.0;
                for (int i = start; i <= end; i++)
                {
                    double x = values[i];
                    double y = Density(k, i);
                    sumX += x;
                    sumY += y;
                    sumXx += x * x;
                    sumYy += y * y;
                    sumXy += x * y;
                }

                double varX = sumXx - sumX * sumX / n;
                double varY = sumYy - sumY * sumY / n;
                if (varX <= 0.0 || varY <= 0.0)
                    return 0.0;
                return (sumXy - sumX * sumY / n) / Math.Sqrt(varX * varY);
            }

            /// <summary>Template <paramref name="k"/> first, then those of <paramref name="others"/> whose segment overlaps its own.</summary>
            private List<int> WithOverlapping(int k, IReadOnlyList<int> others)
            {
                var (start, end) = Segments[k];
                var fitted = new List<int> { k };
                foreach (int j in others)
                {
                    if (j != k && Segments[j].End >= start && Segments[j].Start <= end)
                        fitted.Add(j);
                }

                return fitted;
            }

            /// <summary>
            /// The templates where the trace has at least <see cref="WindowClusterSettings.MinMemberPoints"/>
            /// positive points inside the template's significant range; the only ones it can join.
            /// </summary>
            private IEnumerable<int> TemplatesWithSignal(double[] values)
            {
                var found = new HashSet<int>();
                int i = 0;
                while (i < values.Length)
                {
                    if (values[i] <= 0.0)
                    {
                        i++;
                        continue;
                    }

                    int runStart = i;
                    while (i < values.Length && values[i] > 0.0)
                        i++;
                    found.UnionWith(Overlapping(runStart, i - 1));
                }

                int minPoints = _clusterer._settings.MinMemberPoints;
                return found.Where(k => PositiveCount(values, _supports[k].Start, _supports[k].End) >= minPoints)
                    .OrderBy(k => k);
            }

            private static int PositiveCount(double[] values, int start, int end)
            {
                int count = 0;
                for (int i = Math.Max(0, start); i <= end && i < values.Length; i++)
                {
                    if (values[i] > 0.0)
                        count++;
                }

                return count;
            }

            /// <summary>The templates whose segment intersects scans <paramref name="start"/> to <paramref name="end"/>.</summary>
            private IEnumerable<int> Overlapping(int start, int end)
            {
                for (int i = LowerBound(_starts, start - _maxLength); i < _starts.Length && _starts[i] <= end; i++)
                {
                    int k = _byStart[i];
                    if (Segments[k].End >= start)
                        yield return k;
                }
            }

            private static int LowerBound(int[] values, int x)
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
        }
    }
}
