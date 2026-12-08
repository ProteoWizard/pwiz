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

using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using pwiz.Common.Database;

namespace pwiz.Skyline.Model.Optimization
{
    /// <summary>
    /// The tables of an optimization library (.optdb), and every SQL statement the .optdb code
    /// issues against them. A schema made with no arguments is the current format, the one
    /// Skyline creates; a schema read from a file is what that file has, decided by its columns
    /// and never by its VersionInfo row. The statements name only columns the schema has, and a
    /// test prepares all of them against files of every format Skyline has read, so a statement
    /// naming a column its table lacks fails that test. Columns are named by the properties of
    /// the table's record type, which keeps a statement from naming a column of another table.
    /// </summary>
    public class OptimizationDbSchema
    {
        /// <summary>
        /// The product m/z of the old format, which had it where the current format has
        /// <see cref="DbOptimization.FragmentIon"/> and <see cref="DbOptimization.ProductCharge"/>.
        /// </summary>
        private const string COLUMN_MZ = @"Mz";
        private const string INDEX_PEPTIDE = @"idxPeptide";

        /// <summary>The columns of an optimization the code reads and writes, besides its id.</summary>
        private static readonly string[] OPTIMIZATION_COLUMNS =
        {
            nameof(DbOptimization.PeptideModSeq), nameof(DbOptimization.Charge), nameof(DbOptimization.FragmentIon),
            nameof(DbOptimization.ProductCharge), nameof(DbOptimization.Value), nameof(DbOptimization.Type),
        };

        /// <summary>
        /// The current format, as NHibernate created it from the mapping every released Skyline
        /// used.
        /// </summary>
        public OptimizationDbSchema()
        {
            VersionInfo = new SqliteTableSchema(DbVersionInfo.TABLE, new[]
            {
                new SqliteColumnSchema(nameof(DbVersionInfo.SchemaVersion), @"INT") { NotNull = true, PrimaryKey = true },
            });
            OptimizationLibrary = new SqliteTableSchema(DbOptimization.TABLE, new[]
            {
                new SqliteColumnSchema(nameof(DbOptimization.Id), @"INTEGER") { PrimaryKey = true, AutoIncrement = true },
                new SqliteColumnSchema(nameof(DbOptimization.PeptideModSeq), @"TEXT") { NotNull = true },
                new SqliteColumnSchema(nameof(DbOptimization.Charge), @"TEXT"),
                new SqliteColumnSchema(nameof(DbOptimization.FragmentIon), @"TEXT"),
                new SqliteColumnSchema(nameof(DbOptimization.ProductCharge), @"TEXT"),
                new SqliteColumnSchema(nameof(DbOptimization.Value), @"DOUBLE"),
                new SqliteColumnSchema(nameof(DbOptimization.Type), @"INT"),
            });
        }

        /// <summary>The tables of the library open on <paramref name="connection"/>, as it has them.</summary>
        public OptimizationDbSchema(SqliteConnection connection)
        {
            VersionInfo = new SqliteTableSchema(connection, DbVersionInfo.TABLE);
            OptimizationLibrary = new SqliteTableSchema(connection, DbOptimization.TABLE);
        }

        public SqliteTableSchema VersionInfo { get; }
        public SqliteTableSchema OptimizationLibrary { get; }

        /// <summary>
        /// Whether the library is of the old format, with a product m/z, which
        /// <see cref="OptimizationDb.ConvertFromOldFormat"/> reads with
        /// <see cref="SelectOptimizationsWithProductMz"/>.
        /// </summary>
        public bool HasProductMz
        {
            get { return OptimizationLibrary.HasColumn(COLUMN_MZ); }
        }

        /// <summary>The statements that create an empty library of this schema.</summary>
        public IEnumerable<string> CreateStatements
        {
            get
            {
                yield return VersionInfo.CreateStatement();
                yield return OptimizationLibrary.CreateStatement();
                yield return $@"CREATE INDEX {INDEX_PEPTIDE} ON {DbOptimization.TABLE} ({nameof(DbOptimization.PeptideModSeq)})";
            }
        }

        /// <summary>
        /// Every statement other than <see cref="CreateStatements"/> the code issues against a
        /// library of this schema, for a test to prepare.
        /// </summary>
        public IEnumerable<string> Statements
        {
            get
            {
                if (HasProductMz)
                {
                    yield return SelectOptimizationsWithProductMz;
                    yield break;
                }
                yield return InsertVersionInfo;
                yield return SelectOptimizations;
                yield return InsertOptimization;
                yield return UpdateOptimization;
                yield return DeleteOptimization;
            }
        }

        public void Create(SqliteConnection connection)
        {
            foreach (var sql in CreateStatements)
                SqliteOperations.ExecuteNonQuery(connection, sql);
        }

        public string InsertVersionInfo
        {
            get
            {
                return $@"INSERT INTO {DbVersionInfo.TABLE} ({nameof(DbVersionInfo.SchemaVersion)}) VALUES (@{nameof(DbVersionInfo.SchemaVersion)})";
            }
        }

        /// <summary>
        /// The id and every column of <see cref="OPTIMIZATION_COLUMNS"/> the library has; one it
        /// lacks reads as NULL.
        /// </summary>
        public string SelectOptimizations
        {
            get
            {
                var columns = OptimizationLibrary.ColumnsPresent(OPTIMIZATION_COLUMNS).Prepend(nameof(DbOptimization.Id));
                return $@"SELECT {string.Join(@", ", columns)} FROM {DbOptimization.TABLE}";
            }
        }

        /// <summary>The rows of an old-format library, its product m/z with them.</summary>
        public string SelectOptimizationsWithProductMz
        {
            get
            {
                return $@"SELECT {nameof(DbOptimization.PeptideModSeq)}, {nameof(DbOptimization.Charge)}, {COLUMN_MZ}, " +
                       $@"{nameof(DbOptimization.Value)}, {nameof(DbOptimization.Type)} FROM {DbOptimization.TABLE}";
            }
        }

        /// <summary>Inserts the columns of <see cref="OPTIMIZATION_COLUMNS"/> the library has.</summary>
        public string InsertOptimization
        {
            get
            {
                var columns = OptimizationLibrary.ColumnsPresent(OPTIMIZATION_COLUMNS);
                return $@"INSERT INTO {DbOptimization.TABLE} ({string.Join(@", ", columns)}) " +
                       $@"VALUES ({string.Join(@", ", columns.Select(column => @"@" + column))})";
            }
        }

        /// <summary>Updates the columns of <see cref="OPTIMIZATION_COLUMNS"/> the library has, of the row with the id.</summary>
        public string UpdateOptimization
        {
            get
            {
                var assignments = OptimizationLibrary.ColumnsPresent(OPTIMIZATION_COLUMNS).Select(column => column + @" = @" + column);
                return $@"UPDATE {DbOptimization.TABLE} SET {string.Join(@", ", assignments)} " +
                       $@"WHERE {nameof(DbOptimization.Id)} = @{nameof(DbOptimization.Id)}";
            }
        }

        public string DeleteOptimization
        {
            get
            {
                return $@"DELETE FROM {DbOptimization.TABLE} WHERE {nameof(DbOptimization.Id)} = @{nameof(DbOptimization.Id)}";
            }
        }
    }
}
