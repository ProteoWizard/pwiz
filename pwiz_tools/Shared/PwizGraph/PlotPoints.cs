/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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


namespace Pwiz.Graph;

/// <summary>A curve's points, sorted by X.</summary>
public sealed class PlotPoints
{
    /// <summary>Points already sorted by X.</summary>
    public PlotPoints(double[] x, double[] y)
    {
        if (x.Length != y.Length)
            throw new ArgumentException("X and Y arrays differ in length");
        X = x;
        Y = y;
    }

    /// <summary>No points.</summary>
    public static readonly PlotPoints Empty = new(Array.Empty<double>(), Array.Empty<double>());

    /// <summary>The X values, in ascending order.</summary>
    public double[] X { get; }
    /// <summary>The Y value of each point.</summary>
    public double[] Y { get; }
    /// <summary>The number of points.</summary>
    public int Count => X.Length;

    /// <summary>The index of the first point whose X is not less than <paramref name="x"/>.</summary>
    public int LowerBound(double x)
    {
        int index = Array.BinarySearch(X, x);
        if (index < 0)
            return ~index;
        while (index > 0 && X[index - 1] == x)
            --index;
        return index;
    }

    /// <summary>Sorts by X; equal X values are summed when <paramref name="sumDuplicates"/>.</summary>
    public static PlotPoints CreateSorted(double[] x, double[] y, bool sumDuplicates)
    {
        var xs = (double[])x.Clone();
        var ys = (double[])y.Clone();
        Array.Sort(xs, ys);
        if (!sumDuplicates || xs.Length < 2)
            return new PlotPoints(xs, ys);
        int count = 0;
        for (int i = 0; i < xs.Length; ++i)
        {
            if (count > 0 && xs[count - 1] == xs[i])
            {
                ys[count - 1] += ys[i];
                continue;
            }
            xs[count] = xs[i];
            ys[count] = ys[i];
            ++count;
        }
        return new PlotPoints(xs[..count], ys[..count]);
    }
}
