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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The numerical building blocks of the fits, on problems whose answer is known: the dense
    /// linear solver, Levenberg-Marquardt on problems with known minima, non-negative least
    /// squares against a brute-force search over active sets (rank-deficient and collinear
    /// problems included) and its optimality conditions, and the noise model.
    /// </summary>
    [TestClass]
    public class CoreSolverTest
    {
        [TestMethod]
        public void TestDenseLinearSolver()
        {
            // A textbook system.
            var a = new[,] { { 2.0, 1.0, -1.0 }, { -3.0, -1.0, 2.0 }, { -2.0, 1.0, 2.0 } };
            var b = new[] { 8.0, -11.0, -3.0 };
            var aCopy = (double[,])a.Clone();
            var bCopy = (double[])b.Clone();
            Assert.IsTrue(DenseLinearSolver.TrySolve(a, b, out var z));
            CollectionAssert.AreEqual(new[] { 2.0, 3.0, -1.0 }, z.Select(v => Math.Round(v, 12)).ToArray());

            // Neither input is modified.
            CollectionAssert.AreEqual(aCopy, a);
            CollectionAssert.AreEqual(bCopy, b);

            // A zero on the diagonal needs a row swap, and a tiny pivot is avoided by one.
            Assert.IsTrue(DenseLinearSolver.TrySolve(new[,] { { 0.0, 1.0 }, { 1.0, 0.0 } }, new[] { 3.0, 4.0 }, out z));
            CollectionAssert.AreEqual(new[] { 4.0, 3.0 }, z);
            Assert.IsTrue(DenseLinearSolver.TrySolve(new[,] { { 1e-20, 1.0 }, { 1.0, 1.0 } }, new[] { 1.0, 2.0 }, out z));
            Assert.AreEqual(1.0, z[0], 1e-12);
            Assert.AreEqual(1.0, z[1], 1e-12);

            // Singular and nearly singular systems are refused.
            Assert.IsFalse(DenseLinearSolver.TrySolve(new[,] { { 1.0, 2.0 }, { 2.0, 4.0 } }, new[] { 1.0, 2.0 }, out _));
            Assert.IsFalse(DenseLinearSolver.TrySolve(new[,] { { 1e-16, 0.0 }, { 0.0, 1.0 } }, new[] { 1.0, 1.0 }, out _));
            Assert.IsFalse(DenseLinearSolver.TrySolve(new[,] { { 0.0 } }, new[] { 1.0 }, out _));

            // Random diagonally dominant systems: the solution satisfies every equation.
            var random = new Random(11);
            for (int trial = 0; trial < 50; trial++)
            {
                int n = 1 + trial % 7;
                var m = new double[n, n];
                var rhs = new double[n];
                for (int r = 0; r < n; r++)
                {
                    rhs[r] = random.NextDouble() * 10.0 - 5.0;
                    for (int c = 0; c < n; c++)
                        m[r, c] = random.NextDouble() * 2.0 - 1.0 + (r == c ? n : 0.0);
                }

                Assert.IsTrue(DenseLinearSolver.TrySolve(m, rhs, out var x), @"trial " + trial);
                for (int r = 0; r < n; r++)
                {
                    double sum = 0.0;
                    for (int c = 0; c < n; c++)
                        sum += m[r, c] * x[c];
                    Assert.AreEqual(rhs[r], sum, 1e-12, @"trial " + trial + @" row " + r);
                }
            }
        }

        [TestMethod]
        public void TestLevenbergMarquardt()
        {
            // Curve fits to exact data from distant starts: an exponential decay and a Gaussian.
            var x = Enumerable.Range(0, 21).Select(i => 0.5 * i).ToArray();
            var decay = x.Select(t => 5.0 * Math.Exp(-0.7 * t)).ToArray();
            var decayFit = LevenbergMarquardt.Fit(x, decay, new[] { 1.0, 0.1 }, (p, t) => p[0] * Math.Exp(-p[1] * t));
            Assert.AreEqual(5.0, decayFit[0], 1e-8);
            Assert.AreEqual(0.7, decayFit[1], 1e-8);

            var gaussian = x.Select(t => 3.0 * Math.Exp(-0.5 * Math.Pow((t - 4.2) / 1.3, 2))).ToArray();
            var gaussianFit = LevenbergMarquardt.Fit(x, gaussian, new[] { 1.0, 5.0, 2.0 },
                (p, t) => p[0] * Math.Exp(-0.5 * Math.Pow((t - p[1]) / p[2], 2)));
            Assert.AreEqual(3.0, gaussianFit[0], 1e-8);
            Assert.AreEqual(4.2, gaussianFit[1], 1e-8);
            Assert.AreEqual(1.3, Math.Abs(gaussianFit[2]), 1e-8);

            // No iterations: a copy of the start, not the start itself.
            var start = new[] { 1.0, 0.1 };
            var unchanged = LevenbergMarquardt.Fit(x, decay, start, (p, t) => p[0] * Math.Exp(-p[1] * t), 0);
            CollectionAssert.AreEqual(start, unchanged);
            Assert.AreNotSame(start, unchanged);

            // The residual form on Rosenbrock's function, whose minimum is at (1, 1).
            var rosenbrock = LevenbergMarquardt.FitResiduals(RosenbrockResiduals, new[] { -1.2, 1.0 });
            Assert.AreEqual(1.0, rosenbrock[0], 1e-6);
            Assert.AreEqual(1.0, rosenbrock[1], 1e-6);

            // A linear least-squares problem with residuals left at the minimum: the line through
            // (0, 1), (1, 3), (2, 4), (3, 8) has slope 2.2 and intercept 0.7.
            var px = new[] { 0.0, 1.0, 2.0, 3.0 };
            var py = new[] { 1.0, 3.0, 4.0, 8.0 };
            var line = LevenbergMarquardt.FitResiduals(p => px.Select((v, i) => py[i] - (p[0] + p[1] * v)).ToArray(),
                new[] { 0.0, 0.0 });
            Assert.AreEqual(0.7, line[0], 1e-8);
            Assert.AreEqual(2.2, line[1], 1e-8);
            var lineByModel = LevenbergMarquardt.Fit(px, py, new[] { 0.0, 0.0 }, (p, v) => p[0] + p[1] * v);
            Assert.AreEqual(0.7, lineByModel[0], 1e-8);
            Assert.AreEqual(2.2, lineByModel[1], 1e-8);

            // A looser tolerance stops sooner, with the sum of squares still lowered.
            int tightCalls = 0;
            int looseCalls = 0;
            LevenbergMarquardt.FitResiduals(p =>
            {
                tightCalls++;
                return RosenbrockResiduals(p);
            }, new[] { -1.2, 1.0 });
            var loose = LevenbergMarquardt.FitResiduals(p =>
            {
                looseCalls++;
                return RosenbrockResiduals(p);
            }, new[] { -1.2, 1.0 }, 100, 0.1);
            Assert.IsTrue(looseCalls < tightCalls, @"loose " + looseCalls + @" vs tight " + tightCalls);
            Assert.IsTrue(SumOfSquares(RosenbrockResiduals(loose)) < SumOfSquares(RosenbrockResiduals(new[] { -1.2, 1.0 })));
        }

        [TestMethod]
        public void TestNonNegativeLeastSquares()
        {
            // Random problems, including more unknowns than observations and columns that are
            // copies, multiples or sums of others: the solver reaches the smallest weighted sum of
            // squares over every non-negative solution, and satisfies the optimality conditions.
            var random = new Random(23);
            for (int trial = 0; trial < 300; trial++)
            {
                int p = 1 + trial % 6;
                int n = 2 + trial % 9;
                var columns = Enumerable.Range(0, p)
                    .Select(_ => Enumerable.Range(0, n).Select(__ => random.NextDouble() * 2.0 - 0.5).ToArray())
                    .ToArray();
                if (p >= 2 && trial % 3 == 0)
                    columns[p - 1] = columns[0].Select(v => 2.5 * v).ToArray();
                if (p >= 3 && trial % 3 == 1)
                    columns[p - 1] = columns[0].Select((v, i) => v + columns[1][i]).ToArray();
                var y = Enumerable.Range(0, n).Select(_ => random.NextDouble() * 4.0 - 1.0).ToArray();
                var weights = trial % 4 == 0 ? null : Enumerable.Range(0, n).Select(_ => 0.5 + random.NextDouble()).ToArray();

                double[] x = NonNegativeLeastSquares.Solve(columns, y, weights);
                Assert.AreEqual(p, x.Length);
                Assert.IsTrue(x.All(v => v >= 0.0), @"trial " + trial);
                double sse = NonNegativeLeastSquares.WeightedSumOfSquares(columns, y, weights, x);
                double best = BruteForceBest(columns, y, weights);
                Assert.AreEqual(best, sse, 1e-8 * (1.0 + best), @"trial " + trial);
                AssertOptimal(columns, y, weights, x, @"trial " + trial);
            }

            // An exactly representable non-negative solution is recovered.
            var basis = new[]
            {
                new[] { 1.0, 2.0, 3.0, 4.0, 5.0 }, new[] { 5.0, 3.0, 1.0, 0.0, 0.0 }, new[] { 0.0, 1.0, 0.0, 1.0, 0.0 }
            };
            var truth = new[] { 2.0, 0.5, 3.0 };
            var exact = basis[0].Select((_, i) => basis.Select((c, j) => truth[j] * c[i]).Sum()).ToArray();
            var recovered = NonNegativeLeastSquares.Solve(basis, exact, null);
            for (int j = 0; j < truth.Length; j++)
                Assert.AreEqual(truth[j], recovered[j], 1e-10);

            // When the unconstrained answer wants a negative coefficient, it is held at zero.
            var mixed = basis[0].Select((v, i) => 2.0 * v - 1.0 * basis[1][i]).ToArray();
            var held = NonNegativeLeastSquares.Solve(basis, mixed, null);
            Assert.AreEqual(0.0, held[1]);
            Assert.AreEqual(BruteForceBest(basis, mixed, null),
                NonNegativeLeastSquares.WeightedSumOfSquares(basis, mixed, null, held), 1e-9);

            // Data below every column: the zero solution.
            var below = NonNegativeLeastSquares.Solve(basis, exact.Select(v => -v).ToArray(), null);
            CollectionAssert.AreEqual(new double[3], below);

            // Unweighted is weights of one, and scaling every weight changes nothing.
            var ones = Enumerable.Repeat(1.0, 5).ToArray();
            var y5 = new[] { 3.0, 1.0, 4.0, 1.0, 5.0 };
            CollectionAssert.AreEqual(NonNegativeLeastSquares.Solve(basis, y5, null),
                NonNegativeLeastSquares.Solve(basis, y5, ones));
            var scaled = NonNegativeLeastSquares.Solve(basis, y5, ones.Select(_ => 7.0).ToArray());
            var plain = NonNegativeLeastSquares.Solve(basis, y5, null);
            for (int j = 0; j < 3; j++)
                Assert.AreEqual(plain[j], scaled[j], 1e-12);

            // Nor does it change which columns are told apart: two columns 1e-3 from collinear are
            // resolved at weights of 1 and at weights of 1e-10 alike (ion-rate weights are smaller than
            // count weights by the squared exposure), though the second's Gram pivot is then about
            // 4e-16, under the dense solver's absolute threshold, unless the weights are normalized.
            var near = new[] { new[] { 1.0, 2.0, 3.0, 4.0 }, new[] { 1.001, 1.999, 3.001, 3.999 } };
            var mixture = near[0].Select((v, i) => 2.0 * v + 3.0 * near[1][i]).ToArray();
            foreach (double weight in new[] { 1.0, 1e-10, 1e-14 })
            {
                var resolved = NonNegativeLeastSquares.Solve(near, mixture, Enumerable.Repeat(weight, 4).ToArray());
                Assert.AreEqual(2.0, resolved[0], 1e-6, @"weight " + weight);
                Assert.AreEqual(3.0, resolved[1], 1e-6, @"weight " + weight);
            }

            // A column that is twice another: the data is fitted exactly through either.
            var single = new[] { 1.0, 2.0, 3.0, 2.0, 1.0 };
            var doubled = new[] { single, single.Select(v => 2.0 * v).ToArray() };
            var target = single.Select(v => 6.0 * v).ToArray();
            var split = NonNegativeLeastSquares.Solve(doubled, target, null);
            Assert.AreEqual(6.0, split[0] + 2.0 * split[1], 1e-9);
            Assert.AreEqual(0.0, NonNegativeLeastSquares.WeightedSumOfSquares(doubled, target, null, split), 1e-12);

            // The normal-equation form directly: a diagonal problem whose second variable is bound.
            CollectionAssert.AreEqual(new[] { 2.0, 0.0 },
                NonNegativeLeastSquares.SolveNormal(new[,] { { 2.0, 0.0 }, { 0.0, 3.0 } }, new[] { 4.0, -3.0 }));

            // The weighted sum of squares itself, by hand: residuals (1, -1, 2) weighted (1, 2, 0.5).
            Assert.AreEqual(1.0 + 2.0 + 2.0, NonNegativeLeastSquares.WeightedSumOfSquares(
                new[] { new[] { 1.0, 1.0, 1.0 } }, new[] { 3.0, 1.0, 4.0 }, new[] { 1.0, 2.0, 0.5 }, new[] { 2.0 }), 1e-15);
        }

        [TestMethod]
        public void TestNoiseModel()
        {
            // Counting variance plus the baseline: g * E[intensity] + baseline, with a negative
            // expectation counting as none.
            var noise = new NoiseModel(2.5, 4.0);
            Assert.AreEqual(2.5, noise.IntensityPerIon);
            Assert.AreEqual(4.0, noise.BaselineVariance);
            Assert.AreEqual(29.0, noise.Variance(10.0), 1e-15);
            Assert.AreEqual(4.0, noise.Variance(0.0));
            Assert.AreEqual(4.0, noise.Variance(-3.0));

            // Scaled multiplies every variance by the factor.
            var scaled = noise.Scaled(3.0);
            Assert.AreEqual(7.5, scaled.IntensityPerIon, 1e-15);
            Assert.AreEqual(12.0, scaled.BaselineVariance, 1e-15);
            foreach (double expected in new[] { -1.0, 0.0, 0.5, 10.0, 1e6 })
                Assert.AreEqual(3.0 * noise.Variance(expected), scaled.Variance(expected), 1e-9 * scaled.Variance(expected));

            // Constant variance (no counting term) is allowed; a non-positive or non-finite
            // baseline, or a negative or non-finite intensity per ion, is not.
            Assert.AreEqual(4.0, new NoiseModel(0.0, 4.0).Variance(1e6));
            foreach (double bad in new[] { -1.0, double.NaN, double.PositiveInfinity })
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new NoiseModel(bad, 1.0));
            foreach (double bad in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new NoiseModel(1.0, bad));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => noise.Scaled(0.0));

            // With exposures (each scan's injection time, s), a point is an ion rate whose scan
            // counted rate x s ions: var = (g * rate * s + b) / s^2 at that scan. A rate of 1000 ions/s
            // over 4 ms is 4 ions, variance 2.5 * 4 + 4 = 14 ions^2, 14 / 0.004^2 in rate units. An
            // exposure of 1 is the model without exposures, which ignores the scan.
            var exposure = new[] { 1.0, 0.004, 0.25, 2.0 };
            var exposed = noise.WithExposure(exposure);
            Assert.IsNull(noise.Exposure);
            CollectionAssert.AreEqual(exposure, exposed.Exposure.ToArray());
            Assert.AreEqual(2.5, exposed.IntensityPerIon);
            Assert.AreEqual(4.0, exposed.BaselineVariance);
            Assert.AreEqual(noise.Variance(10.0), exposed.Variance(10.0, 0), 1e-12);
            Assert.AreEqual(14.0 / (0.004 * 0.004), exposed.Variance(1000.0, 1), 1e-6);
            Assert.AreEqual(4.0 / (0.25 * 0.25), exposed.Variance(-3.0, 2), 1e-12);
            Assert.AreEqual((2.5 * 10.0 * 2.0 + 4.0) / 4.0, exposed.Variance(10.0, 3), 1e-12);
            Assert.AreEqual(noise.Variance(10.0), noise.Variance(10.0, 3));

            // Scaling keeps the exposures; null removes them; an exposure must be positive and finite.
            var scaledExposed = exposed.Scaled(3.0);
            CollectionAssert.AreEqual(exposure, scaledExposed.Exposure.ToArray());
            Assert.AreEqual(3.0 * exposed.Variance(1000.0, 1), scaledExposed.Variance(1000.0, 1), 1e-9 * scaledExposed.Variance(1000.0, 1));
            Assert.IsNull(exposed.WithExposure(null).Exposure);
            foreach (double bad in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => noise.WithExposure(new[] { 1.0, bad }));
        }

        /// <summary>Rosenbrock's function as two residuals, minimum zero at (1, 1).</summary>
        private static double[] RosenbrockResiduals(double[] p)
        {
            return new[] { 10.0 * (p[1] - p[0] * p[0]), 1.0 - p[0] };
        }

        private static double SumOfSquares(double[] values)
        {
            return values.Sum(v => v * v);
        }

        /// <summary>
        /// The Karush-Kuhn-Tucker conditions of non-negative least squares: the gradient of the
        /// weighted sum of squares, g = A'W(y - Ax), is zero for every positive coefficient and not
        /// positive for any coefficient held at zero.
        /// </summary>
        private static void AssertOptimal(double[][] columns, double[] y, double[] weights, double[] x, string message)
        {
            var residual = y.Select((v, i) => v - columns.Select((c, j) => c[i] * x[j]).Sum()).ToArray();
            double scale = 1.0 + columns.Sum(c => c.Sum(Math.Abs)) * y.Sum(Math.Abs);
            for (int j = 0; j < columns.Length; j++)
            {
                double gradient = residual.Select((r, i) => (weights?[i] ?? 1.0) * columns[j][i] * r).Sum();
                if (x[j] > 0.0)
                    Assert.AreEqual(0.0, gradient, 1e-8 * scale, message + @" column " + j);
                else
                    Assert.IsTrue(gradient <= 1e-8 * scale, message + @" column " + j + @" gradient " + gradient);
            }
        }

        /// <summary>
        /// The smallest weighted sum of squares over all non-negative solutions: the unconstrained
        /// solution on every subset of columns whose normal equations are not singular, keeping the
        /// feasible ones. An optimal solution on linearly independent columns always exists, so
        /// skipping the singular subsets loses nothing.
        /// </summary>
        private static double BruteForceBest(double[][] columns, double[] y, double[] weights)
        {
            int p = columns.Length;
            double best = y.Select((v, i) => (weights?[i] ?? 1.0) * v * v).Sum();
            for (int mask = 1; mask < 1 << p; mask++)
            {
                var subset = Enumerable.Range(0, p).Where(j => (mask & (1 << j)) != 0).ToArray();
                var gram = new double[subset.Length, subset.Length];
                var rhs = new double[subset.Length];
                for (int a = 0; a < subset.Length; a++)
                {
                    for (int i = 0; i < y.Length; i++)
                    {
                        double w = weights?[i] ?? 1.0;
                        rhs[a] += w * columns[subset[a]][i] * y[i];
                        for (int b = 0; b < subset.Length; b++)
                            gram[a, b] += w * columns[subset[a]][i] * columns[subset[b]][i];
                    }
                }

                var z = GaussJordan(gram, rhs);
                if (z == null || z.Any(v => v < 0.0))
                    continue;
                var x = new double[p];
                for (int a = 0; a < subset.Length; a++)
                    x[subset[a]] = z[a];
                best = Math.Min(best, NonNegativeLeastSquares.WeightedSumOfSquares(columns, y, weights, x));
            }

            return best;
        }

        /// <summary>Gauss-Jordan elimination with a relative singularity test, independent of the code under test; null when singular.</summary>
        private static double[] GaussJordan(double[,] a, double[] b)
        {
            int n = b.Length;
            var m = new double[n, n + 1];
            double scale = 0.0;
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    m[r, c] = a[r, c];
                    scale = Math.Max(scale, Math.Abs(a[r, c]));
                }

                m[r, n] = b[r];
            }

            for (int col = 0; col < n; col++)
            {
                int pivot = Enumerable.Range(col, n - col).OrderByDescending(r => Math.Abs(m[r, col])).First();
                if (Math.Abs(m[pivot, col]) < 1e-10 * scale)
                    return null;
                for (int c = 0; c <= n; c++)
                    (m[col, c], m[pivot, c]) = (m[pivot, c], m[col, c]);
                for (int r = 0; r < n; r++)
                {
                    if (r == col)
                        continue;
                    double factor = m[r, col] / m[col, col];
                    for (int c = col; c <= n; c++)
                        m[r, c] -= factor * m[col, c];
                }
            }

            return Enumerable.Range(0, n).Select(r => m[r, n] / m[r, r]).ToArray();
        }
    }
}
