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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Data.Sqlite;
using pwiz.Common.Database;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// Reads a BiblioSpec <c>.blib</c>: the format counterpart of <see cref="BlibWriter"/>,
    /// returning the records the writer takes, so a column is added in one place for both
    /// directions. It knows the file format and nothing of any tool's domain: Osprey makes its
    /// library entries from the records, Skyline its library keys, and each converts the rows
    /// itself.
    ///
    /// <para>The library's header (<see cref="Info"/>) and its small tables (source files,
    /// score types, proteins, metadata, decoy pairs) are read whole. The spectra and the
    /// retention times stream, each as a scan that can be split into partitions by id - the
    /// span of RefSpectra ids cut into equal ranges, <c>WHERE id BETWEEN low AND high</c>, which
    /// the rowid index serves, where a modulo partition is a full scan of the table per
    /// partition - so a caller can scan on several threads, one reader on its own connection
    /// per thread. A spectrum's peaks, modifications and annotations are also read singly by
    /// id, for a caller that keeps an index of the library and loads a spectrum when it is
    /// asked for.</para>
    ///
    /// <para>A library of an older schema reads through the same calls: a column or table the
    /// library lacks reads as the record's default, and a reader tests for a table
    /// (<see cref="HasTable"/>), never for a schema version. Ordinal reads throughout, with no
    /// object mapper: the dependencies stay Microsoft.Data.Sqlite and Ionic.Zlib, since Osprey and
    /// CarafeSharp run on Linux.</para>
    /// </summary>
    public sealed class BlibReader : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly bool _ownsConnection;
        // Which tables the library has, asked once each: a read-only library's tables do not
        // change, and the by-id reads ask per spectrum.
        private readonly Dictionary<string, bool> _tables = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        // The columns of each table of the format, read from the library once each.
        private readonly Dictionary<Type, SqliteTableSchema> _tableSchemas = new Dictionary<Type, SqliteTableSchema>();
        private BlibLibraryInfo _info;
        private SpectrumColumns _spectrumColumns;
        private RetentionTimeColumns _retentionTimeColumns;
        // The lowest and highest RefSpectra id, read once for the partitioned scans; (1, 0) for
        // a library with no spectra, an empty range.
        private (long Low, long High)? _idSpan;

        /// <summary>Opens the library at <paramref name="path"/> read-only, on a connection of its own.</summary>
        public BlibReader(string path)
            : this(BlibSqlite.OpenReadOnly(path), true)
        {
        }

        /// <summary>Reads the library on <paramref name="connection"/>, which the caller opened and keeps; disposing the reader leaves it open.</summary>
        public BlibReader(SqliteConnection connection)
            : this(connection, false)
        {
        }

        private BlibReader(SqliteConnection connection, bool ownsConnection)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _ownsConnection = ownsConnection;
        }

        /// <summary>The connection the library is read on, for a query of a tool's own tables.</summary>
        public SqliteConnection Connection
        {
            get { return _connection; }
        }

        /// <summary>The <c>LibInfo</c> row, read on first use.</summary>
        public BlibLibraryInfo Info
        {
            get { return _info ?? (_info = ReadInfo()); }
        }

        /// <summary>Whether the library has <paramref name="table"/>: a table of the format, or one a tool keeps beside them.</summary>
        public bool HasTable(string table)
        {
            if (!_tables.TryGetValue(table, out bool exists))
                _tables.Add(table, exists = BlibSqlite.TableExists(_connection, table));
            return exists;
        }

        /// <summary>Whether the library has the table of <typeparamref name="TColumn"/>.</summary>
        public bool HasTable<TColumn>() where TColumn : struct, Enum
        {
            return HasTable(SqliteTableSchema<TColumn>.TableName);
        }

        /// <summary>The table of <typeparamref name="TColumn"/> as the library has it, read once; one without columns where the library lacks it.</summary>
        public SqliteTableSchema<TColumn> Table<TColumn>() where TColumn : struct, Enum
        {
            if (!_tableSchemas.TryGetValue(typeof(TColumn), out var table))
                _tableSchemas.Add(typeof(TColumn), table = new SqliteTableSchema<TColumn>(_connection));
            return (SqliteTableSchema<TColumn>)table;
        }

        /// <summary>Whether the library has <paramref name="column"/>; false for a table it lacks.</summary>
        public bool HasColumn<TColumn>(TColumn column) where TColumn : struct, Enum
        {
            return Table<TColumn>().HasColumn(column);
        }

        /// <summary>Whether the library has <paramref name="column"/>; false for a table it lacks.</summary>
        public bool HasColumn(BlibOptionalColumn column)
        {
            return HasColumn(column.Table, column.Name);
        }

        private bool HasColumn(string table, string column)
        {
            return HasTable(table) && BlibSqlite.ColumnNames(_connection, table).Contains(column);
        }

        /// <summary>The <c>RefSpectra</c> rows counted, for a library whose header does not say (<see cref="BlibLibraryInfo.SpectrumCount"/>).</summary>
        public int CountSpectra()
        {
            using (var command = BlibSqlite.Command(_connection, $@"SELECT COUNT(*) FROM {BlibSchema.RefSpectraTable.Name}"))
                return Convert.ToInt32(command.ExecuteScalar());
        }

        /// <summary>
        /// The <c>RefSpectra</c> ids in ascending order: the order <see cref="ReadSpectra(bool,int,int)"/> reads
        /// the rows in, so a row's position in this list is its index in that order.
        /// </summary>
        public IReadOnlyList<long> ReadSpectrumIds()
        {
            var ids = new List<long>();
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {RefSpectraColumn.id} FROM {BlibSchema.RefSpectraTable.Name} ORDER BY {RefSpectraColumn.id}"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    ids.Add(reader.GetInt64(0));
            }
            return ids;
        }

        /// <summary>The <c>SpectrumSourceFiles</c> rows in id order; empty in a library without the table.</summary>
        public IReadOnlyList<BlibSourceFile> ReadSourceFiles()
        {
            var files = new List<BlibSourceFile>();
            var table = Table<SpectrumSourceFilesColumn>();
            if (!table.Exists)
                return files;
            // The columns after fileName arrived with later schemas; one the library lacks reads as null or DDA.
            bool hasIdFile = table.HasColumn(SpectrumSourceFilesColumn.idFileName);
            bool hasCutoff = table.HasColumn(SpectrumSourceFilesColumn.cutoffScore);
            bool hasWorkflow = table.HasColumn(SpectrumSourceFilesColumn.workflowType);
            string sql = $@"SELECT {SpectrumSourceFilesColumn.id}, {SpectrumSourceFilesColumn.fileName}" +
                         (hasIdFile ? $@", {SpectrumSourceFilesColumn.idFileName}" : string.Empty) +
                         (hasCutoff ? $@", {SpectrumSourceFilesColumn.cutoffScore}" : string.Empty) +
                         (hasWorkflow ? $@", {SpectrumSourceFilesColumn.workflowType}" : string.Empty) +
                         $@" FROM {table.Name} ORDER BY {SpectrumSourceFilesColumn.id}";
            using (var command = BlibSqlite.Command(_connection, sql))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    int next = 2;
                    string idFile = hasIdFile ? GetString(reader, next++) : null;
                    double? cutoff = hasCutoff ? GetDouble(reader, next++) : null;
                    int workflow = hasWorkflow ? GetInt32(reader, next) ?? BlibWriter.WORKFLOW_TYPE_DDA : BlibWriter.WORKFLOW_TYPE_DDA;
                    files.Add(new BlibSourceFile(reader.GetInt64(0), GetString(reader, 1), idFile, cutoff, workflow));
                }
            }
            return files;
        }

        /// <summary>
        /// The distinct <c>RefSpectra.scoreType</c> values, in ascending order: the score types
        /// the library's spectra actually carry, as against the <see cref="ReadScoreTypes"/> rows
        /// every library seeds. Empty in a library without the column.
        /// </summary>
        public IReadOnlyList<int> ReadScoreTypesInUse()
        {
            var scoreTypes = new List<int>();
            string column = SpectrumColumnsOfLibrary().Source(RefSpectraColumn.scoreType);
            if (column == null)
                return scoreTypes;
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT DISTINCT {column} FROM {BlibSchema.RefSpectraTable.Name} WHERE {column} IS NOT NULL ORDER BY 1"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    scoreTypes.Add(GetInt32(reader, 0) ?? BlibWriter.SCORE_TYPE_UNKNOWN);
            }
            return scoreTypes;
        }

        /// <summary>The <c>ScoreTypes</c> rows, name by id; empty in a library without the table.</summary>
        public IReadOnlyDictionary<int, string> ReadScoreTypes()
        {
            var scoreTypes = new Dictionary<int, string>();
            foreach (var scoreType in ReadScoreTypeTable())
                scoreTypes[scoreType.Id] = scoreType.Name;
            return scoreTypes;
        }

        /// <summary>
        /// The <c>ScoreTypes</c> rows in id order, each with how its score reads
        /// (<see cref="BlibScoreType.ProbabilityType"/>); empty in a library without the table.
        /// </summary>
        public IReadOnlyList<BlibScoreType> ReadScoreTypeTable()
        {
            var scoreTypes = new List<BlibScoreType>();
            var table = Table<ScoreTypesColumn>();
            if (!table.Exists)
                return scoreTypes;
            // The probability type arrived with a later schema than the table.
            string probability = table.HasColumn(ScoreTypesColumn.probabilityType) ? ScoreTypesColumn.probabilityType.ToString() : @"NULL";
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {ScoreTypesColumn.id}, {ScoreTypesColumn.scoreType}, {probability} FROM {table.Name} ORDER BY {ScoreTypesColumn.id}"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    scoreTypes.Add(new BlibScoreType(reader.GetInt32(0), GetString(reader, 1), GetString(reader, 2)));
            }
            return scoreTypes;
        }

        /// <summary>
        /// Whether the library has <paramref name="column"/> with a value in some row: an optional
        /// column (<see cref="BlibSchema.OptionalRefSpectraColumns"/>) that is NULL throughout
        /// offers nothing, as a cutoff on it would fail every row. The scan stops at the first
        /// value, so a library with values answers at once.
        /// </summary>
        public bool HasValues(BlibOptionalColumn column)
        {
            if (!HasColumn(column))
                return false;
            using (var command = BlibSqlite.Command(_connection, $@"SELECT 1 FROM {column.Table} WHERE {column.Name} IS NOT NULL LIMIT 1"))
            using (var reader = command.ExecuteReader())
                return reader.Read();
        }

        /// <summary>
        /// The <c>LibMetadata</c> rows (<see cref="BlibMetadata"/>), value by key, or null in a
        /// library without the table; the legacy table is read where the current one is absent.
        /// </summary>
        public IReadOnlyDictionary<string, string> ReadMetadata()
        {
            string table = HasTable<LibMetadataColumn>() ? BlibSchema.LibMetadataTable.Name
                : HasTable(BlibMetadata.LEGACY_TABLE) ? BlibMetadata.LEGACY_TABLE : null;
            if (table == null)
                return null;
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var command = BlibSqlite.Command(_connection, $@"SELECT {LibMetadataColumn.key}, {LibMetadataColumn.value} FROM {table}"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    metadata[reader.GetString(0)] = GetString(reader, 1);
            }
            return metadata;
        }

        /// <summary>
        /// The <c>DecoyPairs</c> rows by RefSpectra id, or null in a library without the table:
        /// one that pairs no decoys of its own. A table with other columns than
        /// <see cref="DecoyPairsColumn"/> declares fails to read as the SQLite error it is.
        /// </summary>
        public IReadOnlyDictionary<long, BlibDecoyPair> ReadDecoyPairs()
        {
            if (!HasTable<DecoyPairsColumn>())
                return null;
            var pairs = new Dictionary<long, BlibDecoyPair>();
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {DecoyPairsColumn.RefSpectraID}, {DecoyPairsColumn.IsDecoy}, {DecoyPairsColumn.IsEntrapment}, " +
                       $@"{DecoyPairsColumn.PairingID}, {DecoyPairsColumn.TargetRefSpectraID}, {DecoyPairsColumn.Method} FROM {BlibSchema.DecoyPairsTable.Name}"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    pairs[reader.GetInt64(0)] = new BlibDecoyPair(reader.GetInt64(1) != 0, reader.GetInt64(2) != 0,
                        (int)reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetInt64(4), GetString(reader, 5));
                }
            }
            return pairs;
        }

        /// <summary>
        /// The protein accessions of every spectrum, by RefSpectra id and in the order the
        /// library maps them; empty in a library without the protein tables. A spectrum without
        /// a protein is absent. The accessions only; <see cref="ReadProteinTable"/> and
        /// <see cref="ReadProteinIds"/> read the rows with their optional values and the mapping
        /// by id, for a copy of the library that keeps them.
        /// </summary>
        public ILookup<long, string> ReadProteins()
        {
            var mappings = new List<KeyValuePair<long, string>>();
            if (HasTable<RefSpectraProteinsColumn>() && HasTable<ProteinsColumn>())
            {
                using (var command = BlibSqlite.Command(_connection,
                           $@"SELECT rsp.{RefSpectraProteinsColumn.RefSpectraId}, p.{ProteinsColumn.accession} " +
                           $@"FROM {BlibSchema.RefSpectraProteinsTable.Name} rsp JOIN {BlibSchema.ProteinsTable.Name} p " +
                           $@"ON rsp.{RefSpectraProteinsColumn.ProteinId} = p.{ProteinsColumn.id} ORDER BY rsp.{RefSpectraProteinsColumn.RefSpectraId}"))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(1))
                            mappings.Add(new KeyValuePair<long, string>(reader.GetInt64(0), reader.GetString(1)));
                    }
                }
            }
            return mappings.ToLookup(mapping => mapping.Key, mapping => mapping.Value);
        }

        /// <summary>
        /// The <c>Proteins</c> rows in id order, with the global q-value and PEP where the library
        /// has those columns; empty in a library without the table.
        /// </summary>
        public IReadOnlyList<BlibProtein> ReadProteinTable()
        {
            var proteins = new List<BlibProtein>();
            var table = Table<ProteinsColumn>();
            if (!table.Exists)
                return proteins;
            string qValue = table.HasColumn(ProteinsColumn.QValue) ? ProteinsColumn.QValue.ToString() : @"NULL";
            string pep = table.HasColumn(ProteinsColumn.Pep) ? ProteinsColumn.Pep.ToString() : @"NULL";
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {ProteinsColumn.id}, {ProteinsColumn.accession}, {qValue}, {pep} FROM {table.Name} ORDER BY {ProteinsColumn.id}"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    proteins.Add(new BlibProtein(reader.GetInt64(0), GetString(reader, 1), GetDouble(reader, 2), GetDouble(reader, 3)));
            }
            return proteins;
        }

        /// <summary>
        /// The <c>Proteins</c> ids of every spectrum, by RefSpectra id and in the order the
        /// library maps them (<c>RefSpectraProteins</c>); empty in a library without the table.
        /// </summary>
        public ILookup<long, long> ReadProteinIds()
        {
            var mappings = new List<KeyValuePair<long, long>>();
            if (HasTable<RefSpectraProteinsColumn>())
            {
                using (var command = BlibSqlite.Command(_connection,
                           $@"SELECT {RefSpectraProteinsColumn.RefSpectraId}, {RefSpectraProteinsColumn.ProteinId} " +
                           $@"FROM {BlibSchema.RefSpectraProteinsTable.Name} ORDER BY {RefSpectraProteinsColumn.RefSpectraId}"))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(1))
                            mappings.Add(new KeyValuePair<long, long>(reader.GetInt64(0), reader.GetInt64(1)));
                    }
                }
            }
            return mappings.ToLookup(mapping => mapping.Key, mapping => mapping.Value);
        }

        /// <summary>
        /// Whether the library records the <c>RefSpectra</c> column <paramref name="column"/>,
        /// under its current name or one it replaced, which the reader reads as it
        /// (<see cref="ReadSpectra(bool,int,int)"/>); a value the library does not record reads
        /// as the record's default.
        /// </summary>
        public bool HasSpectrumColumn(RefSpectraColumn column)
        {
            return SpectrumColumnsOfLibrary().Has(column);
        }

        /// <summary>
        /// The <c>RefSpectra</c> rows in id order, each with <see cref="BlibSpectrumRecord.Id"/>
        /// set and, with <paramref name="withPeaks"/>, its peak blobs from
        /// <c>RefSpectraPeaks</c> (null blobs for a spectrum without a peaks row, or in a library
        /// without the table); without, the blobs are null and the scan touches no blob. The
        /// modifications, proteins and annotations are not filled in: <see cref="ReadProteins"/>
        /// reads them for every spectrum at once, <see cref="ReadModifications"/> and
        /// <see cref="ReadAnnotations"/> for one. With <paramref name="partitionCount"/> above
        /// one, only the rows whose id falls in partition <paramref name="partitionIndex"/> of
        /// the id span cut into that many equal ranges, so the partitions together are the whole
        /// table, each in id order and every id of one partition below every id of the next, and
        /// a caller can scan them on several threads, each with a reader of its own.
        /// </summary>
        public IEnumerable<BlibSpectrumRecord> ReadSpectra(bool withPeaks, int partitionCount = 1, int partitionIndex = 0)
        {
            return ReadSpectra(withPeaks, null, partitionCount, partitionIndex);
        }

        /// <summary>
        /// <see cref="ReadSpectra(bool,int,int)"/> narrowed to the rows <paramref name="filter"/>
        /// admits, in the SQL, so a search tool reads the candidates of one precursor m/z window
        /// without scanning the library. A null filter admits every row.
        /// </summary>
        public IEnumerable<BlibSpectrumRecord> ReadSpectra(bool withPeaks, BlibSpectrumFilter filter, int partitionCount = 1, int partitionIndex = 0)
        {
            ValidatePartition(partitionCount, partitionIndex);
            bool hasPeaksTable = HasTable<RefSpectraPeaksColumn>();
            bool requirePeaksRow = filter != null && filter.RequirePeaksRow;
            if (requirePeaksRow && !hasPeaksTable)
                return Array.Empty<BlibSpectrumRecord>();
            var where = new WhereClause();
            if (partitionCount > 1)
                where.AddPartition($@"r.{RefSpectraColumn.id}", IdSpan(), partitionCount, partitionIndex);
            AddFilter(where, filter);
            return EnumerateSpectra(SpectrumColumnsOfLibrary(), withPeaks && hasPeaksTable, requirePeaksRow, where);
        }

        /// <summary>
        /// The <c>RefSpectra</c> rows with the spectra of one precursor together, read as
        /// <see cref="ReadSpectra(bool,int,int)"/> reads them: ordered by modified sequence,
        /// small-molecule identity, charge and adduct, and within a precursor by the spectrum's
        /// own columns, so a consumer picking one spectrum per precursor (BlibFilter) walks the
        /// groups in one pass. Only spectra of at least <paramref name="minPeaks"/> peaks, except
        /// a precursor-only entry (an empty <c>SpecIDinFile</c>), which has no peaks to count.
        /// </summary>
        public IEnumerable<BlibSpectrumRecord> ReadSpectraByPrecursor(bool withPeaks, int minPeaks)
        {
            var columns = SpectrumColumnsOfLibrary();
            var where = new WhereClause();
            string numPeaks = columns.Source(RefSpectraColumn.numPeaks);
            if (numPeaks != null)
            {
                string condition = $@"r.{numPeaks} >= @minPeaks";
                string specIdInFile = columns.Source(RefSpectraColumn.SpecIDinFile);
                if (specIdInFile != null)
                    condition = $@"({condition} OR r.{specIdInFile} = '')";
                where.Add(condition, @"@minPeaks", minPeaks);
            }
            return EnumerateSpectra(columns, withPeaks && HasTable<RefSpectraPeaksColumn>(), false, where, columns.PrecursorOrder(@"r."));
        }

        /// <summary>
        /// The <c>RefSpectra</c> row of id <paramref name="refId"/>, read as
        /// <see cref="ReadSpectra(bool,int,int)"/> reads a row, or null when the library has no
        /// such row.
        /// </summary>
        public BlibSpectrumRecord ReadSpectrum(long refId, bool withPeaks)
        {
            var where = new WhereClause();
            where.Add($@"r.{RefSpectraColumn.id} = @id", @"@id", refId);
            return EnumerateSpectra(SpectrumColumnsOfLibrary(), withPeaks && HasTable<RefSpectraPeaksColumn>(), false, where).FirstOrDefault();
        }

        private SpectrumColumns SpectrumColumnsOfLibrary()
        {
            return _spectrumColumns ?? (_spectrumColumns = new SpectrumColumns(Table<RefSpectraColumn>()));
        }

        /// <summary>The conditions of <paramref name="filter"/>, each bound inclusive, on the <c>r</c> alias of <c>RefSpectra</c>.</summary>
        private static void AddFilter(WhereClause where, BlibSpectrumFilter filter)
        {
            if (filter == null)
                return;
            if (filter.MinPrecursorMz.HasValue)
                where.Add($@"r.{RefSpectraColumn.precursorMZ} >= @minMz", @"@minMz", filter.MinPrecursorMz.Value);
            if (filter.MaxPrecursorMz.HasValue)
                where.Add($@"r.{RefSpectraColumn.precursorMZ} <= @maxMz", @"@maxMz", filter.MaxPrecursorMz.Value);
            if (filter.MinPrecursorCharge.HasValue)
                where.Add($@"r.{RefSpectraColumn.precursorCharge} >= @minCharge", @"@minCharge", filter.MinPrecursorCharge.Value);
            if (filter.MaxPrecursorCharge.HasValue)
                where.Add($@"r.{RefSpectraColumn.precursorCharge} <= @maxCharge", @"@maxCharge", filter.MaxPrecursorCharge.Value);
            if (filter.MinNumPeaks.HasValue)
                where.Add($@"r.{RefSpectraColumn.numPeaks} >= @minPeaks", @"@minPeaks", filter.MinNumPeaks.Value);
        }

        /// <summary>
        /// The scan of <see cref="ReadSpectra(bool,int,int)"/>, deferred until enumerated; the
        /// arguments were checked by the caller. With <paramref name="requirePeaksRow"/> the
        /// join to the peaks table is inner, so a spectrum without a peaks row is not returned.
        /// </summary>
        private IEnumerable<BlibSpectrumRecord> EnumerateSpectra(SpectrumColumns columns, bool withPeaks, bool requirePeaksRow, WhereClause where,
            string orderBy = null)
        {
            var sql = new StringBuilder(@"SELECT ");
            sql.Append(columns.SelectList(@"r."));
            if (withPeaks)
                sql.Append($@", p.{RefSpectraPeaksColumn.peakMZ}, p.{RefSpectraPeaksColumn.peakIntensity}");
            sql.Append($@" FROM {BlibSchema.RefSpectraTable.Name} r");
            if (withPeaks || requirePeaksRow)
            {
                sql.Append(requirePeaksRow ? @" JOIN" : @" LEFT JOIN")
                    .Append($@" {BlibSchema.RefSpectraPeaksTable.Name} p ON r.{RefSpectraColumn.id} = p.{RefSpectraPeaksColumn.RefSpectraID}");
            }
            orderBy ??= $@"r.{RefSpectraColumn.id}";
            where.AppendTo(sql);
            sql.Append(@" ORDER BY ").Append(orderBy);
            using (var command = BlibSqlite.Command(_connection, sql.ToString()))
            {
                where.Bind(command);
                using (var reader = command.ExecuteReader())
                {
                    int peakMz = columns.Count;
                    int peakIntensity = columns.Count + 1;
                    while (reader.Read())
                    {
                        var spectrum = columns.Read(reader);
                        if (withPeaks)
                        {
                            spectrum.MzBlob = GetBlob(reader, peakMz);
                            spectrum.IntensityBlob = GetBlob(reader, peakIntensity);
                        }
                        yield return spectrum;
                    }
                }
            }
        }

        /// <summary>
        /// The <c>RetentionTimes</c> rows, in RefSpectra id order so one spectrum's observations
        /// come together; empty in a library without the table (a redundant library). Partitioned
        /// by RefSpectra id as <see cref="ReadSpectra(bool,int,int)"/> is.
        /// </summary>
        public IEnumerable<BlibRetentionTimeRecord> ReadRetentionTimes(int partitionCount = 1, int partitionIndex = 0)
        {
            ValidatePartition(partitionCount, partitionIndex);
            var columns = RetentionTimeColumnsOfLibrary();
            if (columns.Count == 0)
                return Array.Empty<BlibRetentionTimeRecord>();
            var where = new WhereClause();
            if (partitionCount > 1)
                where.AddPartition(RetentionTimesColumn.RefSpectraID.ToString(), IdSpan(), partitionCount, partitionIndex);
            return EnumerateRetentionTimes(columns, where);
        }

        /// <summary>
        /// The <c>RetentionTimes</c> rows of spectrum <paramref name="refId"/>, in the order
        /// written: the observations of one spectrum, for a caller showing them; empty without
        /// the table. Served by the index <see cref="BlibWriter.Complete"/> adds, or a scan of
        /// the table in a library written without it.
        /// </summary>
        public IReadOnlyList<BlibRetentionTimeRecord> ReadSpectrumRetentionTimes(long refId)
        {
            var columns = RetentionTimeColumnsOfLibrary();
            if (columns.Count == 0)
                return Array.Empty<BlibRetentionTimeRecord>();
            var where = new WhereClause();
            where.Add($@"{RetentionTimesColumn.RefSpectraID} = @id", @"@id", refId);
            return EnumerateRetentionTimes(columns, where).ToList();
        }

        /// <summary>The <c>RetentionTimes</c> rows counted: every observation of every spectrum; 0 without the table.</summary>
        public int CountRetentionTimes()
        {
            if (!HasTable<RetentionTimesColumn>())
                return 0;
            using (var command = BlibSqlite.Command(_connection, $@"SELECT COUNT(*) FROM {BlibSchema.RetentionTimesTable.Name}"))
                return Convert.ToInt32(command.ExecuteScalar());
        }

        private RetentionTimeColumns RetentionTimeColumnsOfLibrary()
        {
            return _retentionTimeColumns ??
                   (_retentionTimeColumns = new RetentionTimeColumns(Table<RetentionTimesColumn>()));
        }

        /// <summary>The scan of <see cref="ReadRetentionTimes(int,int)"/>, deferred until enumerated; the arguments were checked by the caller.</summary>
        private IEnumerable<BlibRetentionTimeRecord> EnumerateRetentionTimes(RetentionTimeColumns columns, WhereClause where)
        {
            var sql = new StringBuilder(@"SELECT ");
            sql.Append(columns.SelectList(string.Empty));
            sql.Append($@" FROM {BlibSchema.RetentionTimesTable.Name}");
            where.AppendTo(sql);
            sql.Append($@" ORDER BY {RetentionTimesColumn.RefSpectraID}");
            using (var command = BlibSqlite.Command(_connection, sql.ToString()))
            {
                where.Bind(command);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        yield return columns.Read(reader);
                }
            }
        }

        /// <summary>
        /// The peaks of spectrum <paramref name="refId"/>, decoded from its
        /// <c>RefSpectraPeaks</c> row with <paramref name="numPeaks"/> (the spectrum's
        /// <c>RefSpectra.numPeaks</c>) peaks, or null for a spectrum without a peaks row, or in
        /// a library without the table.
        /// </summary>
        public BlibPeaks ReadPeaks(long refId, int numPeaks)
        {
            if (!HasTable<RefSpectraPeaksColumn>())
                return null;
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {RefSpectraPeaksColumn.peakMZ}, {RefSpectraPeaksColumn.peakIntensity} FROM {BlibSchema.RefSpectraPeaksTable.Name} " +
                       $@"WHERE {RefSpectraPeaksColumn.RefSpectraID} = @id"))
            {
                command.Parameters.AddWithValue(@"@id", refId);
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;
                    return DecodePeaks(GetBlob(reader, 0), GetBlob(reader, 1), numPeaks);
                }
            }
        }

        /// <summary>The <c>Modifications</c> rows of spectrum <paramref name="refId"/>, in the order written; empty without the table.</summary>
        public IReadOnlyList<BlibModification> ReadModifications(long refId)
        {
            var modifications = new List<BlibModification>();
            if (!HasTable<ModificationsColumn>())
                return modifications;
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {ModificationsColumn.position}, {ModificationsColumn.mass} FROM {BlibSchema.ModificationsTable.Name} " +
                       $@"WHERE {ModificationsColumn.RefSpectraID} = @id ORDER BY {ModificationsColumn.id}"))
            {
                command.Parameters.AddWithValue(@"@id", refId);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        modifications.Add(new BlibModification(reader.GetInt32(0), reader.GetDouble(1)));
                }
            }
            return modifications;
        }

        /// <summary>The <c>RefSpectraPeakAnnotations</c> rows of spectrum <paramref name="refId"/>, in the order written; empty without the table.</summary>
        public IReadOnlyList<BlibPeakAnnotation> ReadAnnotations(long refId)
        {
            var annotations = new List<BlibPeakAnnotation>();
            if (!HasTable<RefSpectraPeakAnnotationsColumn>())
                return annotations;
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {RefSpectraPeakAnnotationsColumn.peakIndex}, {RefSpectraPeakAnnotationsColumn.name}, {RefSpectraPeakAnnotationsColumn.charge}, " +
                       $@"{RefSpectraPeakAnnotationsColumn.mzTheoretical}, {RefSpectraPeakAnnotationsColumn.mzObserved}, {RefSpectraPeakAnnotationsColumn.formula}, " +
                       $@"{RefSpectraPeakAnnotationsColumn.inchiKey}, {RefSpectraPeakAnnotationsColumn.otherKeys}, {RefSpectraPeakAnnotationsColumn.adduct}, " +
                       $@"{RefSpectraPeakAnnotationsColumn.comment} FROM {BlibSchema.RefSpectraPeakAnnotationsTable.Name} " +
                       $@"WHERE {RefSpectraPeakAnnotationsColumn.RefSpectraID} = @id ORDER BY {RefSpectraPeakAnnotationsColumn.id}"))
            {
                command.Parameters.AddWithValue(@"@id", refId);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        annotations.Add(new BlibPeakAnnotation(reader.GetInt32(0), GetString(reader, 1), GetInt32(reader, 2) ?? 0,
                            reader.GetDouble(3), reader.GetDouble(4), GetString(reader, 5), GetString(reader, 6), GetString(reader, 7),
                            GetString(reader, 8), GetString(reader, 9)));
                    }
                }
            }
            return annotations;
        }

        /// <summary>
        /// The peaks of a spectrum <see cref="ReadSpectra(bool,int,int)"/> read with its blobs, or null for a
        /// spectrum without a peaks row (a null <see cref="BlibSpectrumRecord.MzBlob"/>).
        /// </summary>
        public static BlibPeaks DecodePeaks(BlibSpectrumRecord spectrum)
        {
            if (spectrum.MzBlob == null || spectrum.IntensityBlob == null)
                return null;
            return DecodePeaks(spectrum.MzBlob, spectrum.IntensityBlob, spectrum.NumPeaks);
        }

        /// <summary>The peaks of a <c>RefSpectraPeaks</c> row of <paramref name="numPeaks"/> peaks, through the decoders on <see cref="BlibWriter"/>.</summary>
        public static BlibPeaks DecodePeaks(byte[] mzBlob, byte[] intensityBlob, int numPeaks)
        {
            if (mzBlob == null || intensityBlob == null)
                return null;
            return new BlibPeaks(BlibWriter.DecodeMzs(mzBlob, numPeaks), BlibWriter.DecodeIntensities(intensityBlob, numPeaks));
        }

        public void Dispose()
        {
            if (_ownsConnection)
                _connection.Dispose();
        }

        private BlibLibraryInfo ReadInfo()
        {
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT {LibInfoColumn.libLSID}, {LibInfoColumn.createTime}, {LibInfoColumn.numSpecs}, {LibInfoColumn.majorVersion}, " +
                       $@"{LibInfoColumn.minorVersion} FROM {BlibSchema.LibInfoTable.Name}"))
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                    throw new InvalidDataException(@"The library has no LibInfo row");
                return new BlibLibraryInfo(GetString(reader, 0), GetString(reader, 1), GetInt32(reader, 2) ?? 0,
                    GetInt32(reader, 3) ?? 0, GetInt32(reader, 4) ?? 0);
            }
        }

        private static void ValidatePartition(int partitionCount, int partitionIndex)
        {
            if (partitionCount < 1)
                throw new ArgumentOutOfRangeException(nameof(partitionCount));
            if (partitionIndex < 0 || partitionIndex >= partitionCount)
                throw new ArgumentOutOfRangeException(nameof(partitionIndex));
        }

        /// <summary>The lowest and highest RefSpectra id, read once; (1, 0) when the table is empty.</summary>
        private (long Low, long High) IdSpan()
        {
            if (_idSpan.HasValue)
                return _idSpan.Value;
            using (var command = BlibSqlite.Command(_connection,
                       $@"SELECT MIN({RefSpectraColumn.id}), MAX({RefSpectraColumn.id}) FROM {BlibSchema.RefSpectraTable.Name}"))
            using (var reader = command.ExecuteReader())
            {
                _idSpan = reader.Read() && !reader.IsDBNull(0)
                    ? (reader.GetInt64(0), reader.GetInt64(1))
                    : (1L, 0L);
            }
            return _idSpan.Value;
        }

        private static string GetString(SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        private static double? GetDouble(SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
        }

        private static int? GetInt32(SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
        }

        private static long? GetInt64(SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
        }

        private static byte[] GetBlob(SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : (byte[])reader.GetValue(ordinal);
        }

        /// <summary>
        /// The conditions of a scan, joined by AND, with the values they compare to bound as
        /// parameters of the command (new parameter objects per command, since a deferred scan
        /// may be enumerated more than once); no conditions, no WHERE.
        /// </summary>
        private sealed class WhereClause
        {
            private readonly List<string> _conditions = new List<string>();
            private readonly List<KeyValuePair<string, object>> _parameters = new List<KeyValuePair<string, object>>();

            public void Add(string condition)
            {
                _conditions.Add(condition);
            }

            public void Add(string condition, string parameterName, object value)
            {
                _conditions.Add(condition);
                _parameters.Add(new KeyValuePair<string, object>(parameterName, value));
            }

            /// <summary>
            /// The rows whose <paramref name="idColumn"/> falls in partition <paramref name="partitionIndex"/>
            /// of the id <paramref name="span"/> cut into <paramref name="partitionCount"/> equal ranges: a
            /// range the rowid index serves, so a thread reads its own rows and no other's.
            /// </summary>
            public void AddPartition(string idColumn, (long Low, long High) span, int partitionCount, int partitionIndex)
            {
                long count = span.High - span.Low + 1;
                long from = span.Low + count * partitionIndex / partitionCount;
                long to = span.Low + count * (partitionIndex + 1) / partitionCount - 1;
                Add(string.Format(CultureInfo.InvariantCulture, @"{0} BETWEEN {1} AND {2}", idColumn, from, to));
            }

            public void AppendTo(StringBuilder sql)
            {
                if (_conditions.Count > 0)
                    sql.Append(@" WHERE ").Append(string.Join(@" AND ", _conditions));
            }

            public void Bind(SqliteCommand command)
            {
                foreach (var parameter in _parameters)
                    command.Parameters.AddWithValue(parameter.Key, parameter.Value);
            }
        }

        /// <summary>
        /// The columns of a table the reader knows, the members of <typeparamref name="TColumn"/>
        /// that are not replaced by another, with the ordinal each has in a SELECT of those the
        /// library has, or -1 for a column the library lacks, which reads as the record's
        /// default. A column a library of an older schema holds under a name the current column
        /// replaced (<see cref="SqliteColumnAttribute.ReplacedBy"/>) is read from that name
        /// (<see cref="Source"/>), as the current column.
        /// </summary>
        private abstract class KnownColumns<TColumn> where TColumn : struct, Enum
        {
            // Each indexed by the member's value: the enum's members are numbered from 0 in order.
            private readonly string[] _sources;
            private readonly int[] _ordinals;
            private readonly bool[] _fromReplaced;
            private readonly List<TColumn> _selected = new List<TColumn>();

            protected KnownColumns(SqliteTableSchema<TColumn> table)
            {
                var members = Enum.GetValues<TColumn>();
                _sources = new string[members.Length];
                _ordinals = new int[members.Length];
                _fromReplaced = new bool[members.Length];
                foreach (var member in members)
                {
                    int index = Index(member);
                    _ordinals[index] = -1;
                    if (SqliteTableSchema<TColumn>.Declaration(member).ReplacedBy != null)
                        continue;
                    string source = table.SourceOf(member);
                    if (source == null)
                        continue;
                    _sources[index] = source;
                    _fromReplaced[index] = source != member.ToString();
                    _ordinals[index] = _selected.Count;
                    _selected.Add(member);
                }
            }

            /// <summary>The columns the library has, which the SELECT lists.</summary>
            public int Count
            {
                get { return _selected.Count; }
            }

            /// <summary>
            /// The comma-separated columns the library has, each under <paramref name="prefix"/>
            /// (a table alias with its dot); one read from a replaced name is aliased to its current one.
            /// </summary>
            public string SelectList(string prefix)
            {
                var list = new StringBuilder();
                foreach (var column in _selected)
                {
                    if (list.Length > 0)
                        list.Append(@", ");
                    list.Append(prefix).Append(Source(column));
                    if (FromReplaced(column))
                        list.Append(@" AS ").Append(column);
                }
                return list.ToString();
            }

            /// <summary>Whether the library has <paramref name="column"/>, under its name or one it replaced.</summary>
            public bool Has(TColumn column)
            {
                return _ordinals[Index(column)] >= 0;
            }

            /// <summary>The library's column read for <paramref name="column"/>: its name, one it replaced, or null when the library lacks it.</summary>
            public string Source(TColumn column)
            {
                return _sources[Index(column)];
            }

            protected int Ordinal(TColumn column)
            {
                return _ordinals[Index(column)];
            }

            /// <summary>Whether <paramref name="column"/> is read from a name it replaced.</summary>
            protected bool FromReplaced(TColumn column)
            {
                return _fromReplaced[Index(column)];
            }

            private static int Index(TColumn column)
            {
                return Unsafe.As<TColumn, int>(ref column);
            }

            protected string Text(SqliteDataReader reader, TColumn column)
            {
                return GetString(reader, Ordinal(column));
            }

            protected double? Real(SqliteDataReader reader, TColumn column)
            {
                return GetDouble(reader, Ordinal(column));
            }

            protected int? Integer(SqliteDataReader reader, TColumn column)
            {
                return GetInt32(reader, Ordinal(column));
            }

            protected long? Integer64(SqliteDataReader reader, TColumn column)
            {
                return GetInt64(reader, Ordinal(column));
            }

            /// <summary>
            /// The ion mobility of a row read from the replaced columns: a drift time where the
            /// library has no <c>ionMobilityType</c> to say (schemas 4 and 5); in schemas 2 and 3
            /// <c>ionMobilityValue</c> held a drift time or a CCS, told apart by a type of that
            /// schema's own (1 drift time, 2 CCS), so only the drift time is an ion mobility and
            /// the CCS is returned as one when <paramref name="ccsFromValue"/> says so, which
            /// BlibFilter never did and Skyline always has.
            /// </summary>
            protected static void ReadLegacyIonMobility(string source, bool hasType, bool ccsFromValue,
                ref double? ionMobility, ref int ionMobilityType, ref double? collisionalCrossSection)
            {
                if (source == null)
                    return;
                if (!hasType)
                {
                    if (ionMobility.HasValue)
                        ionMobilityType = BlibWriter.ION_MOBILITY_TYPE_DRIFT_TIME;
                    return;
                }
                if (source != nameof(RefSpectraColumn.ionMobilityValue) || ionMobilityType == BlibWriter.ION_MOBILITY_TYPE_DRIFT_TIME)
                    return;
                // The schema-3 type codes are not the current ones: 2 was a CCS.
                if (ccsFromValue && ionMobilityType == 2 && ionMobility.HasValue)
                    collisionalCrossSection = ionMobility;
                ionMobility = null;
                ionMobilityType = BlibWriter.ION_MOBILITY_TYPE_NONE;
            }
        }

        /// <summary>
        /// The <c>RefSpectra</c> columns of <see cref="RefSpectraColumn"/>, the optional ones
        /// included. A NULL in a column the library has reads as null, or as 0 in a column the
        /// record holds as a plain number. The ion mobility columns of the schemas before
        /// <see cref="BlibSchema.MinVersionImsUnits"/> read as the current ones.
        /// </summary>
        private sealed class SpectrumColumns : KnownColumns<RefSpectraColumn>
        {
            public SpectrumColumns(SqliteTableSchema<RefSpectraColumn> table)
                : base(table)
            {
                if (!Has(RefSpectraColumn.id))
                    throw new InvalidDataException(@"The library has no RefSpectra table");
            }

            /// <summary>
            /// The ORDER BY that brings the spectra of one precursor together, for a scan that
            /// groups them: the modified sequence, then the small-molecule identity where the
            /// library has those columns, then the charge and adduct; within a precursor, the
            /// spectrum's own columns in a fixed order, so the order of a group's members is a
            /// property of their values and not of the file. BlibFilter has always sorted this way.
            /// </summary>
            public string PrecursorOrder(string prefix)
            {
                var columns = new List<RefSpectraColumn> { RefSpectraColumn.peptideModSeq };
                bool smallMolecules = Has(RefSpectraColumn.inchiKey);
                if (smallMolecules)
                {
                    columns.AddRange(new[]
                    {
                        RefSpectraColumn.moleculeName, RefSpectraColumn.chemicalFormula, RefSpectraColumn.inchiKey, RefSpectraColumn.otherKeys,
                    });
                }
                columns.Add(RefSpectraColumn.precursorCharge);
                if (smallMolecules)
                    columns.Add(RefSpectraColumn.precursorAdduct);
                columns.AddRange(new[]
                {
                    RefSpectraColumn.SpecIDinFile, RefSpectraColumn.retentionTime, RefSpectraColumn.ionMobility,
                    RefSpectraColumn.collisionalCrossSectionSqA, RefSpectraColumn.ionMobilityHighEnergyOffset, RefSpectraColumn.startTime,
                    RefSpectraColumn.endTime, RefSpectraColumn.totalIonCurrent,
                });
                return string.Join(@", ", columns.Where(Has).Select(column => prefix + Source(column)));
            }

            public BlibSpectrumRecord Read(SqliteDataReader reader)
            {
                var spectrum = new BlibSpectrumRecord { Id = reader.GetInt64(Ordinal(RefSpectraColumn.id)) };
                if (Has(RefSpectraColumn.peptideSeq))
                    spectrum.PeptideSeq = Text(reader, RefSpectraColumn.peptideSeq);
                if (Has(RefSpectraColumn.precursorMZ))
                    spectrum.PrecursorMz = Real(reader, RefSpectraColumn.precursorMZ) ?? 0;
                if (Has(RefSpectraColumn.precursorCharge))
                    spectrum.PrecursorCharge = Integer(reader, RefSpectraColumn.precursorCharge) ?? 0;
                if (Has(RefSpectraColumn.peptideModSeq))
                    spectrum.PeptideModSeq = Text(reader, RefSpectraColumn.peptideModSeq);
                if (Has(RefSpectraColumn.prevAA))
                    spectrum.PrevAA = Text(reader, RefSpectraColumn.prevAA);
                if (Has(RefSpectraColumn.nextAA))
                    spectrum.NextAA = Text(reader, RefSpectraColumn.nextAA);
                if (Has(RefSpectraColumn.copies))
                    spectrum.Copies = Integer(reader, RefSpectraColumn.copies) ?? 0;
                if (Has(RefSpectraColumn.numPeaks))
                    spectrum.NumPeaks = Integer(reader, RefSpectraColumn.numPeaks) ?? 0;
                if (Has(RefSpectraColumn.ionMobility))
                    spectrum.IonMobility = Real(reader, RefSpectraColumn.ionMobility);
                if (Has(RefSpectraColumn.collisionalCrossSectionSqA))
                    spectrum.CollisionalCrossSectionSqA = Real(reader, RefSpectraColumn.collisionalCrossSectionSqA);
                if (Has(RefSpectraColumn.ionMobilityHighEnergyOffset))
                    spectrum.IonMobilityHighEnergyOffset = Real(reader, RefSpectraColumn.ionMobilityHighEnergyOffset);
                if (Has(RefSpectraColumn.ionMobilityType))
                    spectrum.IonMobilityType = Integer(reader, RefSpectraColumn.ionMobilityType) ?? BlibWriter.ION_MOBILITY_TYPE_NONE;
                if (FromReplaced(RefSpectraColumn.ionMobility))
                {
                    // Only the drift time of a schema-3 row is an ion mobility, as BlibFilter has always read it.
                    double? ionMobility = spectrum.IonMobility, ccs = spectrum.CollisionalCrossSectionSqA;
                    int ionMobilityType = spectrum.IonMobilityType;
                    ReadLegacyIonMobility(Source(RefSpectraColumn.ionMobility), Has(RefSpectraColumn.ionMobilityType), false,
                        ref ionMobility, ref ionMobilityType, ref ccs);
                    spectrum.IonMobility = ionMobility;
                    spectrum.IonMobilityType = ionMobilityType;
                    spectrum.CollisionalCrossSectionSqA = ccs;
                }
                if (Has(RefSpectraColumn.retentionTime))
                    spectrum.RetentionTime = Real(reader, RefSpectraColumn.retentionTime);
                if (Has(RefSpectraColumn.startTime))
                    spectrum.StartTime = Real(reader, RefSpectraColumn.startTime);
                if (Has(RefSpectraColumn.endTime))
                    spectrum.EndTime = Real(reader, RefSpectraColumn.endTime);
                if (Has(RefSpectraColumn.totalIonCurrent))
                    spectrum.TotalIonCurrent = Real(reader, RefSpectraColumn.totalIonCurrent);
                if (Has(RefSpectraColumn.moleculeName))
                    spectrum.MoleculeName = Text(reader, RefSpectraColumn.moleculeName);
                if (Has(RefSpectraColumn.chemicalFormula))
                    spectrum.ChemicalFormula = Text(reader, RefSpectraColumn.chemicalFormula);
                if (Has(RefSpectraColumn.precursorAdduct))
                    spectrum.PrecursorAdduct = Text(reader, RefSpectraColumn.precursorAdduct);
                if (Has(RefSpectraColumn.inchiKey))
                    spectrum.InchiKey = Text(reader, RefSpectraColumn.inchiKey);
                if (Has(RefSpectraColumn.otherKeys))
                    spectrum.OtherKeys = Text(reader, RefSpectraColumn.otherKeys);
                if (Has(RefSpectraColumn.fileID))
                    spectrum.FileId = Integer64(reader, RefSpectraColumn.fileID) ?? 0;
                if (Has(RefSpectraColumn.SpecIDinFile))
                    spectrum.SpecIdInFile = Text(reader, RefSpectraColumn.SpecIDinFile);
                if (Has(RefSpectraColumn.score))
                    spectrum.Score = Real(reader, RefSpectraColumn.score) ?? 0;
                if (Has(RefSpectraColumn.scoreType))
                    spectrum.ScoreType = Integer(reader, RefSpectraColumn.scoreType) ?? BlibWriter.SCORE_TYPE_UNKNOWN;
                if (Has(RefSpectraColumn.PrecursorQValue))
                    spectrum.PrecursorQValue = Real(reader, RefSpectraColumn.PrecursorQValue);
                if (Has(RefSpectraColumn.PrecursorPep))
                    spectrum.PrecursorPep = Real(reader, RefSpectraColumn.PrecursorPep);
                if (Has(RefSpectraColumn.PeptideQValue))
                    spectrum.PeptideQValue = Real(reader, RefSpectraColumn.PeptideQValue);
                if (Has(RefSpectraColumn.PeptidePep))
                    spectrum.PeptidePep = Real(reader, RefSpectraColumn.PeptidePep);
                return spectrum;
            }
        }

        /// <summary>
        /// The <c>RetentionTimes</c> columns of <see cref="RetentionTimesColumn"/>. The ion
        /// mobility columns of the schemas before <see cref="BlibSchema.MinVersionImsUnits"/>
        /// read as the current ones, a schema-3 CCS included, as Skyline has always read its
        /// libraries' observations.
        /// </summary>
        private sealed class RetentionTimeColumns : KnownColumns<RetentionTimesColumn>
        {
            public RetentionTimeColumns(SqliteTableSchema<RetentionTimesColumn> table)
                : base(table)
            {
            }

            public BlibRetentionTimeRecord Read(SqliteDataReader reader)
            {
                var row = new BlibRetentionTimeRecord { RefSpectraId = Integer64(reader, RetentionTimesColumn.RefSpectraID) ?? 0 };
                if (Has(RetentionTimesColumn.RedundantRefSpectraID))
                    row.RedundantRefSpectraId = Integer64(reader, RetentionTimesColumn.RedundantRefSpectraID) ?? 0;
                if (Has(RetentionTimesColumn.SpectrumSourceID))
                    row.SpectrumSourceId = Integer64(reader, RetentionTimesColumn.SpectrumSourceID);
                if (Has(RetentionTimesColumn.ionMobility))
                    row.IonMobility = Real(reader, RetentionTimesColumn.ionMobility);
                if (Has(RetentionTimesColumn.collisionalCrossSectionSqA))
                    row.CollisionalCrossSectionSqA = Real(reader, RetentionTimesColumn.collisionalCrossSectionSqA);
                if (Has(RetentionTimesColumn.ionMobilityHighEnergyOffset))
                    row.IonMobilityHighEnergyOffset = Real(reader, RetentionTimesColumn.ionMobilityHighEnergyOffset);
                if (Has(RetentionTimesColumn.ionMobilityType))
                    row.IonMobilityType = Integer(reader, RetentionTimesColumn.ionMobilityType) ?? BlibWriter.ION_MOBILITY_TYPE_NONE;
                if (FromReplaced(RetentionTimesColumn.ionMobility))
                {
                    double? ionMobility = row.IonMobility, ccs = row.CollisionalCrossSectionSqA;
                    int ionMobilityType = row.IonMobilityType;
                    ReadLegacyIonMobility(Source(RetentionTimesColumn.ionMobility), Has(RetentionTimesColumn.ionMobilityType), true,
                        ref ionMobility, ref ionMobilityType, ref ccs);
                    row.IonMobility = ionMobility;
                    row.IonMobilityType = ionMobilityType;
                    row.CollisionalCrossSectionSqA = ccs;
                }
                if (Has(RetentionTimesColumn.retentionTime))
                    row.RetentionTime = Real(reader, RetentionTimesColumn.retentionTime);
                if (Has(RetentionTimesColumn.startTime))
                    row.StartTime = Real(reader, RetentionTimesColumn.startTime);
                if (Has(RetentionTimesColumn.endTime))
                    row.EndTime = Real(reader, RetentionTimesColumn.endTime);
                if (Has(RetentionTimesColumn.score))
                    row.Score = Real(reader, RetentionTimesColumn.score);
                if (Has(RetentionTimesColumn.bestSpectrum))
                    row.BestSpectrum = (Integer(reader, RetentionTimesColumn.bestSpectrum) ?? 0) != 0;
                return row;
            }
        }
    }

    /// <summary>
    /// The <c>RefSpectra</c> rows a scan returns
    /// (<see cref="BlibReader.ReadSpectra(bool,BlibSpectrumFilter,int,int)"/>): each bound
    /// that is set narrows the scan in its SQL, inclusively, and one left null does not apply.
    /// </summary>
    public sealed class BlibSpectrumFilter
    {
        public double? MinPrecursorMz { get; set; }
        public double? MaxPrecursorMz { get; set; }
        public int? MinPrecursorCharge { get; set; }
        public int? MaxPrecursorCharge { get; set; }
        /// <summary>The fewest peaks (<c>RefSpectra.numPeaks</c>) a row may have.</summary>
        public int? MinNumPeaks { get; set; }
        /// <summary>
        /// Only rows with a <c>RefSpectraPeaks</c> row, the join becoming inner, as BiblioSpec's
        /// own tools select a library's spectra; none in a library without the table.
        /// </summary>
        public bool RequirePeaksRow { get; set; }
    }
}
