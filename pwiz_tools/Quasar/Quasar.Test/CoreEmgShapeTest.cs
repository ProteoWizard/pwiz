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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The EMG elution shape, the error functions it is built on and the run-level shape prior,
    /// each against an answer computed independently of the code under test: the unit integral,
    /// the EMG's definition as a Gaussian convolved with an exponential, a brute-force maximum,
    /// crossings found by bisection, the Gaussian limit as tau goes to zero, and reference erfc
    /// and erfcx values (Python's math.erfc, and the asymptotic series for large arguments).
    /// </summary>
    [TestClass]
    public class CoreEmgShapeTest
    {
        /// <summary>The documented fractional error of the Numerical Recipes erfcc approximation.</summary>
        private const double ERFC_RELATIVE_ERROR = 1.2e-7;

        /// <summary>Shapes from nearly Gaussian to tail-dominated, in minutes.</summary>
        private static readonly EmgShape[] SHAPES =
        {
            new EmgShape(20.0, 0.028, 0.0028),
            new EmgShape(20.0, 0.028, 0.014),
            new EmgShape(35.5, 0.05, 0.05),
            new EmgShape(-3.0, 0.02, 0.1),
            new EmgShape(12.0, 0.25, 0.35)
        };

        /// <summary>erfc(x) from Python's math.erfc.</summary>
        private static readonly (double X, double Erfc)[] ERFC_REFERENCE =
        {
            (-3.0, 1.9999779095030012),
            (-1.5, 1.9661051464753108),
            (-0.5, 1.5204998778130465),
            (0.0, 1.0),
            (0.25, 0.7236736098317631),
            (0.5, 0.4795001221869534),
            (1.0, 0.1572992070502851),
            (1.5, 0.033894853524689274),
            (2.0, 0.004677734981047265),
            (3.0, 2.209049699858544e-05),
            (4.0, 1.5417257900280017e-08),
            (6.0, 2.1519736712498913e-17),
            (10.0, 2.088487583762545e-45)
        };

        /// <summary>
        /// erfcx(x) = exp(x^2) erfc(x): from Python's math.exp(x * x) * math.erfc(x) up to 26, and
        /// beyond, where erfc underflows, from the asymptotic series 1 / (x sqrt(pi)) *
        /// (1 - 1 / (2x^2) + 3 / (4x^4) - ...).
        /// </summary>
        private static readonly (double X, double Erfcx)[] ERFCX_REFERENCE =
        {
            (-2.0, 108.94090438997797),
            (-0.5, 1.952360489182557),
            (0.0, 1.0),
            (0.5, 0.6156903441929258),
            (1.0, 0.4275835761558069),
            (2.0, 0.2553956763105057),
            (5.0, 0.11070463773306866),
            (10.0, 0.056140992743822594),
            (20.0, 0.028174348741051323),
            (26.0, 0.021683584850562907),
            (50.0, 0.011281536265323773),
            (100.0, 0.005641613782989433),
            (1000.0, 0.0005641893014533876),
            (1e5, 5.6418958351954685e-06)
        };

        [TestMethod]
        public void TestEmgShapeDensity()
        {
            foreach (var shape in SHAPES)
            {
                // The density integrates to 1, so a fitted amplitude is the peak area.
                double integral = Simpson(shape.Density, shape.Mu - 12.0 * shape.Sigma,
                    shape.Mu + 12.0 * shape.Sigma + 50.0 * shape.Tau, 20000);
                Assert.AreEqual(1.0, integral, 3e-7, shape.ToString());

                // The stable factorization matches the definition on both of its branches: the
                // erfcx branch left of mu + sigma^2 / tau and the erfc branch in the tail beyond.
                double branchPoint = shape.Mu + shape.Sigma * shape.Sigma / shape.Tau;
                foreach (double t in new[]
                         {
                             shape.Mu - 3.0 * shape.Sigma, shape.Mu - 1.5 * shape.Sigma, shape.Mu,
                             shape.Mu + shape.Sigma, branchPoint, shape.Mu + 2.5 * shape.Sigma + 2.0 * shape.Tau,
                             shape.Mu + shape.Sigma + 6.0 * shape.Tau
                         })
                {
                    double expected = ConvolvedDensity(shape, t);
                    Assert.AreEqual(expected, shape.Density(t), 5e-7 * expected, shape + @" at " + t);
                }

                // Continuous across the branch point.
                double below = shape.Density(branchPoint - 1e-9 * shape.Sigma);
                double above = shape.Density(branchPoint + 1e-9 * shape.Sigma);
                Assert.AreEqual(below, above, 1e-6 * below, shape.ToString());
            }

            // Evaluate: the amplitude scales the density, the parameter array is read in the order
            // area, mu, sigma, tau, negative widths read as their absolute values, and a width
            // below 1e-9 gives zero rather than a division by it.
            var tailed = SHAPES[1];
            double at = tailed.Mu + 0.01;
            Assert.AreEqual(250.0 * tailed.Density(at), EmgShape.Evaluate(250.0, tailed.Mu, tailed.Sigma, tailed.Tau, at),
                1e-12 * 250.0 * tailed.Density(at));
            Assert.AreEqual(EmgShape.Evaluate(250.0, tailed.Mu, tailed.Sigma, tailed.Tau, at),
                EmgShape.Model(new[] { 250.0, tailed.Mu, tailed.Sigma, tailed.Tau }, at));
            Assert.AreEqual(tailed.Density(at), EmgShape.Evaluate(1.0, tailed.Mu, -tailed.Sigma, -tailed.Tau, at));
            Assert.AreEqual(0.0, EmgShape.Evaluate(1.0, tailed.Mu, 1e-10, tailed.Tau, tailed.Mu));
            Assert.AreEqual(0.0, EmgShape.Evaluate(1.0, tailed.Mu, tailed.Sigma, -1e-10, tailed.Mu));
            Assert.AreEqual(4, EmgShape.PARAMETER_COUNT);
        }

        [TestMethod]
        public void TestEmgShapeModeAndCrossings()
        {
            foreach (var shape in SHAPES)
            {
                // The mode is the maximum found by brute force on a fine grid, and right of mu.
                double lo = shape.Mu - 3.0 * shape.Sigma;
                double hi = shape.Mu + 3.0 * shape.Sigma + 3.0 * shape.Tau;
                const int steps = 200000;
                double step = (hi - lo) / steps;
                double gridMax = 0.0;
                double gridArgMax = lo;
                for (int i = 0; i <= steps; i++)
                {
                    double t = lo + i * step;
                    double density = shape.Density(t);
                    if (density > gridMax)
                    {
                        gridMax = density;
                        gridArgMax = t;
                    }
                }

                double mode = shape.Mode;
                Assert.AreEqual(gridArgMax, mode, 2.0 * step, shape.ToString());
                Assert.IsTrue(shape.Density(mode) >= gridMax * (1.0 - 1e-12), shape.ToString());
                Assert.IsTrue(mode > shape.Mu, shape.ToString());

                // The crossings are where the density is that fraction of its peak, found here by
                // bisection outward from the mode; a tailed peak's trailing side is the longer one.
                double peak = shape.Density(mode);
                foreach (double fraction in new[] { 0.05, 0.1, 0.5, 0.9 })
                {
                    var (left, right) = shape.HeightCrossings(fraction);
                    double target = fraction * peak;
                    double exactLeft = Bisect(t => shape.Density(t) - target, mode - 20.0 * shape.Sigma, mode);
                    double exactRight = Bisect(t => shape.Density(t) - target, mode,
                        mode + 20.0 * shape.Sigma + 40.0 * shape.Tau);
                    Assert.AreEqual(exactLeft, left, 2e-3 * shape.Sigma, shape + @" left at " + fraction);
                    Assert.AreEqual(exactRight, right, 2e-3 * shape.Sigma, shape + @" right at " + fraction);
                    if (shape.Tau >= shape.Sigma)
                        Assert.IsTrue(right - mode > mode - left, shape + @" at " + fraction);
                }

                // WithModeAt moves the shape without changing it.
                double apex = shape.Mu + 1.234;
                var moved = shape.WithModeAt(apex);
                Assert.AreEqual(apex, moved.Mode, 1e-12);
                Assert.AreEqual(shape.Sigma, moved.Sigma);
                Assert.AreEqual(shape.Tau, moved.Tau);
                Assert.AreEqual(shape.Mu + apex - mode, moved.Mu, 1e-12);
                double shift = moved.Mu - shape.Mu;
                foreach (double t in new[] { BeforeHalfHeight(shape), mode, mode + shape.Sigma + shape.Tau })
                    Assert.AreEqual(shape.Density(t), moved.Density(t + shift), 1e-9 * shape.Density(t));
                var (movedLeft, movedRight) = moved.HeightCrossings(0.5);
                var (halfLeft, halfRight) = shape.HeightCrossings(0.5);
                Assert.AreEqual(halfLeft + shift, movedLeft, 1e-12);
                Assert.AreEqual(halfRight + shift, movedRight, 1e-12);
            }

            // As tau goes to zero the EMG is a Gaussian of mean mu + tau: its mode is there and its
            // crossings are sigma * sqrt(-2 ln f) either side of it.
            var nearGaussian = new EmgShape(20.0, 0.028, 0.028e-4);
            double gaussianMean = nearGaussian.Mu + nearGaussian.Tau;
            Assert.AreEqual(gaussianMean, nearGaussian.Mode, 1e-6 * nearGaussian.Sigma);
            foreach (double fraction in new[] { 0.05, 0.1, 0.5, 0.9 })
            {
                var (left, right) = nearGaussian.HeightCrossings(fraction);
                double halfWidth = nearGaussian.Sigma * Math.Sqrt(-2.0 * Math.Log(fraction));
                Assert.AreEqual(gaussianMean - halfWidth, left, 2e-4 * nearGaussian.Sigma, @"left at " + fraction);
                Assert.AreEqual(gaussianMean + halfWidth, right, 2e-4 * nearGaussian.Sigma, @"right at " + fraction);
            }

            // The FWHM of the Gaussian limit is 2 sqrt(2 ln 2) sigma.
            var (fwhmLeft, fwhmRight) = nearGaussian.HeightCrossings(0.5);
            Assert.AreEqual(2.0 * Math.Sqrt(2.0 * Math.Log(2.0)) * nearGaussian.Sigma, fwhmRight - fwhmLeft,
                4e-4 * nearGaussian.Sigma);
        }

        [TestMethod]
        public void TestErrorFunctions()
        {
            foreach (var (x, erfc) in ERFC_REFERENCE)
            {
                Assert.AreEqual(erfc, ErrorFunctions.Erfc(x), ERFC_RELATIVE_ERROR * erfc, @"erfc " + x);
                // The reflection erfc(-x) = 2 - erfc(x) holds exactly by construction away from 0,
                // which reflects onto itself.
                if (x != 0.0)
                    Assert.AreEqual(2.0 - ErrorFunctions.Erfc(x), ErrorFunctions.Erfc(-x), 1e-15, @"erfc reflection " + x);
            }

            foreach (var (x, erfcx) in ERFCX_REFERENCE)
                Assert.AreEqual(erfcx, ErrorFunctions.Erfcx(x), ERFC_RELATIVE_ERROR * erfcx, @"erfcx " + x);

            // Large arguments: erfc itself underflows to zero, erfcx stays finite and follows
            // 1 / (x sqrt(pi)).
            Assert.AreEqual(0.0, ErrorFunctions.Erfc(30.0));
            foreach (double x in new[] { 30.0, 300.0, 3e4, 3e6 })
            {
                double inverseSquare = 1.0 / (x * x);
                double asymptote = 1.0 / (x * Math.Sqrt(Math.PI)) *
                                   (1.0 - inverseSquare / 2.0 + 3.0 * inverseSquare * inverseSquare / 4.0);
                Assert.AreEqual(asymptote, ErrorFunctions.Erfcx(x), ERFC_RELATIVE_ERROR * asymptote, @"erfcx " + x);
            }

            // erfcx is erfc with its exp(-x^2) factor left out, on both sides of zero.
            for (double x = -3.0; x <= 6.0; x += 0.25)
            {
                double erfc = ErrorFunctions.Erfc(x);
                Assert.AreEqual(erfc, Math.Exp(-x * x) * ErrorFunctions.Erfcx(x), 1e-13 * erfc, @"identity " + x);
            }
        }

        [TestMethod]
        public void TestEmgShapePrior()
        {
            var prior = new EmgShapePrior(0.03, 0.015, 0.5);
            Assert.AreEqual(0.03, prior.Sigma);
            Assert.AreEqual(0.015, prior.Tau);
            Assert.AreEqual(0.5, prior.LogSpread);
            Assert.AreEqual(EmgShapePrior.DEFAULT_LOG_SPREAD, new EmgShapePrior(0.03, 0.015).LogSpread);

            // The residuals are the log ratio to the typical value in units of the spread.
            Assert.AreEqual(0.0, prior.SigmaResidual(0.03), 1e-15);
            Assert.AreEqual(0.0, prior.TauResidual(0.015), 1e-15);
            Assert.AreEqual(1.0, prior.SigmaResidual(0.03 * Math.Exp(0.5)), 1e-12);
            Assert.AreEqual(-2.0, prior.TauResidual(0.015 * Math.Exp(-1.0)), 1e-12);

            // A fitter stepping through zero sees the absolute value, and zero itself stays finite,
            // at the floor of a millionth of the typical value.
            Assert.AreEqual(prior.SigmaResidual(0.02), prior.SigmaResidual(-0.02), 1e-15);
            Assert.AreEqual(Math.Log(1e-6) / 0.5, prior.TauResidual(0.0), 1e-9);

            foreach (double bad in new[] { 0.0, -0.01, double.NaN })
            {
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new EmgShapePrior(bad, 0.015));
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new EmgShapePrior(0.03, bad));
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new EmgShapePrior(0.03, 0.015, bad));
            }
        }

        /// <summary>A point a little left of the shape's leading half-height crossing.</summary>
        private static double BeforeHalfHeight(EmgShape shape)
        {
            return shape.HeightCrossings(0.5).Left - 0.3 * shape.Sigma;
        }

        /// <summary>
        /// The EMG density from its definition: the integral over s &gt;= 0 of the Gaussian density
        /// at t - mu - s times the exponential density exp(-s / tau) / tau, by Simpson's rule over
        /// the range where both factors matter.
        /// </summary>
        private static double ConvolvedDensity(EmgShape shape, double t)
        {
            double offset = t - shape.Mu;
            double lo = Math.Max(0.0, offset - 12.0 * shape.Sigma);
            double hi = Math.Min(60.0 * shape.Tau, offset + 12.0 * shape.Sigma);
            if (hi <= lo)
                return 0.0;
            return Simpson(s => Gaussian(offset - s, shape.Sigma) * Math.Exp(-s / shape.Tau) / shape.Tau, lo, hi, 20000);
        }

        private static double Gaussian(double x, double sigma)
        {
            return Math.Exp(-0.5 * x * x / (sigma * sigma)) / (sigma * Math.Sqrt(2.0 * Math.PI));
        }

        /// <summary>Simpson's rule over an even number of intervals.</summary>
        private static double Simpson(Func<double, double> f, double a, double b, int intervals)
        {
            double h = (b - a) / intervals;
            double sum = f(a) + f(b);
            for (int i = 1; i < intervals; i++)
                sum += (i % 2 == 1 ? 4.0 : 2.0) * f(a + i * h);
            return sum * h / 3.0;
        }

        /// <summary>The root of <paramref name="f"/> between <paramref name="a"/> and <paramref name="b"/>, where it changes sign.</summary>
        private static double Bisect(Func<double, double> f, double a, double b)
        {
            bool negativeAtA = f(a) < 0.0;
            for (int i = 0; i < 200; i++)
            {
                double mid = 0.5 * (a + b);
                if (f(mid) < 0.0 == negativeAtA)
                    a = mid;
                else
                    b = mid;
            }

            return 0.5 * (a + b);
        }
    }
}
