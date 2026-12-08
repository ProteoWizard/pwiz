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

namespace pwiz.Common.Database
{
    /// <summary>
    /// A row that an UPDATE or DELETE names by its id is not in the database: the caller's copy
    /// of the rows is out of date. NHibernate threw its StaleStateException for the same case.
    /// </summary>
    public class StaleRowException : Exception
    {
        /// <summary>
        /// Executes <paramref name="command"/>, an UPDATE or DELETE of one row by its id, and
        /// throws when no row had that id.
        /// </summary>
        public static void ExecuteOnOneRow(SqliteCommand command)
        {
            if (command.ExecuteNonQuery() == 0)
                throw new StaleRowException(command.CommandText);
        }

        public StaleRowException(string sql)
            : base(string.Format(@"No row matched: {0}", sql))
        {
        }
    }
}
