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
using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// Checks the SQL of one of Skyline's SQLite file formats against databases of that format.
    /// A format's schema object, read from a file, lists every statement its code would issue
    /// against that file; SQLite resolves every table and column a statement names when it
    /// prepares it, so preparing each statement, without running it, against files of every
    /// format Skyline reads fails on a column the table does not have.
    /// </summary>
    public static class SqliteSchemaTester
    {
        /// <summary>
        /// Prepares each of <paramref name="statements"/> against <paramref name="connection"/>
        /// and fails with every statement SQLite rejects, and why. CREATE statements are skipped:
        /// they made the database, or one like it.
        /// </summary>
        public static void AssertPrepare(SqliteConnection connection, IEnumerable<string> statements)
        {
            var failures = new List<string>();
            foreach (var sql in statements)
            {
                if (sql.StartsWith(@"CREATE ", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                try
                {
                    command.Prepare();
                }
                catch (SqliteException e)
                {
                    failures.Add(CommonTextUtil.LineSeparate(sql, e.Message));
                }
            }
            if (failures.Count > 0)
                Assert.Fail(CommonTextUtil.LineSeparate(failures.Prepend(connection.DataSource)));
        }

        /// <summary>
        /// The tables of the database, each column with its declared type, NOT NULL and primary
        /// key position, its indexes with their columns, and its foreign keys, one per line, to compare the schema
        /// a format's code creates with the schema of a file an earlier version wrote. The tables
        /// ANALYZE writes its statistics to are left out: whether a file has them depends on
        /// whether it was analyzed, and by which SQLite.
        /// </summary>
        public static string DescribeSchema(SqliteConnection connection)
        {
            var lines = new List<string>();
            foreach (var table in ReadColumn(connection, @"SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\_stat%' ESCAPE '\' ORDER BY name"))
            {
                lines.Add(@"TABLE " + table);
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"PRAGMA table_info(" + table + @")";
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        lines.Add(string.Format(@"  {0} {1}{2}{3}", reader.GetString(1), reader.GetString(2),
                            reader.GetInt32(3) != 0 ? @" NOT NULL" : string.Empty,
                            reader.GetInt32(5) != 0 ? @" PK" + reader.GetInt32(5) : string.Empty));
                    }
                }
                foreach (var index in ReadColumn(connection, @"SELECT name FROM pragma_index_list('" + table + @"') ORDER BY name"))
                {
                    var columns = ReadColumn(connection, @"SELECT name FROM pragma_index_info('" + index + @"') ORDER BY seqno");
                    lines.Add(string.Format(@"  INDEX {0} ({1})", index, string.Join(@", ", columns)));
                }
                lines.AddRange(ReadColumn(connection,
                    @"SELECT '  FOREIGN KEY (' || ""from"" || ') REFERENCES ' || ""table"" FROM pragma_foreign_key_list('" + table + @"') ORDER BY ""from"""));
            }
            return CommonTextUtil.LineSeparate(lines);
        }

        private static List<string> ReadColumn(SqliteConnection connection, string sql)
        {
            var values = new List<string>();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            while (reader.Read())
                values.Add(reader.IsDBNull(0) ? null : reader.GetString(0));
            return values;
        }
    }
}
