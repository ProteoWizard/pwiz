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
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Features;

namespace pwiz.Quasar.Core.Traces
{
    /// <summary>The settings of Stage 1 (spec, Stage 1: Traces).</summary>
    public sealed class TraceBuilderSettings
    {
        public double PpmTolerance { get; set; } = 10.0;

        /// <summary>
        /// When positive, centroids are linked within this m/z (Th) instead of
        /// <see cref="PpmTolerance"/>: the scan-to-scan m/z precision on unit-resolution data.
        /// </summary>
        public double MzTolerance { get; set; }

        /// <summary>
        /// When set (unit resolution), a centroid trace holding an elution peak becomes an anchor:
        /// there are no isotope envelopes to anchor templates.
        /// </summary>
        public ElutionPeakSettings ElutionPeaks { get; set; }

        /// <summary>A centroid trace may skip this many scans in a row and continue.</summary>
        public int GapTolerance { get; set; } = 1;

        /// <summary>Traces seen in fewer scans are dropped.</summary>
        public int MinScans { get; set; } = 3;

        /// <summary>
        /// Centroid traces whose highest point, in the ions its scan counted, is below this quantile
        /// of the ions of the window's centroids are dropped. A setting, because the low-abundance
        /// tail is where the unassigned peptides are likely to be. The floor counts ions, not ion
        /// rates: it drops traces too weak to carry evidence, and one ion in a short injection is a
        /// high rate but still one ion.
        /// </summary>
        public double IntensityFloorQuantile { get; set; } = 0.2;

        public KronikSettings Kronik { get; set; } = KronikSettings.Default;
    }

    /// <summary>
    /// Stage 1 for one isolation window: turns its scans into <see cref="Trace"/>s on the
    /// window's scan axis, in ion rates (ions per second, <see cref="WindowScan.RatePerIntensity"/>),
    /// so a scan's injection time is not stamped on every profile; each scan's
    /// <see cref="WindowScan.Exposure"/> carries what the noise model needs to count its ions.
    /// <list type="number">
    /// <item>Anchor traces: Hardklor envelopes linked across scans by Kronik, one trace per
    /// persistent feature, at the singly charged monoisotopic m/z. The envelope's intensity
    /// already sums its isotopes; this is the deconvolution.</item>
    /// <item>Centroid traces: every peak no kept envelope claims, linked across scans at
    /// <see cref="TraceBuilderSettings.PpmTolerance"/> with up to
    /// <see cref="TraceBuilderSettings.GapTolerance"/> missed scans, as Kronik links envelopes.</item>
    /// </list>
    /// </summary>
    public static class TraceBuilder
    {
        /// <summary>Proton mass, for the singly charged m/z of a neutral monoisotopic mass.</summary>
        public const double PROTON = 1.007276467;

        /// <summary>Builds the traces of one window from its scans in time order.</summary>
        public static List<Trace> Build(IReadOnlyList<WindowScan> scans, TraceBuilderSettings settings)
        {
            var traces = new List<Trace>();
            var claimed = AddAnchorTraces(scans, settings, traces);
            AddCentroidTraces(scans, settings, claimed, traces);
            return traces;
        }

        /// <summary>
        /// Adds one anchor trace per Kronik feature and returns, per scan, the peaks its envelopes
        /// claim, so the centroid traces do not count them a second time.
        /// </summary>
        private static HashSet<int>[] AddAnchorTraces(IReadOnlyList<WindowScan> scans, TraceBuilderSettings settings,
            List<Trace> traces)
        {
            var keys = scans.Select(s => (IReadOnlyList<EnvelopeKey>)s.Envelopes
                .Select(e => new EnvelopeKey(e.MonoMass, e.Charge, e.Intensity)).ToList()).ToList();
            var linked = Kronik.Link(keys, settings.Kronik);
            var claimed = scans.Select(_ => new HashSet<int>()).ToArray();
            var anchorIntensities = linked.Features.Select(_ => new double[scans.Count]).ToArray();
            for (int s = 0; s < scans.Count; s++)
            {
                var featureOf = linked.FeatureOf[s];
                for (int e = 0; e < featureOf.Length; e++)
                {
                    int feature = featureOf[e];
                    if (feature < 0)
                        continue;
                    var envelope = scans[s].Envelopes[e];
                    anchorIntensities[feature][s] += envelope.Intensity * scans[s].RatePerIntensity;
                    claimed[s].UnionWith(envelope.PeakIndices);
                }
            }

            for (int f = 0; f < linked.Features.Count; f++)
            {
                var feature = linked.Features[f];
                traces.Add(new Trace(traces.Count, true, feature.MonoMass + PROTON, feature.Charge, anchorIntensities[f]));
            }

            return claimed;
        }

        /// <summary>Links the unclaimed peaks of every scan into centroid traces and adds those that pass the filters.</summary>
        private static void AddCentroidTraces(IReadOnlyList<WindowScan> scans, TraceBuilderSettings settings,
            HashSet<int>[] claimed, List<Trace> traces)
        {
            var finished = new List<OpenTrace>();
            var open = new List<OpenTrace>();
            var allRates = new List<double>();
            var allIons = new List<double>();
            for (int s = 0; s < scans.Count; s++)
            {
                var scan = scans[s];
                var extended = new HashSet<OpenTrace>();
                var started = new List<OpenTrace>();
                var openMzs = open.Select(t => t.LastMz).ToArray();
                for (int p = 0; p < scan.Mzs.Length; p++)
                {
                    if (claimed[s].Contains(p) || scan.Intensities[p] <= 0.0)
                        continue;
                    double mz = scan.Mzs[p];
                    double rate = scan.Intensities[p] * scan.RatePerIntensity;
                    double ions = rate * scan.Exposure;
                    allRates.Add(rate);
                    allIons.Add(ions);
                    double tolerance = settings.MzTolerance > 0.0 ? settings.MzTolerance : mz * settings.PpmTolerance * 1e-6;
                    var match = NearestOpen(open, openMzs, mz, tolerance, extended);
                    if (match != null)
                    {
                        match.Add(s, mz, rate, ions);
                        extended.Add(match);
                    }
                    else
                    {
                        var trace = new OpenTrace();
                        trace.Add(s, mz, rate, ions);
                        started.Add(trace);
                    }
                }

                // Traces not extended for more than the gap tolerance are closed.
                var stillOpen = new List<OpenTrace>();
                foreach (var trace in open)
                {
                    if (s - trace.LastScan > settings.GapTolerance)
                        finished.Add(trace);
                    else
                        stillOpen.Add(trace);
                }

                stillOpen.AddRange(started);
                open = stillOpen.OrderBy(t => t.LastMz).ToList();
            }

            finished.AddRange(open);
            double floor = Quantile(allIons, settings.IntensityFloorQuantile);
            var elution = settings.ElutionPeaks;
            double peakFloor = elution != null ? Quantile(allRates, elution.FloorQuantile) : 0.0;
            foreach (var trace in finished)
            {
                if (trace.ScanCount < settings.MinScans || trace.MaxIons < floor)
                    continue;
                var built = trace.ToTrace(traces.Count, scans.Count, false);
                if (elution != null && ElutionPeaks.HasSignalPeak(Span(built), elution, peakFloor))
                    built = trace.ToTrace(built.Id, scans.Count, true);
                traces.Add(built);
            }
        }

        /// <summary>A trace's values from its first to its last scan.</summary>
        private static double[] Span(Trace trace)
        {
            var span = new double[trace.Last - trace.First + 1];
            trace.CopyTo(trace.First, span, span.Length);
            return span;
        }

        /// <summary>
        /// The open trace nearest <paramref name="mz"/> within <paramref name="tolerance"/> (m/z) that
        /// has not taken a peak from this scan yet, or null.
        /// </summary>
        private static OpenTrace NearestOpen(List<OpenTrace> open, double[] openMzs, double mz, double tolerance,
            HashSet<OpenTrace> extended)
        {
            int i = Array.BinarySearch(openMzs, mz);
            if (i < 0)
                i = ~i;
            OpenTrace best = null;
            double bestDistance = tolerance;
            for (int j = Math.Max(0, i - 2); j < Math.Min(openMzs.Length, i + 2); j++)
            {
                double distance = Math.Abs(openMzs[j] - mz);
                if (distance <= bestDistance && !extended.Contains(open[j]))
                {
                    best = open[j];
                    bestDistance = distance;
                }
            }

            return best;
        }

        private static double Quantile(List<double> values, double quantile)
        {
            if (values.Count == 0)
                return 0.0;
            var sorted = values.ToArray();
            Array.Sort(sorted);
            int index = (int)Math.Floor(quantile * (sorted.Length - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, index))];
        }

        /// <summary>A centroid trace being linked: its points so far, as rates, and its most ions in one scan.</summary>
        private sealed class OpenTrace
        {
            private readonly List<int> _scans = new List<int>();
            private readonly List<double> _rates = new List<double>();
            private double _weightedMz;
            private double _weight;

            public int LastScan => _scans[_scans.Count - 1];
            public double LastMz { get; private set; }
            public int ScanCount => _scans.Count;

            /// <summary>The most ions any one of its points counted.</summary>
            public double MaxIons { get; private set; }

            public void Add(int scan, double mz, double rate, double ions)
            {
                _scans.Add(scan);
                _rates.Add(rate);
                LastMz = mz;
                _weightedMz += mz * rate;
                _weight += rate;
                MaxIons = Math.Max(MaxIons, ions);
            }

            /// <summary>The trace, at its rate-weighted mean m/z.</summary>
            public Trace ToTrace(int id, int scanCount, bool isAnchor)
            {
                int first = _scans.Min();
                var span = new double[_scans.Max() - first + 1];
                for (int i = 0; i < _scans.Count; i++)
                    span[_scans[i] - first] += _rates[i];
                return new Trace(id, isAnchor, _weight > 0.0 ? _weightedMz / _weight : LastMz, 0, scanCount, first, span);
            }
        }
    }
}
