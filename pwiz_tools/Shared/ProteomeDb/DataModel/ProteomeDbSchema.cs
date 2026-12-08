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

namespace pwiz.ProteomeDatabase.DataModel
{
    /// <summary>
    /// The tables of a background proteome (.protdb), and every SQL statement the .protdb code
    /// issues against them. A schema made with no arguments is the current format; a schema read
    /// from a file is what that file has, decided by its tables and columns. The protein metadata
    /// columns of <see cref="ProteinName"/> and the <see cref="VersionInfo"/> table were added
    /// later, and <see cref="UpgradeStatements"/> adds them to a file that lacks them. The
    /// <see cref="Subsequence"/> table exists only in a file that has been digested. Files
    /// written before the subsequence table also have tables of an older digestion, which no
    /// code reads. A test prepares every statement against files of every format Skyline reads.
    /// </summary>
    public class ProteomeDbSchema
    {
        public const string TABLE_PROTEIN_ANNOTATION = @"ProteomeDbProteinAnnotation";
        private const string COLUMN_ANNOTATION_NAME = @"Name";
        private const string COLUMN_ANNOTATION_VALUE = @"Value";
        private const string INDEX_PROTEIN = @"Protein";
        private const string PREFIX_PARAMETER = @"Prefix";
        private const string MAX_RESULTS_PARAMETER = @"MaxResults";
        private const string ID_PARAMETER = @"Id";
        private const string PATTERN_PARAMETER = @"Pattern";
        private const string SEQUENCE_PARAMETER = @"Sequence";
        private const string PROTEIN_ID_ALIAS = @"ProteinId";
        private const string PROTEIN_VERSION_ALIAS = @"ProteinVersion";

        /// <summary>The columns of a protein name, besides its id and version, in the order the table has them.</summary>
        private static readonly string[] NAME_COLUMNS =
        {
            nameof(DbProteinName.Protein), nameof(DbProteinName.IsPrimary), nameof(DbProteinName.Name),
            nameof(DbProteinName.Description), nameof(DbProteinName.PreferredName), nameof(DbProteinName.Accession),
            nameof(DbProteinName.Gene), nameof(DbProteinName.Species), nameof(DbProteinName.WebSearchStatus),
        };

        /// <summary>
        /// The current format, as NHibernate created it from the mapping every released Skyline
        /// used.
        /// </summary>
        public ProteomeDbSchema()
        {
            VersionInfo = new SqliteTableSchema(DbVersionInfo.TABLE, new[]
            {
                IdColumn(),
                new SqliteColumnSchema(nameof(DbVersionInfo.SchemaVersionMajor), @"INT"),
                new SqliteColumnSchema(nameof(DbVersionInfo.SchemaVersionMinor), @"INT"),
            });
            Protein = new SqliteTableSchema(DbProtein.TABLE, new[]
            {
                IdColumn(),
                VersionColumn(),
                new SqliteColumnSchema(nameof(DbProtein.Sequence), @"TEXT") { Unique = true },
            });
            ProteinName = new SqliteTableSchema(DbProteinName.TABLE, new[]
            {
                IdColumn(),
                VersionColumn(),
                new SqliteColumnSchema(nameof(DbProteinName.Protein), @"BIGINT") { References = DbProtein.TABLE },
                new SqliteColumnSchema(nameof(DbProteinName.IsPrimary), @"BOOL"),
                new SqliteColumnSchema(nameof(DbProteinName.Name), @"TEXT") { Unique = true },
                new SqliteColumnSchema(nameof(DbProteinName.Description), @"TEXT"),
                new SqliteColumnSchema(nameof(DbProteinName.PreferredName), @"TEXT"),
                new SqliteColumnSchema(nameof(DbProteinName.Accession), @"TEXT"),
                new SqliteColumnSchema(nameof(DbProteinName.Gene), @"TEXT"),
                new SqliteColumnSchema(nameof(DbProteinName.Species), @"TEXT"),
                new SqliteColumnSchema(nameof(DbProteinName.WebSearchStatus), @"TEXT"),
            });
            ProteinAnnotation = new SqliteTableSchema(TABLE_PROTEIN_ANNOTATION, new[]
            {
                IdColumn(),
                VersionColumn(),
                new SqliteColumnSchema(nameof(DbProteinName.Protein), @"BIGINT") { References = DbProtein.TABLE },
                new SqliteColumnSchema(COLUMN_ANNOTATION_NAME, @"TEXT"),
                new SqliteColumnSchema(COLUMN_ANNOTATION_VALUE, @"TEXT"),
            })
            {
                UniqueKeys = { new[] { nameof(DbProteinName.Protein), COLUMN_ANNOTATION_NAME } }
            };
            Subsequence = new SqliteTableSchema(DbSubsequence.TABLE, new[]
            {
                new SqliteColumnSchema(nameof(DbSubsequence.Sequence), @"TEXT") { NotNull = true, PrimaryKey = true },
                new SqliteColumnSchema(nameof(DbSubsequence.ProteinIdBytes), @"BLOB"),
            });
        }

        /// <summary>The tables of the proteome open on <paramref name="connection"/>, as it has them.</summary>
        public ProteomeDbSchema(SqliteConnection connection)
        {
            VersionInfo = new SqliteTableSchema(connection, DbVersionInfo.TABLE);
            Protein = new SqliteTableSchema(connection, DbProtein.TABLE);
            ProteinName = new SqliteTableSchema(connection, DbProteinName.TABLE);
            ProteinAnnotation = new SqliteTableSchema(connection, TABLE_PROTEIN_ANNOTATION);
            Subsequence = new SqliteTableSchema(connection, DbSubsequence.TABLE);
        }

        public SqliteTableSchema VersionInfo { get; }
        public SqliteTableSchema Protein { get; }
        public SqliteTableSchema ProteinName { get; }

        /// <summary>A table every released Skyline created and none has read or written.</summary>
        public SqliteTableSchema ProteinAnnotation { get; }

        public SqliteTableSchema Subsequence { get; }

        /// <summary>Whether the proteome has been digested into <see cref="Subsequence"/>.</summary>
        public bool IsDigested
        {
            get { return Subsequence.Exists; }
        }

        /// <summary>
        /// The statements that create an empty proteome, which is digested. They first drop the
        /// tables, as NHibernate did, so a file chosen to be overwritten loses its proteins; a
        /// table that refers to another is dropped before it.
        /// </summary>
        public IEnumerable<string> CreateStatements
        {
            get
            {
                foreach (var table in new[] { ProteinAnnotation, ProteinName, Protein, VersionInfo, Subsequence })
                    yield return $@"DROP TABLE IF EXISTS {table.Name}";
                yield return VersionInfo.CreateStatement();
                yield return Protein.CreateStatement();
                yield return ProteinName.CreateStatement();
                yield return ProteinAnnotation.CreateStatement();
                yield return Subsequence.CreateStatement();
                yield return $@"CREATE INDEX {INDEX_PROTEIN} ON {DbProteinName.TABLE} ({nameof(DbProteinName.Protein)})";
            }
        }

        /// <summary>
        /// The statements that give this proteome the protein metadata columns and the version
        /// table of <paramref name="current"/>; none when it has them. A version row is inserted
        /// with <see cref="InsertVersionInfo"/> after them.
        /// </summary>
        public IList<string> UpgradeStatements(ProteomeDbSchema current)
        {
            var statements = ProteinName.UpgradeStatements(current.ProteinName).ToList();
            if (!VersionInfo.Exists)
                statements.Add(current.VersionInfo.CreateStatement());
            return statements;
        }

        /// <summary>
        /// Every statement other than the CREATE and upgrade statements the code issues against a
        /// proteome of this schema, for a test to prepare. Statements whose number of values
        /// varies are prepared with two.
        /// </summary>
        public IEnumerable<string> Statements
        {
            get
            {
                if (VersionInfo.Exists)
                {
                    yield return SelectVersionInfo;
                    yield return InsertVersionInfo;
                }
                yield return CountProteins;
                yield return SelectProteins;
                yield return SelectProteinSequencesAndIds;
                yield return SelectProteinSequenceLengths(new long[] { 1, 2 });
                yield return InsertProtein;
                yield return SelectProteinIdsWithSubstrings(2);
                yield return SelectProteinsWithNames(2);
                yield return SelectNames;
                yield return SelectNamesOfProtein;
                yield return SelectNameByName;
                yield return SelectNameByOtherNames;
                yield return SelectNamesWithPrefix;
                yield return SelectWebSearchStatus;
                yield return SelectMinimalProteinInfo;
                yield return SelectProteinIdsMatching(new[] { nameof(DbProteinName.Name), nameof(DbProteinName.Gene) });
                yield return InsertName;
                yield return UpdateName;
                yield return Analyze;
                if (IsDigested)
                {
                    yield return SelectSubsequenceProteinIds(2, 2);
                    yield return DeleteSubsequences;
                    yield return InsertSubsequence;
                }
            }
        }

        public void Create(SqliteConnection connection)
        {
            foreach (var sql in CreateStatements)
                SqliteOperations.ExecuteNonQuery(connection, sql);
        }

        public string SelectVersionInfo
        {
            get
            {
                return $@"SELECT {nameof(DbVersionInfo.SchemaVersionMajor)}, {nameof(DbVersionInfo.SchemaVersionMinor)} FROM {DbVersionInfo.TABLE}";
            }
        }

        public string InsertVersionInfo
        {
            get
            {
                return $@"INSERT INTO {DbVersionInfo.TABLE} ({nameof(DbVersionInfo.SchemaVersionMajor)}, {nameof(DbVersionInfo.SchemaVersionMinor)}) " +
                       $@"VALUES (@{nameof(DbVersionInfo.SchemaVersionMajor)}, @{nameof(DbVersionInfo.SchemaVersionMinor)})";
            }
        }

        public string CountProteins
        {
            get { return $@"SELECT COUNT({nameof(DbProtein.Id)}) FROM {DbProtein.TABLE}"; }
        }

        public string SelectProteins
        {
            get { return $@"SELECT {nameof(DbProtein.Id)}, {nameof(DbProtein.Version)}, {nameof(DbProtein.Sequence)} FROM {DbProtein.TABLE}"; }
        }

        public string SelectProteinSequencesAndIds
        {
            get { return $@"SELECT {nameof(DbProtein.Sequence)}, {nameof(DbProtein.Id)} FROM {DbProtein.TABLE}"; }
        }

        /// <summary>
        /// The id and sequence length of the proteins with <paramref name="proteinIds"/>, or of
        /// every protein when there are 1000 or more ids, which would make the statement too long.
        /// </summary>
        public string SelectProteinSequenceLengths(ICollection<long> proteinIds)
        {
            string sql = $@"SELECT {nameof(DbProtein.Id)}, LENGTH({nameof(DbProtein.Sequence)}) FROM {DbProtein.TABLE}";
            if (proteinIds.Count < 1000)
                sql += $@" WHERE {nameof(DbProtein.Id)} IN ({string.Join(@",", proteinIds)})";
            return sql;
        }

        /// <summary>Inserts a protein, returning its id.</summary>
        public string InsertProtein
        {
            get
            {
                return $@"INSERT INTO {DbProtein.TABLE} ({nameof(DbProtein.Version)}, {nameof(DbProtein.Sequence)}) " +
                       $@"VALUES (1, @{nameof(DbProtein.Sequence)}) RETURNING {nameof(DbProtein.Id)}";
            }
        }

        /// <summary>
        /// The ids of the proteins whose sequence is LIKE one of <paramref name="count"/> patterns,
        /// <see cref="PatternParameter"/> 0 and up.
        /// </summary>
        public string SelectProteinIdsWithSubstrings(int count)
        {
            var likes = Enumerable.Range(0, count).Select(i => $@"{nameof(DbProtein.Sequence)} LIKE @{PatternParameter(i)}");
            return $@"SELECT {nameof(DbProtein.Id)} FROM {DbProtein.TABLE} WHERE {string.Join(@" OR ", likes)}";
        }

        /// <summary>
        /// The proteins with <paramref name="count"/> ids, <see cref="IdParameter"/> 0 and up,
        /// each with every name it has: its own id and version as <see cref="ProteinIdColumn"/>
        /// and <see cref="ProteinVersionColumn"/>, then its sequence and the columns of the name.
        /// A protein with no names is not returned.
        /// </summary>
        public string SelectProteinsWithNames(int count)
        {
            var ids = Enumerable.Range(0, count).Select(i => @"@" + IdParameter(i));
            return $@"SELECT p.{nameof(DbProtein.Id)} AS {PROTEIN_ID_ALIAS}, p.{nameof(DbProtein.Version)} AS {PROTEIN_VERSION_ALIAS}, " +
                   $@"p.{nameof(DbProtein.Sequence)}, {string.Join(@", ", NameColumnsPresent.Select(column => @"pn." + column))} " +
                   $@"FROM {DbProtein.TABLE} p JOIN {DbProteinName.TABLE} pn ON p.{nameof(DbProtein.Id)} = pn.{nameof(DbProteinName.Protein)} " +
                   $@"WHERE p.{nameof(DbProtein.Id)} IN ({string.Join(@", ", ids)})";
        }

        public string ProteinIdColumn
        {
            get { return PROTEIN_ID_ALIAS; }
        }

        public string ProteinVersionColumn
        {
            get { return PROTEIN_VERSION_ALIAS; }
        }

        public string IdParameter(int i)
        {
            return ID_PARAMETER + i;
        }

        public string PatternParameter(int i)
        {
            return PATTERN_PARAMETER + i;
        }

        public string SequenceParameter(int i)
        {
            return SEQUENCE_PARAMETER + i;
        }

        public string MaxResultsParameter
        {
            get { return MAX_RESULTS_PARAMETER; }
        }

        public string PrefixParameter
        {
            get { return PREFIX_PARAMETER; }
        }

        /// <summary>Every protein name, with the id, the version and the columns of <see cref="NAME_COLUMNS"/> the table has.</summary>
        public string SelectNames
        {
            get
            {
                var columns = NameColumnsPresent.Prepend(nameof(DbProteinName.Version)).Prepend(nameof(DbProteinName.Id));
                return $@"SELECT {string.Join(@", ", columns)} FROM {DbProteinName.TABLE}";
            }
        }

        public string SelectNamesOfProtein
        {
            get { return SelectNames + $@" WHERE {nameof(DbProteinName.Protein)} = @{nameof(DbProteinName.Protein)}"; }
        }

        public string SelectNameByName
        {
            get { return SelectNames + $@" WHERE {nameof(DbProteinName.Name)} = @{nameof(DbProteinName.Name)}"; }
        }

        /// <summary>The first name whose accession, gene or preferred name is the name searched for.</summary>
        public string SelectNameByOtherNames
        {
            get
            {
                var matches = new[] { nameof(DbProteinName.Accession), nameof(DbProteinName.Gene), nameof(DbProteinName.PreferredName) }
                    .Select(column => $@"{column} = @{nameof(DbProteinName.Name)}");
                return SelectNames + $@" WHERE {string.Join(@" OR ", matches)} LIMIT 1";
            }
        }

        /// <summary>The first names, in order, that begin with a prefix, compared without case.</summary>
        public string SelectNamesWithPrefix
        {
            get
            {
                return SelectNames + $@" WHERE lower({nameof(DbProteinName.Name)}) LIKE lower(@{PREFIX_PARAMETER}) " +
                       $@"ORDER BY {nameof(DbProteinName.Name)} LIMIT @{MAX_RESULTS_PARAMETER}";
            }
        }

        public string SelectWebSearchStatus
        {
            get { return $@"SELECT {nameof(DbProteinName.WebSearchStatus)} FROM {DbProteinName.TABLE}"; }
        }

        /// <summary>The sequence and id of each protein, with the gene and species of its primary name.</summary>
        public string SelectMinimalProteinInfo
        {
            get
            {
                return $@"SELECT p.{nameof(DbProtein.Sequence)}, p.{nameof(DbProtein.Id)}, pn.{nameof(DbProteinName.Gene)}, pn.{nameof(DbProteinName.Species)} " +
                       $@"FROM {DbProtein.TABLE} p JOIN {DbProteinName.TABLE} pn ON p.{nameof(DbProtein.Id)} = pn.{nameof(DbProteinName.Protein)} " +
                       $@"WHERE pn.{nameof(DbProteinName.IsPrimary)} <> 0";
            }
        }

        /// <summary>
        /// The ids of the proteins with a name one of whose <paramref name="columns"/> is LIKE
        /// <see cref="PatternParameter"/> 0, primary names first and then by name, at most
        /// <see cref="MaxResultsParameter"/>.
        /// </summary>
        public string SelectProteinIdsMatching(IEnumerable<string> columns)
        {
            var likes = columns.Select(column => $@"{column} LIKE @{PatternParameter(0)}");
            return $@"SELECT DISTINCT {nameof(DbProteinName.Protein)} FROM {DbProteinName.TABLE} " +
                   $@"WHERE {nameof(DbProteinName.Protein)} IS NOT NULL AND ({string.Join(@" OR ", likes)}) " +
                   $@"ORDER BY {nameof(DbProteinName.IsPrimary)} DESC, {nameof(DbProteinName.Name)} LIMIT @{MAX_RESULTS_PARAMETER}";
        }

        /// <summary>Inserts the columns of <see cref="NAME_COLUMNS"/> the table has, as the first version of the name.</summary>
        public string InsertName
        {
            get
            {
                var columns = NameColumnsPresent;
                return $@"INSERT INTO {DbProteinName.TABLE} ({nameof(DbProteinName.Version)}, {string.Join(@", ", columns)}) " +
                       $@"VALUES (1, {string.Join(@", ", columns.Select(column => @"@" + column))})";
            }
        }

        /// <summary>
        /// Updates the columns of <see cref="NAME_COLUMNS"/> the table has, of the name with the
        /// id, if it is still the version that was read, and counts the version up.
        /// </summary>
        public string UpdateName
        {
            get
            {
                var assignments = NameColumnsPresent.Select(column => column + @" = @" + column)
                    .Prepend($@"{nameof(DbProteinName.Version)} = @{nameof(DbProteinName.Version)} + 1");
                return $@"UPDATE {DbProteinName.TABLE} SET {string.Join(@", ", assignments)} " +
                       $@"WHERE {nameof(DbProteinName.Id)} = @{nameof(DbProteinName.Id)} AND {nameof(DbProteinName.Version)} = @{nameof(DbProteinName.Version)}";
            }
        }

        /// <summary>Updates the statistics SQLite uses to choose indexes.</summary>
        public string Analyze
        {
            get { return @"ANALYZE"; }
        }

        /// <summary>
        /// The protein ids of the subsequences that are one of <paramref name="exactCount"/>
        /// sequences, <see cref="SequenceParameter"/> 0 and up, or that are LIKE one of
        /// <paramref name="likeCount"/> patterns, <see cref="PatternParameter"/> 0 and up.
        /// </summary>
        public string SelectSubsequenceProteinIds(int exactCount, int likeCount)
        {
            var conditions = Enumerable.Range(0, likeCount)
                .Select(i => $@"{nameof(DbSubsequence.Sequence)} LIKE @{PatternParameter(i)}").ToList();
            if (exactCount > 0)
            {
                var exacts = Enumerable.Range(0, exactCount).Select(i => @"@" + SequenceParameter(i));
                conditions.Add($@"{nameof(DbSubsequence.Sequence)} IN ({string.Join(@", ", exacts)})");
            }
            return $@"SELECT {nameof(DbSubsequence.ProteinIdBytes)} FROM {DbSubsequence.TABLE} WHERE {string.Join(@" OR ", conditions)}";
        }

        public string DeleteSubsequences
        {
            get { return $@"DELETE FROM {DbSubsequence.TABLE}"; }
        }

        public string InsertSubsequence
        {
            get
            {
                return $@"INSERT INTO {DbSubsequence.TABLE} ({nameof(DbSubsequence.Sequence)}, {nameof(DbSubsequence.ProteinIdBytes)}) " +
                       $@"VALUES (@{nameof(DbSubsequence.Sequence)}, @{nameof(DbSubsequence.ProteinIdBytes)})";
            }
        }

        private IList<string> NameColumnsPresent
        {
            get { return ProteinName.ColumnsPresent(NAME_COLUMNS); }
        }

        private static SqliteColumnSchema IdColumn()
        {
            return new SqliteColumnSchema(nameof(DbProtein.Id), @"INTEGER") { PrimaryKey = true, AutoIncrement = true };
        }

        private static SqliteColumnSchema VersionColumn()
        {
            return new SqliteColumnSchema(nameof(DbProtein.Version), @"INT") { NotNull = true };
        }
    }
}
