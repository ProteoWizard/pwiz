/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// One scored row's feature vector: a run of values within an array that may hold many
    /// rows (<see cref="FeatureRowStore"/>) or only this one. It reads as the array it
    /// replaces - a length, an indexer, null when the row has no features - so that a row
    /// is not an object of its own.
    /// </summary>
    public readonly struct FeatureRow : IEquatable<FeatureRow>
    {
        private readonly double[] _values;
        private readonly int _offset;
        private readonly int _length;

        public FeatureRow(double[] values, int offset, int length)
        {
            _values = values;
            _offset = offset;
            _length = length;
        }

        /// <summary>The number of values, 0 for a row with no features.</summary>
        public int Length => _length;

        /// <summary>Whether this is the row with no features, as a null array was.</summary>
        public bool IsNull => _values == null;

        public double this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_length)
                    throw new IndexOutOfRangeException();
                return _values[_offset + index];
            }
            set
            {
                if ((uint)index >= (uint)_length)
                    throw new IndexOutOfRangeException();
                _values[_offset + index] = value;
            }
        }

        public Span<double> AsSpan()
        {
            return new Span<double>(_values, _offset, _length);
        }

        /// <summary>The values as an array of their own.</summary>
        public double[] ToArray()
        {
            if (_values == null)
                return null;
            var copy = new double[_length];
            Array.Copy(_values, _offset, copy, 0, _length);
            return copy;
        }

        /// <summary>
        /// The values as an array: the row's own when it is the whole of one, otherwise a copy.
        /// For a caller that needs an array and does not write to it.
        /// </summary>
        public double[] AsArray()
        {
            return _values != null && _offset == 0 && _length == _values.Length ? _values : ToArray();
        }

        public void CopyTo(double[] destination, int destinationIndex, int count)
        {
            Array.Copy(_values, _offset, destination, destinationIndex, count);
        }

        /// <summary>Arrays as rows, each the whole of its array.</summary>
        public static FeatureRow[] RowsOf(IReadOnlyList<double[]> arrays)
        {
            if (arrays == null)
                return null;
            var rows = new FeatureRow[arrays.Count];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = arrays[i];
            return rows;
        }

        /// <summary>An array as a row: the whole of it, or the row with no features for null.</summary>
        public static implicit operator FeatureRow(double[] values)
        {
            return values == null ? default(FeatureRow) : new FeatureRow(values, 0, values.Length);
        }

        /// <summary>For the null test an array had: <c>row == null</c>.</summary>
        public static bool operator ==(FeatureRow row, double[] values)
        {
            return row._values == values && (values == null || (row._offset == 0 && row._length == values.Length));
        }

        public static bool operator !=(FeatureRow row, double[] values)
        {
            return !(row == values);
        }

        public bool Equals(FeatureRow other)
        {
            return _values == other._values && _offset == other._offset && _length == other._length;
        }

        public override bool Equals(object obj)
        {
            return obj is FeatureRow other && Equals(other);
        }

        public override int GetHashCode()
        {
            return _values == null ? 0 : _values.GetHashCode() ^ _offset;
        }
    }
}
