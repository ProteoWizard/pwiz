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
using MathNet.Numerics;
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.LinearAlgebra.Double;

namespace pwiz.SkylineAlgorithms.GroupComparison
{
    /// <summary>
    /// QR factorization of a matrix with a tolerance for detecting linearly dependent columns,
    /// the same arithmetic as pwiz.Common.DataAnalysis.Matrices.QrFactorization, which Skyline's
    /// group comparisons use. The factorization was taken from MathNet's managed linear algebra
    /// provider; the test for linear dependence follows R's "dqrdc2.f".
    /// </summary>
    internal class QrFactorization
    {
        public static QrFactorization GetQrFactorization(Matrix<double> matrix, double tolerance)
        {
            double[] tau = new double[Math.Min(matrix.RowCount, matrix.ColumnCount)];
            double[,] rFull = matrix.ToArray();
            double[,] q = new DenseMatrix(matrix.RowCount).ToArray();
            var solver = new QrSolver { Tolerance = tolerance };
            int[] indepColumnIndexes = solver.QRFactor(rFull, q, tau);
            return new QrFactorization(q, rFull, tau, indepColumnIndexes);
        }

        private readonly double[,] _q;
        private readonly double[] _qFlat;
        private readonly double[,] _rFull;
        private readonly double[] _independentRFlat;
        private readonly double[] _tau;
        private readonly int[] _independentColumnIndexes;

        private QrFactorization(double[,] q, double[,] rFull, double[] tau, int[] independentColumnIndexes)
        {
            _q = q;
            _qFlat = ToFlatArray(_q);
            _rFull = rFull;
            _tau = tau;
            _independentColumnIndexes = independentColumnIndexes;
            double[,] independentR;
            if (_independentColumnIndexes.SequenceEqual(Enumerable.Range(0, _rFull.GetLength(0))))
            {
                independentR = _rFull;
            }
            else
            {
                independentR = new double[_rFull.GetLength(0), _independentColumnIndexes.Length];
                for (int iRow = 0; iRow < independentR.GetLength(0); iRow++)
                {
                    for (int iCol = 0; iCol < _independentColumnIndexes.Length; iCol++)
                    {
                        independentR[iRow, iCol] = _rFull[iRow, iCol];
                    }
                }
            }
            _independentRFlat = ToFlatArray(independentR);
        }

        public int NumberIndependentColumns
        {
            get { return _independentColumnIndexes.Length; }
        }

        public IList<int> IndependentColumnIndexes
        {
            get { return Array.AsReadOnly(_independentColumnIndexes); }
        }

        public double[] Solve(double[] values)
        {
            double[] finalResult = new double[_rFull.GetLength(1)];
            var originalResult = new double[NumberIndependentColumns];
            MathNet.Numerics.Providers.LinearAlgebra.LinearAlgebraControl.Provider.QRSolveFactored(_qFlat,
                _independentRFlat, _q.GetLength(0), NumberIndependentColumns,
                _tau.Take(NumberIndependentColumns).ToArray(),
                values, 1, originalResult);
            for (int i = 0; i < NumberIndependentColumns; i++)
            {
                finalResult[_independentColumnIndexes[i]] = originalResult[i];
            }
            return finalResult;
        }

        private static T[] ToFlatArray<T>(T[,] array)
        {
            int rowCount = array.GetLength(0);
            int colCount = array.GetLength(1);
            var result = new T[rowCount * colCount];
            for (int iRow = 0; iRow < rowCount; iRow++)
            {
                for (int iCol = 0; iCol < colCount; iCol++)
                {
                    result[iRow + iCol * rowCount] = array[iRow, iCol];
                }
            }
            return result;
        }

        private class QrSolver
        {
            public double Tolerance { get; set; }

            /// <summary>
            /// Computes the QR factorization of A.
            /// </summary>
            /// <param name="r">On entry, the M by N matrix A to factor. On exit, the R matrix
            /// of the QR factorization.</param>
            /// <param name="q">On exit, the M by M Q matrix of the QR factorization.</param>
            /// <param name="tau">A min(m,n) vector. On exit, additional information for the QR
            /// solve routine.</param>
            /// <returns>The indexes of the columns that are linearly independent.</returns>
            public int[] QRFactor(double[,] r, double[,] q, double[] tau)
            {
                int rowsR = r.GetLength(0);
                int columnsR = r.GetLength(1);
                var minmn = Math.Min(rowsR, columnsR);
                for (int i = 0; i < r.GetLength(0); i++)
                {
                    q[i, i] = 1.0;
                }

                var originalNorms = Enumerable.Range(0, columnsR).Select(iCol => GetColumnNorm2(r, iCol)).ToArray();
                int[] originalColumnIndexes = Enumerable.Range(0, columnsR).ToArray();
                int indepColCount = columnsR;

                var newColumns = new List<double[]>();
                for (var i = 0; i < minmn; i++)
                {
                    // Move a column with a negligible norm to the end
                    while (i < indepColCount && GetLowerColumnNorm2(r, i) < originalNorms[i] * Tolerance)
                    {
                        MoveColumnToEnd(r, i);
                        MoveToEnd(originalNorms, i);
                        MoveToEnd(originalColumnIndexes, i);
                        indepColCount--;
                    }
                    var newColumn = GenerateColumn(r, i, i);
                    newColumns.Add(newColumn);
                    ComputeQR(newColumn, r, i, i + 1);
                }

                for (var i = minmn - 1; i >= 0; i--)
                {
                    ComputeQR(newColumns[i], q, i, i);
                }
                return originalColumnIndexes.Take(indepColCount).ToArray();
            }

            private static void ComputeQR(double[] newColumn, double[,] a, int rowStart, int columnStart)
            {
                int rowCount = a.GetLength(0);
                int columnCount = a.GetLength(1);
                if (rowStart > rowCount || columnStart > columnCount)
                {
                    return;
                }

                for (var j = columnStart; j < columnCount; j++)
                {
                    var scale = 0.0;
                    for (var i = rowStart; i < rowCount; i++)
                    {
                        scale += newColumn[i - rowStart] * a[i, j];
                    }

                    for (var i = rowStart; i < rowCount; i++)
                    {
                        a[i, j] -= newColumn[i - rowStart] * scale;
                    }
                }
            }

            private static double[] GenerateColumn(double[,] a, int row, int column)
            {
                int rowCount = a.GetLength(0);
                var resultColumn = new double[rowCount - row];

                for (int i = row; i < rowCount; i++)
                {
                    resultColumn[i - row] = a[i, column];
                    a[i, column] = 0.0;
                }

                var norm = 0.0;
                for (var i = 0; i < rowCount - row; ++i)
                {
                    norm += resultColumn[i] * resultColumn[i];
                }

                norm = Math.Sqrt(norm);
                if (row == rowCount - 1 || norm == 0)
                {
                    a[row, column] = -resultColumn[0];
                    resultColumn[0] = Constants.Sqrt2;
                    return resultColumn;
                }

                var scale = 1.0 / norm;
                if (resultColumn[0] < 0.0)
                {
                    scale *= -1.0;
                }

                a[row, column] = -1.0 / scale;
                for (int i = 0; i < rowCount - row; i++)
                {
                    resultColumn[i] *= scale;
                }
                resultColumn[0] += 1.0;

                var s = Math.Sqrt(1.0 / resultColumn[0]);
                for (int i = 0; i < rowCount - row; i++)
                {
                    resultColumn[i] *= s;
                }
                return resultColumn;
            }

            private static double GetColumnNorm2(double[,] matrix, int columnIndex)
            {
                double total = 0;
                for (int iRow = 0; iRow < matrix.GetLength(0); iRow++)
                {
                    var value = matrix[iRow, columnIndex];
                    total += value * value;
                }
                return Math.Sqrt(total);
            }

            private static double GetLowerColumnNorm2(double[,] matrix, int columnRowIndex)
            {
                double total = 0;
                for (int iRow = columnRowIndex; iRow < matrix.GetLength(0); iRow++)
                {
                    var value = matrix[iRow, columnRowIndex];
                    total += value * value;
                }
                return Math.Sqrt(total);
            }

            private static void MoveColumnToEnd(double[,] matrix, int columnIndex)
            {
                for (int iRow = 0; iRow < matrix.GetLength(0); iRow++)
                {
                    double tmp = matrix[iRow, columnIndex];
                    for (int iCol = columnIndex + 1; iCol < matrix.GetLength(1); iCol++)
                    {
                        matrix[iRow, iCol - 1] = matrix[iRow, iCol];
                    }
                    matrix[iRow, matrix.GetLength(1) - 1] = tmp;
                }
            }

            private static void MoveToEnd<T>(T[] values, int index)
            {
                T tmp = values[index];
                for (int i = index + 1; i < values.Length; i++)
                {
                    values[i - 1] = values[i];
                }
                values[values.Length - 1] = tmp;
            }
        }
    }
}
