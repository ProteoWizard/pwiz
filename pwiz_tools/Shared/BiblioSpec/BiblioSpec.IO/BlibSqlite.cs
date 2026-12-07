/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// The SQLite questions every reader and writer of a library asks: open it read-only, does
    /// it have a table, which columns does a table have. One place, so the connection string and
    /// the <c>sqlite_master</c> query are written once.
    /// </summary>
    internal static class BlibSqlite
    {
        /// <summary>Opens the library at <paramref name="path"/> read-only; the caller disposes it.</summary>
        public static SqliteConnection OpenReadOnly(string path)
        {
            var connection = new SqliteConnection(ConnectionString(path, true));
            try
            {
                connection.Open();
            }
            catch
            {
                connection.Dispose();
                throw;
            }
            return connection;
        }

        /// <summary>
        /// The connection string for the library at <paramref name="path"/>, kept as given (a long
        /// path's <c>\\?\</c> and a ';' are quoted by the builder, not escaped). Without pooling, so
        /// the file is closed when the connection is: a library is moved and deleted once written.
        /// Foreign keys are not enforced, as System.Data.SQLite did not enforce them: the SQLite library
        /// Microsoft.Data.Sqlite loads turns them on, and libraries were never written to satisfy them.
        /// </summary>
        public static string ConnectionString(string path, bool readOnly)
        {
            return new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                ForeignKeys = false,
            }.ToString();
        }

        /// <summary>
        /// A command of <paramref name="sql"/> on <paramref name="connection"/>, in the transaction
        /// open on it if there is one, which Microsoft.Data.Sqlite requires of every command run
        /// while a transaction is open: a reader made on a writer's connection mid-batch reads there.
        /// </summary>
        public static SqliteCommand Command(SqliteConnection connection, string sql)
        {
            var command = connection.CreateCommand();
            command.CommandText = sql;
            return command;
        }

        public static bool TableExists(SqliteConnection connection, string table)
        {
            using (var command = Command(connection, @"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name"))
            {
                command.Parameters.AddWithValue(@"@name", table);
                return Convert.ToInt64(command.ExecuteScalar()) > 0;
            }
        }

        /// <summary>The names of <paramref name="table"/>'s columns, compared without case as SQLite compares them; empty for a table the library lacks.</summary>
        public static HashSet<string> ColumnNames(SqliteConnection connection, string table)
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!TableExists(connection, table))
                return columns;
            using (var command = Command(connection, @"PRAGMA table_info(" + table + @")"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    columns.Add(reader.GetString(1));
            }
            return columns;
        }
    }
}
