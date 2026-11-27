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
    /// The fixed-template window fit (spec Stage 3a) and its membership statistic, against answers
    /// computed independently: the delta chi-square of a noiseless trace from the projection of
    /// the template off the baseline, its null distribution (a 50:50 mixture of 0 and chi-square
    /// with one degree of freedom) and its non-central mean at a known Gaussian noise level, the
    /// support points from the density itself, and the explained signal's share of the variance.
    /// </summary>
    [TestClass]
    public class CoreTemplateFitTest
    {
        private const double CYCLE_MINUTES = 1.1 / 60.0;
        private static readonly EmgShape FIRST = new EmgShape(20.0, 0.028, 0.014);
        private static readonly EmgShape SECOND = new EmgShape(20.05, 0.028, 0.014);
        private static readonly EmgShape THIRD = new EmgShape(20.12, 0.028, 0.014);
        private static readonly NoiseModel COUNTS = new NoiseModel(1.0, 1.0);

        /// <summary>Gaussian noise of standard deviation 2, which a constant-variance model describes exactly.</summary>
        private const double NOISE_SD = 2.0;
        private static readonly NoiseModel CONSTANT = new NoiseModel(0.0, NOISE_SD * NOISE_SD);

        private const int DRAWS = 2000;

        [TestMethod]
        public void TestTemplateFitSampledAndDirect()
        {
            // The same fit from shapes and from columns sampled once: identical to the last bit.
            var rt = Grid(FIRST.Mode, 40);
            var random = new Random(9);
            var templates = new[] { FIRST, SECOND, THIRD };
            var y = rt.Select(t => (double)SyntheticCounts.Poisson(random, 30.0 * FIRST.Density(t) + 12.0 * SECOND.Density(t) + 2.0))
                .ToArray();
            var explained = rt.Select(t => 5.0 * THIRD.Density(t)).ToArray();
            const int start = 5;
            const int end = 32;
            var direct = TemplateFit.Fit(rt, y, start, end, templates, COUNTS, explained, 2);
            var columns = templates.Select(s => TemplateFit.Sample(s, rt, start, end)).ToArray();
            var support = templates.Select(s =>
            {
                var (left, right) = s.HeightCrossings(TemplateFit.SUPPORT_FRACTION);
                return TemplateFit.CountWithin(rt, start, end, left, right);
            }).ToArray();
            var sampled = TemplateFit.FitSampled(rt, y, start, end, columns, support, COUNTS, explained, 2);
            AssertSameFit(direct, sampled);
            Assert.AreEqual(start, direct.Start);
            Assert.AreEqual(end - start + 1, direct.Fitted.Length);

            // The sampled column is the density at each scan of the segment.
            for (int i = start; i <= end; i++)
                Assert.AreEqual(SECOND.Density(rt[i]), columns[1][i - start]);

            // The fitted values are the amplitudes times the templates plus the baseline line, and
            // only the first testedCount templates get a statistic.
            double span = rt[end] - rt[start];
            for (int i = start; i <= end; i++)
            {
                double u = (rt[i] - rt[start]) / span;
                double expected = templates.Select((s, k) => direct.Amplitudes[k] * s.Density(rt[i])).Sum() +
                                  direct.BaselineStart * (1.0 - u) + direct.BaselineEnd * u;
                Assert.AreEqual(expected, direct.Fitted[i - start], 1e-9 * (1.0 + expected), @"fitted at " + i);
            }

            Assert.AreEqual(0.0, direct.DeltaChiSquare[2]);
            var allTested = TemplateFit.Fit(rt, y, start, end, templates, COUNTS, explained);
            CollectionAssert.AreEqual(direct.Amplitudes, allTested.Amplitudes);
            Assert.AreEqual(direct.DeltaChiSquare[0], allTested.DeltaChiSquare[0]);
            Assert.AreEqual(direct.DeltaChiSquare[1], allTested.DeltaChiSquare[1]);

            // The segment is clamped to the axis; an empty one, or one off the axis for the
            // sampled form, is an error.
            AssertSameFit(TemplateFit.Fit(rt, y, 0, rt.Length - 1, templates, COUNTS),
                TemplateFit.Fit(rt, y, -4, rt.Length + 4, templates, COUNTS));
            Assert.ThrowsException<ArgumentException>(() => TemplateFit.Fit(rt, y, 10, 9, templates, COUNTS));
            Assert.ThrowsException<ArgumentException>(() =>
                TemplateFit.FitSampled(rt, y, -1, 10, columns, support, COUNTS, null, 1));
            Assert.ThrowsException<ArgumentException>(() =>
                TemplateFit.FitSampled(rt, y, 30, rt.Length, columns, support, COUNTS, null, 1));
        }

        [TestMethod]
        public void TestTemplateFitDeltaChiSquare()
        {
            var rt = Grid(FIRST.Mode, 40);
            var templates = new[] { FIRST };
            const double baseline = 10.0;
            int n = rt.Length;

            // Noiseless: the full fit is exact, and dropping the template leaves the part of it the
            // baseline line cannot take, so the statistic is a^2 |T - proj(T)|^2 / variance.
            double perpendicular = PerpendicularNormSquared(rt, rt.Select(FIRST.Density).ToArray());
            const double area = 3.0;
            var present = rt.Select(t => area * FIRST.Density(t) + baseline).ToArray();
            var exact = TemplateFit.Fit(rt, present, 0, n - 1, templates, CONSTANT);
            Assert.AreEqual(area, exact.Amplitudes[0], 1e-9);
            Assert.IsTrue(exact.ChiSquare < 1e-18, @"chi-square " + exact.ChiSquare);
            double expectedDelta = area * area * perpendicular / CONSTANT.BaselineVariance;
            Assert.AreEqual(expectedDelta, WeightedBaselineResidual(rt, present, rt.Select(_ => 1.0).ToArray()) /
                                           CONSTANT.BaselineVariance, 1e-9 * expectedDelta);
            Assert.AreEqual(expectedDelta, exact.DeltaChiSquare[0], 1e-9 * expectedDelta);

            // An absent template gets no amplitude and no statistic.
            var absent = TemplateFit.Fit(rt, rt.Select(_ => baseline).ToArray(), 0, n - 1, templates, CONSTANT);
            Assert.AreEqual(0.0, absent.Amplitudes[0]);
            Assert.AreEqual(0.0, absent.DeltaChiSquare[0]);
            Assert.IsFalse(absent.IsMember(0));

            // With Gaussian noise the model describes exactly, the statistic of an absent template
            // is 0 half the time and chi-square with one degree of freedom otherwise: mean 1/2,
            // above 2.706 one time in 20, and above the membership threshold one time in 1000.
            var random = new Random(41);
            var nullDeltas = new List<double>();
            for (int draw = 0; draw < DRAWS; draw++)
            {
                var y = rt.Select(_ => baseline + NOISE_SD * Gaussian(random)).ToArray();
                nullDeltas.Add(TemplateFit.Fit(rt, y, 0, n - 1, templates, CONSTANT).DeltaChiSquare[0]);
            }

            double zeroFraction = nullDeltas.Count(d => d == 0.0) / (double)DRAWS;
            double tailFraction = nullDeltas.Count(d => d > 2.706) / (double)DRAWS;
            Assert.AreEqual(0.5, zeroFraction, 0.035, @"fraction at zero");
            Assert.AreEqual(0.05, tailFraction, 0.015, @"fraction above 2.706");
            Assert.AreEqual(0.5, nullDeltas.Average(), 0.08, @"null mean");
            Assert.IsTrue(nullDeltas.Count(d => d > TemplateFit.DEFAULT_MEMBERSHIP_THRESHOLD) <= 8,
                @"null draws above the membership threshold");

            // A present template at a non-centrality of 25 (a 5 standard deviation signal): the
            // statistic is non-central chi-square with mean 26, the amplitude is unbiased, and the
            // trace is a member about 97% of the time.
            double signalArea = 5.0 * NOISE_SD / Math.Sqrt(perpendicular);
            var deltas = new List<double>();
            var amplitudes = new List<double>();
            int members = 0;
            for (int draw = 0; draw < DRAWS; draw++)
            {
                var y = rt.Select(t => signalArea * FIRST.Density(t) + baseline + NOISE_SD * Gaussian(random)).ToArray();
                var fit = TemplateFit.Fit(rt, y, 0, n - 1, templates, CONSTANT);
                deltas.Add(fit.DeltaChiSquare[0]);
                amplitudes.Add(fit.Amplitudes[0]);
                if (fit.IsMember(0))
                    members++;
            }

            Assert.AreEqual(26.0, deltas.Average(), 1.0, @"non-central mean");
            double amplitudeSd = NOISE_SD / Math.Sqrt(perpendicular);
            Assert.AreEqual(signalArea, amplitudes.Average(), 4.0 * amplitudeSd / Math.Sqrt(DRAWS), @"mean amplitude");
            Assert.AreEqual(0.97, members / (double)DRAWS, 0.02, @"member fraction");

            // The chi-square is the sum of squared residuals over the variance.
            var noisy = rt.Select(t => signalArea * FIRST.Density(t) + baseline + NOISE_SD * Gaussian(random)).ToArray();
            var noisyFit = TemplateFit.Fit(rt, noisy, 0, n - 1, templates, CONSTANT);
            double sumOfSquares = noisy.Select((v, i) => (v - noisyFit.Fitted[i]) * (v - noisyFit.Fitted[i])).Sum();
            Assert.AreEqual(sumOfSquares / CONSTANT.BaselineVariance, noisyFit.ChiSquare, 1e-9 * noisyFit.ChiSquare);
        }

        [TestMethod]
        public void TestTemplateFitSupportAndBaseline()
        {
            // Support points are the segment's scans where the template is at least 5% of its peak.
            var rt = Grid(FIRST.Mode, 40).Select(t => t + 0.31 * CYCLE_MINUTES).ToArray();
            double floor = TemplateFit.SUPPORT_FRACTION * FIRST.Density(FIRST.Mode);
            Assert.IsTrue(rt.All(t => Math.Abs(FIRST.Density(t) - floor) > 0.01 * floor), @"a scan sits on a crossing");
            int bySignal = rt.Count(t => FIRST.Density(t) >= floor);
            Assert.IsTrue(bySignal >= TemplateFit.MIN_SUPPORT_POINTS, @"support " + bySignal);
            Assert.AreEqual(bySignal, TemplateFit.SupportPointCount(FIRST, rt));
            var y = rt.Select(t => 20.0 * FIRST.Density(t) + 1.0).ToArray();
            Assert.AreEqual(bySignal, TemplateFit.Fit(rt, y, 0, rt.Length - 1, new[] { FIRST }, COUNTS).SupportPoints[0]);

            // Only the segment's own scans count, and a template far away has none.
            int apex = Array.FindIndex(rt, t => t >= FIRST.Mode);
            int fromApex = rt.Skip(apex).Count(t => FIRST.Density(t) >= floor);
            Assert.AreEqual(fromApex, TemplateFit.Fit(rt, y, apex, rt.Length - 1, new[] { FIRST }, COUNTS).SupportPoints[0]);
            Assert.AreEqual(0, TemplateFit.SupportPointCount(FIRST.WithModeAt(FIRST.Mode + 5.0), rt));
            Assert.AreEqual(3, TemplateFit.CountWithin(new[] { 1.0, 2.0, 3.0, 4.0, 5.0 }, 1, 4, 2.0, 4.0));
            Assert.AreEqual(2, TemplateFit.CountWithin(new[] { 1.0, 2.0, 3.0, 4.0, 5.0 }, 2, 4, 2.0, 4.0));

            // The baseline columns ramp linearly in time, not in scans: a straight line on an
            // uneven axis is the baseline exactly, with no template amplitude.
            var uneven = Enumerable.Range(0, 30).Select(i => FIRST.Mode - 0.2 + 0.01 * i + 0.0004 * i * i).ToArray();
            double first = uneven[0];
            double last = uneven[uneven.Length - 1];
            var line = uneven.Select(t => 2.0 + 3.0 * (t - first) / (last - first)).ToArray();
            var lineFit = TemplateFit.Fit(uneven, line, 0, uneven.Length - 1, new[] { FIRST }, COUNTS);
            Assert.AreEqual(2.0, lineFit.BaselineStart, 1e-9);
            Assert.AreEqual(5.0, lineFit.BaselineEnd, 1e-9);
            Assert.AreEqual(0.0, lineFit.Amplitudes[0], 1e-9);
            for (int i = 0; i < line.Length; i++)
                Assert.AreEqual(line[i], lineFit.Fitted[i], 1e-9);

            // Explained signal counts toward every point's variance, not toward the fit: with the
            // noiseless fit exact, the weights are 1 / variance(trace + explained), and the
            // statistic is the weighted distance the baseline alone leaves.
            var gridRt = Grid(FIRST.Mode, 40);
            var trace = gridRt.Select(t => 3.0 * FIRST.Density(t) + 3.0).ToArray();
            var explained = gridRt.Select(t => 50.0 + 100.0 * SECOND.Density(t)).ToArray();
            var withExplained = TemplateFit.Fit(gridRt, trace, 0, gridRt.Length - 1, new[] { FIRST }, COUNTS, explained);
            var weights = trace.Select((v, i) => 1.0 / COUNTS.Variance(v + explained[i])).ToArray();
            double expected = WeightedBaselineResidual(gridRt, trace, weights);
            Assert.AreEqual(expected, withExplained.DeltaChiSquare[0], 1e-6 * expected);
            var alone = TemplateFit.Fit(gridRt, trace, 0, gridRt.Length - 1, new[] { FIRST }, COUNTS);
            double expectedAlone = WeightedBaselineResidual(gridRt, trace,
                trace.Select(v => 1.0 / COUNTS.Variance(v)).ToArray());
            Assert.AreEqual(expectedAlone, alone.DeltaChiSquare[0], 1e-6 * expectedAlone);
            Assert.IsTrue(withExplained.DeltaChiSquare[0] < alone.DeltaChiSquare[0]);
            Assert.AreEqual(alone.Amplitudes[0], withExplained.Amplitudes[0], 1e-9);
        }

        [TestMethod]
        public void TestTemplateFitMembership()
        {
            // A member has a positive amplitude, a statistic strictly above the threshold, and at
            // least minSupportPoints support points.
            var result = new TemplateFitResult(0, new[] { 1.0, 0.0, 1.0, 2.0 }, 0.0, 0.0, new double[3], 0.0,
                new[] { 20.0, 20.0, 5.0, 12.0 }, new[] { 4, 4, 3, 2 });
            Assert.IsTrue(result.IsMember(0));
            Assert.IsFalse(result.IsMember(1), @"no amplitude");
            Assert.IsFalse(result.IsMember(2), @"statistic and support too low");
            Assert.IsFalse(result.IsMember(2, 4.0), @"support too low");
            Assert.IsTrue(result.IsMember(2, 4.0, 3));
            Assert.IsFalse(result.IsMember(0, 20.0), @"the threshold is exclusive");
            Assert.IsTrue(result.IsMember(0, 19.999));
            Assert.IsFalse(result.IsMember(0, minSupportPoints: 5));
            Assert.IsTrue(result.IsMember(0, minSupportPoints: 4), @"the support count is inclusive");
            Assert.IsFalse(result.IsMember(3));
            Assert.IsTrue(result.IsMember(3, minSupportPoints: 2));
            Assert.IsFalse(result.IsMember(3, 12.0, 2));
        }

        /// <summary>
        /// The squared norm of <paramref name="column"/> after its projection onto the two baseline
        /// ramps is taken out.
        /// </summary>
        private static double PerpendicularNormSquared(double[] rt, double[] column)
        {
            return BaselineResidual(rt, column, column.Select(_ => 1.0).ToArray()).SumOfSquares;
        }

        /// <summary>
        /// The weighted sum of squares a trace leaves after the best non-negative baseline alone,
        /// which is the unconstrained best line when both its ends are positive, as asserted here.
        /// </summary>
        private static double WeightedBaselineResidual(double[] rt, double[] y, double[] weights)
        {
            var (start, end, sumOfSquares) = BaselineResidual(rt, y, weights);
            Assert.IsTrue(start >= 0.0 && end >= 0.0, @"the baseline is not constrained here");
            return sumOfSquares;
        }

        /// <summary>
        /// The best line in time across the segment, from the 2x2 weighted normal equations of the
        /// two ramps, and the weighted sum of squares it leaves.
        /// </summary>
        private static (double Start, double End, double SumOfSquares) BaselineResidual(double[] rt, double[] y,
            double[] weights)
        {
            double span = rt[rt.Length - 1] - rt[0];
            var up = rt.Select(t => (t - rt[0]) / span).ToArray();
            var down = up.Select(u => 1.0 - u).ToArray();
            double dd = 0.0, du = 0.0, uu = 0.0, dy = 0.0, uy = 0.0;
            for (int i = 0; i < y.Length; i++)
            {
                dd += weights[i] * down[i] * down[i];
                du += weights[i] * down[i] * up[i];
                uu += weights[i] * up[i] * up[i];
                dy += weights[i] * down[i] * y[i];
                uy += weights[i] * up[i] * y[i];
            }

            double determinant = dd * uu - du * du;
            double b0 = (uu * dy - du * uy) / determinant;
            double b1 = (dd * uy - du * dy) / determinant;
            return (b0, b1, y.Select((v, i) => weights[i] * Math.Pow(v - b0 * down[i] - b1 * up[i], 2)).Sum());
        }

        private static void AssertSameFit(TemplateFitResult expected, TemplateFitResult actual)
        {
            Assert.AreEqual(expected.Start, actual.Start);
            CollectionAssert.AreEqual(expected.Amplitudes, actual.Amplitudes);
            Assert.AreEqual(expected.BaselineStart, actual.BaselineStart);
            Assert.AreEqual(expected.BaselineEnd, actual.BaselineEnd);
            CollectionAssert.AreEqual(expected.Fitted, actual.Fitted);
            Assert.AreEqual(expected.ChiSquare, actual.ChiSquare);
            CollectionAssert.AreEqual(expected.DeltaChiSquare, actual.DeltaChiSquare);
            CollectionAssert.AreEqual(expected.SupportPoints, actual.SupportPoints);
        }

        /// <summary><paramref name="n"/> scan times one cycle apart, the apex a third of the way in.</summary>
        private static double[] Grid(double apex, int n)
        {
            int pointsBeforeApex = n / 3;
            double first = apex - pointsBeforeApex * CYCLE_MINUTES;
            return Enumerable.Range(0, n).Select(i => first + i * CYCLE_MINUTES).ToArray();
        }

        /// <summary>A standard normal draw (Box-Muller).</summary>
        private static double Gaussian(Random random)
        {
            double u1 = 1.0 - random.NextDouble();
            double u2 = random.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        }
    }
}
