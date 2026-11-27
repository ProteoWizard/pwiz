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
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The EMG fits against synthetic traces whose shape is known: the single-trace fit, the
    /// pooled template fit (noiseless and noisy recovery, the Huber reweighting against an
    /// interference bump, the shape prior on weak traces, its fallback start and its null cases),
    /// the consensus integrator and the linear baseline. Traces are sampled as an Astral window
    /// is, every 1.1 s, with peaks about 4 s wide.
    /// </summary>
    [TestClass]
    public class CoreEmgFitTest
    {
        private const double CYCLE_MINUTES = 1.1 / 60.0;

        /// <summary>The true elution shape: FWHM about 4 s, tau/sigma 0.5.</summary>
        private static readonly EmgShape TRUE_SHAPE = new EmgShape(20.0, 0.028, 0.014);

        /// <summary>Ions are the intensity unit, plus a small baseline variance.</summary>
        private static readonly NoiseModel COUNTS = new NoiseModel(1.0, 1.0);

        private const int SEED_COUNT = 20;

        [TestMethod]
        public void TestEmgFit()
        {
            // Noiseless: the area and all three shape parameters are recovered, from nearly
            // Gaussian to tail-dominated shapes.
            foreach (var shape in new[]
                     {
                         new EmgShape(20.0, 0.028, 0.014), new EmgShape(20.0, 0.03, 0.045), new EmgShape(5.0, 0.1, 0.03)
                     })
            {
                var x = Enumerable.Range(0, 40)
                    .Select(i => shape.Mu - 4.0 * shape.Sigma + i * (10.0 * shape.Sigma + 6.0 * shape.Tau) / 39.0)
                    .ToArray();
                var fit = EmgFit.Fit(x, x.Select(t => 800.0 * shape.Density(t)).ToArray());
                Assert.IsNotNull(fit, shape.ToString());
                AssertShape(shape, fit.Shape, 1e-6, shape.ToString());
                Assert.AreEqual(800.0, fit.Area, 800.0 * 1e-6, shape.ToString());
            }

            // With counting noise (apex about 400 ions) over the Astral sampling, the median errors
            // over the noise draws are small.
            var rt = Grid(TRUE_SHAPE.Mode, 22);
            var areaErrors = new List<double>();
            var muErrors = new List<double>();
            var sigmaErrors = new List<double>();
            var tauErrors = new List<double>();
            for (int seed = 1; seed <= SEED_COUNT; seed++)
            {
                var random = new Random(seed);
                var y = rt.Select(t => (double)SyntheticCounts.Poisson(random, 40.0 * TRUE_SHAPE.Density(t))).ToArray();
                var fit = EmgFit.Fit(rt, y);
                Assert.IsNotNull(fit, @"seed " + seed);
                areaErrors.Add(Math.Abs(fit.Area - 40.0) / 40.0);
                muErrors.Add(Math.Abs(fit.Shape.Mu - TRUE_SHAPE.Mu) / TRUE_SHAPE.Sigma);
                sigmaErrors.Add(Math.Abs(fit.Shape.Sigma - TRUE_SHAPE.Sigma) / TRUE_SHAPE.Sigma);
                tauErrors.Add(Math.Abs(fit.Shape.Tau - TRUE_SHAPE.Tau) / TRUE_SHAPE.Tau);
            }

            Assert.IsTrue(Median(areaErrors) < 0.03, @"median area error " + Median(areaErrors));
            Assert.IsTrue(Median(muErrors) < 0.2, @"median mu error " + Median(muErrors));
            Assert.IsTrue(Median(sigmaErrors) < 0.15, @"median sigma error " + Median(sigmaErrors));
            Assert.IsTrue(Median(tauErrors) < 0.4, @"median tau error " + Median(tauErrors));

            // No fit from too few points, from no positive area, or from data that only rises, whose
            // peak lies beyond the points.
            var clean = rt.Select(t => 40.0 * TRUE_SHAPE.Density(t)).ToArray();
            int apex = Array.FindIndex(rt, t => t >= TRUE_SHAPE.Mode);
            Assert.IsNotNull(EmgFit.Fit(rt.Skip(apex - 2).Take(EmgFit.MIN_POINTS).ToArray(),
                clean.Skip(apex - 2).Take(EmgFit.MIN_POINTS).ToArray()));
            Assert.IsNull(EmgFit.Fit(rt.Skip(apex - 2).Take(EmgFit.MIN_POINTS - 1).ToArray(),
                clean.Skip(apex - 2).Take(EmgFit.MIN_POINTS - 1).ToArray()));
            Assert.IsNull(EmgFit.Fit(rt, new double[rt.Length]));
            Assert.IsNull(EmgFit.Fit(rt, clean.Select(v => -v).ToArray()));
            var steps = Enumerable.Range(0, 10).Select(i => (double)i).ToArray();
            Assert.IsNull(EmgFit.Fit(steps, steps.Select(i => Math.Pow(2.0, i)).ToArray()));

            // The trapezoid area, on uniform and non-uniform spacing.
            Assert.AreEqual(2.0, EmgFit.TrapezoidArea(new[] { 0.0, 1.0, 2.0 }, new[] { 0.0, 2.0, 0.0 }), 1e-15);
            Assert.AreEqual(5.0, EmgFit.TrapezoidArea(new[] { 0.0, 1.0, 3.0 }, new[] { 1.0, 1.0, 3.0 }), 1e-15);
            Assert.AreEqual(0.0, EmgFit.TrapezoidArea(new[] { 4.0 }, new[] { 7.0 }));
        }

        [TestMethod]
        public void TestPooledEmgFitRecovery()
        {
            // Noiseless traces with their own areas and sloped baselines: the shared shape, every
            // amplitude and every baseline are recovered, and the fit leaves nothing unexplained.
            var rt = Grid(TRUE_SHAPE.Mode, 30);
            var areas = new[] { 100.0, 60.0, 35.0, 20.0, 8.0 };
            var baselines = new[] { (3.0, 5.0), (0.0, 0.0), (10.0, 2.0), (1.0, 1.0), (0.0, 4.0) };
            var traces = areas.Select((a, k) => Peak(rt, TRUE_SHAPE, a, baselines[k].Item1, baselines[k].Item2)).ToList();
            var fit = PooledEmgFit.Fit(rt, traces, 0, rt.Length - 1, COUNTS);
            Assert.IsNotNull(fit);
            AssertShape(TRUE_SHAPE, fit.Shape, 1e-6, @"noiseless pooled");
            for (int k = 0; k < areas.Length; k++)
            {
                Assert.AreEqual(areas[k], fit.Amplitudes[k], 1e-6 * areas[k], @"amplitude " + k);
                Assert.AreEqual(baselines[k].Item1, fit.BaselineStarts[k], 1e-6, @"baseline start " + k);
                Assert.AreEqual(baselines[k].Item2, fit.BaselineEnds[k], 1e-6, @"baseline end " + k);
            }

            Assert.AreEqual(areas.Length * rt.Length, fit.PointCount);
            Assert.IsTrue(fit.ChiSquare < 1e-12, @"chi-square " + fit.ChiSquare);

            // The segment is clamped to the axis, and explained signal of zero is no explained signal.
            var clamped = PooledEmgFit.Fit(rt, traces, -3, rt.Length + 3, COUNTS);
            AssertSameFit(fit, clamped);
            var zeroExplained = PooledEmgFit.Fit(rt, traces, 0, rt.Length - 1, COUNTS, null, null,
                traces.Select(t => new double[t.Length]).ToList());
            AssertSameFit(fit, zeroExplained);

            // With counting noise the shape and the areas are close, over every noise draw.
            for (int seed = 1; seed <= SEED_COUNT; seed++)
            {
                var random = new Random(seed);
                var noisy = areas.Select(a => Sample(random, rt, TRUE_SHAPE, a, 2.0)).ToList();
                var noisyFit = PooledEmgFit.Fit(rt, noisy, 0, rt.Length - 1, COUNTS);
                Assert.IsNotNull(noisyFit, @"seed " + seed);
                Assert.AreEqual(TRUE_SHAPE.Mu, noisyFit.Shape.Mu, 0.15 * TRUE_SHAPE.Sigma, @"mu, seed " + seed);
                Assert.AreEqual(TRUE_SHAPE.Sigma, noisyFit.Shape.Sigma, 0.08 * TRUE_SHAPE.Sigma, @"sigma, seed " + seed);
                Assert.AreEqual(areas[0], noisyFit.Amplitudes[0], 0.07 * areas[0], @"area, seed " + seed);
            }

            // The start: when the pointwise median of the traces is empty (here three traces that
            // never have signal at the same scan) the most intense trace alone gives it, and the
            // fit follows that trace.
            var strong = TRUE_SHAPE;
            var early = TRUE_SHAPE.WithModeAt(TRUE_SHAPE.Mode - 0.35);
            var late = TRUE_SHAPE.WithModeAt(TRUE_SHAPE.Mode + 0.45);
            var wide = Enumerable.Range(0, 75).Select(i => TRUE_SHAPE.Mode - 0.6 + i * CYCLE_MINUTES).ToArray();
            var disjoint = new List<double[]>
            {
                wide.Select(t => Math.Round(1000.0 * strong.Density(t))).ToArray(),
                wide.Select(t => Math.Round(20.0 * early.Density(t))).ToArray(),
                wide.Select(t => Math.Round(20.0 * late.Density(t))).ToArray()
            };
            for (int i = 0; i < wide.Length; i++)
                Assert.IsTrue(disjoint.Count(trace => trace[i] > 0.0) <= 1, @"overlap at " + i);
            var fallback = PooledEmgFit.Fit(wide, disjoint, 0, wide.Length - 1, COUNTS);
            Assert.IsNotNull(fallback);
            AssertShape(strong, fallback.Shape, 0.02, @"fallback start");
            Assert.AreEqual(1000.0, fallback.Amplitudes[0], 10.0);

            // No traces, too few points, or no signal at all: no fit.
            Assert.IsNull(PooledEmgFit.Fit(rt, new List<double[]>(), 0, rt.Length - 1, COUNTS));
            Assert.IsNull(PooledEmgFit.Fit(rt, traces, 10, 10 + EmgFit.MIN_POINTS - 2, COUNTS));
            Assert.IsNotNull(PooledEmgFit.Fit(rt, traces, 8, 8 + EmgFit.MIN_POINTS - 1, COUNTS));
            Assert.IsNull(PooledEmgFit.Fit(rt, new List<double[]> { new double[rt.Length], new double[rt.Length] },
                0, rt.Length - 1, COUNTS));
        }

        [TestMethod]
        public void TestPooledEmgFitRobustness()
        {
            // An interference bump of 40% of its area on one of six noiseless traces, 2 sigma after
            // the apex. One unweighted pass is pulled toward it: the apex moves by a tenth of sigma
            // and the width by 5%. The Huber reweighting gives the bump's points little weight and
            // cuts both shifts by more than a factor of 3, and the other traces keep their areas.
            var rt = Grid(TRUE_SHAPE.Mode, 30);
            var areas = new[] { 100.0, 70.0, 50.0, 35.0, 25.0, 15.0 };
            var traces = areas.Select(a => Peak(rt, TRUE_SHAPE, a, 2.0, 2.0)).ToList();
            var bump = new EmgShape(0.0, 0.02, 0.01).WithModeAt(TRUE_SHAPE.Mode + 2.0 * TRUE_SHAPE.Sigma);
            for (int i = 0; i < rt.Length; i++)
                traces[0][i] += 40.0 * bump.Density(rt[i]);

            var robust = PooledEmgFit.Fit(rt, traces, 0, rt.Length - 1, COUNTS, null, TRUE_SHAPE);
            var plain = PlainPooledShape(rt, traces, COUNTS, TRUE_SHAPE);
            Assert.IsNotNull(robust);
            double robustModeError = Math.Abs(robust.Shape.Mode - TRUE_SHAPE.Mode) / TRUE_SHAPE.Sigma;
            double plainModeError = Math.Abs(plain.Mode - TRUE_SHAPE.Mode) / TRUE_SHAPE.Sigma;
            double robustSigmaError = Math.Abs(robust.Shape.Sigma - TRUE_SHAPE.Sigma) / TRUE_SHAPE.Sigma;
            double plainSigmaError = Math.Abs(plain.Sigma - TRUE_SHAPE.Sigma) / TRUE_SHAPE.Sigma;
            Assert.IsTrue(plainModeError > 0.1, @"unweighted apex shift " + plainModeError);
            Assert.IsTrue(robustModeError < 0.05, @"robust apex shift " + robustModeError);
            Assert.IsTrue(robustModeError < plainModeError / 3.0, @"robust " + robustModeError + @" vs plain " + plainModeError);
            Assert.IsTrue(robustSigmaError < plainSigmaError / 3.0, @"robust " + robustSigmaError + @" vs plain " + plainSigmaError);
            for (int k = 1; k < areas.Length; k++)
                Assert.AreEqual(areas[k], robust.Amplitudes[k], 0.01 * areas[k], @"clean amplitude " + k);

            // Weak traces (apexes about 10 to 120 ions) cannot settle the tail: without a prior tau
            // collapses toward zero on some noise draws, while the run's shape prior, even 20% off
            // the truth, keeps every draw near it.
            var weakRt = Grid(TRUE_SHAPE.Mode, 22);
            var weakAreas = new[] { 10.0, 7.0, 5.0, 3.5, 2.5, 1.5 };
            var prior = new EmgShapePrior(TRUE_SHAPE.Sigma * 1.2, TRUE_SHAPE.Tau * 0.8);
            var freeRatios = new List<double>();
            var priorRatios = new List<double>();
            for (int seed = 1; seed <= SEED_COUNT; seed++)
            {
                var random = new Random(seed);
                var weak = weakAreas.Select(a => Sample(random, weakRt, TRUE_SHAPE, a, 2.0)).ToList();
                var free = PooledEmgFit.Fit(weakRt, weak, 0, weakRt.Length - 1, COUNTS);
                var steadied = PooledEmgFit.Fit(weakRt, weak, 0, weakRt.Length - 1, COUNTS, prior);
                Assert.IsNotNull(free, @"seed " + seed);
                Assert.IsNotNull(steadied, @"seed " + seed);
                freeRatios.Add(free.Shape.Tau / TRUE_SHAPE.Tau);
                priorRatios.Add(steadied.Shape.Tau / TRUE_SHAPE.Tau);
            }

            Assert.IsTrue(freeRatios.Count(r => r < 0.2) >= 2,
                @"tau ratios without the prior " + string.Join(@", ", freeRatios.OrderBy(r => r).Take(3)));
            Assert.IsTrue(priorRatios.Min() > 0.5, @"smallest tau ratio with the prior " + priorRatios.Min());
            Assert.AreEqual(1.0, Median(priorRatios), 0.2);

            // A strong template's own points outweigh the prior.
            var strongTraces = areas.Select(a => Peak(rt, TRUE_SHAPE, a, 2.0, 2.0)).ToList();
            var strongWithPrior = PooledEmgFit.Fit(rt, strongTraces, 0, rt.Length - 1, COUNTS, prior);
            Assert.IsNotNull(strongWithPrior);
            AssertShape(TRUE_SHAPE, strongWithPrior.Shape, 0.01, @"strong traces with the prior");
        }

        [TestMethod]
        public void TestConsensusEmgIntegrator()
        {
            // Four noiseless traces: the median of an even count is the mean of the middle two,
            // which has the true shape, so the shape and every area are exact.
            var rt = Grid(TRUE_SHAPE.Mode, 40);
            var areas = new[] { 400.0, 300.0, 200.0, 100.0 };
            var traces = areas.Select(a => Peak(rt, TRUE_SHAPE, a, 0.0, 0.0)).ToArray();
            var result = ConsensusEmgIntegrator.Integrate(rt, traces, 0, rt.Length - 1);
            Assert.IsNotNull(result.Shape);
            AssertShape(TRUE_SHAPE, result.Shape, 1e-5, @"consensus");
            for (int k = 0; k < areas.Length; k++)
                Assert.AreEqual(areas[k], result.Areas[k], 1e-5 * areas[k], @"area " + k);

            // Only points where the shape is at least 5% of its peak count toward an area: signal
            // on the far flanks of one trace, on more points than the peak itself, changes nothing.
            var flanked = traces.Select(t => (double[])t.Clone()).ToArray();
            double peakDensity = TRUE_SHAPE.Density(TRUE_SHAPE.Mode);
            int flankPoints = 0;
            for (int i = 0; i < rt.Length; i++)
            {
                if (TRUE_SHAPE.Density(rt[i]) < 0.04 * peakDensity)
                {
                    flanked[0][i] += 50.0;
                    flankPoints++;
                }
            }

            Assert.IsTrue(flankPoints > rt.Length / 2, @"flank points " + flankPoints);
            var floored = ConsensusEmgIntegrator.Integrate(rt, flanked, 0, rt.Length - 1);
            Assert.AreEqual(areas[0], floored.Areas[0], 1e-5 * areas[0]);

            // Over a sub-range around the peak, and with the end past the axis, the same areas.
            int apex = Array.FindIndex(rt, t => t >= TRUE_SHAPE.Mode);
            var subRange = ConsensusEmgIntegrator.Integrate(rt, traces, apex - 6, rt.Length + 10);
            for (int k = 0; k < areas.Length; k++)
                Assert.AreEqual(areas[k], subRange.Areas[k], 1e-4 * areas[k], @"sub-range area " + k);

            // A trace with no positive amplitude has no area; no traces, no shape.
            var withEmpty = traces.Concat(new[] { new double[rt.Length], traces[1].Select(v => -v).ToArray() }).ToArray();
            var emptyAreas = ConsensusEmgIntegrator.Integrate(rt, withEmpty, 0, rt.Length - 1).Areas;
            Assert.IsTrue(double.IsNaN(emptyAreas[4]) && double.IsNaN(emptyAreas[5]));
            var none = ConsensusEmgIntegrator.Integrate(rt, Array.Empty<double[]>(), 0, rt.Length - 1);
            Assert.IsNull(none.Shape);
            Assert.AreEqual(0, none.Areas.Length);
            var unfit = ConsensusEmgIntegrator.Integrate(rt, new[] { new double[rt.Length] }, 0, rt.Length - 1);
            Assert.IsNull(unfit.Shape);
            Assert.IsTrue(double.IsNaN(unfit.Areas[0]));
        }

        [TestMethod]
        public void TestLinearBaseline()
        {
            var x = new[] { 1.0, 2.0, 4.0, 5.0, 8.0 };
            var y = new[] { 10.0, 20.0, 0.0, 6.0, 12.0 };

            // Clamped to the end values outside the samples, exact on them, linear between.
            Assert.AreEqual(10.0, LinearBaseline.Interpolate(x, y, -3.0));
            Assert.AreEqual(10.0, LinearBaseline.Interpolate(x, y, 1.0));
            Assert.AreEqual(12.0, LinearBaseline.Interpolate(x, y, 8.0));
            Assert.AreEqual(12.0, LinearBaseline.Interpolate(x, y, 100.0));
            Assert.AreEqual(0.0, LinearBaseline.Interpolate(x, y, 4.0));
            Assert.AreEqual(15.0, LinearBaseline.Interpolate(x, y, 1.5), 1e-12);
            Assert.AreEqual(10.0, LinearBaseline.Interpolate(x, y, 3.0), 1e-12);
            Assert.AreEqual(8.0, LinearBaseline.Interpolate(x, y, 6.0), 1e-12);

            // A triangle peak on a sloped background, with boundaries between scans where the peak
            // is zero: the line through the boundary values is the background, and what is left is
            // the peak, clipped at zero outside it.
            var rt = Enumerable.Range(0, 21).Select(i => 10.0 + 0.5 * i).ToArray();
            var peak = rt.Select(t => Math.Max(0.0, 40.0 - 20.0 * Math.Abs(t - 15.0))).ToArray();
            var sloped = peak.Select((v, i) => v + 7.0 + 0.8 * rt[i]).ToArray();
            var subtracted = LinearBaseline.Subtract(rt, sloped, 12.25, 17.75);
            for (int i = 0; i < rt.Length; i++)
                Assert.AreEqual(peak[i], subtracted[i], 1e-9, @"point " + i);

            // A background above the line is left, one below it is clipped.
            var stepped = peak.Select((v, i) => v + (rt[i] > 18.0 ? 5.0 : 0.0) - (rt[i] < 11.0 ? 5.0 : 0.0)).ToArray();
            var steppedResult = LinearBaseline.Subtract(rt, stepped, 12.25, 17.75);
            Assert.AreEqual(5.0, steppedResult[rt.Length - 1], 1e-9);
            Assert.AreEqual(0.0, steppedResult[0]);

            // Equal boundaries subtract a constant: the value there.
            var flat = LinearBaseline.Subtract(rt, sloped, 13.0, 13.0);
            double atBoundary = LinearBaseline.Interpolate(rt, sloped, 13.0);
            for (int i = 0; i < rt.Length; i++)
                Assert.AreEqual(Math.Max(0.0, sloped[i] - atBoundary), flat[i], 1e-9, @"flat point " + i);
        }

        /// <summary>
        /// The shape one pass of the pooled fit gives without the Huber reweighting: the shape
        /// minimizing the weighted residuals of every trace, each with its own non-negative
        /// amplitude and baseline solved exactly, weighted by the noise model at the observed values.
        /// </summary>
        private static EmgShape PlainPooledShape(double[] rt, IReadOnlyList<double[]> traces, NoiseModel noise,
            EmgShape initial)
        {
            double span = rt[rt.Length - 1] - rt[0];
            var rampUp = rt.Select(t => (t - rt[0]) / span).ToArray();
            var rampDown = rampUp.Select(u => 1.0 - u).ToArray();
            var weights = traces.Select(trace => trace.Select(v => 1.0 / noise.Variance(v)).ToArray()).ToArray();

            double[] Residuals(double[] theta)
            {
                var shape = new EmgShape(theta[0], Math.Abs(theta[1]), Math.Abs(theta[2]));
                var columns = new[] { rt.Select(shape.Density).ToArray(), rampDown, rampUp };
                var residuals = new List<double>();
                for (int k = 0; k < traces.Count; k++)
                {
                    var c = NonNegativeLeastSquares.Solve(columns, traces[k], weights[k]);
                    for (int i = 0; i < rt.Length; i++)
                    {
                        double fitted = c[0] * columns[0][i] + c[1] * rampDown[i] + c[2] * rampUp[i];
                        residuals.Add(Math.Sqrt(weights[k][i]) * (traces[k][i] - fitted));
                    }
                }

                return residuals.ToArray();
            }

            var fitted = LevenbergMarquardt.FitResiduals(Residuals, new[] { initial.Mu, initial.Sigma, initial.Tau },
                60, 1e-8);
            return new EmgShape(fitted[0], Math.Abs(fitted[1]), Math.Abs(fitted[2]));
        }

        private static void AssertShape(EmgShape expected, EmgShape actual, double relativeTolerance, string message)
        {
            Assert.AreEqual(expected.Mu, actual.Mu, relativeTolerance * expected.Sigma, @"mu, " + message);
            Assert.AreEqual(expected.Sigma, actual.Sigma, relativeTolerance * expected.Sigma, @"sigma, " + message);
            Assert.AreEqual(expected.Tau, actual.Tau, relativeTolerance * expected.Tau, @"tau, " + message);
        }

        private static void AssertSameFit(PooledEmgFitResult expected, PooledEmgFitResult actual)
        {
            Assert.IsNotNull(actual);
            Assert.AreEqual(expected.Shape.Mu, actual.Shape.Mu);
            Assert.AreEqual(expected.Shape.Sigma, actual.Shape.Sigma);
            Assert.AreEqual(expected.Shape.Tau, actual.Shape.Tau);
            CollectionAssert.AreEqual(expected.Amplitudes, actual.Amplitudes);
            CollectionAssert.AreEqual(expected.BaselineStarts, actual.BaselineStarts);
            CollectionAssert.AreEqual(expected.BaselineEnds, actual.BaselineEnds);
            Assert.AreEqual(expected.ChiSquare, actual.ChiSquare);
            Assert.AreEqual(expected.PointCount, actual.PointCount);
        }

        /// <summary><paramref name="n"/> scan times one cycle apart, the apex a third of the way in.</summary>
        private static double[] Grid(double apex, int n)
        {
            int pointsBeforeApex = n / 3;
            double first = apex - pointsBeforeApex * CYCLE_MINUTES;
            return Enumerable.Range(0, n).Select(i => first + i * CYCLE_MINUTES).ToArray();
        }

        /// <summary>A noiseless trace: the shape at <paramref name="area"/> on a baseline sloping from <paramref name="start"/> to <paramref name="end"/>.</summary>
        private static double[] Peak(double[] rt, EmgShape shape, double area, double start, double end)
        {
            double span = rt[rt.Length - 1] - rt[0];
            return rt.Select(t => area * shape.Density(t) + start + (end - start) * (t - rt[0]) / span).ToArray();
        }

        private static double[] Sample(Random random, double[] rt, EmgShape shape, double area, double baseline)
        {
            return rt.Select(t => (double)SyntheticCounts.Poisson(random, area * shape.Density(t) + baseline)).ToArray();
        }

        private static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            int mid = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[mid] : 0.5 * (sorted[mid - 1] + sorted[mid]);
        }
    }
}
