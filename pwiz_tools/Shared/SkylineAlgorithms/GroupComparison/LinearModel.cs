/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2014 University of Washington - Seattle, WA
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
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    /// <summary>
    /// An ordinary least squares fit of a design matrix, with a t-test of each row of a contrast
    /// matrix, as Skyline's group comparisons fit it (pwiz.Common.DataAnalysis.LinearModel).
    /// Linearly dependent columns of the design matrix are dropped.
    /// </summary>
    public class LinearModel
    {
        public const double DEFAULT_TOLERANCE = 1E-7;

        private readonly Matrix<double> _designMatrix;
        private readonly Matrix<double> _contrastValues;
        private readonly QrFactorization _qrFactorization;
        private readonly Matrix<double> _matrixCrossproductInverse;

        /// <param name="designMatrix">One row per observation, one column per coefficient.</param>
        /// <param name="contrastValues">One row per contrast, with as many columns as
        /// <paramref name="designMatrix"/>.</param>
        /// <param name="tolerance">Below this fraction of its original norm, a column is linearly
        /// dependent on the ones before it.</param>
        public LinearModel(Matrix<double> designMatrix, Matrix<double> contrastValues, double tolerance = DEFAULT_TOLERANCE)
        {
            if (contrastValues.ColumnCount != designMatrix.ColumnCount)
            {
                throw new ArgumentException(@"Wrong number of columns");
            }
            _designMatrix = designMatrix;
            _contrastValues = contrastValues;
            _qrFactorization = QrFactorization.GetQrFactorization(designMatrix, tolerance);
            _matrixCrossproductInverse = ComputeMatrixCrossproduct(designMatrix, _qrFactorization.IndependentColumnIndexes).Inverse();
        }

        public IList<LinearFitResult> Fit(double[] observations)
        {
            if (observations.Length != _designMatrix.RowCount)
            {
                throw new ArgumentException(@"Wrong number of rows");
            }
            var coefficients = _qrFactorization.Solve(observations);
            var residuals = new double[observations.Length];
            for (int iRow = 0; iRow < observations.Length; iRow++)
            {
                var designRow = Enumerable.Range(0, _designMatrix.ColumnCount).Select(index => _designMatrix[iRow, index]).ToArray();
                residuals[iRow] = observations[iRow] - DotProduct(designRow, coefficients);
            }
            double rss = DotProduct(residuals, residuals);

            int degreesOfFreedom = observations.Length - _qrFactorization.NumberIndependentColumns;
            double resVar = rss / degreesOfFreedom;
            double sigma = Math.Sqrt(resVar);
            var scaledCovariance = _matrixCrossproductInverse.Multiply(sigma * sigma);
            var indepColIndexes = _qrFactorization.IndependentColumnIndexes.ToArray();
            var result = new List<LinearFitResult>();
            foreach (var contrastRow in _contrastValues.EnumerateRows())
            {
                double standardError = 0;
                for (int iRow = 0; iRow < indepColIndexes.Length; iRow++)
                {
                    for (int iCol = 0; iCol < indepColIndexes.Length; iCol++)
                    {
                        standardError += contrastRow[indepColIndexes[iRow]] * scaledCovariance[iRow, iCol] * contrastRow[indepColIndexes[iCol]];
                    }
                }
                standardError = Math.Sqrt(standardError);
                double foldChange = DotProduct(coefficients, contrastRow);
                double tValue = foldChange / standardError;
                double pValue;
                if (0 != degreesOfFreedom)
                {
                    var studentT = new StudentT(0, 1.0, degreesOfFreedom);
                    pValue = (1 - studentT.CumulativeDistribution(Math.Abs(tValue))) * 2;
                }
                else
                {
                    pValue = 1;
                }
                result.Add(new LinearFitResult(foldChange, standardError, tValue, degreesOfFreedom, pValue));
            }
            return result;
        }

        private static Matrix<double> ComputeMatrixCrossproduct(Matrix<double> matrix, IList<int> columnIndexes)
        {
            var result = new DenseMatrix(columnIndexes.Count, columnIndexes.Count);
            for (int iRow = 0; iRow < columnIndexes.Count; iRow++)
            {
                for (int iCol = 0; iCol < columnIndexes.Count; iCol++)
                {
                    result[iRow, iCol] = matrix.Column(columnIndexes[iRow]).DotProduct(matrix.Column(columnIndexes[iCol]));
                }
            }
            return result;
        }

        private static double DotProduct(IEnumerable<double> vector1, IEnumerable<double> vector2)
        {
            double total = 0;
            using var en1 = vector1.GetEnumerator();
            using var en2 = vector2.GetEnumerator();
            while (en1.MoveNext())
            {
                en2.MoveNext();
                total += en1.Current * en2.Current;
            }
            return total;
        }
    }
}
