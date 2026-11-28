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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Stage 1 at its settings' boundaries: the sparse trace storage, linking in ppm against Th,
    /// the gap tolerance, the minimum scan count, the intensity floor quantile, which envelope
    /// peaks are claimed, and the elution-peak test's prominence, flank window and floor.
    /// </summary>
    [TestClass]
    public class CoreTraceTest
    {
        /// <summary>The apex scan of the elution-peak spans.</summary>
        private const int APEX = 15;

        [TestMethod]
        public void TestTraceStorage()
        {
            // Only the span from the first to the last non-zero scan is stored, inner zeros and a
            // negative residual value included; everything else reads as zero.
            var intensities = new[] { 0.0, 0.0, 3.0, 0.0, -1.0, 5.0, 2.0, 0.0, 0.0 };
            var trace = new Trace(7, false, 500.25, 0, intensities);
            Assert.AreEqual(7, trace.Id);
            Assert.IsFalse(trace.IsAnchor);
            Assert.AreEqual(500.25, trace.Mz);
            Assert.AreEqual(0, trace.Charge);
            Assert.AreEqual(9, trace.ScanCount);
            Assert.AreEqual(2, trace.First);
            Assert.AreEqual(6, trace.Last);
            for (int scan = -3; scan < 12; scan++)
                Assert.AreEqual(scan >= 0 && scan < intensities.Length ? intensities[scan] : 0.0, trace[scan], @"scan " + scan);

            // Dense is the full axis, as a new array each time.
            CollectionAssert.AreEqual(intensities, trace.Dense());
            Assert.AreNotSame(trace.Dense(), trace.Dense());

            // CopyTo reads across both ends of the stored span and of the axis.
            var copy = Enumerable.Repeat(9.0, 13).ToArray();
            trace.CopyTo(-2, copy, 13);
            CollectionAssert.AreEqual(new[] { 0.0, 0.0, 0.0, 0.0, 3.0, 0.0, -1.0, 5.0, 2.0, 0.0, 0.0, 0.0, 0.0 }, copy);
            var part = new double[3];
            trace.CopyTo(5, part, 2);
            CollectionAssert.AreEqual(new[] { 5.0, 2.0, 0.0 }, part);

            // PositiveCount counts only values above zero, within the range given and the span.
            Assert.AreEqual(3, trace.PositiveCount(0, 8));
            Assert.AreEqual(3, trace.PositiveCount(-100, 100));
            Assert.AreEqual(0, trace.PositiveCount(3, 4));
            Assert.AreEqual(2, trace.PositiveCount(5, 6));
            Assert.AreEqual(1, trace.PositiveCount(6, 8));
            Assert.AreEqual(0, trace.PositiveCount(7, 8));
            Assert.AreEqual(0, trace.PositiveCount(0, 1));
            Assert.AreEqual(0, trace.PositiveCount(6, 2));

            // A trace with no signal stores nothing.
            var empty = new Trace(1, false, 300.0, 0, new double[5]);
            Assert.AreEqual(0, empty.First);
            Assert.AreEqual(-1, empty.Last);
            CollectionAssert.AreEqual(new double[5], empty.Dense());
            Assert.AreEqual(0, empty.PositiveCount(0, 4));
            Assert.AreEqual(0.0, empty[0]);

            // The span constructor, up to the end of the axis, and its argument checks.
            var anchor = new Trace(2, true, 801.4, 2, 6, 4, new[] { 1.5, 2.5 });
            Assert.IsTrue(anchor.IsAnchor);
            Assert.AreEqual(2, anchor.Charge);
            Assert.AreEqual(4, anchor.First);
            Assert.AreEqual(5, anchor.Last);
            CollectionAssert.AreEqual(new[] { 0.0, 0.0, 0.0, 0.0, 1.5, 2.5 }, anchor.Dense());
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new Trace(3, true, 801.4, 2, 6, -1, new[] { 1.0 }));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new Trace(3, true, 801.4, 2, 6, 5, new[] { 1.0, 2.0 }));
        }

        [TestMethod]
        public void TestTraceBuilderLinking()
        {
            // Two series alternating between m/z values: 8 ppm apart at 1000 and 15 ppm apart at
            // 700, the higher m/z with three times the intensity.
            var scans = Scans(4, s => new[]
            {
                (700.0 + (s % 2 == 1 ? 0.0105 : 0.0), 100.0), (1000.0 + (s % 2 == 1 ? 0.008 : 0.0), s % 2 == 1 ? 300.0 : 100.0)
            });

            // At 10 ppm the 1000 series is one trace, at its intensity-weighted mean m/z, and the
            // 700 series two. An absolute tolerance replaces ppm: at 0.005 Th neither links, at
            // 0.02 Th both do.
            var ppm = TraceBuilder.Build(scans, Unfiltered(2));
            Assert.AreEqual(1, ppm.Count(t => t.Mz > 900.0));
            Assert.AreEqual(2, ppm.Count(t => t.Mz < 900.0));
            var linked = ppm.Single(t => t.Mz > 900.0);
            Assert.AreEqual((1000.0 * 200.0 + 1000.008 * 600.0) / 800.0, linked.Mz, 1e-9);
            CollectionAssert.AreEqual(new[] { 100.0, 300.0, 100.0, 300.0 }, linked.Dense());

            var narrow = Unfiltered(2);
            narrow.MzTolerance = 0.005;
            var narrowTraces = TraceBuilder.Build(scans, narrow);
            Assert.AreEqual(2, narrowTraces.Count(t => t.Mz > 900.0));
            Assert.AreEqual(2, narrowTraces.Count(t => t.Mz < 900.0));
            var wide = Unfiltered(2);
            wide.MzTolerance = 0.02;
            var wideTraces = TraceBuilder.Build(scans, wide);
            Assert.AreEqual(1, wideTraces.Count(t => t.Mz > 900.0));
            Assert.AreEqual(1, wideTraces.Count(t => t.Mz < 900.0));

            // A peak joins the nearest open trace, and only one peak per scan joins a trace: the
            // second of two close peaks starts a trace of its own.
            var crowded = Scans(3, s => s == 1
                ? new[] { (500.0005, 10.0), (500.0035, 10.0), (800.0010, 10.0), (800.0020, 10.0) }
                : new[] { (500.0, 10.0), (500.004, 10.0), (800.0, 10.0) });
            var crowdedTraces = TraceBuilder.Build(crowded, Unfiltered(1));
            var near500 = crowdedTraces.Where(t => t.Mz < 600.0).OrderBy(t => t.Mz).ToList();
            Assert.AreEqual(2, near500.Count);
            Assert.AreEqual((500.0 + 500.0005 + 500.0) / 3.0, near500[0].Mz, 1e-9);
            Assert.AreEqual((500.004 + 500.0035 + 500.004) / 3.0, near500[1].Mz, 1e-9);
            var near800 = crowdedTraces.Where(t => t.Mz > 600.0).OrderBy(t => t.Mz).ToList();
            Assert.AreEqual(2, near800.Count);
            Assert.AreEqual(3, near800[0].PositiveCount(0, 2));
            Assert.AreEqual(800.0020, near800[1].Mz, 1e-9);
            Assert.AreEqual(1, near800[1].First);
            Assert.AreEqual(1, near800[1].Last);

            // The gap tolerance: scans 0, 2, 4 at 300; 0, 3, 6 at 400; 0 to 2 at 500.
            var gapped = Scans(7, s => new[]
                {
                    s % 2 == 0 && s <= 4 ? (300.0, 10.0) : (0.0, 0.0),
                    s % 3 == 0 ? (400.0, 10.0) : (0.0, 0.0),
                    s <= 2 ? (500.0, 10.0) : (0.0, 0.0)
                }.Where(p => p.Item2 > 0.0).ToArray());
            foreach (var (gap, at300, at400) in new[] { (0, 3, 3), (1, 1, 3), (2, 1, 1) })
            {
                var settings = Unfiltered(1);
                settings.GapTolerance = gap;
                var traces = TraceBuilder.Build(gapped, settings);
                Assert.AreEqual(at300, traces.Count(t => Math.Abs(t.Mz - 300.0) < 0.01), @"300 at gap " + gap);
                Assert.AreEqual(at400, traces.Count(t => Math.Abs(t.Mz - 400.0) < 0.01), @"400 at gap " + gap);
                Assert.AreEqual(1, traces.Count(t => Math.Abs(t.Mz - 500.0) < 0.01), @"500 at gap " + gap);
            }

            var gapTwo = Unfiltered(1);
            gapTwo.GapTolerance = 2;
            CollectionAssert.AreEqual(new[] { 10.0, 0.0, 0.0, 10.0, 0.0, 0.0, 10.0 },
                TraceBuilder.Build(gapped, gapTwo).Single(t => Math.Abs(t.Mz - 400.0) < 0.01).Dense());

            // MinScans: the three-scan trace at 500 is kept at 3 and dropped at 4.
            Assert.AreEqual(1, TraceBuilder.Build(gapped, Unfiltered(3)).Count(t => Math.Abs(t.Mz - 500.0) < 0.01));
            Assert.AreEqual(0, TraceBuilder.Build(gapped, Unfiltered(4)).Count(t => Math.Abs(t.Mz - 500.0) < 0.01));

            // A window with no centroids has no traces, and no intensities to take a floor from.
            Assert.AreEqual(0, TraceBuilder.Build(Scans(3, _ => Array.Empty<(double Mz, double Intensity)>()),
                new TraceBuilderSettings()).Count);
        }

        [TestMethod]
        public void TestTraceBuilderFloorAndClaims()
        {
            // Ten centroid traces of three scans, the k-th at a constant 2(k + 1) ions/s (intensity
            // k + 1 at 2 ions/s per unit), counted for 1 s. The floor is the quantile of the ions of all
            // 30 centroids, sorted[floor(q * 29)], and a trace whose highest point counted fewer ions
            // is dropped.
            const double ratePerIntensity = 2.0;
            var peaks = Enumerable.Range(0, 10).Select(k => (200.0 + 10.0 * k, k + 1.0)).ToArray();
            var scans = Scans(3, _ => peaks, ratePerIntensity);
            foreach (var (quantile, kept) in new[] { (0.0, 10), (0.34, 7), (0.5, 6), (1.0, 1) })
            {
                var settings = Unfiltered(3);
                settings.IntensityFloorQuantile = quantile;
                var traces = TraceBuilder.Build(scans, settings);
                Assert.AreEqual(kept, traces.Count, @"quantile " + quantile);
                double lowest = traces.Min(t => t.Dense().Max());
                Assert.AreEqual(2.0 * (10 - kept + 1), lowest, 1e-12, @"quantile " + quantile);
            }

            // An envelope Kronik keeps (in all three scans) becomes an anchor in ion rates and claims its
            // peaks: they form no centroid trace and do not count toward the floor, however
            // intense. An envelope seen in one scan only is not kept and claims nothing, so its
            // peaks, present in every scan, form a centroid trace.
            var withEnvelopes = new List<WindowScan>();
            for (int s = 0; s < 3; s++)
            {
                var all = peaks.Concat(new[] { (601.0, 5000.0), (601.5, 4000.0), (901.0, 3.0), (901.5, 2.0) })
                    .OrderBy(p => p.Item1).ToArray();
                var mzs = all.Select(p => p.Item1).ToArray();
                var envelopes = new List<IsotopeEnvelope>
                {
                    new IsotopeEnvelope(1199.985, 2, 9000f + s, 601.0, 0.99, 600.9, 601.6,
                        new[] { Array.IndexOf(mzs, 601.0), Array.IndexOf(mzs, 601.5) })
                };
                if (s == 0)
                {
                    envelopes.Add(new IsotopeEnvelope(1799.985, 2, 5f, 901.0, 0.99, 900.9, 901.6,
                        new[] { Array.IndexOf(mzs, 901.0), Array.IndexOf(mzs, 901.5) }));
                }

                withEnvelopes.Add(new WindowScan(20.0 + 0.02 * s, ratePerIntensity, 0.01, mzs,
                    all.Select(p => p.Item2).ToArray(), envelopes));
            }

            var half = Unfiltered(3);
            half.IntensityFloorQuantile = 0.5;
            var built = TraceBuilder.Build(withEnvelopes, half);
            var anchor = built.Single(t => t.IsAnchor);
            Assert.AreEqual(1199.985 + TraceBuilder.PROTON, anchor.Mz, 1e-9);
            Assert.AreEqual(2, anchor.Charge);
            CollectionAssert.AreEqual(new[] { 18000.0, 18002.0, 18004.0 }, anchor.Dense());
            Assert.IsFalse(built.Any(t => !t.IsAnchor && Math.Abs(t.Mz - 601.0) < 0.6), @"claimed peaks became a trace");

            // Without the claimed peaks, the 36 centroids put the median at 8 ions/s (0.08 ions in
            // 10 ms scans): the seven traces from 8 ions/s up survive, and neither 901 trace (4 and 6
            // ions/s). Counting the claimed peaks would have put it at 10 ions/s.
            var centroids = built.Where(t => !t.IsAnchor).ToList();
            Assert.AreEqual(7, centroids.Count, string.Join(@"; ", centroids));
            Assert.AreEqual(8.0, centroids.Min(t => t.Dense().Max()), 1e-12);
            var lowFloor = Unfiltered(3);
            var unfloored = TraceBuilder.Build(withEnvelopes, lowFloor);
            Assert.AreEqual(1, unfloored.Count(t => !t.IsAnchor && Math.Abs(t.Mz - 901.0) < 0.01), @"unclaimed peak");
            Assert.AreEqual(1, unfloored.Count(t => !t.IsAnchor && Math.Abs(t.Mz - 901.5) < 0.01), @"unclaimed peak");
            Assert.AreEqual(1, unfloored.Count(t => t.IsAnchor));

            // The floor counts ions, not rates: a trace of 100 ions/s in 1 ms scans (0.1 ion a scan)
            // falls under the 60% floor of 1 ion, and one of 10 ions/s in 100 ms scans (1 ion a scan)
            // stays, though by rate it would be the other way round.
            var mixed = Enumerable.Range(0, 6).Select(s => new WindowScan(20.0 + 0.02 * s, 1.0, s < 3 ? 0.001 : 0.1,
                new[] { s < 3 ? 400.0 : 500.0 }, new[] { s < 3 ? 100.0 : 10.0 }, Array.Empty<IsotopeEnvelope>())).ToList();
            var countFloor = Unfiltered(3);
            countFloor.IntensityFloorQuantile = 0.6;
            var counted = TraceBuilder.Build(mixed, countFloor);
            Assert.AreEqual(1, counted.Count, string.Join(@"; ", counted));
            Assert.AreEqual(500.0, counted[0].Mz, 1e-9);
            CollectionAssert.AreEqual(new[] { 0.0, 0.0, 0.0, 10.0, 10.0, 10.0 }, counted[0].Dense());
        }

        [TestMethod]
        public void TestElutionPeakBoundaries()
        {
            // A width of 2 scans puts the flanks 3 to 6 scans from the apex.
            var settings = new ElutionPeakSettings(2.0);
            Assert.AreEqual(ElutionPeakSettings.DEFAULT_NEIGHBOR_FRACTION, settings.NeighborFraction);
            Assert.AreEqual(ElutionPeakSettings.DEFAULT_MIN_NEIGHBORS, settings.MinNeighbors);
            Assert.AreEqual(ElutionPeakSettings.DEFAULT_PROMINENCE, settings.Prominence);
            Assert.AreEqual(ElutionPeakSettings.DEFAULT_FLOOR_QUANTILE, settings.FloorQuantile);

            // The prominence boundary is inclusive: an apex of exactly 3 x (flank median + floor).
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(Span(30.0, 15.0, 5.0), settings, 5.0));
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(Span(29.99, 15.0, 5.0), settings, 5.0));
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(Span(25.0, 15.0, 5.0), new ElutionPeakSettings(2.0) { Prominence = 2.0 }, 5.0));

            // The floor alone, with empty flanks.
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(Span(30.0, 15.0, 0.0), settings, 10.0));
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(Span(29.99, 15.0, 0.0), settings, 10.0));

            // The flank window: isolated spikes 2 and 7 scans out on both sides are outside it and
            // change nothing; at 3 and 6 scans they are half the flank values and raise its median.
            var outside = Span(100.0, 50.0, 0.0);
            var inside = Span(100.0, 50.0, 0.0);
            foreach (int side in new[] { -1, 1 })
            {
                outside[APEX + 2 * side] = 1000.0;
                outside[APEX + 7 * side] = 1000.0;
                inside[APEX + 3 * side] = 1000.0;
                inside[APEX + 6 * side] = 1000.0;
            }

            Assert.IsTrue(ElutionPeaks.HasSignalPeak(outside, settings, 1.0), @"spikes outside the flanks");
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(inside, settings, 1.0), @"spikes inside the flanks");
            var oneSide = Span(100.0, 50.0, 0.0);
            oneSide[APEX - 3] = 1000.0;
            oneSide[APEX - 6] = 1000.0;
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(oneSide, settings, 1.0), @"a quarter of the flanks is not the median");

            // The neighbor boundary is inclusive: one neighbor at exactly a fifth of the apex counts.
            var lopsided = new double[31];
            lopsided[APEX] = 100.0;
            lopsided[APEX - 1] = 20.0;
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(lopsided, settings, 1.0));
            lopsided[APEX - 1] = 19.99;
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(lopsided, settings, 1.0));
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(lopsided, new ElutionPeakSettings(2.0) { NeighborFraction = 0.1 }, 1.0));

            // At either end of the span, what lies beyond it is zero.
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(new[] { 100.0, 50.0, 0.0, 0.0 }, settings, 1.0));
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(new[] { 0.0, 0.0, 50.0, 100.0 }, settings, 1.0));
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(Array.Empty<double>(), settings, 1.0));

            foreach (double bad in new[] { 0.0, -2.0, double.NaN, double.PositiveInfinity })
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new ElutionPeakSettings(bad));
        }

        /// <summary>
        /// 31 scans: an apex at scan 15 with both neighbors at <paramref name="neighbor"/>, and
        /// <paramref name="flank"/> 3 to 6 scans either side of it.
        /// </summary>
        private static double[] Span(double apex, double neighbor, double flank)
        {
            var span = new double[31];
            span[APEX] = apex;
            span[APEX - 1] = neighbor;
            span[APEX + 1] = neighbor;
            for (int d = 3; d <= 6; d++)
            {
                span[APEX - d] = flank;
                span[APEX + d] = flank;
            }

            return span;
        }

        /// <summary>Settings that keep every trace of at least <paramref name="minScans"/> scans.</summary>
        private static TraceBuilderSettings Unfiltered(int minScans)
        {
            return new TraceBuilderSettings { IntensityFloorQuantile = 0.0, MinScans = minScans };
        }

        /// <summary>
        /// <paramref name="count"/> scans with the centroids <paramref name="peaksOf"/> gives each, no
        /// envelopes, and an exposure of 1 s.
        /// </summary>
        private static List<WindowScan> Scans(int count, Func<int, (double Mz, double Intensity)[]> peaksOf,
            double ratePerIntensity = 1.0)
        {
            return Enumerable.Range(0, count).Select(s =>
            {
                var sorted = peaksOf(s).OrderBy(p => p.Mz).ToArray();
                return new WindowScan(20.0 + 0.02 * s, ratePerIntensity, 1.0, sorted.Select(p => p.Mz).ToArray(),
                    sorted.Select(p => p.Intensity).ToArray(), Array.Empty<IsotopeEnvelope>());
            }).ToList();
        }
    }
}
