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

namespace pwiz.Skyline.Model.Irt
{
    /// <summary>
    /// The tables of an iRT database (.irtdb), and every SQL statement the .irtdb code issues
    /// against them. A schema made with no arguments is the current format; a schema read from a
    /// file is what that file has, decided by its tables and columns and never by its VersionInfo
    /// row. Two tables are optional: <see cref="IrtHistory"/>, which only a redundant database
    /// has, and <see cref="DocumentXml"/>, which a database gets when its standard's document is
    /// first stored. The statements name only tables and columns the schema has, and a test
    /// prepares all of them against files of every format Skyline has read.
    /// </summary>
    public class IrtDbSchema
    {
        public const string TABLE_DOCUMENT_XML = @"DocumentXml";
        public const string COLUMN_XML = @"Xml";
        public const string COLUMN_REGRESSION_TYPE = @"RegressionType";
        private const string INDEX_PEPTIDE = @"idxIrtPeptide";
        private const string INDEX_PEPTIDE_ID = @"idxPeptideId";

        /// <summary>The columns of a peptide the code reads and writes, besides its id.</summary>
        private static readonly string[] PEPTIDE_COLUMNS =
        {
            nameof(DbIrtPeptide.PeptideModSeq), nameof(DbIrtPeptide.Irt), nameof(DbIrtPeptide.Standard),
            nameof(DbIrtPeptide.TimeSource),
        };

        /// <summary>The columns of a history the code reads and writes, besides its id.</summary>
        private static readonly string[] HISTORY_COLUMNS =
        {
            nameof(DbIrtHistory.PeptideId), nameof(DbIrtHistory.Irt), nameof(DbIrtHistory.SaveTime),
        };

        /// <summary>
        /// The current format, as NHibernate created it from the mapping every released Skyline
        /// used, with the <see cref="DocumentXml"/> table Skyline has added itself.
        /// </summary>
        public IrtDbSchema()
        {
            VersionInfo = new SqliteTableSchema(DbVersionInfo.TABLE, new[]
            {
                new SqliteColumnSchema(nameof(DbVersionInfo.SchemaVersion), @"INT") { NotNull = true, PrimaryKey = true },
            });
            IrtLibrary = new SqliteTableSchema(DbIrtPeptide.TABLE, new[]
            {
                new SqliteColumnSchema(nameof(DbIrtPeptide.Id), @"INTEGER") { PrimaryKey = true, AutoIncrement = true },
                new SqliteColumnSchema(nameof(DbIrtPeptide.PeptideModSeq), @"TEXT") { NotNull = true },
                new SqliteColumnSchema(nameof(DbIrtPeptide.Irt), @"DOUBLE"),
                new SqliteColumnSchema(nameof(DbIrtPeptide.Standard), @"BOOL"),
                new SqliteColumnSchema(nameof(DbIrtPeptide.TimeSource), @"INT"),
            });
            IrtHistory = new SqliteTableSchema(DbIrtHistory.TABLE, new[]
            {
                new SqliteColumnSchema(nameof(DbIrtHistory.Id), @"INTEGER") { PrimaryKey = true, AutoIncrement = true },
                new SqliteColumnSchema(nameof(DbIrtHistory.PeptideId), @"BIGINT") { NotNull = true },
                new SqliteColumnSchema(nameof(DbIrtHistory.Irt), @"DOUBLE") { NotNull = true },
                new SqliteColumnSchema(nameof(DbIrtHistory.SaveTime), @"TEXT") { NotNull = true },
            });
            DocumentXml = new SqliteTableSchema(TABLE_DOCUMENT_XML, new[]
            {
                new SqliteColumnSchema(COLUMN_XML, @"TEXT"),
                new SqliteColumnSchema(COLUMN_REGRESSION_TYPE, @"TEXT"),
            });
        }

        /// <summary>The tables of the database open on <paramref name="connection"/>, as it has them.</summary>
        public IrtDbSchema(SqliteConnection connection)
        {
            VersionInfo = new SqliteTableSchema(connection, DbVersionInfo.TABLE);
            IrtLibrary = new SqliteTableSchema(connection, DbIrtPeptide.TABLE);
            IrtHistory = new SqliteTableSchema(connection, DbIrtHistory.TABLE);
            DocumentXml = new SqliteTableSchema(connection, TABLE_DOCUMENT_XML);
        }

        public SqliteTableSchema VersionInfo { get; }
        public SqliteTableSchema IrtLibrary { get; }
        public SqliteTableSchema IrtHistory { get; }
        public SqliteTableSchema DocumentXml { get; }

        /// <summary>Whether the database keeps the earlier iRTs of its library peptides.</summary>
        public bool IsRedundant
        {
            get { return IrtHistory.Exists; }
        }

        /// <summary>
        /// The statements that create an empty database: one that is not redundant and has no
        /// document. The tables often go into a spectral library that already exists, so any
        /// iRT tables it has are dropped first, except <see cref="DocumentXml"/>, which
        /// NHibernate, not having it in its mapping, never dropped.
        /// </summary>
        public IEnumerable<string> CreateStatements
        {
            get
            {
                yield return $@"DROP TABLE IF EXISTS {DbIrtHistory.TABLE}";
                yield return $@"DROP TABLE IF EXISTS {DbIrtPeptide.TABLE}";
                yield return $@"DROP TABLE IF EXISTS {DbVersionInfo.TABLE}";
                yield return VersionInfo.CreateStatement();
                yield return IrtLibrary.CreateStatement();
                yield return $@"CREATE INDEX {INDEX_PEPTIDE} ON {DbIrtPeptide.TABLE} ({nameof(DbIrtPeptide.PeptideModSeq)})";
            }
        }

        /// <summary>The statements that make a database redundant.</summary>
        public IEnumerable<string> CreateHistoryStatements
        {
            get
            {
                yield return IrtHistory.CreateStatement();
                yield return $@"CREATE INDEX {INDEX_PEPTIDE_ID} ON {DbIrtHistory.TABLE} ({nameof(DbIrtHistory.PeptideId)})";
            }
        }

        public string DropHistory
        {
            get { return $@"DROP TABLE {DbIrtHistory.TABLE}"; }
        }

        /// <summary>
        /// The statements that give this database the <see cref="DocumentXml"/> table of
        /// <paramref name="current"/>, which Skyline has had in two forms: before the regression
        /// type, the table had only the document.
        /// </summary>
        public IEnumerable<string> UpgradeDocumentXmlStatements(IrtDbSchema current)
        {
            return DocumentXml.UpgradeStatements(current.DocumentXml);
        }

        /// <summary>
        /// Every statement other than the CREATE and upgrade statements the code issues against a
        /// database of this schema, for a test to prepare.
        /// </summary>
        public IEnumerable<string> Statements
        {
            get
            {
                yield return InsertVersionInfo;
                yield return SelectPeptides;
                yield return InsertPeptide;
                yield return UpdatePeptide;
                yield return DeletePeptide;
                yield return DeleteLibraryPeptidesThatAreStandards;
                if (IrtHistory.Exists)
                {
                    yield return DropHistory;
                    yield return SelectHistories;
                    yield return InsertHistory;
                    yield return DeleteUnusedHistories;
                }
                if (DocumentXml.Exists)
                {
                    yield return CountDocumentXmlRows;
                    yield return InsertDocumentXmlRow;
                }
                if (DocumentXml.HasColumn(COLUMN_XML))
                {
                    yield return SelectXml;
                    yield return UpdateXml;
                }
                if (DocumentXml.HasColumn(COLUMN_REGRESSION_TYPE))
                {
                    yield return SelectRegressionType;
                    yield return UpdateRegressionType;
                }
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
        /// The id and every column of <see cref="PEPTIDE_COLUMNS"/> the database has; one it lacks
        /// reads as NULL.
        /// </summary>
        public string SelectPeptides
        {
            get
            {
                var columns = IrtLibrary.ColumnsPresent(PEPTIDE_COLUMNS).Prepend(nameof(DbIrtPeptide.Id));
                return $@"SELECT {string.Join(@", ", columns)} FROM {DbIrtPeptide.TABLE}";
            }
        }

        /// <summary>Inserts the columns of <see cref="PEPTIDE_COLUMNS"/> the database has, returning the new id.</summary>
        public string InsertPeptide
        {
            get { return InsertReturningId(IrtLibrary, PEPTIDE_COLUMNS, nameof(DbIrtPeptide.Id)); }
        }

        /// <summary>Updates the columns of <see cref="PEPTIDE_COLUMNS"/> the database has, of the row with the id.</summary>
        public string UpdatePeptide
        {
            get
            {
                var assignments = IrtLibrary.ColumnsPresent(PEPTIDE_COLUMNS).Select(column => column + @" = @" + column);
                return $@"UPDATE {DbIrtPeptide.TABLE} SET {string.Join(@", ", assignments)} " +
                       $@"WHERE {nameof(DbIrtPeptide.Id)} = @{nameof(DbIrtPeptide.Id)}";
            }
        }

        public string DeletePeptide
        {
            get { return $@"DELETE FROM {DbIrtPeptide.TABLE} WHERE {nameof(DbIrtPeptide.Id)} = @{nameof(DbIrtPeptide.Id)}"; }
        }

        /// <summary>Deletes each library peptide whose sequence is also a standard's.</summary>
        public string DeleteLibraryPeptidesThatAreStandards
        {
            get
            {
                const string seq = nameof(DbIrtPeptide.PeptideModSeq);
                const string standard = nameof(DbIrtPeptide.Standard);
                return $@"DELETE FROM {DbIrtPeptide.TABLE} WHERE {standard} = 0 AND {seq} IN " +
                       $@"(SELECT {seq} FROM {DbIrtPeptide.TABLE} WHERE {standard} = 1)";
            }
        }

        public string SelectHistories
        {
            get
            {
                var columns = HISTORY_COLUMNS.Prepend(nameof(DbIrtHistory.Id));
                return $@"SELECT {string.Join(@", ", columns)} FROM {DbIrtHistory.TABLE}";
            }
        }

        public string InsertHistory
        {
            get
            {
                return $@"INSERT INTO {DbIrtHistory.TABLE} ({string.Join(@", ", HISTORY_COLUMNS)}) " +
                       $@"VALUES ({string.Join(@", ", HISTORY_COLUMNS.Select(column => @"@" + column))})";
            }
        }

        /// <summary>Deletes the histories of peptides that are no longer library peptides.</summary>
        public string DeleteUnusedHistories
        {
            get
            {
                return $@"DELETE FROM {DbIrtHistory.TABLE} WHERE {nameof(DbIrtHistory.PeptideId)} NOT IN " +
                       $@"(SELECT {nameof(DbIrtPeptide.Id)} FROM {DbIrtPeptide.TABLE} WHERE {nameof(DbIrtPeptide.Standard)} = 0)";
            }
        }

        public string SelectXml
        {
            get { return $@"SELECT {COLUMN_XML} FROM {TABLE_DOCUMENT_XML}"; }
        }

        public string UpdateXml
        {
            get { return $@"UPDATE {TABLE_DOCUMENT_XML} SET {COLUMN_XML} = @{COLUMN_XML}"; }
        }

        public string SelectRegressionType
        {
            get { return $@"SELECT {COLUMN_REGRESSION_TYPE} FROM {TABLE_DOCUMENT_XML}"; }
        }

        public string UpdateRegressionType
        {
            get { return $@"UPDATE {TABLE_DOCUMENT_XML} SET {COLUMN_REGRESSION_TYPE} = @{COLUMN_REGRESSION_TYPE}"; }
        }

        public string CountDocumentXmlRows
        {
            get { return $@"SELECT COUNT(*) FROM {TABLE_DOCUMENT_XML}"; }
        }

        /// <summary>The single row the document and regression type are stored in, empty.</summary>
        public string InsertDocumentXmlRow
        {
            get { return $@"INSERT INTO {TABLE_DOCUMENT_XML} DEFAULT VALUES"; }
        }

        private static string InsertReturningId(SqliteTableSchema table, IEnumerable<string> columns, string idColumn)
        {
            var present = table.ColumnsPresent(columns);
            return $@"INSERT INTO {table.Name} ({string.Join(@", ", present)}) " +
                   $@"VALUES ({string.Join(@", ", present.Select(column => @"@" + column))}) RETURNING {idColumn}";
        }
    }
}
