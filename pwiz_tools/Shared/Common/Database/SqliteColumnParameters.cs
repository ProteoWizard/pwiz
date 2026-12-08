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
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using pwiz.Common.SystemUtil;

namespace pwiz.Common.Database
{
    /// <summary>
    /// The parameters of a command run for many rows, one per column of a table, each named
    /// <c>@column</c>. A parameter is added the first time its column is set and kept, so later
    /// rows neither build its name nor look it up.
    /// </summary>
    public sealed class SqliteColumnParameters<TColumn> where TColumn : struct, Enum
    {
        private readonly SqliteCommand _command;
        private readonly Dictionary<TColumn, SqliteParameter> _parameters = new Dictionary<TColumn, SqliteParameter>();

        public SqliteColumnParameters(SqliteCommand command)
        {
            _command = command;
        }

        /// <summary>Sets the parameter of <paramref name="column"/>, storing null and NaN as NULL, as <see cref="SqliteValue"/> does.</summary>
        public void Set(TColumn column, object value)
        {
            if (_parameters.TryGetValue(column, out var parameter))
            {
                parameter.Value = SqliteValue.Of(value);
            }
            else
            {
                _parameters.Add(column, _command.Parameters.AddWithValue(@"@" + column, SqliteValue.Of(value)));
            }
        }
    }
}
