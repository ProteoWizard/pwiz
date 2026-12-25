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
using pwiz.Osprey.Core;
using pwiz.Osprey.Demux;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Tests for <see cref="ScanningDemultiplexer"/>, <see cref="FragmentChannelFinder"/> and
    /// <see cref="ScanningLayout"/> against synthetic sweeps simulated through the same
    /// transmission the solve uses: a trapezoid like the one measured on a ZenoTOF 8600, flat
    /// within 2 Th of the precursor and falling to zero at 9.5 Th, stepped 1.18 Th.
    /// </summary>
    [TestClass]
    public class ScanningDemuxTest
    {
        private const double STEP = 1.18;
        private const double FIRST_CENTER = 500.0;
        private const int BINS = 60;
        private const int CYCLES = 9;

        // The most the solve may misplace of a weak fragment's ions, as a fraction of what an even split does.
        private const double WEAK_MAX_MISPLACED_OF_EVEN = 0.65;

        /// <summary>
        /// Channels: a fragment with a few ppm of jitter across its cells is one channel; two
        /// fragments 30 ppm apart are two; two within the tolerance are one; a weak lone peak is in
        /// none; and shuffling the peaks does not change which peaks share a channel.
        /// </summary>
        [TestMethod]
        public void TestScanningChannelFinder()
        {
            var random = new Random(3);
            var mz = new List<double>();
            var ions = new List<double>();
            var source = new List<int>();
            void AddFragment(double center, double amount, int id)
            {
                for (int cell = 0; cell < 16; cell++)
                {
                    mz.Add(center * (1 + (random.NextDouble() - 0.5) * 4e-6));
                    ions.Add(amount);
                    source.Add(id);
                }
            }
            AddFragment(400.2, 20, 0);
            AddFragment(400.2 * (1 + 30e-6), 20, 1);
            AddFragment(700.3, 20, 2);
            AddFragment(700.3 * (1 + 6e-6), 5, 3);  // within 10 ppm of fragment 2
            mz.Add(900.9);  // one weak lone peak
            ions.Add(1);
            source.Add(4);

            var channel = new int[mz.Count];
            int channels = FragmentChannelFinder.Find(mz.ToArray(), ions.ToArray(), 10, 8, channel);
            Assert.AreEqual(3, channels);
            AssertOneChannelPerSource(channel, source, 0);
            AssertOneChannelPerSource(channel, source, 1);
            AssertOneChannelPerSource(channel, source, 2);
            Assert.AreNotEqual(ChannelOf(channel, source, 0), ChannelOf(channel, source, 1));
            Assert.AreEqual(ChannelOf(channel, source, 2), ChannelOf(channel, source, 3));
            Assert.AreEqual(-1, ChannelOf(channel, source, 4));

            // The same peaks in reverse order: the same grouping and channel numbering.
            var reversed = new int[mz.Count];
            FragmentChannelFinder.Find(Enumerable.Reverse(mz).ToArray(), Enumerable.Reverse(ions).ToArray(), 10, 8,
                reversed);
            for (int i = 0; i < mz.Count; i++)
                Assert.AreEqual(channel[i], reversed[mz.Count - 1 - i]);
        }

        /// <summary>
        /// The channels and weighted solve on a stepped staggered acquisition: twelve bins,
        /// windows of two bins in one set and offset by one bin in the other, the sets acquired
        /// half a cycle apart. With a constant elution the interpolation is exact, so each
        /// spectrum's observed peaks are apportioned exactly to their sources' bins, including a
        /// fragment two bins share.
        /// </summary>
        [TestMethod]
        public void TestStaggeredDemuxRecovers()
        {
            const int bins = 12, cycles = 10;
            var windows = new List<(int First, int Last, double Offset)>();
            for (int b = 0; b < bins; b += 2)
                windows.Add((b, b + 1, 0.0));
            for (int b = 1; b + 1 < bins; b += 2)
                windows.Add((b, b + 1, 0.5));
            var a = new double[windows.Count, bins];
            for (int r = 0; r < windows.Count; r++)
            {
                for (int j = windows[r].First; j <= windows[r].Last; j++)
                    a[r, j] = 1;
            }
            // The last is 2 ions in one bin: every fragment is solved, however weak.
            var sources = new[]
            {
                (Bin: 3, Mz: 500.1, Amount: 100.0), (Bin: 6, Mz: 500.1, Amount: 60.0), (Bin: 5, Mz: 610.2, Amount: 80.0),
                (Bin: 8, Mz: 720.3, Amount: 2.0),
            };

            // The default solve, the solve from block-wide channels, repeated weighting, and the lasso with its refit are
            // all exact here.
            foreach (var parameters in new[]
                     {
                         new ScanningDemuxParams(), new ScanningDemuxParams { PeakCentered = false },
                         new ScanningDemuxParams { WeightingPasses = 3 }, new ScanningDemuxParams { L1Z = 1, L1Refit = true },
                     })
            {
                var unit = SimulateStaggered(a, windows, cycles, sources, null);
                var result = ScanningDemultiplexer.DemuxInterpolatedUnit(unit, parameters);
                Assert.AreEqual(0, result.PassedThrough.Count);
                Assert.AreEqual(result.Channels, result.ChannelsSolved);
                for (int s = 0; s < unit.OutputSpectrum.Length; s++)
                {
                    var w = windows[unit.OutputRow[s]];
                    for (int bin = w.First; bin <= w.Last; bin++)
                    {
                        foreach (var fragment in sources.GroupBy(t => t.Mz))
                        {
                            double expected = fragment.Where(t => t.Bin == bin).Sum(t => t.Amount);
                            double found = result.Demultiplexed
                                .Where(p => p.Cycle == unit.OutputSpectrum[s] && p.Bin == bin && Math.Abs(p.Mz - fragment.Key) < 1e-6)
                                .Sum(p => p.Ions);
                            Assert.AreEqual(expected, found, 1e-6 * 100, string.Format(@"L1 z {0}, spectrum {1}, bin {2}, m/z {3}",
                                parameters.L1Z, unit.OutputSpectrum[s], bin, fragment.Key));
                        }
                    }
                }
                // Each spectrum keeps only its own window's bins.
                Assert.IsTrue(result.Demultiplexed.All(p =>
                {
                    var w = windows[unit.OutputRow[Array.IndexOf(unit.OutputSpectrum, p.Cycle)]];
                    return w.First <= p.Bin && p.Bin <= w.Last;
                }));
            }

            // Under counting noise, on weak fragments, the lasso writes fewer pieces, and like the solve without it
            // divides every ion acquired: it never drops a peak.
            var weak = Enumerable.Range(1, 10).Select(b => (Bin: b, Mz: 400.0 + b, Amount: 6.0)).ToArray();
            var plain = ScanningDemultiplexer.DemuxInterpolatedUnit(
                SimulateStaggered(a, windows, cycles, weak, new Random(5)), new ScanningDemuxParams());
            var lasso = ScanningDemultiplexer.DemuxInterpolatedUnit(
                SimulateStaggered(a, windows, cycles, weak, new Random(5)), new ScanningDemuxParams { L1Z = 1 });
            Assert.IsTrue(lasso.Demultiplexed.Count < plain.Demultiplexed.Count,
                string.Format(@"{0} pieces written with the lasso, {1} without", lasso.Demultiplexed.Count, plain.Demultiplexed.Count));
            Assert.AreEqual(plain.Demultiplexed.Sum(p => p.Ions), lasso.Demultiplexed.Sum(p => p.Ions), 1e-3);
        }

        /// <summary>
        /// The staggered solve takes only the windows and bins that can bear on a peak, which must not change its split:
        /// on a block crowded with fragments, under counting noise and with uneven fill times, every split is that of the
        /// whole block's equations, solved here without any of the shortcuts.
        /// </summary>
        [TestMethod]
        public void TestStaggeredSolveMatchesWholeBlock()
        {
            const int bins = 14, cycles = 10, fragments = 60;
            var windows = new List<(int First, int Last, double Offset)>();
            for (int b = 0; b < bins; b += 2)
                windows.Add((b, b + 1, 0.0));
            for (int b = 1; b + 1 < bins; b += 2)
                windows.Add((b, b + 1, 0.5));
            // The ends of the windows either side of the block, without which its equations have more than one solution.
            windows.Add((0, 0, 0.5));
            windows.Add((bins - 1, bins - 1, 0.5));
            int rows = windows.Count;
            var a = new double[rows, bins];
            for (int r = 0; r < rows; r++)
            {
                for (int j = windows[r].First; j <= windows[r].Last; j++)
                    a[r, j] = 1;
            }
            var random = new Random(3);
            // From one bin to nearly all of them, so the connected bins run from a pair to the whole block.
            var sources = Enumerable.Range(0, fragments).SelectMany(i => Enumerable.Range(0, bins)
                .Where(b => random.Next(fragments) <= i)
                .Select(b => (Bin: b, Mz: 400.0 + i, Amount: 1 + 40 * random.NextDouble()))).ToArray();
            foreach (bool weighted in new[] { false, true })
            {
                var parameters = new ScanningDemuxParams { PoissonWeights = weighted };
                var unit = SimulateStaggered(a, windows, cycles, sources, new Random(17));
                unit.RowExposure = unit.RowTimes.Select(times => times.Select(t => 0.5 + random.NextDouble()).ToArray()).ToArray();
                var split = ScanningDemultiplexer.DemuxInterpolatedUnit(unit, parameters).Demultiplexed
                    .GroupBy(p => (p.Cycle, Fragment: (int)Math.Round(p.Mz)))
                    .ToDictionary(g => g.Key, g => g.GroupBy(p => p.Bin).ToDictionary(p => p.Key, p => p.Sum(q => q.Ions)));
                int partial = 0;
                for (int s = 0; s < unit.OutputSpectrum.Length; s++)
                {
                    for (int i = 0; i < fragments; i++)
                    {
                        var y = Enumerable.Range(0, rows).Select(r => SignalAt(unit, r, 400 + i, unit.OutputTime[s])).ToArray();
                        int own = unit.OutputRow[s];
                        if (y[own] <= 0)
                            continue;
                        if (y.Any(v => v <= 0))
                            partial++;
                        var unweighted = SolveBlock(a, y, Enumerable.Repeat(1.0, rows).ToArray());
                        var x = unweighted;
                        if (weighted)
                        {
                            x = SolveBlock(a, y, Enumerable.Range(0, rows).Select(r =>
                            {
                                double exposure = ScanningDemultiplexer.InterpolateLinear(unit.RowTimes[r], unit.RowExposure[r], unit.OutputTime[s]);
                                double expected = Enumerable.Range(0, bins).Sum(j => a[r, j] * unweighted[j]);
                                return exposure / Math.Max(expected, parameters.WeightFloorIons / exposure);
                            }).ToArray());
                        }
                        double total = Enumerable.Range(0, bins).Sum(j => a[own, j] * x[j]);
                        split.TryGetValue((unit.OutputSpectrum[s], 400 + i), out var found);
                        for (int bin = windows[own].First; bin <= windows[own].Last; bin++)
                        {
                            double expected = total > 0 ? y[own] * x[bin] / total : 0;
                            double actual = found != null && found.TryGetValue(bin, out double ions) ? ions : 0;
                            Assert.AreEqual(expected, actual, 1e-5 * y[own], string.Format(@"weighted {0}, spectrum {1}, bin {2}, fragment {3}",
                                weighted, unit.OutputSpectrum[s], bin, i));
                        }
                    }
                }
                Assert.IsTrue(partial > 100, @"Few of the block's solves leave out a window without signal");
            }
        }

        /// <summary>A window's signal at an m/z, interpolated from all its acquisitions to a time.</summary>
        private static double SignalAt(InterpolatedUnit unit, int row, double mz, double time)
        {
            var values = new double[unit.RowTimes[row].Length];
            for (int i = 0; i < unit.Mz.Length; i++)
            {
                if (unit.Row[i] == row && Math.Abs(unit.Mz[i] - mz) < 0.1)
                    values[unit.Acquisition[i]] += unit.Ions[i];
            }
            return Math.Max(0, RtInterpolator.Interpolate(RtInterpolation.makima, unit.RowTimes[row], values, values.Length, time));
        }

        /// <summary>The non-negative least squares solution of all the rows, each with its weight.</summary>
        private static double[] SolveBlock(double[,] a, double[] y, double[] weights)
        {
            int rows = a.GetLength(0), columns = a.GetLength(1);
            var scaled = new double[rows, columns];
            var b = new double[rows];
            for (int r = 0; r < rows; r++)
            {
                double root = Math.Sqrt(weights[r]);
                b[r] = root * y[r];
                for (int j = 0; j < columns; j++)
                    scaled[r, j] = root * a[r, j];
            }
            var x = new double[columns];
            Assert.AreNotEqual(NnlsPath.iteration_cap, new NnlsSolver(scaled).Solve(b, x, new NnlsSolver.Workspace(columns)));
            return x;
        }

        /// <summary>
        /// Weak fragments at known answers, under counting noise: each m/z comes from two neighboring bins, three parts to
        /// one, so a spectrum of one window holds both and the offset windows hold one each. At every level the default
        /// solve puts far more of the ions in the right bin than splitting them evenly does, it does better the more ions
        /// there are, and it neither gains nor loses any. None is too weak to be solved: at half an ion a spectrum, a
        /// fragment has only a few ions in the whole block.
        /// </summary>
        [TestMethod]
        public void TestStaggeredWeakFragments()
        {
            const int bins = 12, cycles = 10, fragments = 200;
            var windows = new List<(int First, int Last, double Offset)>();
            for (int b = 0; b < bins; b += 2)
                windows.Add((b, b + 1, 0.0));
            for (int b = 1; b + 1 < bins; b += 2)
                windows.Add((b, b + 1, 0.5));
            var a = new double[windows.Count, bins];
            for (int r = 0; r < windows.Count; r++)
            {
                for (int j = windows[r].First; j <= windows[r].Last; j++)
                    a[r, j] = 1;
            }

            double previous = double.MaxValue;
            foreach (double level in new[] { 0.5, 4.0, 8.0, 20.0, 100.0 })
            {
                var sources = Enumerable.Range(0, fragments).SelectMany(i => new[]
                {
                    (Bin: 1 + i % 9, Mz: 400.0 + i, Amount: 0.75 * level), (Bin: 2 + i % 9, Mz: 400.0 + i, Amount: 0.25 * level),
                }).ToArray();
                double solved = MisplacedShare(new ScanningDemuxParams(), true);
                double even = MisplacedShare(new ScanningDemuxParams { MinChannelIons = double.MaxValue }, false);
                string message = string.Format(@"{0} ions: {1:P1} misplaced, {2:P1} split evenly", level, solved, even);
                Assert.IsTrue(solved < WEAK_MAX_MISPLACED_OF_EVEN * even, message);
                Assert.IsTrue(solved < previous, message);
                previous = solved;

                // The share of the ions acquired that are written in the wrong bin.
                double MisplacedShare(ScanningDemuxParams parameters, bool everyFragmentSolved)
                {
                    var unit = SimulateStaggered(a, windows, cycles, sources, new Random(11));
                    var result = ScanningDemultiplexer.DemuxInterpolatedUnit(unit, parameters);
                    if (everyFragmentSolved)
                    {
                        Assert.AreEqual(0, result.PassedThrough.Count, string.Format(@"{0} ions", level));
                        Assert.AreEqual(result.Channels, result.ChannelsSolved);
                    }
                    var written = result.Demultiplexed.Concat(result.PassedThrough)
                        .ToLookup(p => (p.Cycle, Mz: (int)Math.Round(p.Mz)), p => (p.Bin, p.Ions));
                    double total = 0, misplaced = 0;
                    for (int p = 0; p < unit.Mz.Length; p++)
                    {
                        int s = Array.IndexOf(unit.OutputSpectrum, unit.Row[p] * cycles + unit.Acquisition[p]);
                        if (s < 0)
                            continue;
                        var w = windows[unit.Row[p]];
                        int mz = (int)Math.Round(unit.Mz[p]);
                        double first = sources.Where(t => (int)t.Mz == mz && t.Bin == w.First).Sum(t => t.Amount);
                        double last = sources.Where(t => (int)t.Mz == mz && t.Bin == w.Last).Sum(t => t.Amount);
                        var pieces = written[(unit.OutputSpectrum[s], mz)].ToList();
                        Assert.AreEqual(unit.Ions[p], pieces.Sum(piece => piece.Ions), 1e-6 * unit.Ions[p]);
                        total += unit.Ions[p];
                        misplaced += Math.Abs(pieces.Where(piece => piece.Bin == w.First).Sum(piece => piece.Ions) -
                                              unit.Ions[p] * first / (first + last));
                    }
                    Assert.IsTrue(total > 0);
                    return misplaced / total;
                }
            }
        }

        /// <summary>
        /// Profile events to centroids: adjacent points are one peak at their weighted mean and summed counts, a lone
        /// point stays (one ion), a valley under half the smaller maximum splits a run and a shallower one does not, and
        /// zeros separate peaks whether or not the file keeps them.
        /// </summary>
        [TestMethod]
        public void TestEventCentroider()
        {
            // Points on a grid even in sqrt(m/z), as a TOF digitizer samples.
            Func<int, double> mzOf = i => Math.Pow(20 + 1e-4 * i, 2);
            var profile = new double[]
            {
                0, 100, 0, 0, 100, 300, 100, 0, 0, 400, 100, 400, 0, 0, 400, 300, 400, 0, 0, 0,
            };
            var expected = new[] { (First: 1, Last: 1), (First: 4, Last: 6), (First: 9, Last: 10), (First: 11, Last: 11), (First: 14, Last: 16) };
            var mz = new List<double>();
            var counts = new List<double>();
            foreach (bool keepZeros in new[] { true, false })
            {
                var points = Enumerable.Range(0, profile.Length).Where(i => keepZeros || profile[i] > 0).ToArray();
                EventCentroider.Centroid(points.Select(mzOf).ToArray(), points.Select(i => profile[i]).ToArray(), mz, counts);
                Assert.AreEqual(expected.Length, mz.Count);
                for (int k = 0; k < expected.Length; k++)
                {
                    var peak = Enumerable.Range(expected[k].First, expected[k].Last - expected[k].First + 1).ToArray();
                    double sum = peak.Sum(i => profile[i]);
                    Assert.AreEqual(sum, counts[k], 1e-9);
                    Assert.AreEqual(peak.Sum(i => profile[i] * mzOf(i)) / sum, mz[k], 1e-9);
                }
            }
            // The lists are replaced, not added to.
            EventCentroider.Centroid(new double[0], new double[0], mz, counts);
            Assert.AreEqual(0, mz.Count + counts.Count);
        }

        /// <summary>
        /// The transmission kernel: samples in any order, scaled to a peak of 1, missing and negative ones no
        /// transmission, linear between samples and zero outside them; and what cannot be a kernel refused.
        /// </summary>
        [TestMethod]
        public void TestScanningKernel()
        {
            var kernel = ScanningKernel.FromSamples(new[] { 2.0, -2.0, 0.0, 1.0, -1.0, 0.5 },
                new[] { 0.0, -3.0, 40.0, 20.0, 20.0, double.NaN });
            Assert.AreEqual(-2, kernel.MinOffset);
            Assert.AreEqual(2, kernel.MaxOffset);
            Assert.AreEqual(1, kernel.Evaluate(0), 1e-12);
            Assert.AreEqual(0.75, kernel.Evaluate(0.5), 1e-12);
            Assert.AreEqual(0.25, kernel.Evaluate(-1.5), 1e-12);
            Assert.AreEqual(0, kernel.Evaluate(2.5));
            Assert.AreEqual(2, kernel.Fwhm, 0.03);
            Assert.AreNotEqual(kernel.Descriptor,
                ScanningKernel.FromSamples(new[] { -2.0, 0.0, 2.0 }, new[] { 0.0, 1.0, 0.0 }).Descriptor);
            Assert.ThrowsException<ArgumentNullException>(() => ScanningKernel.FromSamples(null, new double[1]));
            Assert.ThrowsException<ArgumentNullException>(() => ScanningKernel.FromSamples(new double[1], null));
            Assert.ThrowsException<ArgumentException>(() => ScanningKernel.FromSamples(new double[2], new double[1]));
            Assert.ThrowsException<ArgumentException>(() => ScanningKernel.FromSamples(new[] { 0.0, 1.0 }, new[] { -1.0, double.NaN }));
        }

        /// <summary>
        /// A staggered run of constant elution whose windows are acquired at their own offsets within the cycle, cycles
        /// 2 to 7 written; with Poisson counts when <paramref name="noise"/> is given.
        /// </summary>
        private static InterpolatedUnit SimulateStaggered(double[,] a, List<(int First, int Last, double Offset)> windows, int cycles,
            (int Bin, double Mz, double Amount)[] sources, Random noise)
        {
            int bins = a.GetLength(1);
            var rowTimes = new double[windows.Count][];
            var rowSpectra = new int[windows.Count][];
            var outputRow = new List<int>();
            var outputAcquisition = new List<int>();
            var outputTime = new List<double>();
            var outputSpectrum = new List<int>();
            var mz = new List<double>();
            var ions = new List<double>();
            var row = new List<int>();
            var acquisition = new List<int>();
            for (int r = 0; r < windows.Count; r++)
            {
                rowTimes[r] = new double[cycles];
                rowSpectra[r] = new int[cycles];
                for (int c = 0; c < cycles; c++)
                {
                    rowTimes[r][c] = c + windows[r].Offset + 0.01 * r;
                    rowSpectra[r][c] = r * cycles + c;
                    if (c >= 2 && c <= 7)
                    {
                        outputRow.Add(r);
                        outputAcquisition.Add(c);
                        outputTime.Add(rowTimes[r][c]);
                        outputSpectrum.Add(rowSpectra[r][c]);
                    }
                    foreach (var fragment in sources.GroupBy(s => s.Mz))
                    {
                        double value = fragment.Where(s => a[r, s.Bin] > 0).Sum(s => s.Amount);
                        if (noise != null)
                            value = Poisson(noise, value);
                        if (value <= 0)
                            continue;
                        mz.Add(fragment.Key);
                        ions.Add(value);
                        row.Add(r);
                        acquisition.Add(c);
                    }
                }
            }
            return new InterpolatedUnit(a, Enumerable.Range(0, bins).ToArray(), rowTimes, rowSpectra,
                outputRow.ToArray(), outputAcquisition.ToArray(), outputTime.ToArray(), outputSpectrum.ToArray(), 0, bins - 1)
            {
                Mz = mz.ToArray(),
                Ions = ions.ToArray(),
                Row = row.ToArray(),
                Acquisition = acquisition.ToArray(),
            };
        }

        /// <summary>
        /// Layouts: the spectra a centered and a tiled layout plan for a run of bins; merging of
        /// one channel's peaks from neighboring positions; and parsing.
        /// </summary>
        [TestMethod]
        public void TestScanningLayout()
        {
            var centered = ScanningLayout.Parse(@"centered:5");
            var planCentered = centered.Plan(100, 112);
            Assert.AreEqual(13, planCentered.Count);
            Assert.AreEqual(new ScanningOutputSpectrum(100, 100, 98, 102), planCentered[0]);
            Assert.AreEqual(@"centered5", centered.Name);

            var tiled = ScanningLayout.Parse(@"tiled:5");
            var planTiled = tiled.Plan(100, 112);
            Assert.AreEqual(3, planTiled.Count);
            Assert.AreEqual(new ScanningOutputSpectrum(100, 104, 100, 104), planTiled[0]);
            Assert.AreEqual(new ScanningOutputSpectrum(110, 112, 110, 112), planTiled[2]);

            var framed = ScanningLayout.Parse(@"framed:3:1");
            var planFramed = framed.Plan(100, 112);
            Assert.AreEqual(5, planFramed.Count);
            Assert.AreEqual(new ScanningOutputSpectrum(100, 102, 99, 103), planFramed[0]);
            Assert.AreEqual(new ScanningOutputSpectrum(112, 112, 111, 113), planFramed[4]);
            Assert.AreEqual(@"framed3m1", framed.Name);

            Assert.ThrowsException<ArgumentException>(() => ScanningLayout.Parse(@"centered:4"));
            Assert.ThrowsException<FormatException>(() => ScanningLayout.Parse(@"stacked:5"));
            Assert.ThrowsException<FormatException>(() => ScanningLayout.Parse(@"framed:3"));

            // One channel from three positions (the third 2 ppm off) merges; a pass-through peak at
            // the same m/z does not.
            var demultiplexed = new[]
            {
                new ScanningPeak(100, 7, 600.0, 10),
                new ScanningPeak(101, 7, 600.0, 30),
                new ScanningPeak(102, 7, 600.0012, 10),
                new ScanningPeak(101, 7, 650.0, 5),
            };
            var passedThrough = new[] { new ScanningPeak(101, 7, 600.0, 1) };
            ScanningLayout.Assemble(passedThrough, demultiplexed, out double[] mz, out double[] ions);
            CollectionAssert.AreEqual(new[] { 1.0, 50.0, 5.0 }, ions);
            Assert.AreEqual(600.0, mz[0], 1e-12);
            Assert.AreEqual((600.0 * 40 + 600.0012 * 10) / 50, mz[1], 1e-9);
            Assert.AreEqual(650.0, mz[2], 1e-12);

            // Within a distance of the merged peak so far (the joint solve's sigma rule): the second peak joins
            // the first, the third is too far from their centre although it is as close to the second.
            var spaced = new[]
            {
                new ScanningPeak(100, 7, 600.000, 10),
                new ScanningPeak(101, 7, 600.005, 10),
                new ScanningPeak(102, 7, 600.010, 10),
            };
            ScanningLayout.Assemble(Array.Empty<ScanningPeak>(), spaced, out mz, out ions, mergeWithin: m => 0.006);
            CollectionAssert.AreEqual(new[] { 20.0, 10.0 }, ions);
            Assert.AreEqual(600.0025, mz[0], 1e-9);
            Assert.AreEqual(600.010, mz[1], 1e-12);
            // The chained rule at the same distance takes all three.
            ScanningLayout.Assemble(Array.Empty<ScanningPeak>(), spaced, out mz, out ions, 0.006 / 600.005 * 1e6);
            CollectionAssert.AreEqual(new[] { 30.0 }, ions);
        }

        /// <summary>
        /// Detecting a scanning quadrupole from the data: cycles of 128 contiguous 1.18 Th bins whose fragments stay
        /// in the 9 bins after their precursor's are a scan; the same windows with each fragment in its own bin only
        /// (narrow-window DIA) are not, nor are windows that do not step up, nor too few bins a cycle. Survey scans
        /// are found from SCIEX ids and, for other ids, from the MS level.
        /// </summary>
        [TestMethod]
        public void TestScanningDetection()
        {
            var scan = new SyntheticSweeps(128, 5, 9, sciexIds: true);
            var detection = DemuxSchemeDetector.DetectScanning(scan);
            Assert.IsTrue(detection.IsScanning);
            Assert.AreEqual(5, detection.Cycles);
            Assert.AreEqual(128, detection.BinsPerCycle);
            Assert.AreEqual(STEP, detection.BinWidth, 1e-9);
            Assert.AreEqual(9, detection.Persistence);

            var narrow = new SyntheticSweeps(128, 5, 0, sciexIds: false);
            detection = DemuxSchemeDetector.DetectScanning(narrow);
            Assert.IsFalse(detection.IsScanning);
            Assert.AreEqual(5, detection.Cycles);
            Assert.AreEqual(0, detection.Persistence);

            Assert.IsFalse(DemuxSchemeDetector.DetectScanning(new SyntheticSweeps(32, 5, 9, sciexIds: true)).IsScanning);
            Assert.IsFalse(DemuxSchemeDetector.DetectScanning(new SyntheticSweeps(128, 5, 9, sciexIds: true, reversed: true)).IsScanning);

            var surveys = new List<int>();
            var sweeps = new List<int[]>();
            DemuxSchemeDetector.FindCycles(narrow, surveys, sweeps);
            CollectionAssert.AreEqual(new[] { 0, 129, 258, 387, 516 }, surveys);
            Assert.IsTrue(sweeps.All(s => s.Length == 128));
        }

        internal static double Elution(int cycle)
        {
            return Math.Exp(-0.5 * Math.Pow((cycle - 4) / 1.2, 2));
        }

        /// <summary>The elution summed over the core sweeps 2 to 6.</summary>
        internal static double TotalElution()
        {
            return Enumerable.Range(2, 5).Sum(Elution);
        }

        internal static ScanningKernel TrapezoidKernel()
        {
            var offsets = new List<double>();
            var values = new List<double>();
            for (double d = -12; d <= 12.001; d += 0.25)
            {
                double abs = Math.Abs(d);
                offsets.Add(d);
                values.Add(abs <= 2 ? 1 : abs >= 9.5 ? 0 : (9.5 - abs) / 7.5);
            }
            return ScanningKernel.FromSamples(offsets, values);
        }

        /// <summary>
        /// Cycles of a survey scan and a sweep of contiguous 1.18 Th bins from 500 m/z. Each bin's precursor has
        /// three fragments; a spectrum holds those of the precursors within <c>reach</c> bins of its own, strongest
        /// for its own, as a scanning quadrupole's transmission does, so a spectrum's strongest fragments stay in
        /// about the <c>reach</c> bins after it.
        /// </summary>
        private sealed class SyntheticSweeps : IDemuxSource
        {
            private readonly int _bins;
            private readonly int _reach;
            private readonly bool _sciexIds;
            private readonly bool _reversed;

            public SyntheticSweeps(int bins, int cycles, int reach, bool sciexIds, bool reversed = false)
            {
                _bins = bins;
                _reach = reach;
                _sciexIds = sciexIds;
                _reversed = reversed;
                Count = cycles * (bins + 1);
            }

            public int Count { get; }

            public string NativeId(int index)
            {
                return _sciexIds
                    ? string.Format(@"sample=1 period=1 cycle={0} experiment={1}", index / (_bins + 1) + 1, index % (_bins + 1) + 1)
                    : string.Format(@"scan={0}", index + 1);
            }

            public DemuxSpectrumInfo Describe(int index)
            {
                int bin = index % (_bins + 1) - 1;
                if (bin < 0)
                    return new DemuxSpectrumInfo(1, false, default, index);
                double target = FIRST_CENTER + STEP * (_reversed ? _bins - 1 - bin : bin);
                return new DemuxSpectrumInfo(2, true, IsolationWindow.Symmetric(target, STEP / 2), index);
            }

            public void Read(int index, out IReadOnlyList<double> mz, out IReadOnlyList<double> intensity)
            {
                int bin = index % (_bins + 1) - 1;
                var points = new List<(double Mz, double Intensity)>();
                for (int source = Math.Max(0, bin - _reach); source <= Math.Min(_bins - 1, bin + _reach); source++)
                {
                    for (int f = 0; f < 3; f++)
                        points.Add((200 + 7.31 * source + 101.7 * f, 1000.0 - 10 * Math.Abs(bin - source) - f));
                }
                points.Sort(); // Array.Sort OK: m/z are distinct
                mz = points.Select(p => p.Mz).ToList();
                intensity = points.Select(p => p.Intensity).ToList();
            }

            public void Release(int index)
            {
            }

            public void Forget(int index)
            {
            }
        }

        private static int ChannelOf(int[] channel, List<int> source, int id)
        {
            return channel[source.IndexOf(id)];
        }

        private static void AssertOneChannelPerSource(int[] channel, List<int> source, int id)
        {
            var assigned = Enumerable.Range(0, source.Count).Where(i => source[i] == id).Select(i => channel[i]).Distinct()
                .ToList();
            Assert.AreEqual(1, assigned.Count, @"source " + id);
            Assert.AreNotEqual(-1, assigned[0], @"source " + id);
        }

        /// <summary>A Poisson draw: Knuth's method for small means, a rounded normal for large ones.</summary>
        internal static double Poisson(Random random, double mean)
        {
            if (mean > 50)
            {
                double u1 = 1 - random.NextDouble(), u2 = random.NextDouble();
                double z = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
                return Math.Max(0, Math.Round(mean + Math.Sqrt(mean) * z));
            }
            double limit = Math.Exp(-mean), product = 1;
            int k = 0;
            do
            {
                k++;
                product *= random.NextDouble();
            }
            while (product > limit);
            return k - 1;
        }
    }
}
