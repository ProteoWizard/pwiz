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

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// The feature vectors of one run's scored rows, held in blocks of whole rows rather than
    /// as an array per row. A run scores millions of rows of some seventy to a hundred
    /// values: as an array each that is millions of objects for the collector to trace, and
    /// as one array it is a count of values within two doublings of the most an array holds.
    /// A row is a run of its block, so it never straddles two, and a block is released
    /// when the last row in it is.
    /// </summary>
    public sealed class FeatureRowStore
    {
        /// <summary>Rows in a block. At 70 values a block is 2.3 MB.</summary>
        public const int DEFAULT_ROWS_PER_BLOCK = 4096;

        private readonly object _lock = new object();
        private readonly int _rowLength;
        private readonly int _rowsPerBlock;
        private double[] _block;
        private int _rowsInBlock;

        public FeatureRowStore(int rowLength, int rowsPerBlock = DEFAULT_ROWS_PER_BLOCK)
        {
            _rowLength = rowLength;
            _rowsPerBlock = rowsPerBlock;
        }

        /// <summary>The number of rows handed out.</summary>
        public long RowCount { get; private set; }

        /// <summary>A new row of zeros. Safe to call from several threads at once.</summary>
        public FeatureRow NewRow()
        {
            if (_rowLength == 0)
                return new FeatureRow(Array.Empty<double>(), 0, 0);
            lock (_lock)
            {
                if (_block == null || _rowsInBlock == _rowsPerBlock)
                {
                    _block = new double[_rowLength * _rowsPerBlock];
                    _rowsInBlock = 0;
                }
                RowCount++;
                return new FeatureRow(_block, _rowLength * _rowsInBlock++, _rowLength);
            }
        }
    }
}
