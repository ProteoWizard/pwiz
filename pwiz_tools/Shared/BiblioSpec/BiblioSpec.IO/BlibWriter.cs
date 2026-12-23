/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;
using pwiz.Common.SystemUtil;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// Writes a BiblioSpec <c>.blib</c> (schema <see cref="BlibSchema.CurrentMinorVersion"/>)
    /// that Skyline, Osprey and CarafeSharp read: the tables of <see cref="BlibSchema"/>, one
    /// <see cref="BlibSpectrumRecord"/> per <c>RefSpectra</c> row with its peaks, annotations,
    /// modifications and proteins, one <c>RetentionTimes</c> row per observation, the
    /// <c>LibMetadata</c> rows about the library as a whole (<see cref="BlibMetadata"/>), and
    /// whatever tables the writing tool keeps beside them (<see cref="IBlibExtensionTables"/>).
    /// BiblioSpec's own BlibBuild and BlibFilter, Osprey's search output and CarafeSharp's
    /// predicted libraries are written through it, so a library any of them writes is the same
    /// database for every reader.
    ///
    /// <para>The constructor starts a new non-redundant library with every table. BiblioSpec
    /// takes the longer way in through <see cref="Open"/>: the database with no schema yet, so
    /// that it can attach its input libraries first (a filtered library's LSID comes from the
    /// redundant one) and then <see cref="CreateSchema"/>; or, when appending, the library it
    /// is adding to, written in place. A redundant library has no <c>RetentionTimes</c> table
    /// and a library carries <c>LibMetadata</c> once something is recorded in it.</para>
    ///
    /// <para>A new library is written to a <see cref="SimpleFileSaver"/> temp beside
    /// <c>path</c> and moved over the final name by <see cref="Complete"/>, so
    /// until then any library already there is left as it is, and a run that stops short
    /// leaves no half-written library. An appended library is written in place, as BiblioSpec
    /// has always appended: its own rollback journal covers a run that stops short, and a copy
    /// of a redundant library of some gigabytes to add one more file's spectra is not worth
    /// what it would buy. Peak blobs are little-endian float64 m/z and float32
    /// intensity, zlib-compressed (Ionic.Zlib level 6, stock zlib's bytes, as Skyline's own
    /// writer does) only when that is smaller - the BiblioSpec reader's test for compression.
    /// Row ids are SQLite's autoincrement ids, in insertion order.</para>
    /// </summary>
    public sealed class BlibWriter : IDisposable
    {
        /// <summary>The library revision a new library gets (<c>LibInfo.majorVersion</c>) unless <see cref="SetRevision"/> says otherwise.</summary>
        public const int MAJOR_VERSION = 1;

        /// <summary><c>ScoreTypes</c> ids: a spectrum without a score, and a generic q-value.</summary>
        public const int SCORE_TYPE_UNKNOWN = 0;
        public const int SCORE_TYPE_GENERIC_QVALUE = 19;

        /// <summary><c>SpectrumSourceFiles.workflowType</c>: 0 for DDA, 1 for DIA.</summary>
        public const int WORKFLOW_TYPE_DDA = 0;
        public const int WORKFLOW_TYPE_DIA = 1;

        /// <summary><c>IonMobilityTypes</c> ids.</summary>
        public const int ION_MOBILITY_TYPE_NONE = 0;
        public const int ION_MOBILITY_TYPE_DRIFT_TIME = 1;
        public const int ION_MOBILITY_TYPE_INVERSE_K0 = 2;
        public const int ION_MOBILITY_TYPE_COMPENSATION_VOLTAGE = 3;

        /// <summary>
        /// The most annotation rows one INSERT takes; a spectrum with more peaks takes several.
        /// Each row binds 10 variables and the spectrum id 1 more, so 99 rows bind 991: under
        /// 999, SQLite's SQLITE_MAX_VARIABLE_NUMBER before 3.32, let alone the 32766 of the
        /// SQLite bundled with Microsoft.Data.Sqlite.
        /// </summary>
        public const int MAX_ANNOTATIONS_PER_INSERT = 99;

        /// <summary>The <c>SpectrumSourceFiles</c> row for spectra whose source the library does not record.</summary>
        public const string UNKNOWN_SOURCE_FILE = @"UNKNOWN";

        // The RefSpectra columns the spectrum INSERT names, after the id, with their types.
        private static readonly string[] SPECTRUM_COLUMNS =
        {
            @"peptideSeq", @"precursorMZ", @"precursorCharge", @"peptideModSeq", @"prevAA", @"nextAA", @"copies", @"numPeaks",
            @"ionMobility", @"collisionalCrossSectionSqA", @"ionMobilityHighEnergyOffset", @"ionMobilityType", @"retentionTime",
            @"startTime", @"endTime", @"totalIonCurrent", @"moleculeName", @"chemicalFormula", @"precursorAdduct", @"inchiKey",
            @"otherKeys", @"fileID", @"SpecIDinFile", @"score", @"scoreType",
        };

        private static readonly DbType[] SPECTRUM_COLUMN_TYPES =
        {
            DbType.String, DbType.Double, DbType.Int32, DbType.String, DbType.String, DbType.String, DbType.Int32, DbType.Int32,
            DbType.Double, DbType.Double, DbType.Double, DbType.Int32, DbType.Double, DbType.Double, DbType.Double, DbType.Double,
            DbType.String, DbType.String, DbType.String, DbType.String, DbType.String, DbType.Int64, DbType.String, DbType.Double,
            DbType.Int32,
        };

        // The RefSpectra columns added since the first schema, with the types UpgradeSchema adds
        // them as; the small-molecule columns come from BlibSchema.SmallMoleculeColumns.
        private static readonly (string Name, string Type)[] UPGRADE_REF_SPECTRA_COLUMNS =
        {
            (@"retentionTime", @"REAL"), (@"startTime", @"REAL"), (@"endTime", @"REAL"), (@"fileID", @"INTEGER"),
            (@"SpecIDinFile", @"VARCHAR(256)"), (@"score", @"REAL"), (@"scoreType", @"TINYINT"),
            (@"collisionalCrossSectionSqA", @"REAL"), (@"ionMobility", @"REAL"), (@"ionMobilityHighEnergyOffset", @"REAL"),
            (@"ionMobilityType", @"TINYINT"), (@"totalIonCurrent", @"REAL"),
        };

        /// <summary>
        /// Indexes on the per-spectrum tables beyond BiblioSpec's own, so a reader that walks a
        /// spectrum's rows by RefSpectraID does not scan the table; each with the table it is
        /// on, since a redundant library has no RetentionTimes.
        /// </summary>
        private static readonly (string Table, string Name, string Statement)[] EXTRA_INDEXES =
        {
            (BlibSchema.TABLE_REF_SPECTRA_PROTEINS, @"idxRefIdProteins", @"CREATE INDEX idxRefIdProteins ON RefSpectraProteins (RefSpectraId)"),
            (BlibSchema.TABLE_MODIFICATIONS, @"idxRefIdModifications", @"CREATE INDEX idxRefIdModifications ON Modifications (RefSpectraID)"),
            (BlibSchema.TABLE_RETENTION_TIMES, @"idxRefIdRetentionTimes", @"CREATE INDEX idxRefIdRetentionTimes ON RetentionTimes (RefSpectraID)"),
        };

        // The temp a new library is written to; null for a library appended to in place.
        private readonly SimpleFileSaver _file;
        private readonly string _path;
        private IBlibExtensionTables _extensions;
        private readonly Dictionary<string, long> _proteinIds = new Dictionary<string, long>(StringComparer.Ordinal);
        // The Proteins rows written or filled with an optional value, so AddProtein fills a row at most once.
        private readonly HashSet<long> _proteinIdsWithValues = new HashSet<long>();
        // The INSERT of n annotation rows at index n, prepared when first needed.
        private readonly AnnotationInsert[] _insertAnnotations = new AnnotationInsert[MAX_ANNOTATIONS_PER_INSERT + 1];
        private SqliteConnection _connection;
        private SqliteTransaction _batch;
        // Prepared on the first row written, once the schema exists.
        private PreparedInsert _insertSpectrum;
        // The same INSERT naming the id, for a copy that keeps the source library's ids.
        private PreparedInsert _insertSpectrumWithId;
        private PreparedInsert _insertPeaks;
        private PreparedInsert _insertModification;
        private PreparedInsert _insertProtein;
        // The UPDATE filling a protein row's NULL optional values; null while the library has no Proteins column to fill.
        private PreparedInsert _updateProtein;
        private PreparedInsert _insertSpectrumProtein;
        // The optional columns the library has (BlibSchema.OptionalRefSpectraColumns and
        // OptionalProteinsColumns): added by AddOptionalColumn, or found in an appended library.
        // The spectrum and protein inserts list them after the standard columns.
        private readonly List<BlibOptionalColumn> _optionalSpectrumColumns = new List<BlibOptionalColumn>();
        private readonly List<BlibOptionalColumn> _optionalProteinColumns = new List<BlibOptionalColumn>();
        // Prepared, with its table created, by EnsureRetentionTimes: a redundant library has none.
        private PreparedInsert _insertRetentionTime;
        // Prepared, with its table created, on the first AddMetadata.
        private PreparedInsert _insertMetadata;
        // Prepared, with its table created, on the first AddDecoyPair: a library without
        // supplied decoys has no DecoyPairs table.
        private PreparedInsert _insertDecoyPair;
        private int _spectrumCount;
        private int _revision = MAJOR_VERSION;
        // An appended library's LibInfo.majorVersion, read at open; null for a new library.
        private int? _existingRevision;
        // The SpectrumSourceFiles row named UNKNOWN, once a spectrum without a source needed it.
        private long? _unknownSourceFileId;

        /// <summary>
        /// Starts the non-redundant library that <see cref="Complete"/> writes to
        /// <paramref name="path"/>, with every table. <paramref name="libraryName"/> names it in
        /// <c>LibInfo</c> (the file name by default), and <paramref name="extensions"/>, when
        /// given, adds the writing tool's own tables before any row is written.
        /// </summary>
        public BlibWriter(string path, string libraryName = null, IBlibExtensionTables extensions = null)
            : this(path, false)
        {
            _extensions = extensions;
            try
            {
                CreateSchema(BlibSchema.NonRedundantLsid(libraryName ?? Path.GetFileName(path)));
                EnsureRetentionTimes();
                EnsureMetadata();
                _extensions?.CreateTables(_connection);
                EnsurePrepared();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private BlibWriter(string path, bool append)
        {
            _path = Path.GetFullPath(path);
            _file = append ? null : new SimpleFileSaver(path);
            try
            {
                _connection = new SqliteConnection(BlibSqlite.ConnectionString(TempPath, false));
                _connection.Open();
                // No sync per transaction, as BiblioSpec has always written. A new library is a
                // temp until Complete moves it into place, so a crash loses nothing durable and
                // there is no journal to replay either; an appended library keeps its rollback
                // journal, which is what makes writing it in place safe.
                Execute(@"PRAGMA synchronous=OFF");
                // The sort of an index creation and the temp tables of a bulk copy stay in memory.
                Execute(@"PRAGMA temp_store=MEMORY");
                if (!append)
                    Execute(@"PRAGMA journal_mode=MEMORY");
                // A library opened in place may be a file of another tool's tables with no
                // library in it yet (Skyline adds its iRT table before the library); the schema
                // comes with CreateSchema then.
                if (append && TableExists(BlibSchema.TABLE_REF_SPECTRA))
                {
                    _spectrumCount = (int)Scalar(@"SELECT COUNT(*) FROM RefSpectra");
                    _existingRevision = (int)Scalar(@"SELECT IFNULL(MAX(majorVersion), 0) FROM LibInfo");
                    LoadProteinIds();
                    LoadOptionalColumns();
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// Starts a new library under an LSID of the caller's own, as Skyline names the library it
        /// minimizes from another (the source library's authority and name, with a GUID) and its
        /// redundant companion (<c>:redundant:</c> in place of <c>:nr:</c>): every table, as the
        /// constructor creates them, except that a <paramref name="redundant"/> library gets no
        /// <c>RetentionTimes</c> table, every spectrum there being its own observation. With
        /// <paramref name="inPlace"/> the library is written into the file at <paramref name="path"/>
        /// as it stands, the format's own tables dropped and made anew and any other tool's
        /// tables left as they are, where Skyline's NHibernate writer did the same: a document
        /// library gets its iRT table before its spectra. Without it, as a new file moved over
        /// the path by <see cref="Complete"/>.
        /// </summary>
        public static BlibWriter Create(string path, string lsid, bool redundant = false, bool inPlace = false)
        {
            if (string.IsNullOrEmpty(lsid))
                throw new ArgumentException(@"A library needs an LSID", nameof(lsid));
            var writer = new BlibWriter(path, inPlace);
            try
            {
                if (inPlace)
                    writer.DropFormatTables();
                writer.CreateSchema(lsid);
                if (!redundant)
                    writer.EnsureRetentionTimes();
                writer.EnsureMetadata();
                writer.EnsurePrepared();
            }
            catch
            {
                writer.Dispose();
                throw;
            }
            return writer;
        }

        /// <summary>
        /// Opens the library BiblioSpec's BlibBuild or BlibFilter writes to <paramref name="path"/>
        /// without a schema, for the tool to attach its input libraries to
        /// <see cref="Connection"/> and then <see cref="CreateSchema"/>, with
        /// <see cref="Complete"/> moving the result over <paramref name="path"/>; or, with
        /// <paramref name="append"/>, the library at <paramref name="path"/> itself, schema and
        /// rows included, for the tool to add to in place (it brings a library of an older schema
        /// up to date itself, and drops the indexes with <see cref="DropIndexes"/> before the bulk
        /// inserts).
        /// </summary>
        public static BlibWriter Open(string path, bool append)
        {
            return new BlibWriter(path, append);
        }

        /// <summary>
        /// The database being written, for the writing tool's own tables and for BiblioSpec's
        /// transfers between an attached library and this one. Rows written through it inside
        /// <see cref="BeginBatch"/> / <see cref="CommitBatch"/> commit with the batch.
        /// </summary>
        public SqliteConnection Connection
        {
            get { return _connection; }
        }

        /// <summary>The file being written: the temp <see cref="Complete"/> moves over the final name, or the library itself when appending.</summary>
        public string TempPath
        {
            get { return _file != null ? _file.SafeName : _path; }
        }

        /// <summary>
        /// <c>RefSpectra</c> rows so far, those of an appended library included; the next spectrum
        /// written without an id of its own gets this plus one as its id.
        /// </summary>
        public int SpectrumCount
        {
            get { return _spectrumCount; }
        }

        /// <summary>
        /// An appended library's revision (<c>LibInfo.majorVersion</c>) as it was opened, for the
        /// tool to count up from (<see cref="SetRevision"/>); null for a new library.
        /// </summary>
        public int? ExistingRevision
        {
            get { return _existingRevision; }
        }

        /// <summary>
        /// Sets SQLite's page cache for this connection to <paramref name="megabytes"/>, for a
        /// bulk write; the default is a few megabytes.
        /// </summary>
        public void SetCacheSize(int megabytes)
        {
            if (megabytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(megabytes));
            // A negative cache_size is a size in KiB rather than in pages.
            Execute(@"PRAGMA cache_size=" + (-megabytes * 1024L).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Brings an appended library of an older schema up to the current one, as BiblioSpec has
        /// always done before adding to a library: the tables it lacks are created with their
        /// seed rows, the <c>RefSpectra</c> and <c>SpectrumSourceFiles</c> columns it lacks are
        /// added, a spectrum without a source file is given the UNKNOWN one, and a spectrum
        /// without a score type the unknown type.
        /// </summary>
        public void UpgradeSchema()
        {
            if (!TableExists(BlibSchema.TABLE_REF_SPECTRA))
                throw new InvalidOperationException(@"The library has no RefSpectra table");
            if (!TableExists(BlibSchema.TABLE_SPECTRUM_SOURCE_FILES))
                Execute(BlibSchema.CreateSpectrumSourceFiles);
            if (!TableExists(BlibSchema.TABLE_SCORE_TYPES))
            {
                Execute(BlibSchema.CreateScoreTypes);
                SeedScoreTypes();
            }
            if (!TableExists(BlibSchema.TABLE_ION_MOBILITY_TYPES))
            {
                Execute(BlibSchema.CreateIonMobilityTypes);
                SeedIonMobilityTypes();
            }
            if (!TableExists(BlibSchema.TABLE_REF_SPECTRA_PEAK_ANNOTATIONS))
                Execute(BlibSchema.CreateRefSpectraPeakAnnotations);
            if (!TableExists(BlibSchema.TABLE_PROTEINS))
                Execute(BlibSchema.CreateProteins);
            if (!TableExists(BlibSchema.TABLE_REF_SPECTRA_PROTEINS))
                Execute(BlibSchema.CreateRefSpectraProteins);

            var spectrumColumns = BlibSqlite.ColumnNames(_connection, BlibSchema.TABLE_REF_SPECTRA);
            foreach (var (name, type) in UPGRADE_REF_SPECTRA_COLUMNS)
            {
                if (!spectrumColumns.Contains(name))
                    Execute(@"ALTER TABLE " + BlibSchema.TABLE_REF_SPECTRA + @" ADD " + name + @" " + type);
            }
            foreach (var column in BlibSchema.SmallMoleculeColumns)
            {
                if (!spectrumColumns.Contains(column.Name))
                    Execute(@"ALTER TABLE " + BlibSchema.TABLE_REF_SPECTRA + @" ADD " + column.Name + @" VARCHAR(128)");
            }
            // The ion mobility values a library of an earlier schema holds under the earlier column
            // names move to the current columns, which a reader prefers once they exist.
            if (!spectrumColumns.Contains(@"ionMobility"))
            {
                if (spectrumColumns.Contains(@"driftTimeMsec"))
                {
                    Execute(@"UPDATE RefSpectra SET ionMobility = driftTimeMsec, ionMobilityType = " +
                            ION_MOBILITY_TYPE_DRIFT_TIME.ToString(CultureInfo.InvariantCulture) + @" WHERE driftTimeMsec IS NOT NULL AND driftTimeMsec != 0");
                }
                else if (spectrumColumns.Contains(@"ionMobilityValue") && spectrumColumns.Contains(@"ionMobilityType"))
                {
                    // Schema 3 told a drift time from a CCS by the type; only the drift time is an ion mobility.
                    Execute(@"UPDATE RefSpectra SET ionMobility = ionMobilityValue WHERE ionMobilityType = " +
                            ION_MOBILITY_TYPE_DRIFT_TIME.ToString(CultureInfo.InvariantCulture));
                }
                Execute(@"UPDATE RefSpectra SET ionMobilityType = " + ION_MOBILITY_TYPE_NONE.ToString(CultureInfo.InvariantCulture) +
                        @" WHERE ionMobilityType IS NULL");
            }
            if (!spectrumColumns.Contains(@"ionMobilityHighEnergyOffset"))
            {
                foreach (string legacy in new[] { @"driftTimeHighEnergyOffsetMsec", @"ionMobilityHighEnergyDriftTimeOffsetMsec" })
                {
                    if (spectrumColumns.Contains(legacy))
                        Execute(@"UPDATE RefSpectra SET ionMobilityHighEnergyOffset = " + legacy + @" WHERE " + legacy + @" IS NOT NULL");
                }
            }
            var fileColumns = BlibSqlite.ColumnNames(_connection, BlibSchema.TABLE_SPECTRUM_SOURCE_FILES);
            if (!fileColumns.Contains(@"idFileName"))
                Execute(@"ALTER TABLE " + BlibSchema.TABLE_SPECTRUM_SOURCE_FILES + @" ADD COLUMN idFileName TEXT");
            if (!fileColumns.Contains(@"cutoffScore"))
                Execute(@"ALTER TABLE " + BlibSchema.TABLE_SPECTRUM_SOURCE_FILES + @" ADD COLUMN cutoffScore REAL");
            if (!fileColumns.Contains(@"workflowType"))
            {
                Execute(@"ALTER TABLE " + BlibSchema.TABLE_SPECTRUM_SOURCE_FILES + @" ADD COLUMN workflowType TINYINT");
                Execute(@"UPDATE SpectrumSourceFiles SET workflowType = " + WORKFLOW_TYPE_DDA.ToString(CultureInfo.InvariantCulture));
            }
            if (Scalar(@"SELECT COUNT(*) FROM RefSpectra WHERE fileID IS NULL") > 0)
            {
                Execute(@"UPDATE RefSpectra SET fileID = " + EnsureUnknownSourceFile().ToString(CultureInfo.InvariantCulture) +
                        @" WHERE fileID IS NULL");
            }
            Execute(@"UPDATE RefSpectra SET scoreType = " + SCORE_TYPE_UNKNOWN.ToString(CultureInfo.InvariantCulture) +
                    @" WHERE scoreType IS NULL");
            LoadOptionalColumns();
            ResetPrepared();
        }

        /// <summary>
        /// The id of the <c>SpectrumSourceFiles</c> row named <c>UNKNOWN</c>, for a spectrum
        /// whose source the library does not record, added on first use with no cutoff.
        /// </summary>
        public long EnsureUnknownSourceFile()
        {
            if (_unknownSourceFileId.HasValue)
                return _unknownSourceFileId.Value;
            if (TryFindSourceFile(UNKNOWN_SOURCE_FILE, out long id, out _))
                _unknownSourceFileId = id;
            else
                _unknownSourceFileId = AddSourceFile(UNKNOWN_SOURCE_FILE, null, -1, WORKFLOW_TYPE_DDA);
            return _unknownSourceFileId.Value;
        }

        /// <summary>
        /// Finds the <c>SpectrumSourceFiles</c> row named <paramref name="fileName"/>, with its
        /// cutoff score; false when the library has none.
        /// </summary>
        public bool TryFindSourceFile(string fileName, out long id, out double? cutoffScore)
        {
            id = 0;
            cutoffScore = null;
            if (!TableExists(BlibSchema.TABLE_SPECTRUM_SOURCE_FILES))
                return false;
            bool hasCutoff = BlibSqlite.ColumnNames(_connection, BlibSchema.TABLE_SPECTRUM_SOURCE_FILES).Contains(@"cutoffScore");
            using (var command = BlibSqlite.Command(_connection, @"SELECT id, " + (hasCutoff ? @"cutoffScore" : @"NULL") +
                                                   @" FROM SpectrumSourceFiles WHERE fileName = @file ORDER BY id LIMIT 1"))
            {
                command.Parameters.AddWithValue(@"@file", fileName);
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return false;
                    id = reader.GetInt64(0);
                    cutoffScore = reader.IsDBNull(1) ? null : reader.GetDouble(1);
                    return true;
                }
            }
        }

        /// <summary>
        /// Sets the cutoff score of source file <paramref name="id"/>: -1 when the spectra of
        /// one file were filtered at more than one threshold, which BiblioSpec records as unknown.
        /// </summary>
        public void SetCutoffScore(long id, double? cutoffScore)
        {
            using (var command = BlibSqlite.Command(_connection, @"UPDATE SpectrumSourceFiles SET cutoffScore = @cutoff WHERE id = @id"))
            {
                command.Parameters.AddWithValue(@"@cutoff", SqliteValue.Of(cutoffScore));
                command.Parameters.AddWithValue(@"@id", id);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>The <c>SpectrumSourceFiles</c> rows written so far, in id order.</summary>
        public IReadOnlyList<BlibSourceFile> ReadSourceFiles()
        {
            using (var reader = new BlibReader(_connection))
                return reader.ReadSourceFiles();
        }

        /// <summary>
        /// Removes the source files named in <paramref name="fileNames"/> from an appended library
        /// with everything of theirs: their spectra, those spectra's peaks, modifications,
        /// annotations, protein mappings and observations, and the file rows. Skyline takes runs
        /// out of a document's redundant library this way before filtering it again.
        /// </summary>
        public void DeleteSourceFiles(IEnumerable<string> fileNames)
        {
            if (fileNames == null)
                throw new ArgumentNullException(nameof(fileNames));
            var names = fileNames.ToList();
            if (names.Count == 0)
                return;
            string parameters = string.Join(@", ", names.Select((name, i) => @"@file" + i.ToString(CultureInfo.InvariantCulture)));
            string fileIds = @"(SELECT id FROM SpectrumSourceFiles WHERE fileName IN (" + parameters + @"))";
            string spectrumIds = @"(SELECT id FROM RefSpectra WHERE fileID IN " + fileIds + @")";
            var statements = new List<string>();
            foreach (var (table, column) in new[]
                     {
                         (BlibSchema.TABLE_MODIFICATIONS, @"RefSpectraID"), (BlibSchema.TABLE_REF_SPECTRA_PEAKS, @"RefSpectraID"),
                         (BlibSchema.TABLE_REF_SPECTRA_PEAK_ANNOTATIONS, @"RefSpectraID"), (BlibSchema.TABLE_REF_SPECTRA_PROTEINS, @"RefSpectraId"),
                         (BlibSchema.TABLE_RETENTION_TIMES, @"RefSpectraID"),
                     })
            {
                if (TableExists(table))
                    statements.Add(@"DELETE FROM " + table + @" WHERE " + column + @" IN " + spectrumIds);
            }
            if (TableExists(BlibSchema.TABLE_DECOY_PAIRS))
            {
                // A decoy whose target goes keeps its row, with no target to name.
                statements.Add(@"UPDATE DecoyPairs SET TargetRefSpectraID = NULL WHERE TargetRefSpectraID IN " + spectrumIds);
                statements.Add(@"DELETE FROM DecoyPairs WHERE RefSpectraID IN " + spectrumIds);
            }
            statements.Add(@"DELETE FROM RefSpectra WHERE id IN " + spectrumIds);
            statements.Add(@"DELETE FROM SpectrumSourceFiles WHERE fileName IN (" + parameters + @")");
            // The header's count follows the rows, as a library closed by Complete carries it.
            statements.Add(@"UPDATE LibInfo SET numSpecs = (SELECT COUNT(*) FROM RefSpectra)");
            InTransaction(() =>
            {
                foreach (string sql in statements)
                {
                    using (var command = BlibSqlite.Command(_connection, sql))
                    {
                        for (int i = 0; i < names.Count; i++)
                            command.Parameters.AddWithValue(@"@file" + i.ToString(CultureInfo.InvariantCulture), names[i]);
                        command.ExecuteNonQuery();
                    }
                }
            });
            _spectrumCount = (int)Scalar(@"SELECT COUNT(*) FROM RefSpectra");
        }

        /// <summary>
        /// The id of the <c>ScoreTypes</c> row named <paramref name="name"/>, added with
        /// <paramref name="probabilityType"/> when the library has none: BiblioSpec's own types
        /// (<see cref="BlibSchema.ScoreTypes"/>) are seeded in every library, and a score of
        /// another tool's gets the next id after them. A spectrum's <see cref="BlibSpectrumRecord.ScoreType"/>
        /// refers to the id returned.
        /// </summary>
        public int AddScoreType(string name, string probabilityType)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException(@"A score type needs a name", nameof(name));
            using (var find = BlibSqlite.Command(_connection, @"SELECT id FROM ScoreTypes WHERE scoreType = @name ORDER BY id LIMIT 1"))
            {
                find.Parameters.AddWithValue(@"@name", name);
                object existing = find.ExecuteScalar();
                if (existing != null && existing != DBNull.Value)
                    return Convert.ToInt32(existing, CultureInfo.InvariantCulture);
            }
            int id = (int)Scalar(@"SELECT IFNULL(MAX(id), -1) + 1 FROM ScoreTypes");
            using (var insert = BlibSqlite.Command(_connection, @"INSERT INTO ScoreTypes (id, scoreType, probabilityType) VALUES (@id, @name, @probability)"))
            {
                insert.Parameters.AddWithValue(@"@id", id);
                insert.Parameters.AddWithValue(@"@name", name);
                insert.Parameters.AddWithValue(@"@probability", (object)probabilityType ?? DBNull.Value);
                insert.ExecuteNonQuery();
            }
            return id;
        }

        /// <summary>
        /// Folds the source files <paramref name="mergedIds"/> into <paramref name="keepId"/>,
        /// renamed <paramref name="fileName"/>: their spectra move to it and their rows go, as
        /// BlibBuild collapses the Q1, Q2 and Q3 files of one Waters MSe run into one source.
        /// </summary>
        public void MergeSourceFiles(long keepId, IReadOnlyCollection<long> mergedIds, string fileName)
        {
            if (mergedIds == null)
                throw new ArgumentNullException(nameof(mergedIds));
            if (mergedIds.Count > 0)
            {
                string ids = string.Join(@", ", mergedIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
                Execute(@"UPDATE RefSpectra SET fileID = " + keepId.ToString(CultureInfo.InvariantCulture) + @" WHERE fileID IN (" + ids + @")");
                Execute(@"DELETE FROM SpectrumSourceFiles WHERE id IN (" + ids + @")");
            }
            using (var command = BlibSqlite.Command(_connection, @"UPDATE SpectrumSourceFiles SET fileName = @name WHERE id = @id"))
            {
                command.Parameters.AddWithValue(@"@name", fileName);
                command.Parameters.AddWithValue(@"@id", keepId);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Creates the tables of <see cref="BlibSchema"/> in a library <see cref="Open"/> began
        /// without them, with their seed rows: <c>LibInfo</c> under <paramref name="lsid"/>, the
        /// spectrum count and revision to be set by <see cref="Complete"/>, the <c>ScoreTypes</c>
        /// and the <c>IonMobilityTypes</c>. Not <c>RetentionTimes</c>, which
        /// <see cref="EnsureRetentionTimes"/> adds, nor the optional tables.
        /// </summary>
        public void CreateSchema(string lsid)
        {
            if (TableExists(BlibSchema.TABLE_LIB_INFO))
                throw new InvalidOperationException(@"The library already has its schema");
            foreach (string statement in BlibSchema.AllCreateTableStatements)
                Execute(statement);
            InTransaction(() =>
            {
                // -1 spectra and revision 0 until Complete counts and stamps the library, as
                // BiblioSpec has always written a library in progress.
                using (var info = BlibSqlite.Command(_connection, @"INSERT INTO LibInfo VALUES (@lsid, @time, -1, 0, @minor)"))
                {
                    info.Parameters.AddWithValue(@"@lsid", lsid);
                    info.Parameters.AddWithValue(@"@time", BlibSchema.FormatCreateTime(DateTime.Now));
                    info.Parameters.AddWithValue(@"@minor", BlibSchema.CurrentMinorVersion);
                    info.ExecuteNonQuery();
                }
                SeedScoreTypes();
                SeedIonMobilityTypes();
            });
        }

        /// <summary>
        /// Drops every table of the format the file holds, with their indexes, for a library
        /// written anew into a file another tool keeps tables in; that tool's tables stay.
        /// </summary>
        private void DropFormatTables()
        {
            foreach (string table in BlibSchema.AllTableNames)
                Execute(@"DROP TABLE IF EXISTS " + table);
            _spectrumCount = 0;
            _existingRevision = null;
            _proteinIds.Clear();
            _proteinIdsWithValues.Clear();
            _optionalSpectrumColumns.Clear();
            _optionalProteinColumns.Clear();
            _unknownSourceFileId = null;
        }

        /// <summary>One <c>ScoreTypes</c> row per <see cref="BlibSchema.ScoreTypes"/> entry, the id its index.</summary>
        private void SeedScoreTypes()
        {
            for (int i = 0; i < BlibSchema.ScoreTypes.Length; i++)
            {
                using (var score = BlibSqlite.Command(_connection, @"INSERT INTO ScoreTypes VALUES (@id, @name, @probability)"))
                {
                    score.Parameters.AddWithValue(@"@id", i);
                    score.Parameters.AddWithValue(@"@name", BlibSchema.ScoreTypes[i].ScoreType);
                    score.Parameters.AddWithValue(@"@probability", BlibSchema.ScoreTypes[i].ProbabilityType);
                    score.ExecuteNonQuery();
                }
            }
        }

        /// <summary>One <c>IonMobilityTypes</c> row per <see cref="BlibSchema.IonMobilityTypes"/> entry, the id its index.</summary>
        private void SeedIonMobilityTypes()
        {
            for (int i = 0; i < BlibSchema.IonMobilityTypes.Length; i++)
            {
                using (var mobility = BlibSqlite.Command(_connection, @"INSERT INTO IonMobilityTypes VALUES (@id, @name)"))
                {
                    mobility.Parameters.AddWithValue(@"@id", i);
                    mobility.Parameters.AddWithValue(@"@name", BlibSchema.IonMobilityTypes[i]);
                    mobility.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Adds the <c>RetentionTimes</c> table (<see cref="BlibSchema.CreateRetentionTimes"/>)
        /// when the library has none: the per-observation table of a non-redundant library, which
        /// BlibFilter and a DIA-NN library build add to a library <see cref="Open"/> began.
        /// </summary>
        public void EnsureRetentionTimes()
        {
            if (_insertRetentionTime != null)
                return;
            if (!TableExists(BlibSchema.TABLE_RETENTION_TIMES))
                Execute(BlibSchema.CreateRetentionTimes);
            _insertRetentionTime = Prepare(@"INSERT INTO RetentionTimes (RefSpectraID, RedundantRefSpectraID, SpectrumSourceID, ionMobility, " +
                                           @"collisionalCrossSectionSqA, ionMobilityHighEnergyOffset, ionMobilityType, retentionTime, startTime, " +
                                           @"endTime, score, bestSpectrum) VALUES (@id, @redundant, @file, @im, @ccs, @imOffset, @imType, @rt, " +
                                           @"@start, @end, @score, @best)",
                new[] { @"@id", @"@redundant", @"@file", @"@im", @"@ccs", @"@imOffset", @"@imType", @"@rt", @"@start", @"@end", @"@score", @"@best" },
                new[]
                {
                    DbType.Int64, DbType.Int64, DbType.Int64, DbType.Double, DbType.Double, DbType.Double, DbType.Int32, DbType.Double,
                    DbType.Double, DbType.Double, DbType.Double, DbType.Int32,
                });
        }

        /// <summary>
        /// The revision <see cref="Complete"/> stamps in <c>LibInfo.majorVersion</c>:
        /// <see cref="MAJOR_VERSION"/> for a new library unless the tool says otherwise, as
        /// BiblioSpec does for a filtered library (the redundant library's) and an appended one
        /// (its own plus one).
        /// </summary>
        public void SetRevision(int majorVersion)
        {
            _revision = majorVersion;
        }

        /// <summary>
        /// Drops every index <see cref="Complete"/> creates, where it exists, before a bulk
        /// insert into an appended library; <see cref="Complete"/> creates them again.
        /// </summary>
        public void DropIndexes()
        {
            foreach (string name in BlibSchema.AllIndexNames)
                Execute(@"DROP INDEX IF EXISTS " + name);
            foreach (var index in EXTRA_INDEXES)
                Execute(@"DROP INDEX IF EXISTS " + index.Name);
            Execute(@"DROP INDEX IF EXISTS " + BlibSchema.IdxDecoyPairsTargetName);
        }

        /// <summary>Begins a transaction over the rows that follow; one per batch of spectra keeps the inserts fast.</summary>
        public void BeginBatch()
        {
            if (_batch == null)
                _batch = _connection.BeginTransaction();
        }

        /// <summary>Commits the batch <see cref="BeginBatch"/> began; without one, does nothing.</summary>
        public void CommitBatch()
        {
            if (_batch == null)
                return;
            _batch.Commit();
            _batch.Dispose();
            _batch = null;
        }

        /// <summary>Rolls back the batch <see cref="BeginBatch"/> began, so none of its rows reach the library; without one, does nothing.</summary>
        public void RollbackBatch()
        {
            if (_batch == null)
                return;
            _batch.Rollback();
            _batch.Dispose();
            _batch = null;
        }

        /// <summary>
        /// Runs <paramref name="action"/> in one transaction: the batch open, if there is one, or
        /// its own, committed when it returns. The batch is the one transaction on the connection,
        /// so the prepared inserts know which to run in.
        /// </summary>
        private void InTransaction(Action action)
        {
            if (_batch != null)
            {
                action();
                return;
            }
            BeginBatch();
            try
            {
                action();
                CommitBatch();
            }
            finally
            {
                RollbackBatch();
            }
        }

        /// <summary>
        /// Adds a <c>SpectrumSourceFiles</c> row and returns its id. <paramref name="fileName"/>
        /// is the spectrum source (BlibBuild resolves it to a full path),
        /// <paramref name="idFileName"/> the identification file, if any, and
        /// <paramref name="cutoffScore"/> the score threshold the spectra were filtered at, if any.
        /// </summary>
        public long AddSourceFile(string fileName, string idFileName, double? cutoffScore, int workflowType)
        {
            using (var command = BlibSqlite.Command(_connection, 
                       @"INSERT INTO SpectrumSourceFiles (fileName, idFileName, cutoffScore, workflowType) VALUES (@file, @idFile, @cutoff, @workflow)"))
            {
                command.Parameters.AddWithValue(@"@file", fileName);
                command.Parameters.AddWithValue(@"@idFile", (object)idFileName ?? DBNull.Value);
                command.Parameters.AddWithValue(@"@cutoff", SqliteValue.Of(cutoffScore));
                command.Parameters.AddWithValue(@"@workflow", workflowType);
                command.ExecuteNonQuery();
            }
            return LastInsertRowId();
        }

        /// <summary>
        /// Adds a <c>ParameterSets</c> row with its <c>ExtractionParameters</c> and returns its id,
        /// for <see cref="SetParameterSet"/>. The id <paramref name="parameterSet"/> already has is
        /// ignored. The tables are created on the first call, and each optional column when a row
        /// first has a value for it.
        /// </summary>
        public long AddParameterSet(BlibParameterSet parameterSet)
        {
            if (parameterSet == null)
                throw new ArgumentNullException(nameof(parameterSet));
            parameterSet.Validate();
            long id = 0;
            InTransaction(() =>
            {
                if (!TableExists(BlibSchema.TABLE_PARAMETER_SETS))
                    Execute(BlibSchema.CreateParameterSets);
                Execute(@"INSERT INTO ParameterSets DEFAULT VALUES");
                id = LastInsertRowId();
                UpdateRow(BlibSchema.TABLE_PARAMETER_SETS, id, (BlibSchema.ParameterSetSource, parameterSet.Source));
                foreach (var parameters in parameterSet.ExtractionParameters)
                    AddExtractionParameters(id, parameters);
            });
            return id;
        }

        /// <summary>Records that source file <paramref name="sourceFileId"/> was processed with <paramref name="parameterSetId"/>.</summary>
        public void SetParameterSet(long sourceFileId, long parameterSetId)
        {
            UpdateRow(BlibSchema.TABLE_SPECTRUM_SOURCE_FILES, sourceFileId, (BlibSchema.SourceFileParameterSetId, parameterSetId));
        }

        /// <summary>
        /// Writes a spectrum: its <c>RefSpectra</c> row, its peak blobs, its annotations, its
        /// modifications and its protein mappings. Returns the <c>RefSpectra</c> id. A spectrum
        /// with a null <see cref="BlibSpectrumRecord.MzBlob"/> gets no <c>RefSpectraPeaks</c> row,
        /// as BiblioSpec writes a precursor-only entry; one with empty blobs gets a row of them.
        /// </summary>
        public long AddSpectrum(BlibSpectrumRecord spectrum)
        {
            return AddSpectrum(spectrum, false);
        }

        /// <summary>
        /// <see cref="AddSpectrum(BlibSpectrumRecord)"/>, writing the row under the record's own
        /// <see cref="BlibSpectrumRecord.Id"/> when <paramref name="keepId"/> is set, as a copy of
        /// a library that keeps its ids does (BlibFilter's output refers to the redundant
        /// library's spectra by their ids). The ids of the spectra written without one continue
        /// from the highest id so far.
        /// </summary>
        public long AddSpectrum(BlibSpectrumRecord spectrum, bool keepId)
        {
            if (spectrum == null)
                throw new ArgumentNullException(nameof(spectrum));
            EnsurePrepared();
            if (keepId)
                _insertSpectrumWithId.Execute(SpectrumValues(spectrum, true));
            else
                _insertSpectrum.Execute(SpectrumValues(spectrum, false));
            long refId = LastInsertRowId();
            _spectrumCount++;
            if (spectrum.MzBlob != null)
                _insertPeaks.Execute(refId, spectrum.MzBlob, spectrum.IntensityBlob);
            InsertAnnotations(refId, spectrum.Annotations);
            foreach (var modification in spectrum.Modifications)
                _insertModification.Execute(refId, modification.Position, modification.Mass);
            foreach (string accession in spectrum.Proteins)
            {
                if (string.IsNullOrEmpty(accession))
                    continue;
                _insertSpectrumProtein.Execute(refId, AddProtein(accession));
            }
            return refId;
        }

        /// <summary>
        /// Adds a <c>Proteins</c> row for <paramref name="accession"/> (a protein, or a protein
        /// group as its accessions joined by semicolons) with its optional global q-value and PEP
        /// (<see cref="BlibSchema.ProteinQValue"/>, <see cref="BlibSchema.ProteinPep"/>, written
        /// where <see cref="AddOptionalColumn"/> added them), and returns its id. The row an
        /// accession already has is returned, so a protein is written once however many spectra
        /// map to it: <see cref="AddSpectrum(BlibSpectrumRecord)"/> adds the record's accessions this way, without
        /// values, and <see cref="AddSpectrumProtein"/> maps a spectrum to a row added here. A row
        /// written without values takes the first values a later call supplies for it (a value it
        /// already has is kept), so the order a reader meets a protein's spectra in does not decide
        /// whether its value is written.
        /// </summary>
        public long AddProtein(string accession, double? qValue = null, double? pep = null)
        {
            if (string.IsNullOrEmpty(accession))
                throw new ArgumentException(@"A protein needs an accession", nameof(accession));
            if (_proteinIds.TryGetValue(accession, out long proteinId))
            {
                FillProteinValues(proteinId, qValue, pep);
                return proteinId;
            }
            EnsurePrepared();
            var values = new List<object>(1 + _optionalProteinColumns.Count) { accession };
            foreach (var column in _optionalProteinColumns)
                values.Add(Nullable(OptionalValue(column, qValue, pep)));
            _insertProtein.Execute(values.ToArray());
            proteinId = LastInsertRowId();
            _proteinIds.Add(accession, proteinId);
            if (qValue.HasValue || pep.HasValue)
                _proteinIdsWithValues.Add(proteinId);
            return proteinId;
        }

        /// <summary>Maps spectrum <paramref name="refId"/> to the <c>Proteins</c> row <paramref name="proteinId"/>, as <see cref="AddSpectrum(BlibSpectrumRecord)"/> maps the record's accessions.</summary>
        public void AddSpectrumProtein(long refId, long proteinId)
        {
            EnsurePrepared();
            _insertSpectrumProtein.Execute(refId, proteinId);
        }

        /// <summary>Whether the library has <paramref name="column"/>, one of <see cref="BlibSchema.OptionalRefSpectraColumns"/> or <see cref="BlibSchema.OptionalProteinsColumns"/>.</summary>
        public bool HasOptionalColumn(BlibOptionalColumn column)
        {
            return _optionalSpectrumColumns.Contains(column) || _optionalProteinColumns.Contains(column);
        }

        /// <summary>
        /// Adds <paramref name="column"/> to the library, if it is not there already, so the
        /// spectra and proteins written after it carry the value the record holds for it
        /// (<see cref="BlibSpectrumRecord.PrecursorQValue"/> and the others, or
        /// <see cref="AddProtein"/>'s q-value and PEP); rows written before it keep NULL there.
        /// A library gets an optional column only when its writer has values for it, so a
        /// library export has none.
        /// </summary>
        public void AddOptionalColumn(BlibOptionalColumn column)
        {
            if (column == null)
                throw new ArgumentNullException(nameof(column));
            if (HasOptionalColumn(column))
                return;
            Execute(@"ALTER TABLE " + column.Table + @" ADD COLUMN " + column.Name + @" " + column.Type);
            OptionalColumnsOf(column.Table).Add(column);
            ResetPrepared();
        }

        /// <summary>
        /// Drops every optional column the library has, for a library whose rows come to span
        /// more than one experiment (BlibBuild appending to it): a global value from one
        /// experiment means nothing next to another's.
        /// </summary>
        public void RemoveOptionalColumns()
        {
            foreach (var column in _optionalSpectrumColumns.Concat(_optionalProteinColumns).ToList())
                Execute(@"ALTER TABLE " + column.Table + @" DROP COLUMN " + column.Name);
            _optionalSpectrumColumns.Clear();
            _optionalProteinColumns.Clear();
            ResetPrepared();
        }

        /// <summary>
        /// Adds a <c>RetentionTimes</c> row: one observation of spectrum <paramref name="refId"/>
        /// in source file <paramref name="sourceFileId"/>. A null <paramref name="retentionTime"/>
        /// is an observation without an identification; null <paramref name="startTime"/> and
        /// <paramref name="endTime"/> are an observation without peak boundaries (Skyline reads
        /// them as explicit boundaries when given). The ion mobility columns are null unless given.
        /// <paramref name="redundantRefId"/> is the observation's own spectrum in the redundant
        /// library this one was filtered from, when it was (BlibFilter), and 0 otherwise.
        /// </summary>
        public void AddRetentionTime(long refId, long sourceFileId, double? retentionTime, double? startTime, double? endTime,
            double score, bool bestSpectrum, double? ionMobility = null, double? collisionalCrossSectionSqA = null,
            double? ionMobilityHighEnergyOffset = null, int ionMobilityType = ION_MOBILITY_TYPE_NONE, long redundantRefId = 0)
        {
            EnsureRetentionTimes();
            _insertRetentionTime.Execute(refId, redundantRefId, sourceFileId, Nullable(ionMobility), Nullable(collisionalCrossSectionSqA),
                Nullable(ionMobilityHighEnergyOffset), ionMobilityType, Nullable(retentionTime), Nullable(startTime), Nullable(endTime),
                score, bestSpectrum ? 1 : 0);
        }

        /// <summary>
        /// Adds or replaces a <c>LibMetadata</c> row (<see cref="BlibMetadata"/>): a value about
        /// the library as a whole, under a key the writing tool namespaces
        /// (<c>osprey.command</c>). A null <paramref name="value"/> is stored as NULL. The table
        /// is created on the first call in a library <see cref="Open"/> began.
        /// </summary>
        public void AddMetadata(string key, string value)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException(@"A metadata key is required", nameof(key));
            EnsureMetadata();
            _insertMetadata.Execute(key, (object)value ?? DBNull.Value);
        }

        /// <summary>
        /// Adds a <c>DecoyPairs</c> row (<see cref="BlibSchema.CreateDecoyPairs"/>): spectrum
        /// <paramref name="refId"/> is a decoy or a target, of the entrapment partition or not,
        /// belongs to the pairing <paramref name="pairingId"/> (the manifest's
        /// <c>peptide_pair_index</c>, shared by a target, its entrapment target and both their
        /// decoys), and, when it is a decoy with a target, names that target's spectrum in
        /// <paramref name="targetRefSpectraId"/>. <paramref name="method"/> names how a decoy
        /// was made (<c>reverse</c>, <c>cycle</c>) and is null on a target or when unknown. The
        /// table is created on the first call, so a library that supplies no decoys has none: a
        /// reader takes the table's presence to mean the library pairs its own decoys.
        /// </summary>
        public void AddDecoyPair(long refId, bool isDecoy, bool isEntrapment, int pairingId, long? targetRefSpectraId, string method)
        {
            if (_insertDecoyPair == null)
            {
                if (!TableExists(BlibSchema.TABLE_DECOY_PAIRS))
                    Execute(BlibSchema.CreateDecoyPairs);
                _insertDecoyPair = Prepare(@"INSERT INTO DecoyPairs (RefSpectraID, IsDecoy, IsEntrapment, PairingID, TargetRefSpectraID, Method) " +
                                           @"VALUES (@id, @decoy, @entrapment, @pairing, @target, @method)",
                    new[] { @"@id", @"@decoy", @"@entrapment", @"@pairing", @"@target", @"@method" },
                    new[] { DbType.Int64, DbType.Int32, DbType.Int32, DbType.Int32, DbType.Int64, DbType.String });
            }
            _insertDecoyPair.Execute(refId, isDecoy ? 1 : 0, isEntrapment ? 1 : 0, pairingId,
                (object)targetRefSpectraId ?? DBNull.Value, (object)method ?? DBNull.Value);
        }

        /// <summary>
        /// Records the spectrum count and the revision in <c>LibInfo</c>, adds BiblioSpec's
        /// indexes and the writing tool's, closes the file and moves it over the final name,
        /// replacing any library there.
        /// </summary>
        public void Complete()
        {
            CommitBatch();
            // Counted from the table rather than from AddSpectrum: BiblioSpec transfers spectra
            // between an attached library and this one by SQL on the connection.
            using (var update = BlibSqlite.Command(_connection, @"UPDATE LibInfo SET numSpecs = (SELECT COUNT(*) FROM RefSpectra), majorVersion = @revision"))
            {
                update.Parameters.AddWithValue(@"@revision", _revision);
                update.ExecuteNonQuery();
            }
            foreach (string statement in BlibSchema.AllIndexStatements)
                Execute(statement);
            foreach (var index in EXTRA_INDEXES)
            {
                if (TableExists(index.Table))
                    Execute(index.Statement);
            }
            if (TableExists(BlibSchema.TABLE_DECOY_PAIRS))
                Execute(BlibSchema.CreateIdxDecoyPairsTarget);
            _extensions?.CreateIndexes(_connection);
            CloseConnection();
            _file?.Commit();
        }

        /// <summary>
        /// Moves the completed library to <paramref name="path"/>, which nothing may hold, when
        /// <see cref="Complete"/> could not move it over the final name. Nothing for a library
        /// appended in place, which is already where it belongs.
        /// </summary>
        public void CommitAs(string path)
        {
            _file?.CommitAs(path);
        }

        /// <summary>Closes the file; without <see cref="Complete"/>, deletes a new library's temp and leaves the final name as it was.</summary>
        public void Dispose()
        {
            CloseConnection();
            _file?.Dispose();
        }

        /// <summary>The <c>RefSpectraPeaks.peakMZ</c> blob of these m/z values: little-endian float64, compressed when that is smaller.</summary>
        public static byte[] CompressMzs(double[] mzs)
        {
            return EncodeMzs(mzs, true);
        }

        /// <summary>The <c>RefSpectraPeaks.peakIntensity</c> blob of these intensities: little-endian float32, compressed when that is smaller.</summary>
        public static byte[] CompressIntensities(float[] intensities)
        {
            return EncodeIntensities(intensities, true);
        }

        /// <summary>
        /// The <c>peakMZ</c> blob of these m/z values: little-endian float64, compressed when
        /// <paramref name="compress"/> and that is smaller, else as they are (BlibBuild's
        /// compression level 0).
        /// </summary>
        public static byte[] EncodeMzs(ReadOnlySpan<double> mzs, bool compress)
        {
            var bytes = MemoryMarshal.AsBytes(mzs).ToArray();
            return compress ? CompressIfSmaller(bytes) : bytes;
        }

        /// <summary>The <c>peakIntensity</c> blob of these intensities: little-endian float32, compressed when <paramref name="compress"/> and that is smaller.</summary>
        public static byte[] EncodeIntensities(ReadOnlySpan<float> intensities, bool compress)
        {
            var bytes = MemoryMarshal.AsBytes(intensities).ToArray();
            return compress ? CompressIfSmaller(bytes) : bytes;
        }

        /// <summary>
        /// Reverses the blob encoding: raw when the length matches <paramref name="expectedLength"/>,
        /// else zlib, which must inflate to that length or the blob does not hold the peaks the
        /// spectrum's <c>numPeaks</c> says it does.
        /// </summary>
        public static byte[] DecodeBlob(byte[] blob, int expectedLength)
        {
            if (blob.Length == expectedLength)
                return blob;
            var bytes = Inflate(blob);
            if (bytes.Length != expectedLength)
            {
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                    @"A peak blob of {0} bytes inflated to {1} bytes where {2} were expected", blob.Length, bytes.Length, expectedLength));
            }
            return bytes;
        }

        /// <summary>The m/z values of a <c>peakMZ</c> blob holding <paramref name="count"/> peaks.</summary>
        public static double[] DecodeMzs(byte[] blob, int count)
        {
            var bytes = DecodeBlob(blob, count * sizeof(double));
            var values = new double[count];
            Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            return values;
        }

        /// <summary>
        /// The intensities of a <c>peakIntensity</c> blob holding <paramref name="count"/> peaks:
        /// the format's float32, raw or inflated as the m/z values are. A blob of eight bytes per
        /// peak, raw or inflated, holds float64 intensities, which an earlier writer stored and
        /// the Rust osprey reader accepted. A compressed float32 blob is never eight bytes per
        /// peak from any writer of ours, which keep the compressed bytes only when they are
        /// fewer than the raw four per peak.
        /// </summary>
        public static float[] DecodeIntensities(byte[] blob, int count)
        {
            int floatLength = count * sizeof(float);
            int doubleLength = count * sizeof(double);
            var bytes = blob.Length == floatLength || blob.Length == doubleLength ? blob : Inflate(blob);
            var values = new float[count];
            if (bytes.Length == floatLength)
            {
                Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            }
            else if (bytes.Length == doubleLength)
            {
                for (int i = 0; i < count; i++)
                    values[i] = (float)BitConverter.ToDouble(bytes, i * sizeof(double));
            }
            else
            {
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                    @"An intensity blob of {0} bytes holds {1} bytes where {2} or {3} were expected", blob.Length, bytes.Length,
                    floatLength, doubleLength));
            }
            return values;
        }

        /// <summary>The bytes of a zlib blob; one that is not a zlib stream is refused as library data, not as a codec fault.</summary>
        private static byte[] Inflate(byte[] blob)
        {
            try
            {
                using (var input = new MemoryStream(blob))
                using (var zlib = new Ionic.Zlib.ZlibStream(input, Ionic.Zlib.CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    zlib.CopyTo(output);
                    return output.ToArray();
                }
            }
            catch (Ionic.Zlib.ZlibException ex)
            {
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                    @"A peak blob of {0} bytes is neither the expected raw length nor a zlib stream", blob.Length), ex);
            }
        }

        private void EnsurePrepared()
        {
            if (_insertSpectrum != null)
                return;
            _insertSpectrumWithId = PrepareInsert(BlibSchema.TABLE_REF_SPECTRA,
                new List<string>(SPECTRUM_COLUMNS.Prepend(@"id")), new List<DbType>(SPECTRUM_COLUMN_TYPES.Prepend(DbType.Int64)),
                _optionalSpectrumColumns);
            _insertSpectrum = PrepareInsert(BlibSchema.TABLE_REF_SPECTRA, new List<string>(SPECTRUM_COLUMNS), new List<DbType>(SPECTRUM_COLUMN_TYPES),
                _optionalSpectrumColumns);
            _insertPeaks = Prepare(@"INSERT INTO RefSpectraPeaks (RefSpectraID, peakMZ, peakIntensity) VALUES (@id, @mz, @intensity)",
                new[] { @"@id", @"@mz", @"@intensity" }, new[] { DbType.Int64, DbType.Binary, DbType.Binary });
            _insertModification = Prepare(@"INSERT INTO Modifications (RefSpectraID, position, mass) VALUES (@id, @position, @mass)",
                new[] { @"@id", @"@position", @"@mass" }, new[] { DbType.Int64, DbType.Int32, DbType.Double });
            _insertProtein = PrepareInsert(BlibSchema.TABLE_PROTEINS, new List<string> { @"accession" }, new List<DbType> { DbType.String },
                _optionalProteinColumns);
            if (_optionalProteinColumns.Count > 0)
            {
                // Each column takes the bound value only where the row has NULL.
                var names = _optionalProteinColumns.Select(column => @"@" + column.Name).Concat(new[] { @"@id" }).ToArray();
                var types = _optionalProteinColumns.Select(column => DbType.Double).Concat(new[] { DbType.Int64 }).ToArray();
                _updateProtein = Prepare(@"UPDATE Proteins SET " + string.Join(@", ",
                        _optionalProteinColumns.Select(column => column.Name + @" = IFNULL(" + column.Name + @", @" + column.Name + @")")) +
                    @" WHERE id = @id", names, types);
            }
            _insertSpectrumProtein = Prepare(@"INSERT INTO RefSpectraProteins (RefSpectraId, ProteinId) VALUES (@id, @protein)",
                new[] { @"@id", @"@protein" }, new[] { DbType.Int64, DbType.Int64 });
        }

        /// <summary>
        /// An INSERT of <paramref name="columns"/> and then the optional columns the library has,
        /// each bound by its column name, in the order <see cref="SpectrumValues"/> and
        /// <see cref="AddProtein"/> supply the values.
        /// </summary>
        private PreparedInsert PrepareInsert(string table, List<string> columns, List<DbType> types, List<BlibOptionalColumn> optionalColumns)
        {
            foreach (var column in optionalColumns)
            {
                columns.Add(column.Name);
                types.Add(DbType.Double);
            }
            var names = columns.Select(column => @"@" + column).ToArray();
            string sql = @"INSERT INTO " + table + @" (" + string.Join(@", ", columns) + @") VALUES (" + string.Join(@", ", names) + @")";
            return Prepare(sql, names, types.ToArray());
        }

        /// <summary>Disposes the standard inserts, so the next row prepares them again with the library's current columns.</summary>
        private void ResetPrepared()
        {
            _insertSpectrum?.Dispose();
            _insertSpectrum = null;
            _insertSpectrumWithId?.Dispose();
            _insertSpectrumWithId = null;
            _insertPeaks?.Dispose();
            _insertPeaks = null;
            _insertModification?.Dispose();
            _insertModification = null;
            _insertProtein?.Dispose();
            _insertProtein = null;
            _updateProtein?.Dispose();
            _updateProtein = null;
            _insertSpectrumProtein?.Dispose();
            _insertSpectrumProtein = null;
        }

        /// <summary>
        /// The <c>RefSpectra</c> values of <paramref name="spectrum"/>, in the order
        /// <see cref="EnsurePrepared"/> lists the columns; with <paramref name="withId"/>, the
        /// record's id first. A <see cref="BlibSpectrumRecord.FileId"/> of 0, the id no
        /// <c>SpectrumSourceFiles</c> row has, is written as NULL: a spectrum whose source the
        /// library does not record, as <see cref="BlibReader"/> reads a NULL back and as Skyline
        /// has always written a spectrum minimized from a library without source files.
        /// </summary>
        private object[] SpectrumValues(BlibSpectrumRecord spectrum, bool withId)
        {
            var values = new List<object>(26 + _optionalSpectrumColumns.Count);
            if (withId)
                values.Add(spectrum.Id);
            values.AddRange(new[]
            {
                spectrum.PeptideSeq, spectrum.PrecursorMz, spectrum.PrecursorCharge, spectrum.PeptideModSeq,
                spectrum.PrevAA, spectrum.NextAA, spectrum.Copies, spectrum.NumPeaks,
                Nullable(spectrum.IonMobility), Nullable(spectrum.CollisionalCrossSectionSqA), Nullable(spectrum.IonMobilityHighEnergyOffset),
                spectrum.IonMobilityType, Nullable(spectrum.RetentionTime), Nullable(spectrum.StartTime), Nullable(spectrum.EndTime),
                Nullable(spectrum.TotalIonCurrent), spectrum.MoleculeName, spectrum.ChemicalFormula, spectrum.PrecursorAdduct,
                spectrum.InchiKey, spectrum.OtherKeys, spectrum.FileId > 0 ? spectrum.FileId : DBNull.Value,
                (object)spectrum.SpecIdInFile ?? DBNull.Value, spectrum.Score, spectrum.ScoreType,
            });
            foreach (var column in _optionalSpectrumColumns)
                values.Add(Nullable(OptionalValue(spectrum, column)));
            return values.ToArray();
        }

        private static double? OptionalValue(BlibSpectrumRecord spectrum, BlibOptionalColumn column)
        {
            if (column == BlibSchema.PrecursorQValue)
                return spectrum.PrecursorQValue;
            if (column == BlibSchema.PrecursorPep)
                return spectrum.PrecursorPep;
            if (column == BlibSchema.PeptideQValue)
                return spectrum.PeptideQValue;
            if (column == BlibSchema.PeptidePep)
                return spectrum.PeptidePep;
            throw new ArgumentOutOfRangeException(nameof(column), column.ToString(), null);
        }

        private static double? OptionalValue(BlibOptionalColumn column, double? qValue, double? pep)
        {
            if (column == BlibSchema.ProteinQValue)
                return qValue;
            if (column == BlibSchema.ProteinPep)
                return pep;
            throw new ArgumentOutOfRangeException(nameof(column), column.ToString(), null);
        }

        /// <summary>
        /// Writes <paramref name="qValue"/> and <paramref name="pep"/> into the optional columns
        /// of Proteins row <paramref name="proteinId"/> where it has NULL, the first time a value
        /// is supplied for the row (<see cref="AddProtein"/> meeting an accession again). A row
        /// written with a value, or filled once, is left as it is.
        /// </summary>
        private void FillProteinValues(long proteinId, double? qValue, double? pep)
        {
            if (_optionalProteinColumns.Count == 0 || !(qValue.HasValue || pep.HasValue))
                return;
            if (!_proteinIdsWithValues.Add(proteinId))
                return;
            EnsurePrepared();
            var values = new List<object>(1 + _optionalProteinColumns.Count);
            foreach (var column in _optionalProteinColumns)
                values.Add(Nullable(OptionalValue(column, qValue, pep)));
            values.Add(proteinId);
            _updateProtein.Execute(values.ToArray());
        }

        private List<BlibOptionalColumn> OptionalColumnsOf(string table)
        {
            if (string.Equals(table, BlibSchema.TABLE_REF_SPECTRA, StringComparison.OrdinalIgnoreCase))
                return _optionalSpectrumColumns;
            if (string.Equals(table, BlibSchema.TABLE_PROTEINS, StringComparison.OrdinalIgnoreCase))
                return _optionalProteinColumns;
            throw new ArgumentOutOfRangeException(nameof(table), table, null);
        }

        /// <summary>The optional columns an appended library already has.</summary>
        private void LoadOptionalColumns()
        {
            _optionalSpectrumColumns.Clear();
            _optionalProteinColumns.Clear();
            var spectrumColumns = BlibSqlite.ColumnNames(_connection, BlibSchema.TABLE_REF_SPECTRA);
            foreach (var column in BlibSchema.OptionalRefSpectraColumns)
            {
                if (spectrumColumns.Contains(column.Name))
                    _optionalSpectrumColumns.Add(column);
            }
            var proteinColumns = BlibSqlite.ColumnNames(_connection, BlibSchema.TABLE_PROTEINS);
            foreach (var column in BlibSchema.OptionalProteinsColumns)
            {
                if (proteinColumns.Contains(column.Name))
                    _optionalProteinColumns.Add(column);
            }
        }

        private void EnsureMetadata()
        {
            if (_insertMetadata != null)
                return;
            if (!TableExists(BlibMetadata.TABLE))
                Execute(BlibSchema.CreateLibMetadata);
            _insertMetadata = Prepare(BlibMetadata.INSERT_SQL,
                new[] { @"@key", @"@value" }, new[] { DbType.String, DbType.String });
        }

        /// <summary>
        /// One annotation row per peak, in peak order: one INSERT for a spectrum of up to
        /// <see cref="MAX_ANNOTATIONS_PER_INSERT"/> peaks, several above that.
        /// </summary>
        private void InsertAnnotations(long refId, IReadOnlyList<BlibPeakAnnotation> annotations)
        {
            for (int start = 0; start < annotations.Count; start += MAX_ANNOTATIONS_PER_INSERT)
            {
                int rows = Math.Min(MAX_ANNOTATIONS_PER_INSERT, annotations.Count - start);
                var insert = _insertAnnotations[rows] ?? (_insertAnnotations[rows] = new AnnotationInsert(this, rows));
                insert.Execute(refId, annotations, start);
            }
        }

        /// <summary>The proteins an appended library already has, so a spectrum of one maps to the existing row.</summary>
        private void LoadProteinIds()
        {
            if (!TableExists(BlibSchema.TABLE_PROTEINS))
                return;
            using (var command = BlibSqlite.Command(_connection, @"SELECT id, accession FROM Proteins"))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!reader.IsDBNull(1))
                        _proteinIds[reader.GetString(1)] = reader.GetInt64(0);
                }
            }
        }

        private void AddExtractionParameters(long parameterSetId, BlibExtractionParameters parameters)
        {
            if (!TableExists(BlibSchema.TABLE_EXTRACTION_PARAMETERS))
                Execute(BlibSchema.CreateExtractionParameters);
            Execute(@"INSERT INTO ExtractionParameters (ParameterSetId) VALUES (" + parameterSetId.ToString(CultureInfo.InvariantCulture) + @")");
            UpdateRow(BlibSchema.TABLE_EXTRACTION_PARAMETERS, LastInsertRowId(),
                (BlibSchema.ExtractionMsLevel, parameters.MsLevel),
                (BlibSchema.ExtractionMz, BlibParameterValue.FromNumbers(parameters.Mz)),
                (BlibSchema.ExtractionRetentionTime, BlibParameterValue.FromNumbers(parameters.RetentionTime)),
                (BlibSchema.ExtractionMzOffset, BlibParameterValue.FromNumbers(parameters.MzOffset)),
                (BlibSchema.ExtractionMzOffsetPpm, BlibParameterValue.FromNumbers(parameters.MzOffsetPpm)),
                (BlibSchema.ExtractionMzTolerance, BlibParameterValue.FromNumbers(parameters.MzTolerance)),
                (BlibSchema.ExtractionMzTolerancePpm, BlibParameterValue.FromNumbers(parameters.MzTolerancePpm)),
                (BlibSchema.ExtractionCentroided, parameters.Centroided),
                (BlibSchema.ExtractionExtractor, parameters.Extractor));
        }

        /// <summary>Sets the values that are not null in a row, adding the columns the table does not have yet.</summary>
        private void UpdateRow(string table, long rowId, params (BlibOptionalColumn Column, object Value)[] values)
        {
            values = values.Where(value => value.Value != null).ToArray();
            if (values.Length == 0)
                return;
            foreach (var (column, _) in values)
            {
                if (!HasColumn(column))
                    Execute(@"ALTER TABLE " + table + @" ADD COLUMN " + column.Name + @" " + column.Type);
            }
            using var command = BlibSqlite.Command(_connection, @"UPDATE " + table + @" SET " +
                string.Join(@", ", values.Select(value => value.Column.Name + @" = @" + value.Column.Name)) + @" WHERE rowid = @rowid");
            foreach (var (column, value) in values)
                command.Parameters.AddWithValue(@"@" + column.Name, value);
            command.Parameters.AddWithValue(@"@rowid", rowId);
            command.ExecuteNonQuery();
        }

        private bool HasColumn(BlibOptionalColumn column)
        {
            return BlibSqlite.ColumnNames(_connection, column.Table).Contains(column.Name);
        }

        private bool TableExists(string table)
        {
            return BlibSqlite.TableExists(_connection, table);
        }

        private PreparedInsert Prepare(string sql, string[] names, DbType[] types)
        {
            return new PreparedInsert(this, sql, names, types);
        }

        private long LastInsertRowId()
        {
            return SQLitePCL.raw.sqlite3_last_insert_rowid(_connection.Handle);
        }

        private void Execute(string sql)
        {
            using (var command = BlibSqlite.Command(_connection, sql))
                command.ExecuteNonQuery();
        }

        private long Scalar(string sql)
        {
            using (var command = BlibSqlite.Command(_connection, sql))
                return Convert.ToInt64(command.ExecuteScalar());
        }

        private void CloseConnection()
        {
            if (_batch != null)
            {
                // A batch left open is a write that did not finish: nothing of it reaches the file.
                _batch.Dispose();
                _batch = null;
            }
            _insertSpectrum?.Dispose();
            _insertSpectrumWithId?.Dispose();
            _insertPeaks?.Dispose();
            _insertModification?.Dispose();
            _insertProtein?.Dispose();
            _updateProtein?.Dispose();
            _insertSpectrumProtein?.Dispose();
            _insertRetentionTime?.Dispose();
            _insertMetadata?.Dispose();
            _insertDecoyPair?.Dispose();
            _insertSpectrum = _insertSpectrumWithId = _insertPeaks = _insertModification = null;
            _insertProtein = _updateProtein = _insertSpectrumProtein = _insertRetentionTime = _insertMetadata = _insertDecoyPair = null;
            for (int i = 0; i < _insertAnnotations.Length; i++)
            {
                _insertAnnotations[i]?.Dispose();
                _insertAnnotations[i] = null;
            }
            // The tool's prepared statements are on this connection: they go before it does, or
            // SQLite keeps the file open until they are finalized.
            _extensions?.Dispose();
            _extensions = null;
            _connection?.Dispose();
            _connection = null;
        }

        private static object Nullable(double? value)
        {
            return value.HasValue ? value.Value : DBNull.Value;
        }

        /// <summary>
        /// zlib at level 6 through Ionic.Zlib, whose output is stock zlib's (the bytes Skyline's
        /// writer, the C++ BlibBuild and Rust osprey's flate2 produce), kept only when it is
        /// shorter than the raw bytes - the BiblioSpec reader's test for compression. .NET's own
        /// ZLibStream is not used: its deflate bytes differ, which would split the parity both
        /// tools' regressions hold against their goldens.
        /// </summary>
        private static byte[] CompressIfSmaller(byte[] raw)
        {
            byte[] compressed;
            using (var output = new MemoryStream())
            {
                using (var zlib = new Ionic.Zlib.ZlibStream(output, Ionic.Zlib.CompressionMode.Compress, Ionic.Zlib.CompressionLevel.Level6, true))
                    zlib.Write(raw, 0, raw.Length);
                compressed = output.ToArray();
            }
            return compressed.Length < raw.Length ? compressed : raw;
        }

        /// <summary>
        /// A command of <paramref name="sql"/> on <paramref name="connection"/> with a parameter of
        /// each name and type, prepared once for the many rows it inserts.
        /// </summary>
        private static SqliteCommand PrepareCommand(SqliteConnection connection, string sql, IEnumerable<(string Name, DbType Type)> parameters)
        {
            var command = BlibSqlite.Command(connection, sql);
            foreach (var (name, type) in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.DbType = type;
                command.Parameters.Add(parameter);
            }
            command.Prepare();
            return command;
        }

        /// <summary>
        /// A prepared single-row INSERT whose parameters are set by position, without the name
        /// lookup of <see cref="SqliteParameterCollection"/>. It runs in the writer's batch, if one
        /// is open, which may have begun after it was prepared.
        /// </summary>
        private sealed class PreparedInsert : IDisposable
        {
            private readonly BlibWriter _writer;
            private readonly SqliteCommand _command;

            public PreparedInsert(BlibWriter writer, string sql, string[] names, DbType[] types)
            {
                _writer = writer;
                _command = PrepareCommand(writer._connection, sql, names.Zip(types, (name, type) => (name, type)));
            }

            /// <summary>Inserts a row with these values of the parameters, in the order they were named.</summary>
            public void Execute(params object[] values)
            {
                for (int i = 0; i < _command.Parameters.Count; i++)
                    _command.Parameters[i].Value = SqliteValue.Of(values[i]);
                _command.Transaction = _writer._batch;
                _command.ExecuteNonQuery();
            }

            public void Dispose()
            {
                _command.Dispose();
            }
        }

        /// <summary>
        /// A prepared multi-row INSERT of a fixed number of consecutive peak annotations of one
        /// spectrum. SQLite inserts the rows in the order listed, so their ids and values are
        /// those of one single-row INSERT per peak, with the same parameter types.
        /// </summary>
        private sealed class AnnotationInsert : IDisposable
        {
            // Each row's parameters, after the spectrum id, in the order the VALUES list them.
            private static readonly (string Name, DbType Type)[] ROW_PARAMETERS =
            {
                (@"@index", DbType.Int32), (@"@name", DbType.String), (@"@formula", DbType.String), (@"@inchiKey", DbType.String),
                (@"@otherKeys", DbType.String), (@"@charge", DbType.Int32), (@"@adduct", DbType.String), (@"@comment", DbType.String),
                (@"@theoretical", DbType.Double), (@"@observed", DbType.Double),
            };

            private readonly BlibWriter _writer;
            private readonly SqliteCommand _command;
            private readonly int _rows;

            public AnnotationInsert(BlibWriter writer, int rows)
            {
                _writer = writer;
                _rows = rows;
                var sql = new StringBuilder(@"INSERT INTO RefSpectraPeakAnnotations (RefSpectraID, peakIndex, name, formula, inchiKey, " +
                                            @"otherKeys, charge, adduct, comment, mzTheoretical, mzObserved) VALUES ");
                for (int row = 0; row < rows; row++)
                {
                    if (row > 0)
                        sql.Append(@", ");
                    sql.AppendFormat(CultureInfo.InvariantCulture,
                        @"(@id, @index{0}, @name{0}, @formula{0}, @inchiKey{0}, @otherKeys{0}, @charge{0}, @adduct{0}, @comment{0}, @theoretical{0}, @observed{0})", row);
                }
                var parameters = new List<(string, DbType)> { (@"@id", DbType.Int64) };
                for (int row = 0; row < rows; row++)
                {
                    string suffix = row.ToString(CultureInfo.InvariantCulture);
                    parameters.AddRange(ROW_PARAMETERS.Select(p => (p.Name + suffix, p.Type)));
                }
                _command = PrepareCommand(writer._connection, sql.ToString(), parameters);
            }

            /// <summary>Inserts the annotations from <paramref name="start"/> of spectrum <paramref name="refId"/>.</summary>
            public void Execute(long refId, IReadOnlyList<BlibPeakAnnotation> annotations, int start)
            {
                var parameters = _command.Parameters;
                parameters[0].Value = refId;
                int i = 1;
                for (int row = 0; row < _rows; row++)
                {
                    var annotation = annotations[start + row];
                    parameters[i++].Value = annotation.PeakIndex;
                    parameters[i++].Value = SqliteValue.Of(annotation.Name);
                    parameters[i++].Value = SqliteValue.Of(annotation.Formula);
                    parameters[i++].Value = SqliteValue.Of(annotation.InchiKey);
                    parameters[i++].Value = SqliteValue.Of(annotation.OtherKeys);
                    parameters[i++].Value = annotation.Charge;
                    parameters[i++].Value = SqliteValue.Of(annotation.Adduct);
                    parameters[i++].Value = SqliteValue.Of(annotation.Comment);
                    parameters[i++].Value = SqliteValue.Of(annotation.MzTheoretical);
                    parameters[i++].Value = SqliteValue.Of(annotation.MzObserved);
                }
                _command.Transaction = _writer._batch;
                _command.ExecuteNonQuery();
            }

            public void Dispose()
            {
                _command.Dispose();
            }
        }
    }
}
