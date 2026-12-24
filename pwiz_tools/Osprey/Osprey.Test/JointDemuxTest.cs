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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Centroid;
using pwiz.Osprey.Demux;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Tests for <see cref="TofGrid"/>, <see cref="IonCalibration"/> and <see cref="JointDemultiplexer"/>, the
    /// last against profile sweeps simulated through the solve's own model: the trapezoid transmission of
    /// <see cref="ScanningDemuxTest"/> over 60 encoded bins 1.18 Th apart, and a Gaussian TOF peak on a
    /// ZenoTOF-like grid.
    /// </summary>
    [TestClass]
    public class JointDemuxTest
    {
        private const double STEP = 1.18;
        private const double FIRST_CENTER = 500.0;
        private const int BINS = 60;
        private const int CYCLES = 9;
        private const double ROOT_STEP = 9.786595e-05;

        /// <summary>
        /// Above the solve's numerical residue: coefficients under its tolerance are dropped, but on these noise-free
        /// sources a few centroids of 1e-3 to 3e-3 ions remain beside the real ones, written since there is no output
        /// floor (<see cref="JointDemuxParams.MinOutputIons"/>).
        /// </summary>
        private const double RESIDUE_IONS = 0.01;

        /// <summary>ZT Scan's detector counts of one ion, near enough (99.665 measured).</summary>
        private const double COUNTS_PER_ION = 100;

        /// <summary>
        /// The grid of a profile spectrum, a TOF's and a linear ion trap's: found from its points, with or without its
        /// zero samples, and from m/z stored in 32 bits; a sample's index and m/z round-trip; and points off one
        /// uniform grid give no grid.
        /// </summary>
        [TestMethod]
        public void TestTofGrid()
        {
            var truth = new TofGrid(Math.Sqrt(400.0) - 3 * ROOT_STEP, ROOT_STEP);
            var all = Enumerable.Range(0, 2000).Select(k => truth.Mz(k)).ToList();
            var grid = TofGrid.Detect(all);
            Assert.IsNotNull(grid);
            Assert.AreEqual(ROOT_STEP, grid.Step, 1e-12);
            // Only every third run of samples present, as in a spectrum with its zero points dropped.
            var sparse = Enumerable.Range(0, 6000).Where(k => k % 30 < 8).Select(k => truth.Mz(k)).ToList();
            var fromSparse = TofGrid.Detect(sparse);
            Assert.IsNotNull(fromSparse);
            Assert.AreEqual(ROOT_STEP, fromSparse.Step, 1e-12);
            for (int k = 0; k < 6000; k += 997)
            {
                Assert.AreEqual(k, fromSparse.Index(truth.Mz(k)));
                Assert.AreEqual(truth.Mz(k), fromSparse.Mz(k), 1e-9);
            }
            var shifted = sparse.Select((mz, i) => i == 100 ? truth.Mz(100.3) : mz).ToList();
            Assert.IsNull(TofGrid.Detect(shifted));

            // A linear ion trap's grid (the Stellar's 0.2 Th), also with m/z stored in 32 bits, which rounds every gap
            // the same way: the median gap is then 0.20001220703125, 0.3 samples off by 1200 m/z.
            var linear = Enumerable.Range(0, 5000).Select(k => 200.2 + 0.2 * k).ToList();
            var linearGrid = LinearGrid.Detect(linear);
            Assert.IsNotNull(linearGrid);
            Assert.AreEqual(0.2, linearGrid.Step, 1e-12);
            var single = linear.Select(mz => (double)(float)mz).ToList();
            var singleGrid = LinearGrid.Detect(single);
            Assert.IsNotNull(singleGrid);
            Assert.AreEqual(0.2, singleGrid.Step, 1e-6);
            for (int k = 0; k < 5000; k += 499)
                Assert.AreEqual(k, singleGrid.Index(single[k]));
            Assert.IsNull(LinearGrid.Detect(linear.Select((mz, i) => i == 100 ? mz + 0.06 : mz).ToList()));
        }

        /// <summary>
        /// Counts per ion from a profile spectrum's lowest levels: whole numbers of ions of q counts, rounded to
        /// integers, give q back at an MS2-like and an MS1-like scale, with every low point on a multiple;
        /// centroid-like continuous intensities do not fit; too few points give no estimate.
        /// </summary>
        [TestMethod]
        public void TestIonCalibration()
        {
            var random = new Random(3);
            foreach (double q in new[] { 99.665, 7.27 })
            {
                // Mostly one or two ions, a few strong peaks, and zeros between them.
                var intensities = Enumerable.Range(0, 5000).Select(i =>
                {
                    int ions = i % 7 == 0 ? 0 : 1 + (int)Math.Floor(-Math.Log(1 - random.NextDouble()) * 2);
                    if (i % 97 == 0)
                        ions += 500;
                    return Math.Round(ions * q);
                }).ToList();
                double found = IonCalibration.CountsPerIon(intensities, out double fit);
                Assert.AreEqual(q, found, 0.002 * q, string.Format(@"counts per ion {0}", q));
                Assert.AreEqual(1.0, fit, 1e-12, string.Format(@"fit at {0}", q));
            }
            var continuous = Enumerable.Range(0, 5000).Select(i => 1 + 10000 * random.NextDouble()).ToList();
            IonCalibration.CountsPerIon(continuous, out double continuousFit);
            Assert.IsTrue(continuousFit < IonCalibration.MIN_FIT, @"continuous intensities fit");
            Assert.IsTrue(double.IsNaN(IonCalibration.CountsPerIon(new[] { 100.0, 200.0 }, out _)));
            // Closely spaced levels far above zero all round to one times their own value, which shows no ion.
            var floor = Enumerable.Range(0, 5000).Select(i => 500 + i * 19.9).ToList();
            IonCalibration.CountsPerIon(floor, out double floorFit);
            Assert.IsTrue(floorFit < IonCalibration.MIN_FIT, @"levels of one multiple fit");
        }

        /// <summary>
        /// The TOF peak's measured kernel: isolated peaks of a known shape with heavier tails than a Gaussian,
        /// their centres a random fraction of a sample off the grid, give back that shape at whole offsets for a
        /// peak centred on a grid point; a close pair is not isolated and is left out; a bin with too few peaks
        /// gives no kernel. The settings interpolate measured kernels by m/z and hold the nearest beyond them,
        /// give their second moment as the width, and without them fit the Gaussian of the sigma table.
        /// </summary>
        [TestMethod]
        public void TestTofPeakShape()
        {
            var grid = new TofGrid(Math.Sqrt(300.0), ROOT_STEP);
            var random = new Random(7);
            double Shape(double x) => 0.9 * Math.Exp(-0.5 * x * x / 0.64) + 0.1 * Math.Exp(-0.5 * x * x / 4.0);
            var centers = new List<double>();
            for (long k = 2000; k < 120000; k += 100)
                centers.Add(k + random.NextDouble() - 0.5);
            // A second peak 4 samples after one: the pair is not isolated.
            centers.Add(centers[10] + 4);
            var points = new SortedDictionary<long, double>();
            foreach (double c in centers)
            {
                for (long k = (long)Math.Round(c) - 8; k <= (long)Math.Round(c) + 8; k++)
                {
                    points.TryGetValue(k, out double v);
                    points[k] = v + 1000 * Shape(k - c);
                }
            }
            var shape = new TofPeakShape(new[] { 300.0, 1000.0 });
            shape.Add(points.Keys.Select(k => grid.Mz(k)).ToList(), points.Values.ToList(), grid, 100);
            const int half = 5;
            var kernels = shape.Kernels(half, 50);
            Assert.IsTrue(kernels.HasValue);
            var kernel = kernels.Value.Kernels[0];
            // The truth: the shape at whole offsets, averaged over centres within a quarter sample of the grid.
            var expected = new double[2 * half + 1];
            for (int d = -half; d <= half; d++)
            {
                for (int i = 0; i <= 100; i++)
                    expected[d + half] += Shape(d - 0.25 + 0.005 * i);
            }
            double total = expected.Sum();
            for (int d = 0; d < expected.Length; d++)
                Assert.AreEqual(expected[d] / total, kernel[d], 0.01, string.Format(@"B[{0}]", d - half));
            Assert.IsNull(shape.Kernels(half, 100000));
            // A support wider than the samples measured: zero past them, the measured part unchanged.
            int wide = TofPeakShape.ISOLATION + 2;
            var wideKernel = shape.Kernels(wide, 50).Value.Kernels[0];
            Assert.AreEqual(2 * wide + 1, wideKernel.Length);
            Assert.AreEqual(0.0, wideKernel[0]);
            Assert.AreEqual(0.0, wideKernel[2 * wide]);
            Assert.AreEqual(1.0, wideKernel.Sum(), 1e-12);
            Assert.AreEqual(kernel[half], wideKernel[wide], 0.001);

            var flat = Enumerable.Repeat(1.0 / (2 * half + 1), 2 * half + 1).ToArray();
            var parameters = new JointDemuxParams { PeakShapeMz = new[] { 400.0, 800.0 }, PeakShapes = new[] { flat, kernel } };
            var between = parameters.PeakAt(600);
            var below = parameters.PeakAt(300);
            var above = parameters.PeakAt(900);
            double moment = 0;
            for (int d = 0; d < kernel.Length; d++)
            {
                Assert.AreEqual(0.5 * (flat[d] + kernel[d]), between[d], 1e-12);
                Assert.AreEqual(flat[d], below[d], 1e-12);
                Assert.AreEqual(kernel[d], above[d], 1e-12);
                moment += (d - half) * (d - half) * kernel[d];
            }
            Assert.AreEqual(Math.Sqrt(moment), parameters.SigmaAt(900), 1e-12);
            var gaussian = new JointDemuxParams().PeakAt(550);
            Assert.AreEqual(1.0, gaussian.Sum(), 1e-12);
            Assert.AreEqual(Math.Exp(-0.5 / (1.35 * 1.35)), gaussian[half + 1] / gaussian[half], 1e-12);
            Assert.AreEqual(1.35, new JointDemuxParams().SigmaAt(550), 1e-12);
            // A narrower Gaussian fitted, merged within the default widths.
            var narrow = new JointDemuxParams
            {
                PeakSigmaSamples = new[] { 0.8, 0.9, 1.0, 1.0 },
                MergeSigmaSamples = new[] { 1.17, 1.35, 1.51, 1.52 },
            };
            Assert.AreEqual(0.9, narrow.GaussianSigmaAt(550), 1e-12);
            Assert.AreEqual(1.35, narrow.SigmaAt(550), 1e-12);
            Assert.AreEqual(0.5 * (1.35 + 1.51), narrow.SigmaAt(700), 1e-12);
            Assert.AreEqual(Math.Exp(-0.5 / (0.9 * 0.9)), narrow.PeakAt(550)[half + 1] / narrow.PeakAt(550)[half], 1e-12);
            // The ZT Scan solve's peak: 1.3 times the measured sigma, merged within it, on a support of 7 samples;
            // what the caller set is kept.
            var scanning = new JointDemuxParams().UseScanningDefaults();
            Assert.AreEqual(1.3 * 1.35, scanning.GaussianSigmaAt(550), 1e-12);
            Assert.AreEqual(1.3 * 1.35, scanning.SigmaAt(550), 1e-12);
            Assert.AreEqual(7, scanning.PeakHalfWidth);
            Assert.AreEqual(15, scanning.PeakAt(550).Length);
            var named = new JointDemuxParams { PeakSigmaSamples = new[] { 1.0 }, PeakSigmaMz = new[] { 500.0 } }
                .UseScanningDefaults(name => name == nameof(JointDemuxParams.PeakSigmaSamples));
            Assert.AreEqual(1.0, named.GaussianSigmaAt(550), 1e-12);
            Assert.AreEqual(5, named.PeakHalfWidth);
        }

        /// <summary>
        /// The joint solve with one bin and one position, as it centroids MS1: noiseless peaks on the grid come
        /// back one centroid each, at their own m/z and intensity.
        /// </summary>
        [TestMethod]
        public void TestJointCentroidsOneBin()
        {
            var grid = new TofGrid(Math.Sqrt(400.0), ROOT_STEP);
            var parameters = new JointDemuxParams { L1Z = 0, ChunkSamples = 256 };
            int half = parameters.PeakHalfWidth;
            var sources = new[] { (Sample: 5000L, Ions: 500.0), (Sample: 5030L, Ions: 80.0), (Sample: 9000L, Ions: 30.0) };
            var mz = new List<double>();
            var ions = new List<double>();
            foreach (var s in sources)
            {
                for (int d = -half; d <= half; d++)
                {
                    mz.Add(grid.Mz(s.Sample + d));
                    ions.Add(s.Ions * Peak(parameters.SigmaAt(grid.Mz(s.Sample)), d, half));
                }
            }
            var unit = new ScanningUnit(new double[,] { { 1 } }, new[] { 0 }, new[] { 0 }, new[] { 0 }, 0, 0, 0, 0)
            {
                Mz = mz.ToArray(),
                Ions = ions.ToArray(),
                Row = new int[mz.Count],
                Cycle = new int[mz.Count],
            };
            var result = JointDemultiplexer.DemuxUnit(unit, parameters, grid);
            // With no output floor, the solve's numerical residue above its tolerance is written too: a few centroids of
            // thousandths of an ion beside the sources, which are the only ones above it.
            Assert.AreEqual(sources.Length, result.Demultiplexed.Count(p => p.Ions >= RESIDUE_IONS));
            foreach (var s in sources)
            {
                var peak = result.Demultiplexed.Single(p => Math.Abs(grid.Position(p.Mz) - s.Sample) < 1);
                Assert.AreEqual(s.Ions, peak.Ions, 0.005 * s.Ions, string.Format(@"ions at sample {0}", s.Sample));
                Assert.AreEqual(s.Sample, grid.Position(peak.Mz), 0.05, string.Format(@"position of sample {0}", s.Sample));
            }
        }

        /// <summary>
        /// Demultiplexing and centroiding profile sweeps in one solve: noiseless, every fragment returns to
        /// its precursor's position at its own m/z and intensity, with and without the relaxed lasso; two
        /// fragments of different precursors two samples apart, within one TOF peak, keep their own
        /// positions, m/z and intensities; with counting noise, the three positions centered on each
        /// precursor hold its intensity; and the result is the same twice. Solving neighboring grid points two to
        /// five at a time gives the same recoveries, and so do the staggered defaults: each sweep started from the
        /// previous sweep's solve, a looser first descent and a tolerance on the active set's growth.
        /// </summary>
        [TestMethod]
        public void TestJointDemuxRecovers()
        {
            var (a, grid, sources) = RecoverySetup();
            long Sample(double mz) => grid.Index(mz);
            // A source's intensity found in its own bin and the bins either side, within 3 samples of it.
            double Around(ScanningUnitResult result, (int Bin, long Sample, double Amount) s) =>
                Enumerable.Range(s.Bin - 1, 3).Sum(bin => Sum(result.Demultiplexed, bin, grid, s.Sample, 3));
            var exactParams = new JointDemuxParams { L1Z = 0, ChunkSamples = 256 };
            AssertRecovered(Demux(a, grid, sources, null, exactParams), grid, sources, 0.01, @"unpenalized");
            var relaxedParams = new JointDemuxParams { L1Z = 2, Relaxed = true, ChunkSamples = 256 };
            AssertRecovered(Demux(a, grid, sources, null, relaxedParams), grid, sources, 0.01, @"relaxed lasso");

            // Near-isobaric: two precursors' fragments two samples apart (about 15 ppm), inside one peak.
            long shared = Sample(610.5);
            var close = new[] { (Bin: 20, Sample: shared, Amount: 1000.0), (Bin: 34, Sample: shared + 2, Amount: 600.0) };
            AssertRecovered(Demux(a, grid, close, null, exactParams), grid, close, 0.02, @"near-isobaric");

            var noisyParams = new JointDemuxParams { ChunkSamples = 256 };
            var noisy = Demux(a, grid, sources, new Random(5), noisyParams);
            foreach (var s in sources)
            {
                double expected = s.Amount * ScanningDemuxTest.TotalElution();
                Assert.AreEqual(expected, Around(noisy, s), 0.15 * expected, string.Format(@"noisy, sample {0}, 3 bins", s.Sample));
            }
            var again = Demux(a, grid, sources, new Random(5), noisyParams);
            CollectionAssert.AreEqual(noisy.Demultiplexed, again.Demultiplexed);

            // Neighboring grid points solved together, two to five at a time: the same recoveries.
            for (int points = 2; points <= JointDemultiplexer.MAX_BLOCK_POINTS; points++)
            {
                string label = string.Format(@"{0}-point blocks", points);
                var blockParams = new JointDemuxParams { L1Z = 0, ChunkSamples = 256, BlockPoints = points };
                AssertRecovered(Demux(a, grid, sources, null, blockParams), grid, sources, 0.01, label);
                AssertRecovered(Demux(a, grid, close, null, blockParams), grid, close, 0.02, label + @", near-isobaric");
                var blockNoisy = Demux(a, grid, sources, new Random(5), new JointDemuxParams { ChunkSamples = 256, BlockPoints = points });
                foreach (var s in sources)
                {
                    double expected = s.Amount * ScanningDemuxTest.TotalElution();
                    Assert.AreEqual(expected, Around(blockNoisy, s), 0.15 * expected, string.Format(@"{0}, noisy, sample {1}", label, s.Sample));
                }
            }

            // The staggered defaults: the same recoveries, and with counting noise the same sums as each sweep solved from
            // zero.
            var staggered = new JointDemuxParams { L1Z = 0, ChunkSamples = 256 }.UseStaggeredDefaults();
            AssertRecovered(Demux(a, grid, sources, null, staggered), grid, sources, 0.01, @"staggered defaults");
            AssertRecovered(Demux(a, grid, close, null, staggered), grid, close, 0.02, @"staggered defaults, near-isobaric");
            var warmNoisy = Demux(a, grid, sources, new Random(5), new JointDemuxParams { ChunkSamples = 256 }.UseStaggeredDefaults());
            foreach (var s in sources)
            {
                double fromZero = Around(noisy, s);
                Assert.AreEqual(fromZero, Around(warmNoisy, s), 0.01 * fromZero, string.Format(@"staggered defaults, noisy, sample {0}", s.Sample));
            }
        }

        /// <summary>
        /// The staggered defaults are applied where the caller left them, a setting the caller named is kept, on or off,
        /// and none is applied when the caller asked for a convergence of its own. The first descent is loosened only
        /// where a reweighting can refit (Poisson weights, which move), and never past the second descent's tolerance.
        /// </summary>
        [TestMethod]
        public void TestJointStaggeredDefaults()
        {
            var defaults = new JointDemuxParams().UseStaggeredDefaults();
            Assert.IsTrue(defaults.WarmStart);
            Assert.AreEqual(1e-3, defaults.FirstRelativeTolerance);
            Assert.AreEqual(1e-4, defaults.GrowRelativeTolerance);
            Assert.AreEqual(1e-3, defaults.FirstDescentTolerance);

            var named = new JointDemuxParams { WarmStart = false, GrowRelativeTolerance = 1e-3 }
                .UseStaggeredDefaults(name => name == nameof(JointDemuxParams.WarmStart) ||
                                              name == nameof(JointDemuxParams.GrowRelativeTolerance));
            Assert.IsFalse(named.WarmStart);
            Assert.AreEqual(1e-3, named.FirstRelativeTolerance);
            Assert.AreEqual(1e-3, named.GrowRelativeTolerance);

            foreach (var convergence in new[] { nameof(JointDemuxParams.RelativeTolerance), nameof(JointDemuxParams.ToleranceIons),
                         nameof(JointDemuxParams.MaxRounds), nameof(JointDemuxParams.MaxPasses) })
            {
                var converged = new JointDemuxParams().UseStaggeredDefaults(name => name == convergence);
                Assert.IsFalse(converged.WarmStart, convergence);
                Assert.AreEqual(0, converged.FirstRelativeTolerance, convergence);
                Assert.AreEqual(0, converged.GrowRelativeTolerance, convergence);
            }

            Assert.AreEqual(1e-4, new JointDemuxParams { FirstRelativeTolerance = 1e-3, Reweight = false }.FirstDescentTolerance);
            Assert.AreEqual(1e-4, new JointDemuxParams { FirstRelativeTolerance = 1e-3, PoissonWeights = false }.FirstDescentTolerance);
            Assert.AreEqual(1e-2, new JointDemuxParams { FirstRelativeTolerance = 1e-3, RelativeTolerance = 1e-2 }.FirstDescentTolerance);
        }

        /// <summary>
        /// Each speed setting changes the solve where it should and nowhere else, output against output, with counting
        /// noise: the looser first descent changes a weighted solve but not an unweighted one, which reweighting cannot
        /// refit; a growth stop at every round after the first solves that round's additions, as a solve of two rounds
        /// does; and without a lasso the reweighting still refits, its weights having moved. And a warm start carries each
        /// sweep's coefficients to the next sweep's scale: noiseless sweeps on scales powers of two apart, solved with one
        /// pass each (so each result is close to its start), come back as the same sweeps' coefficients on one scale times
        /// their scales.
        /// </summary>
        [TestMethod]
        public void TestJointSolveSettingsTakeEffect()
        {
            var (a, grid, sources) = RecoverySetup();
            List<ScanningPeak> Noisy(JointDemuxParams parameters) => Demux(a, grid, sources, new Random(5), parameters).Demultiplexed;

            var weighted = Noisy(new JointDemuxParams { ChunkSamples = 256 });
            CollectionAssert.AreNotEqual(weighted, Noisy(new JointDemuxParams { ChunkSamples = 256, FirstRelativeTolerance = 1e-3 }));
            CollectionAssert.AreEqual(Noisy(new JointDemuxParams { ChunkSamples = 256, PoissonWeights = false }),
                Noisy(new JointDemuxParams { ChunkSamples = 256, PoissonWeights = false, FirstRelativeTolerance = 1e-3 }));

            var stopAtOnce = Noisy(new JointDemuxParams { ChunkSamples = 256, GrowRelativeTolerance = 1e300 });
            CollectionAssert.AreEqual(Noisy(new JointDemuxParams { ChunkSamples = 256, MaxRounds = 2 }), stopAtOnce);
            CollectionAssert.AreNotEqual(Noisy(new JointDemuxParams { ChunkSamples = 256, MaxRounds = 1 }), stopAtOnce);

            CollectionAssert.AreNotEqual(Noisy(new JointDemuxParams { ChunkSamples = 256, L1Z = 0, Reweight = false }),
                Noisy(new JointDemuxParams { ChunkSamples = 256, L1Z = 0 }));

            // Without a lasso, weights or a tolerance in ions, whose thresholds are not on the sweeps' scales; the
            // coefficients themselves (each sweep's are what the next starts from).
            var onePass = new JointDemuxParams
            {
                ChunkSamples = 256, L1Z = 0, Reweight = false, PoissonWeights = false, ToleranceIons = 0, MaxRounds = 1,
                MaxPasses = 1, WarmStart = true, KeepCoefficients = true,
            };
            var unit = SimulateProfile(a, grid, sources, null, onePass);
            var scale = new[] { 1.0, 2, 0.5, 4, 1, 0.25, 2, 1, 8 };
            var oneScale = JointDemultiplexer.DemuxUnit(unit, onePass, grid).Demultiplexed;
            var scaled = JointDemultiplexer.DemuxUnit(Rescaled(unit, scale), onePass, grid).Demultiplexed;
            Assert.AreEqual(oneScale.Count, scaled.Count);
            for (int i = 0; i < oneScale.Count; i++)
            {
                double expected = oneScale[i].Ions * scale[oneScale[i].Cycle];
                Assert.AreEqual(expected, scaled[i].Ions, 1e-12 * expected, string.Format(@"coefficient {0}, sweep {1}", i, oneScale[i].Cycle));
            }
        }

        /// <summary>
        /// Centrix on the TOF grid's sample index (<see cref="GridCentroider"/>), unpenalized: peaks of the grid's own
        /// width, their zero samples dropped and 130,000 samples apart, come back one centroid each at their own position
        /// and summed counts, and two peaks three samples (about 2.4 sigma) apart are both found.
        /// </summary>
        [TestMethod]
        public void TestGridCentroider()
        {
            var grid = new TofGrid(Math.Sqrt(300.0), ROOT_STEP);
            var parameters = new JointDemuxParams();
            var peaks = new[] { (Sample: 30000L, Counts: 50000.0), (Sample: 30003L, Counts: 20000.0), (Sample: 160000L, Counts: 8000.0) };
            var profile = new SortedDictionary<long, double>();
            foreach (var peak in peaks)
            {
                double sigma = parameters.SigmaAt(grid.Mz(peak.Sample));
                for (int d = -6; d <= 6; d++)
                {
                    profile.TryGetValue(peak.Sample + d, out double sum);
                    profile[peak.Sample + d] = sum + peak.Counts * Math.Exp(-0.5 * d * d / (sigma * sigma)) / (sigma * Math.Sqrt(2 * Math.PI));
                }
            }
            var centroider = new GridCentroider(grid, Unpenalized(), parameters.SigmaAt, 600);
            var centroids = centroider.Centroid(profile.Keys.ToArray(), profile.Values.ToArray());
            string found = Describe(grid, centroids);
            Assert.AreEqual(peaks.Length, centroids.Count(c => c.Intensity >= 80), found);
            foreach (var peak in peaks)
            {
                var centroid = centroids.Where(c => Math.Abs(grid.Position(c.Mz) - peak.Sample) < 1.5)
                    .OrderByDescending(c => c.Intensity).First();
                Assert.AreEqual(peak.Sample, grid.Position(centroid.Mz), 0.1, found);
                Assert.AreEqual(peak.Counts, centroid.Intensity, 0.02 * peak.Counts, found);
            }
        }

        /// <summary>
        /// The ZT Scan joint solve with the measurements kept (<c>--joint-centrix</c>): the profile split among the
        /// source positions by the fit, each position's share summed over its encoded bins, scaled back by their
        /// transmission and centroided by Centrix. Noiseless, every fragment returns to its precursor's position at its
        /// own m/z and intensity, the two fragments of different precursors two samples apart included.
        /// </summary>
        [TestMethod]
        public void TestJointCentrixRecovers()
        {
            var centers = Enumerable.Range(0, BINS).Select(b => FIRST_CENTER + b * STEP).ToArray();
            var a = ScanningDemultiplexer.TransmissionMatrix(ScanningDemuxTest.TrapezoidKernel(), centers, centers, STEP);
            var grid = new TofGrid(Math.Sqrt(300.0), ROOT_STEP);
            long Sample(double mz) => grid.Index(mz);
            var sources = new[]
            {
                (Bin: 20, Sample: Sample(412.2345), Amount: 1000.0),
                (Bin: 20, Sample: Sample(655.4321), Amount: 400.0),
                (Bin: 34, Sample: Sample(520.3456), Amount: 800.0),
                (Bin: 28, Sample: Sample(733.1111), Amount: 500.0),
            };
            long shared = Sample(610.5);
            var close = new[] { (Bin: 20, Sample: shared, Amount: 1000.0), (Bin: 34, Sample: shared + 2, Amount: 600.0) };
            var parameters = new JointDemuxParams { L1Z = 0, ChunkSamples = 256 };
            var centrix = new GridCentroider(grid, Unpenalized(), parameters.SigmaAt, 600);
            foreach (var (set, label) in new[] { (sources, @"split + Centrix"), (close, @"split + Centrix, near-isobaric") })
            {
                var unit = SimulateProfile(a, grid, set, null, parameters);
                var result = ScanningDemuxPlan.SolveJointApportioned(unit, parameters, grid, centrix, COUNTS_PER_ION);
                AssertRecovered(result, grid, set, 0.02, label);
            }
        }

        /// <summary>The recovery tests' transmission, grid and sources: two in one bin, two in bins of their own.</summary>
        private static (double[,] A, TofGrid Grid, (int Bin, long Sample, double Amount)[] Sources) RecoverySetup()
        {
            var centers = Enumerable.Range(0, BINS).Select(b => FIRST_CENTER + b * STEP).ToArray();
            var a = ScanningDemultiplexer.TransmissionMatrix(ScanningDemuxTest.TrapezoidKernel(), centers, centers, STEP);
            var grid = new TofGrid(Math.Sqrt(300.0), ROOT_STEP);
            var sources = new[]
            {
                (Bin: 20, Sample: grid.Index(412.2345), Amount: 1000.0),
                (Bin: 20, Sample: grid.Index(655.4321), Amount: 400.0),
                (Bin: 34, Sample: grid.Index(520.3456), Amount: 800.0),
                (Bin: 28, Sample: grid.Index(733.1111), Amount: 500.0),
            };
            return (a, grid, sources);
        }

        /// <summary>
        /// The unit with each sweep's values times its scale, which it carries as <see cref="ScanningUnit.SweepScale"/>.
        /// </summary>
        private static ScanningUnit Rescaled(ScanningUnit unit, double[] scale)
        {
            return new ScanningUnit(unit.Transmission, unit.RowBins, unit.ColumnBins, unit.Cycles, unit.FirstCoreBin,
                unit.LastCoreBin, unit.FirstCoreCycle, unit.LastCoreCycle)
            {
                Mz = unit.Mz,
                Ions = unit.Ions.Select((ions, p) => ions * scale[unit.Cycle[p]]).ToArray(),
                Row = unit.Row,
                Cycle = unit.Cycle,
                SweepScale = scale,
            };
        }

        /// <summary>
        /// Each source's intensity, over the core sweeps, in its own position within half a sample of its
        /// m/z, within a relative tolerance; and each centroid there within 0.2 samples of the source, apart from the
        /// solve's residue (<see cref="RESIDUE_IONS"/>).
        /// </summary>
        private static void AssertRecovered(ScanningUnitResult result, TofGrid grid,
            (int Bin, long Sample, double Amount)[] sources, double tolerance, string label)
        {
            foreach (var s in sources)
            {
                double expected = s.Amount * ScanningDemuxTest.TotalElution();
                Assert.AreEqual(expected, Sum(result.Demultiplexed, s.Bin, grid, s.Sample, 3), tolerance * expected,
                    string.Format(@"{0}, bin {1}, sample {2}", label, s.Bin, s.Sample));
                foreach (var peak in result.Demultiplexed.Where(p => p.Bin == s.Bin && p.Ions >= RESIDUE_IONS &&
                    Math.Abs(grid.Position(p.Mz) - s.Sample) < 3))
                {
                    Assert.AreEqual(s.Sample, grid.Position(peak.Mz), 0.2, string.Format(@"{0}, bin {1} centroid", label, s.Bin));
                }
            }
        }

        private static ScanningUnitResult Demux(double[,] a, TofGrid grid, (int Bin, long Sample, double Amount)[] sources,
            Random noise, JointDemuxParams parameters)
        {
            return JointDemultiplexer.DemuxUnit(SimulateProfile(a, grid, sources, noise, parameters), parameters, grid);
        }

        /// <summary>
        /// One block of <see cref="BINS"/> bins by <see cref="CYCLES"/> sweeps, the core the middle 40 bins and
        /// sweeps 2 to 6: each source's fragment transmitted through its bin's column of <paramref name="a"/>,
        /// spread over the grid by the solve's own TOF peak, with the elution of <see cref="ScanningDemuxTest"/>,
        /// and Poisson counts when <paramref name="noise"/> is given.
        /// </summary>
        private static ScanningUnit SimulateProfile(double[,] a, TofGrid grid, (int Bin, long Sample, double Amount)[] sources,
            Random noise, JointDemuxParams parameters)
        {
            int half = parameters.PeakHalfWidth;
            var mz = new List<double>();
            var ions = new List<double>();
            var row = new List<int>();
            var cycle = new List<int>();
            var samples = sources.SelectMany(s => Enumerable.Range((int)(s.Sample - half), 2 * half + 1).Select(k => (long)k))
                .Distinct().OrderBy(k => k).ToList();
            for (int c = 0; c < CYCLES; c++)
            {
                for (int r = 0; r < BINS; r++)
                {
                    foreach (long k in samples)
                    {
                        double expected = 0;
                        foreach (var s in sources)
                        {
                            long d = k - s.Sample;
                            if (Math.Abs(d) <= half)
                                expected += s.Amount * a[r, s.Bin] * Peak(parameters.SigmaAt(grid.Mz(s.Sample)), (int)d, half);
                        }
                        expected *= ScanningDemuxTest.Elution(c);
                        double value = noise == null ? expected : ScanningDemuxTest.Poisson(noise, expected);
                        if (value <= 0)
                            continue;
                        mz.Add(grid.Mz(k));
                        ions.Add(value);
                        row.Add(r);
                        cycle.Add(c);
                    }
                }
            }
            var bins = Enumerable.Range(0, BINS).ToArray();
            return new ScanningUnit(a, bins, bins, Enumerable.Range(0, CYCLES).ToArray(), 10, 49, 2, 6)
            {
                Mz = mz.ToArray(),
                Ions = ions.ToArray(),
                Row = row.ToArray(),
                Cycle = cycle.ToArray(),
            };
        }

        /// <summary>The Gaussian TOF peak at offset d, unit area over its support of +/- half samples.</summary>
        private static double Peak(double sigma, int d, int half)
        {
            double sum = 0;
            for (int e = -half; e <= half; e++)
                sum += Math.Exp(-0.5 * e * e / (sigma * sigma));
            return Math.Exp(-0.5 * d * d / (sigma * sigma)) / sum;
        }

        /// <summary>
        /// Centrix without its lasso penalty, solved exactly: these profiles hold only peaks, so its noise estimate, the
        /// interquartile range of every point given, reads hundreds of counts and the penalty would shrink each peak by
        /// about 1.4 times it. What penalty suits counting data is measured on real data, not here.
        /// </summary>
        private static CentrixParams Unpenalized()
        {
            return new CentrixParams { LambdaFactor = 0, Solver = CentrixSolver.active_set };
        }

        private static string Describe(TofGrid grid, IEnumerable<(double Mz, double Intensity)> centroids)
        {
            return string.Join(@", ", centroids.Select(c => string.Format(CultureInfo.InvariantCulture, @"{0:F2}:{1:F0}",
                grid.Position(c.Mz), c.Intensity)));
        }

        /// <summary>The ions of a bin's peaks within a number of grid samples of a sample.</summary>
        private static double Sum(IEnumerable<ScanningPeak> peaks, int bin, TofGrid grid, long sample, double withinSamples)
        {
            return peaks.Where(p => p.Bin == bin && Math.Abs(grid.Position(p.Mz) - sample) <= withinSamples).Sum(p => p.Ions);
        }
    }
}
