/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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

using pwiz.BiblioSpec.IO;

namespace Pwiz.Tools.BiblioSpec;

/// <summary>
/// The correction a search tool made to the m/z values of one source file, estimated from the errors
/// it reported for individual ions, for a tool that does not write the correction itself. It is a
/// quadratic in m/z, which is what DIA-NN uses.
/// </summary>
internal sealed class MzErrorCurve
{
    private const int MaxErrors = 10000; // Every other error is dropped when there are this many
    private const int MinErrorsForCurve = 50; // With fewer, the offset is the same at every m/z
    private const int PointCount = 8;
    private const int FitCount = 5;

    private readonly List<(double Mz, double Error)> _errors = new();
    private long _addedCount;
    private int _interval = 1;

    /// <param name="mz">The theoretical m/z.</param>
    /// <param name="error">Observed minus theoretical m/z.</param>
    public void Add(double mz, double error)
    {
        if (_addedCount++ % _interval != 0)
            return;
        _errors.Add((mz, error));
        if (_errors.Count < MaxErrors)
            return;
        for (int i = 0; i < _errors.Count / 2; i++)
            _errors[i] = _errors[i * 2];
        _errors.RemoveRange(_errors.Count / 2, _errors.Count - _errors.Count / 2);
        _interval *= 2;
    }

    /// <summary>
    /// Parameters whose windows follow the curve, or have no offset if there are no errors.
    /// </summary>
    public ExtractionParameters CreateParameters(double mzTolerancePpm)
    {
        if (_errors.Count == 0)
            return new ExtractionParameters { Windows = new[] { CreateWindow(null) } };

        var sortedMzs = _errors.Select(error => error.Mz).Order().ToArray();
        // The curve is not reliable at the ends, where there are few ions
        double minMz = sortedMzs[sortedMzs.Length / 100];
        double maxMz = sortedMzs[sortedMzs.Length - 1 - sortedMzs.Length / 100];
        double interval = (maxMz - minMz) / (PointCount - 1);
        if (_errors.Count < MinErrorsForCurve || interval < 2)
            return new ExtractionParameters { Windows = new[] { CreateWindow(Median(_errors.Select(error => error.Error / error.Mz * 1E6))) } };

        var curve = FitWithoutOutliers();
        var mzs = Enumerable.Range(0, PointCount).Select(i => Math.Round(minMz + i * interval)).ToArray();
        return new ExtractionParameters
        {
            Mzs = mzs,
            Windows = mzs.Select(mz => CreateWindow(curve(mz) / mz * 1E6)).ToArray()
        };

        ExtractionParameters.ExtractionWindow CreateWindow(double? offsetPpm)
        {
            return new ExtractionParameters.ExtractionWindow
            {
                MzOffsetPpm = offsetPpm.HasValue ? Math.Round(offsetPpm.Value, 3) : null,
                MzTolerancePpm = mzTolerancePpm
            };
        }
    }

    private Func<double, double> FitWithoutOutliers()
    {
        var curve = Fit(_errors);
        for (int i = 1; i < FitCount; i++)
        {
            var residuals = _errors.Select(error => Math.Abs((error.Error - curve(error.Mz)) / error.Mz)).ToArray();
            double maxResidual = 3 * 1.4826 * Median(residuals); // Three standard deviations
            curve = Fit(_errors.Where((_, index) => residuals[index] <= maxResidual));
        }
        return curve;
    }

    /// <summary>The least squares quadratic through the errors, by Gauss-Jordan elimination.</summary>
    private static Func<double, double> Fit(IEnumerable<(double Mz, double Error)> errors)
    {
        const int size = 3;
        const double scale = 1000; // To keep the powers of m/z near one
        var matrix = new double[size, size + 1];
        foreach (var (mz, error) in errors)
        {
            var powers = new[] { 1, mz / scale, mz / scale * (mz / scale) };
            for (int row = 0; row < size; row++)
            {
                for (int column = 0; column < size; column++)
                    matrix[row, column] += powers[row] * powers[column];
                matrix[row, size] += powers[row] * error;
            }
        }
        // The matrix is positive definite, so it needs no pivoting
        for (int pivot = 0; pivot < size; pivot++)
        {
            for (int row = 0; row < size; row++)
            {
                if (row == pivot)
                    continue;
                double factor = matrix[row, pivot] / matrix[pivot, pivot];
                for (int column = pivot; column <= size; column++)
                    matrix[row, column] -= factor * matrix[pivot, column];
            }
        }
        double constant = matrix[0, size] / matrix[0, 0];
        double linear = matrix[1, size] / matrix[1, 1];
        double quadratic = matrix[2, size] / matrix[2, 2];
        return mz => constant + (linear + quadratic * mz / scale) * mz / scale;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}
