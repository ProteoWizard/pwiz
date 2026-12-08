/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;
using pwiz.Common.Database;
using pwiz.Common.SystemUtil;
using pwiz.ProteomeDatabase.DataModel;
using pwiz.ProteomeDatabase.Fasta;
using pwiz.ProteomeDatabase.Properties;
using pwiz.ProteomeDatabase.Util;
namespace pwiz.ProteomeDatabase.API
{
    /// <summary>
    /// Public interface to a proteome database.
    /// </summary>
    public class ProteomeDb : IDisposable
    {
        public const string EXT_PROTDB = ".protdb";

        public const int SCHEMA_VERSION_MAJOR_0 = 0;
        public const int SCHEMA_VERSION_MINOR_0 = 0;
        public const int SCHEMA_VERSION_MINOR_1 = 1;
        public const int SCHEMA_VERSION_MAJOR_CURRENT = SCHEMA_VERSION_MAJOR_0; // v0.0 protdb files are just subsets of v0.1 files
        public const int SCHEMA_VERSION_MINOR_CURRENT = SCHEMA_VERSION_MINOR_1; // v0.1 adds protein metadata, and schema versioning
        private int _schemaVersionMajor;
        private int _schemaVersionMinor;
        private int _schemaVersionMajorAsRead;
        private int _schemaVersionMinorAsRead;
        public const int MIN_SEQUENCE_LENGTH = 4;
        public const int MAX_SEQUENCE_LENGTH = 6;
        private DatabaseResource _databaseResource;

        private ProteomeDb(String path, CancellationToken cancellationToken)
        {
            if (!File.Exists(path))
            {
                // Do not try to open the file if it does not exist, because that would create a zero byte file.
                throw new FileLoadException(String.Format(Resources.ProteomeDb_ProteomeDb_The_file__0__does_not_exist_, path));
            }
            _databaseResource = DatabaseResource.GetDbResource(path);
            CancellationToken = cancellationToken;
            try
            {
                using (var connection = OpenConnection())
                {
                    // Is this even a proper protDB file? (https://skyline.ms/announcements/home/issues/exceptions/thread.view?rowId=14893)
                    if (!SqliteOperations.TableExists(connection.Connection, DbProteinName.TABLE))
                    {
                        throw new FileLoadException(
                            String.Format(Resources.ProteomeDb_ProteomeDb__0__does_not_appear_to_be_a_valid___protDB__background_proteome_file_, path));
                    }
                    Schema = new ProteomeDbSchema(connection.Connection);
                    ReadVersion(connection.Connection);
                }
                // The columns decide whether the file needs upgrading. The version is checked only
                // to refuse a file written by a newer Skyline.
                if (_schemaVersionMajor != SCHEMA_VERSION_MAJOR_CURRENT)
                {
                    throw new FileLoadException(
                        String.Format(Resources.SessionFactoryFactory_EnsureVersion_Background_proteome_file__0__has_a_format_which_is_newer_than_the_current_software___Please_update_to_the_latest_software_version_and_try_again_,
                            Path));
                }
                if (Schema.UpgradeStatements(new ProteomeDbSchema()).Count > 0)
                {
                    UpdateSchema();
                }
            }
            catch (Exception)
            {
                Dispose();
                throw;
            }
        }

        private bool UpdateProgressAndCheckForCancellation(IProgressMonitor progressMonitor, ref IProgressStatus status, string message, int pctComplete)
        {
            if (progressMonitor.IsCanceled)
                return false;
            if (pctComplete != status.PercentComplete)
                progressMonitor.UpdateProgress(status = status.ChangeMessage(message).ChangePercentComplete(pctComplete));
            return true;
        }

        public CancellationToken CancellationToken { get; private set; }

        /// <summary>
        /// The tables of the file as this object last read them: after any upgrade, and after a
        /// <see cref="Digest"/> has added the subsequence table.
        /// </summary>
        internal ProteomeDbSchema Schema { get; private set; }

        private void ReadVersion(SqliteConnection connection)
        {
            // do we even have a version? 0th-gen protdb doesn't have this.
            if (!Schema.VersionInfo.Exists)
            {
                _schemaVersionMajor = SCHEMA_VERSION_MAJOR_0; // an ancient, unversioned file
                _schemaVersionMinor = SCHEMA_VERSION_MINOR_0; // an ancient, unversioned file
            }
            else
            {
                _schemaVersionMajor = _schemaVersionMinor = 0;
                using var cmd = SqliteOperations.CreateCommand(connection, Schema.SelectVersionInfo);
                using var reader = new SqliteRowReader(cmd);
                int iMajor = reader.Ordinal(nameof(DbVersionInfo.SchemaVersionMajor));
                int iMinor = reader.Ordinal(nameof(DbVersionInfo.SchemaVersionMinor));
                if (reader.Read())
                {
                    _schemaVersionMajor = reader.GetNullableInt32(iMajor) ?? 0;
                    _schemaVersionMinor = reader.GetNullableInt32(iMinor) ?? 0;
                }
            }
            _schemaVersionMajorAsRead = _schemaVersionMajor;
            _schemaVersionMinorAsRead = _schemaVersionMinor;
        }

        public bool IsDigested()
        {
            using var connection = OpenConnection();
            return new ProteomeDbSchema(connection.Connection).IsDigested;
        }

        public void Digest(IProgressMonitor progressMonitor, ref IProgressStatus progressStatus)
        {
            try
            {
                using var connection = new SqliteConnectionWithLock(Path, DatabaseLock, true, CancellationToken);
                using (var transaction = connection.Connection.BeginTransaction())
                {
                    var noNames = new DbProteinName[0];
                    var proteinSequences = new Dictionary<string, ProtIdNames>();
                    using (var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectProteinSequencesAndIds))
                    using (var reader = new SqliteRowReader(cmd))
                    {
                        int iSequence = reader.Ordinal(nameof(DbProtein.Sequence));
                        int iId = reader.Ordinal(nameof(DbProtein.Id));
                        while (reader.Read())
                            proteinSequences.Add(reader.GetString(iSequence), new ProtIdNames(reader.GetInt64(iId), noNames));
                    }

                    if (!new ProteomeDbSchema(connection.Connection).IsDigested)
                    {
                        SqliteOperations.ExecuteNonQuery(connection.Connection, new ProteomeDbSchema().Subsequence.CreateStatement());
                    }
                    DigestProteins(connection.Connection, proteinSequences, progressMonitor, ref progressStatus);
                    if (progressMonitor.IsCanceled)
                    {
                        return;
                    }
                    transaction.Commit();
                }
                Schema = new ProteomeDbSchema(connection.Connection);
            }
            catch (Exception)
            {
                // If the operation was cancelled, then we want to throw OperationCancelledException instead of whatever we caught
                CancellationToken.ThrowIfCancellationRequested();
                // Otherwise, throw the original exception
                throw;
            }
        }

        /// <summary>
        /// Adds the protein metadata columns and the version table to a file written before them.
        /// </summary>
        private void UpdateSchema()
        {
            using var connection = OpenWriteConnection();
            // Read the tables again, in case another thread upgraded the file first
            var schema = new ProteomeDbSchema(connection.Connection);
            var current = new ProteomeDbSchema();
            var statements = schema.UpgradeStatements(current);
            if (statements.Count > 0)
            {
                using var transaction = connection.Connection.BeginTransaction();
                foreach (var sql in statements)
                    SqliteOperations.ExecuteNonQuery(connection.Connection, sql);
                if (!schema.VersionInfo.Exists)
                    InsertVersionInfo(connection.Connection, current);
                transaction.Commit();
            }
            Schema = new ProteomeDbSchema(connection.Connection);
            _schemaVersionMajor = SCHEMA_VERSION_MAJOR_CURRENT;
            _schemaVersionMinor = SCHEMA_VERSION_MINOR_CURRENT;
        }

        private static void InsertVersionInfo(SqliteConnection connection, ProteomeDbSchema schema)
        {
            using var cmd = SqliteOperations.CreateCommand(connection, schema.InsertVersionInfo);
            SqliteOperations.SetParameter(cmd, nameof(DbVersionInfo.SchemaVersionMajor), SCHEMA_VERSION_MAJOR_CURRENT);
            SqliteOperations.SetParameter(cmd, nameof(DbVersionInfo.SchemaVersionMinor), SCHEMA_VERSION_MINOR_CURRENT);
            cmd.ExecuteNonQuery();
        }

        public void Dispose()
        {
            DatabaseResource databaseResource = Interlocked.Exchange(ref _databaseResource, null);
            if (null != databaseResource)
            {
                databaseResource.Release();
            }
        }

        /// <summary>
        /// A connection holding the read side of the lock this object shares with every other
        /// open on the same file, whose running statement stops when <see cref="CancellationToken"/>
        /// is canceled.
        /// </summary>
        public SqliteConnectionWithLock OpenConnection()
        {
            return new SqliteConnectionWithLock(Path, DatabaseLock, false, CancellationToken);
        }

        /// <summary>
        /// A connection holding the write side of the lock. The version reported as read becomes
        /// the version this object has upgraded the file to.
        /// </summary>
        private SqliteConnectionWithLock OpenWriteConnection()
        {
            var connection = new SqliteConnectionWithLock(Path, DatabaseLock, true, CancellationToken);
            _schemaVersionMajorAsRead = _schemaVersionMajor; // now it's natively current version
            _schemaVersionMinorAsRead = _schemaVersionMinor; // now it's natively current version
            return connection;
        }

        public ReaderWriterLock DatabaseLock { get { return _databaseResource.DatabaseLock; } }
        public String Path { get { return _databaseResource.Path; } }
        public ProteomeDbPath ProteomeDbPath {get { return new ProteomeDbPath(Path);}}
        private struct ProtIdNames
        {
            public ProtIdNames(long id, ICollection<DbProteinName> names) : this()
            {
                Id = id;
                Names = names;
            }

            public long Id { get; private set; }
            public ICollection<DbProteinName> Names { get; private set; }
        }

        public void AddFastaFile(StreamReader reader, IProgressMonitor progressMonitor, ref IProgressStatus status, bool delayAnalyzeDb)
        {
            AddFastaFile(reader, progressMonitor, ref status, delayAnalyzeDb, out _);
        }

        public void AddFastaFile(StreamReader reader, IProgressMonitor progressMonitor, ref IProgressStatus status,
            bool delayAnalyzeDb, out int duplicateSequenceCount)
        {
            Dictionary<string, ProtIdNames> proteinIds = new Dictionary<string, ProtIdNames>();
            // Not locked: this is a long connection, but there's no harm since db is useless till its done
            using (var connection = SqliteOperations.OpenConnection(Path, true))
            {
                var schema = new ProteomeDbSchema(connection);
                ILookup<long, DbProteinName> proteinNames;
                using (var cmd = SqliteOperations.CreateCommand(connection, schema.SelectNames))
                {
                    proteinNames = ReadNames(cmd).Where(name => name.Protein != null)
                        .ToLookup(name => name.Protein.Id.Value);
                }
                using (var cmd = SqliteOperations.CreateCommand(connection, schema.SelectProteinSequencesAndIds))
                using (var proteinReader = new SqliteRowReader(cmd))
                {
                    int iSequence = proteinReader.Ordinal(nameof(DbProtein.Sequence));
                    int iId = proteinReader.Ordinal(nameof(DbProtein.Id));
                    while (proteinReader.Read())
                    {
                        long id = proteinReader.GetInt64(iId);
                        proteinIds.Add(proteinReader.GetString(iSequence), new ProtIdNames(id, proteinNames[id].ToArray()));
                    }
                }
                int proteinCount = 0;
                duplicateSequenceCount = 0;
                using (var transaction = connection.BeginTransaction())
                using (var insertProtein = SqliteOperations.CreateCommand(connection, schema.InsertProtein))
                using (var insertName = SqliteOperations.CreateCommand(connection, schema.InsertName))
                {
                    WebEnabledFastaImporter fastaImporter = new WebEnabledFastaImporter(new WebEnabledFastaImporter.DelayedWebSearchProvider()); // just parse, no search for now
                    foreach (DbProtein protein in fastaImporter.Import(reader))
                    {
                        int iProgress = (int)(reader.BaseStream.Position * 100 / (reader.BaseStream.Length + 1));
                        if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status, string.Format(Resources.ProteomeDb_AddFastaFile_Added__0__proteins,proteinCount), iProgress))
                        {
                            return;
                        }
                        bool existingProtein = false;
                        ProtIdNames proteinIdNames;
                        if (proteinIds.TryGetValue(protein.Sequence, out proteinIdNames))
                        {
                            existingProtein = true;
                            duplicateSequenceCount++;
                        }
                        else
                        {
                            SqliteOperations.SetParameter(insertProtein, nameof(DbProtein.Sequence), protein.Sequence);
                            proteinIdNames = new ProtIdNames(Convert.ToInt64(insertProtein.ExecuteScalar()), new DbProteinName[0]);
                            proteinIds.Add(protein.Sequence, proteinIdNames);
                            proteinCount++;
                        }
                        foreach (var proteinName in protein.Names)
                        {
                            // Skip any names that already exist
                            if (proteinIdNames.Names.Any(dbProteinName => Equals(dbProteinName.Name, proteinName.Name)))
                                continue;

                            try
                            {
                                SqliteOperations.SetParameter(insertName, nameof(DbProteinName.Protein), proteinIdNames.Id);
                                SqliteOperations.SetParameter(insertName, nameof(DbProteinName.IsPrimary), proteinName.IsPrimary && !existingProtein);
                                SetNameParameters(insertName, proteinName);
                                insertName.ExecuteNonQuery();
                            }
                            catch (Exception exception)
                            {
                                Console.Out.WriteLine(exception);
                            }
                        }
                    }
                    if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status, Resources.ProteomeDb_AddFastaFile_Saving_changes, 99))
                    {
                        return;
                    }

                    if (schema.IsDigested)
                    {
                        DigestProteins(connection, proteinIds, progressMonitor, ref status);
                    }
                    if (progressMonitor.IsCanceled)
                    {
                        return;
                    }
                    transaction.Commit();
                }
                if (!delayAnalyzeDb)
                {
                    AnalyzeDb(connection);
                }
                UpdateProgressAndCheckForCancellation(progressMonitor, ref status,
                    string.Format(Resources.ProteomeDb_AddFastaFile_Finished_importing__0__proteins, proteinCount), 100);
            }
        }

        /// <summary>
        /// Sets the parameters of an insert or update of a protein name for its metadata columns,
        /// which a file of an older format may not have.
        /// </summary>
        private static void SetNameParameters(SqliteCommand command, DbProteinName name)
        {
            SqliteOperations.SetParameter(command, nameof(DbProteinName.Name), name.Name);
            SqliteOperations.SetParameter(command, nameof(DbProteinName.Description), name.Description);
            SqliteOperations.SetParameter(command, nameof(DbProteinName.PreferredName), name.PreferredName);
            SqliteOperations.SetParameter(command, nameof(DbProteinName.Accession), name.Accession);
            SqliteOperations.SetParameter(command, nameof(DbProteinName.Gene), name.Gene);
            SqliteOperations.SetParameter(command, nameof(DbProteinName.Species), name.Species);
            SqliteOperations.SetParameter(command, nameof(DbProteinName.WebSearchStatus), name.WebSearchStatus); // represent as a string for ease of serialization
        }

        /// <summary>
        /// Updates the statistics SQLite uses to choose indexes.
        /// This should be called after a large number of records have been inserted.
        /// </summary>
        private void AnalyzeDb(SqliteConnection connection)
        {
            SqliteOperations.ExecuteNonQuery(connection, Schema.Analyze);
        }

        public void AnalyzeDb()
        {
            using var connection = OpenWriteConnection();
            AnalyzeDb(connection.Connection);
        }

        public int GetSchemaVersionMajor()
        {
            return _schemaVersionMajorAsRead;
        }

        public int GetSchemaVersionMinor()
        {
            return _schemaVersionMinorAsRead;
        }

        public int GetProteinCount()
        {
            using var connection = OpenConnection();
            using var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.CountProteins);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public static ProteomeDb OpenProteomeDb(String path)
        {
            return new ProteomeDb(path, CancellationToken.None);
        }

        public static ProteomeDb OpenProteomeDb(String path, CancellationToken cancellationToken)
        {
            return new ProteomeDb(path, cancellationToken);
        }

        public static ProteomeDb CreateProteomeDb(String path)
        {
            using (var connection = SqliteOperations.OpenConnection(path, true))
            using (var transaction = connection.BeginTransaction())
            {
                var schema = new ProteomeDbSchema();
                schema.Create(connection);
                InsertVersionInfo(connection, schema);
                transaction.Commit();
            }

            return OpenProteomeDb(path);
        }

        public bool HasProteinNamesWithUnresolvedMetadata()
        {
            // Get a list of proteins with unresolved metadata websearches
            using var connection = OpenConnection();
            using var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectWebSearchStatus);
            using var reader = new SqliteRowReader(cmd);
            int iStatus = reader.Ordinal(nameof(DbProteinName.WebSearchStatus));
            while (reader.Read())
            {
                var webSearchInfo = WebSearchInfo.FromString(reader.GetString(iStatus) ?? string.Empty);
                if (webSearchInfo.GetPendingSearchTerm().Length > 0 || // Protein not yet searched
                    webSearchInfo.IsEmpty()) // Protein has never been considered for metadata search
                {
                    return true;
                }
            }
            return false;
        }

        public IList<Protein> ListProteinSequences()
        {
            using var connection = OpenConnection();
            using var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectProteins);
            using var reader = new SqliteRowReader(cmd);
            int iId = reader.Ordinal(nameof(DbProtein.Id));
            int iVersion = reader.Ordinal(nameof(DbProtein.Version));
            int iSequence = reader.Ordinal(nameof(DbProtein.Sequence));
            List<Protein> proteins = new List<Protein>();
            while (reader.Read())
            {
                var dbProtein = new DbProtein
                {
                    Id = reader.GetInt64(iId),
                    Version = reader.GetInt32(iVersion),
                    Sequence = reader.GetString(iSequence)
                };
                proteins.Add(new Protein(ProteomeDbPath, dbProtein));
            }
            return proteins;
        }

        public IList<Protein> ListProteinsWithPrefix(String prefix, int maxResults)
        {
            using var connection = OpenConnection();
            IList<DbProteinName> proteinNames;
            using (var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectNamesWithPrefix))
            {
                SqliteOperations.SetParameter(cmd, Schema.PrefixParameter, prefix + @"%");
                SqliteOperations.SetParameter(cmd, Schema.MaxResultsParameter, maxResults);
                proteinNames = ReadNames(cmd);
            }
            return MakeProteinsOfNames(connection.Connection, proteinNames);
        }

        /// <summary>
        /// Return protein matching given string - as a name, or failing that as an accession ID or PreferredName
        /// </summary>
        /// <param name="name">name or accession value</param>
        public Protein GetProteinByName(String name)
        {
            if (!String.IsNullOrEmpty(name))
            {
                using var connection = OpenConnection();
                var proteinName = GetProteinName(connection.Connection, name);
                if (proteinName == null)
                {
                    return null;
                }
                return MakeProteinsOfNames(connection.Connection, new[] { proteinName }).FirstOrDefault();
            }
            return null;
        }

        /// <summary>
        /// Return metadata for protein matching given string - as a name, or failing that as an accession ID or PreferredName
        /// </summary>
        /// <param name="name">name or accession value</param>
        public ProteinMetadata GetProteinMetadataByName(String name)
        {
            if (!String.IsNullOrEmpty(name))
            {
                using var connection = OpenConnection();
                return GetProteinName(connection.Connection, name)?.GetProteinMetadata();
            }
            return null;
        }

        private DbProteinName GetProteinName(SqliteConnection connection, string searchName)
        {
            foreach (var sql in new[] { Schema.SelectNameByName, Schema.SelectNameByOtherNames })
            {
                using var cmd = SqliteOperations.CreateCommand(connection, sql);
                SqliteOperations.SetParameter(cmd, nameof(DbProteinName.Name), searchName);
                var proteinName = ReadNames(cmd).FirstOrDefault();
                if (proteinName != null)
                    return proteinName;
            }
            return null;
        }

        /// <summary>
        /// The protein of each name, with the metadata of that name and every other name of the
        /// protein as its alternatives. A name of no protein is skipped.
        /// </summary>
        private IList<Protein> MakeProteinsOfNames(SqliteConnection connection, IList<DbProteinName> proteinNames)
        {
            var proteinIds = proteinNames.Where(name => name.Protein != null).Select(name => name.Protein.Id.Value).Distinct().ToArray();
            var proteins = ReadProteinsWithNames(connection, proteinIds).ToDictionary(protein => protein.Id.Value);
            var result = new List<Protein>();
            foreach (var proteinName in proteinNames)
            {
                if (proteinName.Protein != null && proteins.TryGetValue(proteinName.Protein.Id.Value, out var dbProtein))
                {
                    proteinName.Protein = dbProtein;
                    result.Add(new Protein(ProteomeDbPath, dbProtein, proteinName));
                }
            }
            return result;
        }

        /// <summary>The names of the protein with <paramref name="proteinId"/>.</summary>
        internal IList<DbProteinName> GetNamesOfProtein(long proteinId)
        {
            using var connection = OpenConnection();
            using var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectNamesOfProtein);
            SqliteOperations.SetParameter(cmd, nameof(DbProteinName.Protein), proteinId);
            return ReadNames(cmd);
        }

        /// <summary>
        /// The protein names a query returns. The query may lack the id and version of the
        /// names, and the metadata columns of a file of an older format.
        /// </summary>
        private static IList<DbProteinName> ReadNames(SqliteCommand command)
        {
            var names = new List<DbProteinName>();
            using var reader = new SqliteRowReader(command);
            var nameReader = new ProteinNameReader(reader);
            while (reader.Read())
                names.Add(nameReader.Read());
            return names;
        }

        /// <summary>
        /// Reads protein names from the rows of a query, looking up the ordinals of their columns
        /// once.
        /// </summary>
        private sealed class ProteinNameReader
        {
            private readonly SqliteRowReader _reader;
            private readonly int _id;
            private readonly int _version;
            private readonly int _protein;
            private readonly int _isPrimary;
            private readonly int _name;
            private readonly int _description;
            private readonly int _preferredName;
            private readonly int _accession;
            private readonly int _gene;
            private readonly int _species;
            private readonly int _webSearchStatus;

            public ProteinNameReader(SqliteRowReader reader)
            {
                _reader = reader;
                _id = reader.OptionalOrdinal(nameof(DbProteinName.Id));
                _version = reader.OptionalOrdinal(nameof(DbProteinName.Version));
                _protein = reader.Ordinal(nameof(DbProteinName.Protein));
                _isPrimary = reader.Ordinal(nameof(DbProteinName.IsPrimary));
                _name = reader.Ordinal(nameof(DbProteinName.Name));
                _description = reader.Ordinal(nameof(DbProteinName.Description));
                _preferredName = reader.OptionalOrdinal(nameof(DbProteinName.PreferredName));
                _accession = reader.OptionalOrdinal(nameof(DbProteinName.Accession));
                _gene = reader.OptionalOrdinal(nameof(DbProteinName.Gene));
                _species = reader.OptionalOrdinal(nameof(DbProteinName.Species));
                _webSearchStatus = reader.OptionalOrdinal(nameof(DbProteinName.WebSearchStatus));
            }

            public DbProteinName Read()
            {
                var proteinId = _reader.GetNullableInt64(_protein);
                return new DbProteinName
                {
                    Id = _reader.GetNullableInt64(_id),
                    Version = _reader.GetNullableInt32(_version) ?? 0,
                    Protein = proteinId.HasValue ? new DbProtein { Id = proteinId } : null,
                    IsPrimary = (_reader.GetNullableInt32(_isPrimary) ?? 0) != 0,
                    Name = _reader.GetString(_name),
                    Description = _reader.GetString(_description),
                    PreferredName = _reader.GetString(_preferredName),
                    Accession = _reader.GetString(_accession),
                    Gene = _reader.GetString(_gene),
                    Species = _reader.GetString(_species),
                    WebSearchStatus = _reader.GetString(_webSearchStatus),
                };
            }
        }

        public Digestion GetDigestion()
        {
            return new Digestion(this);
        }

        // ReSharper disable once UnusedMethodReturnValue.Local
        private bool DigestProteins(SqliteConnection connection, IDictionary<String, ProtIdNames> protSequences, IProgressMonitor progressMonitor, ref IProgressStatus status)
        {
            progressMonitor.UpdateProgress(status = status.ChangeMessage(Resources.ProteomeDb_DigestProteins_Analyzing_protein_sequences));
            Dictionary<String, byte[]> subsequenceProteinIds = new Dictionary<string, byte[]>();
            foreach (var entry in protSequences)
            {
                if (progressMonitor.IsCanceled)
                {
                    return false;
                }
                long id = entry.Value.Id;
                byte[] idBytes = DbSubsequence.ProteinIdsToBytes(new[] {id});
                String proteinSequence = entry.Key;
                HashSet<string> subsequences = new HashSet<string>();
                for (int ich = 0; ich < proteinSequence.Length - MIN_SEQUENCE_LENGTH; ich++)
                {
                    String subsequence = proteinSequence.Substring(ich,
                        Math.Min(proteinSequence.Length - ich, MAX_SEQUENCE_LENGTH));
                    if (subsequences.Add(subsequence))
                    {
                        byte[] idListBytes;
                        if (!subsequenceProteinIds.TryGetValue(subsequence, out idListBytes))
                        {
                            subsequenceProteinIds.Add(subsequence, idBytes);
                        }
                        else
                        {
                            var bytesNew = new byte[idListBytes.Length + idBytes.Length];
                            Array.Copy(idListBytes, 0, bytesNew, 0, idListBytes.Length);
                            Array.Copy(idBytes, 0, bytesNew, idListBytes.Length, idBytes.Length);
                            subsequenceProteinIds[subsequence] = bytesNew;
                        }
                    }
                }
            }
            var current = new ProteomeDbSchema();
            SqliteOperations.ExecuteNonQuery(connection, current.DeleteSubsequences);
            var tuples = subsequenceProteinIds.ToArray();
            Array.Sort(tuples, (t1, t2) => StringComparer.Ordinal.Compare(t1.Key, t2.Key));
            using (var insertCommand = SqliteOperations.CreateCommand(connection, current.InsertSubsequence))
            {
                for (int iTuple = 0; iTuple < tuples.Length; iTuple++)
                {
                    if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status,
                        Resources.ProteomeDb_AddFastaFile_Saving_changes, iTuple*100/tuples.Length))
                    {
                        return false;
                    }
                    var tuple = tuples[iTuple];
                    SqliteOperations.SetParameter(insertCommand, nameof(DbSubsequence.Sequence), tuple.Key);
                    SqliteOperations.SetParameter(insertCommand, nameof(DbSubsequence.ProteinIdBytes), tuple.Value);
                    insertCommand.ExecuteNonQuery();
                }
            }
            return true;
        }

        //
        // Minimal amount of protein info sufficient for peptide uniqueness checks
        //
        public class MinimalProteinInfo
        {
            public string Sequence;
            public long Id;
            public string Gene;
            public string Species;
        }

        public IEnumerable<MinimalProteinInfo> GetMinimalProteinInfo()
        {
            using var connection = OpenConnection();
            using var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectMinimalProteinInfo);
            using var reader = new SqliteRowReader(cmd);
            int iSequence = reader.Ordinal(nameof(DbProtein.Sequence));
            int iId = reader.Ordinal(nameof(DbProtein.Id));
            int iGene = reader.Ordinal(nameof(DbProteinName.Gene));
            int iSpecies = reader.Ordinal(nameof(DbProteinName.Species));
            while (reader.Read())
            {
                yield return new MinimalProteinInfo
                {
                    Sequence = reader.GetString(iSequence),
                    Id = reader.GetInt64(iId),
                    Gene = reader.GetString(iGene),
                    Species = reader.GetString(iSpecies)
                };
            }
            yield return null; // Done
        }

        /// <summary>
        /// Access the web to resolve protein metadata not directly found in fasta file.
        /// The fasta text importer will have left search hints in ProteinMetadata.
        /// </summary>
        /// <param name="progressMonitor"></param>
        /// <param name="status"></param>
        /// <param name="fastaImporter">object that accesses the web, or pretends to if in a test</param>
        /// <param name="parseOnly">if true, attempt to parse protein metadata from descriptions but do not proceed to web access</param>
        /// <param name="done">will return true if there is nothing more to look up</param>
        /// <returns>true on success</returns>
        public bool LookupProteinMetadata(IProgressMonitor progressMonitor, ref IProgressStatus status, WebEnabledFastaImporter fastaImporter, bool parseOnly, out bool done)
        {
            var unsearchedProteins = new List<ProteinSearchInfo>();
            done = false;
            // If we're here, it's because the background loader is done digesting and has moved on to protein metadata,
            // or because the PeptideSettingsUI thread needs to have protein metadata resolved for uniqueness purposes before
            // it can proceed.   Either way, we should be working on a temp copy and be the only one needing write access, so get a lock now
            using (var connection = OpenWriteConnection()) // We may update the protdb file with web search results
            {
                if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status, Resources.ProteomeDb_LookupProteinMetadata_looking_for_unresolved_protein_details, 0))
                {
                    return false;
                }
                // get a list of proteins with unresolved metadata websearches
                IList<DbProteinName> allNames;
                using (var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectNames))
                {
                    allNames = ReadNames(cmd);
                }
                var proteinNames = allNames.Where(x => x.WebSearchInfo.NeedsSearch()).ToList();
                var proteinsToSearch =
                    proteinNames.Where(proteinName => (proteinName.GetProteinMetadata().GetPendingSearchTerm().Length > 0))
                        .ToList();
                if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status, Resources.ProteomeDb_LookupProteinMetadata_looking_for_unresolved_protein_details, 0))
                    return false;
                // and a list of proteins which have never been considered for metadata search
                var untaggedProteins = proteinNames.Where(proteinName => proteinName.WebSearchInfo.IsEmpty()).ToList();

                foreach (var untaggedProtein in untaggedProteins)
                {
                    untaggedProtein.SetWebSearchCompleted(); // by default take this out of consideration for next time
                    var metadata = untaggedProtein.GetProteinMetadata();
                    if (metadata.HasMissingMetadata())
                    {
                        var search = fastaImporter.ParseProteinMetaData(metadata);
                        if (search!=null)
                        {
                            metadata = untaggedProtein.ChangeProteinMetadata(metadata.Merge(search)); // don't stomp name by accident
                            metadata = untaggedProtein.ChangeProteinMetadata(metadata.ChangeWebSearchInfo(search.WebSearchInfo));
                        }
                    }
                    if (metadata.NeedsSearch())
                        proteinsToSearch.Add(untaggedProtein); // add to the list of things to commit back to the db
                }
                // Get the lengths of the sequences without getting the sequences themselves, for best speed
                var proteinIds = proteinsToSearch.Where(name => name.Protein != null)
                    .Select(name => name.Protein.Id.Value).Distinct().ToArray();
                var proteinLengths = new Dictionary<long, int>();
                using (var cmd = SqliteOperations.CreateCommand(connection.Connection, Schema.SelectProteinSequenceLengths(proteinIds)))
                using (var reader = new SqliteRowReader(cmd))
                {
                    while (reader.Read())
                    {
                        proteinLengths.Add(reader.GetInt64(0), reader.GetNullableInt32(1) ?? 0);
                        if (proteinLengths.Count % 100 == 0)  // Periodic cancellation check
                        {
                            if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status, Resources.ProteomeDb_LookupProteinMetadata_looking_for_unresolved_protein_details, 0))
                                return false;
                        }
                    }
                }
                foreach (var p in proteinsToSearch)
                {
                    int length = 0;
                    if (p.Protein?.Id != null)
                        proteinLengths.TryGetValue(p.Protein.Id.Value, out length);
                    unsearchedProteins.Add(new ProteinSearchInfo(p, length));
                }

                // Write back the names never considered for search before, now tagged with what was found
                // or that no search is possible
                UpdateNames(connection.Connection, untaggedProteins);

                if (unsearchedProteins.Any() && !parseOnly)
                {
                    int resultsCount = 0;
                    int unsearchedCount = unsearchedProteins.Count;
                    for (bool success = true; success;)
                    {
                        success = false; // Until we see at least one succeed this round
                        var results = new List<DbProteinName>();
                        if (progressMonitor.IsCanceled)
                            return false;

                        // The "true" arg means "do just one batch then return"
                        foreach (var result in fastaImporter.DoWebserviceLookup(unsearchedProteins, progressMonitor, true))
                        {
                            if (result != null)
                            {
                                string message = string.Format(Resources.ProteomeDb_LookupProteinMetadata_Retrieving_details_for__0__proteins,
                                                               unsearchedProteins.Count);
                                // Make it clearer when web access is faked during testing
                                if (fastaImporter.IsAccessFaked)
                                    message = @"FAKED: " + message;
                                if (!UpdateProgressAndCheckForCancellation(progressMonitor, ref status, message, 100*resultsCount++/unsearchedCount))
                                {
                                    return false;
                                }
                                success = true;
                                results.Add(result.ProteinDbInfo);
                            }
                        }
                        UpdateNames(connection.Connection, results); // save this batch
                        // Edit this list rather than rederive with database access
                        var hits = unsearchedProteins.Where(p => !p.GetProteinMetadata().NeedsSearch()).ToList();
                        foreach (var hit in hits)
                        {
                            unsearchedProteins.Remove(hit);
                        }
                    }
                }
                done = !unsearchedProteins.Any();
            } // End write connection
            return true;
        }

        /// <summary>
        /// Writes the metadata of protein names read from the file, in one transaction, counting
        /// up the version of each. Throws <see cref="StaleRowException"/> when a name was changed
        /// since it was read.
        /// </summary>
        private void UpdateNames(SqliteConnection connection, ICollection<DbProteinName> names)
        {
            if (names.Count == 0)
                return;
            using var transaction = connection.BeginTransaction();
            using var cmd = SqliteOperations.CreateCommand(connection, Schema.UpdateName);
            foreach (var name in names)
            {
                SqliteOperations.SetParameter(cmd, nameof(DbProteinName.Id), name.Id);
                SqliteOperations.SetParameter(cmd, nameof(DbProteinName.Version), name.Version);
                SqliteOperations.SetParameter(cmd, nameof(DbProteinName.Protein), name.Protein?.Id);
                SqliteOperations.SetParameter(cmd, nameof(DbProteinName.IsPrimary), name.IsPrimary);
                SetNameParameters(cmd, name);
                StaleRowException.ExecuteOnOneRow(cmd);
            }
            transaction.Commit();
            foreach (var name in names)
                name.Version++;
        }

        /// <summary>
        /// The proteins with <paramref name="proteinIds"/> that have a name, each with every
        /// name it has.
        /// </summary>
        internal IList<Protein> GetProteinsWithIds(SqliteConnection connection, IList<long> proteinIds)
        {
            if (proteinIds.Count == 0)
            {
                return new Protein[0];
            }

            return BatchUpArgumentsForFunction(ids =>
                ReadProteinsWithNames(connection, ids).Select(protein => new Protein(ProteomeDbPath, protein, protein.Names)),
                proteinIds, 1000);
        }

        /// <summary>
        /// The proteins with <paramref name="proteinIds"/> that have a name, with their names, in
        /// the order the file returns them.
        /// </summary>
        private IList<DbProtein> ReadProteinsWithNames(SqliteConnection connection, ICollection<long> proteinIds)
        {
            var proteins = new List<DbProtein>();
            if (proteinIds.Count == 0)
                return proteins;
            var proteinsById = new Dictionary<long, DbProtein>();
            using var cmd = SqliteOperations.CreateCommand(connection, Schema.SelectProteinsWithNames(proteinIds.Count));
            int i = 0;
            foreach (var id in proteinIds)
                SqliteOperations.SetParameter(cmd, Schema.IdParameter(i++), id);
            using var reader = new SqliteRowReader(cmd);
            int iProteinId = reader.Ordinal(Schema.ProteinIdColumn);
            int iProteinVersion = reader.Ordinal(Schema.ProteinVersionColumn);
            int iSequence = reader.Ordinal(nameof(DbProtein.Sequence));
            var nameReader = new ProteinNameReader(reader);
            while (reader.Read())
            {
                long proteinId = reader.GetInt64(iProteinId);
                if (!proteinsById.TryGetValue(proteinId, out var protein))
                {
                    protein = new DbProtein
                    {
                        Id = proteinId,
                        Version = reader.GetInt32(iProteinVersion),
                        Sequence = reader.GetString(iSequence)
                    };
                    proteinsById.Add(proteinId, protein);
                    proteins.Add(protein);
                }
                var name = nameReader.Read();
                name.Protein = protein;
                protein.Names.Add(name);
            }
            return proteins;
        }

        /// <summary>
        /// The ids of the proteins with a name one of whose <paramref name="columns"/> is LIKE
        /// <paramref name="pattern"/>, primary names first and then by name, at most
        /// <paramref name="maxResults"/>.
        /// </summary>
        internal IList<long> GetProteinIdsMatching(SqliteConnection connection, IEnumerable<string> columns, string pattern, int maxResults)
        {
            using var cmd = SqliteOperations.CreateCommand(connection, Schema.SelectProteinIdsMatching(columns));
            SqliteOperations.SetParameter(cmd, Schema.PatternParameter(0), pattern);
            SqliteOperations.SetParameter(cmd, Schema.MaxResultsParameter, maxResults);
            var ids = new List<long>();
            using var reader = new SqliteRowReader(cmd);
            while (reader.Read())
                ids.Add(reader.GetInt64(0));
            return ids;
        }

        internal IList<TResult> BatchUpArgumentsForFunction<TArg, TResult>(Func<ICollection<TArg>, IEnumerable<TResult>> function,
            IList<TArg> arguments, int maxBatchSize)
        {
            var processedArgumentCount = 0;
            List<TResult> results = new List<TResult>();
            for (var batchSize = Math.Min(maxBatchSize, arguments.Count); ; )  // A retry loop in case our query overwhelms SQLite
            {
                try
                {
                    while (processedArgumentCount < arguments.Count)
                    {
                        CancellationToken.ThrowIfCancellationRequested();
                        results.AddRange(function(arguments.Skip(processedArgumentCount).Take(batchSize).ToArray()));
                        processedArgumentCount += batchSize;
                    }
                    return results;
                }
                catch (Exception)
                {
                    // Failed - probably due to too-large query
                    batchSize /= 2;
                    if (batchSize < 1)
                    {
                        throw;
                    }
                }
            } // End dynamic query size loop
        }
    }
}
