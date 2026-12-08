/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using Microsoft.Data.Sqlite;
using pwiz.Common.SystemUtil;

namespace pwiz.Common.Database
{
    /// <summary>
    /// Reads the rows of a query the way Dapper does: the caller looks up each column's ordinal
    /// once, with <see cref="Ordinal"/> or <see cref="OptionalOrdinal"/>, before the first row, and reads every row with typed
    /// getters, so no row pays for a name lookup, boxing or a conversion. A NULL reads as
    /// <see cref="SqliteValue"/> writes it: null for a string, NaN for a double.
    /// </summary>
    public sealed class SqliteRowReader : IDisposable
    {
        private readonly SqliteDataReader _reader;

        public SqliteRowReader(SqliteCommand command)
        {
            _reader = command.ExecuteReader();
        }

        /// <summary>
        /// The ordinal of <paramref name="column"/> in the result. Throws when the query does not
        /// select it, so a column the code reads but forgot to select fails on the first query.
        /// </summary>
        public int Ordinal(string column)
        {
            return _reader.GetOrdinal(column);
        }

        /// <summary>
        /// The ordinal of <paramref name="column"/> in the result, or -1 when the query does not
        /// select it because the file lacks it; <see cref="GetString"/>, <see cref="GetDouble"/>
        /// and <see cref="GetNullableInt32"/> read -1 as NULL.
        /// </summary>
        public int OptionalOrdinal(string column)
        {
            for (int i = 0; i < _reader.FieldCount; i++)
            {
                if (string.Equals(_reader.GetName(i), column, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>The ordinal of a column of a table declared by a column enum; see <see cref="Ordinal(string)"/>.</summary>
        public int Ordinal<TColumn>(TColumn column) where TColumn : struct, Enum
        {
            return Ordinal(column.ToString());
        }

        /// <summary>The ordinal of a column of a table declared by a column enum; see <see cref="OptionalOrdinal(string)"/>.</summary>
        public int OptionalOrdinal<TColumn>(TColumn column) where TColumn : struct, Enum
        {
            return OptionalOrdinal(column.ToString());
        }

        public bool Read()
        {
            return _reader.Read();
        }

        public string GetString(int ordinal)
        {
            return IsNull(ordinal) ? null : _reader.GetString(ordinal);
        }

        public double GetDouble(int ordinal)
        {
            return IsNull(ordinal) ? double.NaN : _reader.GetDouble(ordinal);
        }

        /// <summary>The value of an INTEGER column; throws on NULL.</summary>
        public int GetInt32(int ordinal)
        {
            return _reader.GetInt32(ordinal);
        }

        /// <summary>The value of an INTEGER column; throws on NULL.</summary>
        public long GetInt64(int ordinal)
        {
            return _reader.GetInt64(ordinal);
        }

        /// <summary>The value of an INTEGER column, or null for NULL or a column the query lacks.</summary>
        public int? GetNullableInt32(int ordinal)
        {
            return IsNull(ordinal) ? (int?) null : _reader.GetInt32(ordinal);
        }

        /// <summary>The value of an INTEGER column, or null for NULL or a column the query lacks.</summary>
        public long? GetNullableInt64(int ordinal)
        {
            return IsNull(ordinal) ? (long?) null : _reader.GetInt64(ordinal);
        }

        /// <summary>The bytes of a BLOB column, or null for NULL or a column the query lacks.</summary>
        public byte[] GetBlob(int ordinal)
        {
            return IsNull(ordinal) ? null : _reader.GetFieldValue<byte[]>(ordinal);
        }

        /// <summary>Whether an INTEGER column is not 0; throws on NULL.</summary>
        public bool GetBoolean(int ordinal)
        {
            return _reader.GetInt64(ordinal) != 0;
        }

        public void Dispose()
        {
            _reader.Dispose();
        }

        private bool IsNull(int ordinal)
        {
            return ordinal < 0 || _reader.IsDBNull(ordinal);
        }
    }
}
