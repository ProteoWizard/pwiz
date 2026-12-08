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
    /// issues against them. A schema made with no arguments is the current format, as the column
    /// enums in ProteomeDbColumns.cs declare it; a schema read from a file is what that file has,
    /// decided by its tables and columns. The protein metadata columns of
    /// <see cref="ProteinName"/> and the <see cref="VersionInfo"/> table were added later, and
    /// <see cref="UpgradeStatements"/> adds them to a file that lacks them. The
    /// <see cref="Subsequence"/> table exists only in a file that has been digested. Files
    /// written before the subsequence table also have tables of an older digestion, which no
    /// code reads. A test prepares every statement against files of every format Skyline reads.
    /// </summary>
    public class ProteomeDbSchema
    {
        private const string INDEX_PROTEIN = @"Protein";
        private const string PREFIX_PARAMETER = @"Prefix";
        private const string MAX_RESULTS_PARAMETER = @"MaxResults";
        private const string ID_PARAMETER = @"Id";
        private const string PATTERN_PARAMETER = @"Pattern";
        private const string SEQUENCE_PARAMETER = @"Sequence";
        private const string PROTEIN_ID_ALIAS = @"ProteinId";
        private const string PROTEIN_VERSION_ALIAS = @"ProteinVersion";

        /// <summary>The columns of a protein name, besides its id and version, in the order the table has them.</summary>
        private static readonly ProteinNameColumn[] NAME_COLUMNS =
        {
            ProteinNameColumn.Protein, ProteinNameColumn.IsPrimary, ProteinNameColumn.Name,
            ProteinNameColumn.Description, ProteinNameColumn.PreferredName, ProteinNameColumn.Accession,
            ProteinNameColumn.Gene, ProteinNameColumn.Species, ProteinNameColumn.WebSearchStatus,
        };

        /// <summary>The current format, as NHibernate created it from the mapping every released Skyline used.</summary>
        public ProteomeDbSchema()
        {
            VersionInfo = new SqliteTableSchema<SchemaVersionColumn>();
            Protein = new SqliteTableSchema<ProteinColumn>();
            ProteinName = new SqliteTableSchema<ProteinNameColumn>();
            ProteinAnnotation = new SqliteTableSchema<ProteinAnnotationColumn>();
            Subsequence = new SqliteTableSchema<SubsequenceColumn>();
        }

        /// <summary>The tables of the proteome open on <paramref name="connection"/>, as it has them.</summary>
        public ProteomeDbSchema(SqliteConnection connection)
        {
            VersionInfo = new SqliteTableSchema<SchemaVersionColumn>(connection);
            Protein = new SqliteTableSchema<ProteinColumn>(connection);
            ProteinName = new SqliteTableSchema<ProteinNameColumn>(connection);
            ProteinAnnotation = new SqliteTableSchema<ProteinAnnotationColumn>(connection);
            Subsequence = new SqliteTableSchema<SubsequenceColumn>(connection);
        }

        public SqliteTableSchema<SchemaVersionColumn> VersionInfo { get; }
        public SqliteTableSchema<ProteinColumn> Protein { get; }
        public SqliteTableSchema<ProteinNameColumn> ProteinName { get; }
        public SqliteTableSchema<ProteinAnnotationColumn> ProteinAnnotation { get; }
        public SqliteTableSchema<SubsequenceColumn> Subsequence { get; }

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
                foreach (var table in new SqliteTableSchema[] { ProteinAnnotation, ProteinName, Protein, VersionInfo, Subsequence })
                    yield return $@"DROP TABLE IF EXISTS {table.Name}";
                yield return VersionInfo.CreateStatement();
                yield return Protein.CreateStatement();
                yield return ProteinName.CreateStatement();
                yield return ProteinAnnotation.CreateStatement();
                yield return Subsequence.CreateStatement();
                yield return $@"CREATE INDEX {INDEX_PROTEIN} ON {ProteinName.Name} ({ProteinNameColumn.Protein})";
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
                yield return SelectProteinIdsMatching(new[] { ProteinNameColumn.Name, ProteinNameColumn.Gene });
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
                return $@"SELECT {SchemaVersionColumn.SchemaVersionMajor}, {SchemaVersionColumn.SchemaVersionMinor} FROM {VersionInfo.Name}";
            }
        }

        public string InsertVersionInfo
        {
            get
            {
                return $@"INSERT INTO {VersionInfo.Name} ({SchemaVersionColumn.SchemaVersionMajor}, {SchemaVersionColumn.SchemaVersionMinor}) " +
                       $@"VALUES (@{SchemaVersionColumn.SchemaVersionMajor}, @{SchemaVersionColumn.SchemaVersionMinor})";
            }
        }

        public string CountProteins
        {
            get { return $@"SELECT COUNT({ProteinColumn.Id}) FROM {Protein.Name}"; }
        }

        public string SelectProteins
        {
            get { return $@"SELECT {ProteinColumn.Id}, {ProteinColumn.Version}, {ProteinColumn.Sequence} FROM {Protein.Name}"; }
        }

        public string SelectProteinSequencesAndIds
        {
            get { return $@"SELECT {ProteinColumn.Sequence}, {ProteinColumn.Id} FROM {Protein.Name}"; }
        }

        /// <summary>
        /// The id and sequence length of the proteins with <paramref name="proteinIds"/>, or of
        /// every protein when there are 1000 or more ids, which would make the statement too long.
        /// </summary>
        public string SelectProteinSequenceLengths(ICollection<long> proteinIds)
        {
            string sql = $@"SELECT {ProteinColumn.Id}, LENGTH({ProteinColumn.Sequence}) FROM {Protein.Name}";
            if (proteinIds.Count < 1000)
                sql += $@" WHERE {ProteinColumn.Id} IN ({string.Join(@",", proteinIds)})";
            return sql;
        }

        /// <summary>Inserts a protein, returning its id.</summary>
        public string InsertProtein
        {
            get
            {
                return $@"INSERT INTO {Protein.Name} ({ProteinColumn.Version}, {ProteinColumn.Sequence}) " +
                       $@"VALUES (1, @{ProteinColumn.Sequence}) RETURNING {ProteinColumn.Id}";
            }
        }

        /// <summary>
        /// The ids of the proteins whose sequence is LIKE one of <paramref name="count"/> patterns,
        /// <see cref="PatternParameter"/> 0 and up.
        /// </summary>
        public string SelectProteinIdsWithSubstrings(int count)
        {
            var likes = Enumerable.Range(0, count).Select(i => $@"{ProteinColumn.Sequence} LIKE @{PatternParameter(i)}");
            return $@"SELECT {ProteinColumn.Id} FROM {Protein.Name} WHERE {string.Join(@" OR ", likes)}";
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
            return $@"SELECT p.{ProteinColumn.Id} AS {PROTEIN_ID_ALIAS}, p.{ProteinColumn.Version} AS {PROTEIN_VERSION_ALIAS}, " +
                   $@"p.{ProteinColumn.Sequence}, {string.Join(@", ", NameColumnsPresent.Select(column => @"pn." + column))} " +
                   $@"FROM {Protein.Name} p JOIN {ProteinName.Name} pn ON p.{ProteinColumn.Id} = pn.{ProteinNameColumn.Protein} " +
                   $@"WHERE p.{ProteinColumn.Id} IN ({string.Join(@", ", ids)})";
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
                var columns = NameColumnsPresent.Prepend(ProteinNameColumn.Version).Prepend(ProteinNameColumn.Id);
                return $@"SELECT {string.Join(@", ", columns)} FROM {ProteinName.Name}";
            }
        }

        public string SelectNamesOfProtein
        {
            get { return SelectNames + $@" WHERE {ProteinNameColumn.Protein} = @{ProteinNameColumn.Protein}"; }
        }

        public string SelectNameByName
        {
            get { return SelectNames + $@" WHERE {ProteinNameColumn.Name} = @{ProteinNameColumn.Name}"; }
        }

        /// <summary>The first name whose accession, gene or preferred name is the name searched for.</summary>
        public string SelectNameByOtherNames
        {
            get
            {
                var matches = new[] { ProteinNameColumn.Accession, ProteinNameColumn.Gene, ProteinNameColumn.PreferredName }
                    .Select(column => $@"{column} = @{ProteinNameColumn.Name}");
                return SelectNames + $@" WHERE {string.Join(@" OR ", matches)} LIMIT 1";
            }
        }

        /// <summary>The first names, in order, that begin with a prefix, compared without case.</summary>
        public string SelectNamesWithPrefix
        {
            get
            {
                return SelectNames + $@" WHERE lower({ProteinNameColumn.Name}) LIKE lower(@{PREFIX_PARAMETER}) " +
                       $@"ORDER BY {ProteinNameColumn.Name} LIMIT @{MAX_RESULTS_PARAMETER}";
            }
        }

        public string SelectWebSearchStatus
        {
            get { return $@"SELECT {ProteinNameColumn.WebSearchStatus} FROM {ProteinName.Name}"; }
        }

        /// <summary>The sequence and id of each protein, with the gene and species of its primary name.</summary>
        public string SelectMinimalProteinInfo
        {
            get
            {
                return $@"SELECT p.{ProteinColumn.Sequence}, p.{ProteinColumn.Id}, pn.{ProteinNameColumn.Gene}, pn.{ProteinNameColumn.Species} " +
                       $@"FROM {Protein.Name} p JOIN {ProteinName.Name} pn ON p.{ProteinColumn.Id} = pn.{ProteinNameColumn.Protein} " +
                       $@"WHERE pn.{ProteinNameColumn.IsPrimary} <> 0";
            }
        }

        /// <summary>
        /// The ids of the proteins with a name one of whose <paramref name="columns"/> is LIKE
        /// <see cref="PatternParameter"/> 0, primary names first and then by name, at most
        /// <see cref="MaxResultsParameter"/>.
        /// </summary>
        public string SelectProteinIdsMatching(IEnumerable<ProteinNameColumn> columns)
        {
            var likes = columns.Select(column => $@"{column} LIKE @{PatternParameter(0)}");
            return $@"SELECT DISTINCT {ProteinNameColumn.Protein} FROM {ProteinName.Name} " +
                   $@"WHERE {ProteinNameColumn.Protein} IS NOT NULL AND ({string.Join(@" OR ", likes)}) " +
                   $@"ORDER BY {ProteinNameColumn.IsPrimary} DESC, {ProteinNameColumn.Name} LIMIT @{MAX_RESULTS_PARAMETER}";
        }

        /// <summary>Inserts the columns of <see cref="NAME_COLUMNS"/> the table has, as the first version of the name.</summary>
        public string InsertName
        {
            get
            {
                var columns = NameColumnsPresent;
                return $@"INSERT INTO {ProteinName.Name} ({ProteinNameColumn.Version}, {string.Join(@", ", columns)}) " +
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
                var assignments = NameColumnsPresent.Select(column => $@"{column} = @{column}")
                    .Prepend($@"{ProteinNameColumn.Version} = @{ProteinNameColumn.Version} + 1");
                return $@"UPDATE {ProteinName.Name} SET {string.Join(@", ", assignments)} " +
                       $@"WHERE {ProteinNameColumn.Id} = @{ProteinNameColumn.Id} AND {ProteinNameColumn.Version} = @{ProteinNameColumn.Version}";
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
                .Select(i => $@"{SubsequenceColumn.Sequence} LIKE @{PatternParameter(i)}").ToList();
            if (exactCount > 0)
            {
                var exacts = Enumerable.Range(0, exactCount).Select(i => @"@" + SequenceParameter(i));
                conditions.Add($@"{SubsequenceColumn.Sequence} IN ({string.Join(@", ", exacts)})");
            }
            return $@"SELECT {SubsequenceColumn.ProteinIdBytes} FROM {Subsequence.Name} WHERE {string.Join(@" OR ", conditions)}";
        }

        public string DeleteSubsequences
        {
            get { return $@"DELETE FROM {Subsequence.Name}"; }
        }

        public string InsertSubsequence
        {
            get
            {
                return $@"INSERT INTO {Subsequence.Name} ({SubsequenceColumn.Sequence}, {SubsequenceColumn.ProteinIdBytes}) " +
                       $@"VALUES (@{SubsequenceColumn.Sequence}, @{SubsequenceColumn.ProteinIdBytes})";
            }
        }

        private IList<ProteinNameColumn> NameColumnsPresent
        {
            get { return ProteinName.ColumnsPresent(NAME_COLUMNS); }
        }
    }
}
