/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2011 University of Washington - Seattle, WA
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

using Microsoft.Data.Sqlite;
using pwiz.Common.Database;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util.Extensions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Model.Irt
{
    public class DatabaseOpeningException : CalculatorException
    {
        public DatabaseOpeningException(string message) : base(message)
        {
        }

        public DatabaseOpeningException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    public class IrtDb : Immutable, IValidating
    {
        public const string EXT = ".irtdb";

        public static string FILTER_IRTDB => TextUtil.FileDialogFilter(IrtResources.IrtDb_FILTER_IRTDB_iRT_Database_Files, EXT);

        public const int SCHEMA_VERSION_CURRENT = 2;

        private readonly string _path;
        private readonly ReaderWriterLock _databaseLock;

        private DateTime _modifiedTime;
        private TargetMap<double> _dictStandards;
        private TargetMap<TargetInfo> _dictLibrary;

        private IrtDb(string path)
        {
            _path = path;
            _databaseLock = new ReaderWriterLock();
        }

        public void Validate()
        {
            // Set the modified time to the modified time for the database path
            try
            {
                _modifiedTime = File.GetLastWriteTime(_path);
            }
            catch (Exception)
            {
                _modifiedTime = new DateTime();
            }

            UnknownScore = ChooseUnknownScore(PeptideScores.Select(score => score.Value));
        }

        public static double ChooseUnknownScore(IEnumerable<double> scores)
        {
            double min = double.MaxValue, minNext = double.MaxValue;
            foreach (var score in scores)
            {
                if (score < min)
                {
                    minNext = min;
                    min = score;
                }
                else if (min < score && score < minNext)
                {
                    minNext = score;
                }
            }
            if (min == double.MaxValue)
                return 0;
            else if (minNext == double.MaxValue)
                return min - 5;
            else
                return min - (minNext - min) * 2;
        }


        public double UnknownScore { get; private set; }

        public IEnumerable<KeyValuePair<Target, double>> PeptideScores => DictStandards.Concat(
            DictLibrary.Select(kvp => new KeyValuePair<Target, double>(kvp.Key, kvp.Value.Irt)));

        private IDictionary<Target, double> DictStandards
        {
            get => _dictStandards;
            set => _dictStandards = new TargetMap<double>(value);
        }

        private IDictionary<Target, TargetInfo> DictLibrary
        {
            get => _dictLibrary;
            set => _dictLibrary = new TargetMap<TargetInfo>(value);
        }

        private SqliteConnectionWithLock OpenReadConnection()
        {
            return new SqliteConnectionWithLock(_path, _databaseLock, false);
        }

        private SqliteConnectionWithLock OpenWriteConnection()
        {
            return new SqliteConnectionWithLock(_path, _databaseLock, true);
        }

        public IEnumerable<Target> StandardPeptides => DictStandards.Keys;

        public bool IsStandard(Target seq)
        {
            return DictStandards.ContainsKey(seq);
        }

        public int StandardPeptideCount => DictStandards.Count;

        public IEnumerable<Target> LibraryPeptides => DictLibrary.Keys;

        public int LibraryPeptideCount => DictLibrary.Count;

        public bool Redundant {get; private set; }

        public string DocumentXml { get; private set; }

        public IrtRegressionType RegressionType { get; private set; }

        public double? ScoreSequence(Target seq)
        {
            if (seq == null)
                return null;
            if (DictStandards.TryGetValue(seq, out var irt))
                return irt;
            if (DictLibrary.TryGetValue(seq, out var info))
                return info.Irt;
            return null;
        }

        public IEnumerable<double> GetHistory(Target seq)
        {
            return seq != null && DictLibrary.TryGetValue(seq, out var info) ? info.PrevIrts : null;
        }

        public bool TryGetLatestHistory(Target seq, out double history)
        {
            if (seq != null && DictLibrary.TryGetValue(seq, out var info))
            {
                var latest = info.LatestIrt;
                if (latest.HasValue)
                {
                    history = latest.Value;
                    return true;
                }
            }
            history = 0;
            return false;
        }

        public IList<DbIrtPeptide> ReadPeptides()
        {
            using var connection = OpenReadConnection();
            return ReadPeptides(connection.Connection, new IrtDbSchema(connection.Connection));
        }

        /// <summary>The earlier iRTs of the library peptides, or null when the database is not redundant.</summary>
        public IList<DbIrtHistory> ReadHistories()
        {
            using var connection = OpenReadConnection();
            return ReadHistories(connection.Connection, new IrtDbSchema(connection.Connection));
        }

        /// <summary>
        /// The peptides of the database. A peptide without a <see cref="DbIrtPeptide.TimeSource"/>
        /// column reads as of unknown time source.
        /// </summary>
        private static List<DbIrtPeptide> ReadPeptides(SqliteConnection connection, IrtDbSchema schema)
        {
            var peptides = new List<DbIrtPeptide>();
            using var command = SqliteOperations.CreateCommand(connection, schema.SelectPeptides);
            using var reader = new SqliteRowReader(command);
            int id = reader.Ordinal(nameof(DbIrtPeptide.Id));
            int peptideModSeq = reader.Ordinal(nameof(DbIrtPeptide.PeptideModSeq));
            int irt = reader.Ordinal(nameof(DbIrtPeptide.Irt));
            int standard = reader.Ordinal(nameof(DbIrtPeptide.Standard));
            int timeSource = reader.OptionalOrdinal(nameof(DbIrtPeptide.TimeSource));
            while (reader.Read())
            {
                peptides.Add(new DbIrtPeptide
                {
                    Id = reader.GetInt64(id),
                    PeptideModSeq = reader.GetString(peptideModSeq),
                    Irt = reader.GetDouble(irt),
                    Standard = reader.GetBoolean(standard),
                    TimeSource = reader.GetNullableInt32(timeSource),
                });
            }
            return peptides;
        }

        private static List<DbIrtHistory> ReadHistories(SqliteConnection connection, IrtDbSchema schema)
        {
            if (!schema.IsRedundant)
                return null;
            var histories = new List<DbIrtHistory>();
            using var command = SqliteOperations.CreateCommand(connection, schema.SelectHistories);
            using var reader = new SqliteRowReader(command);
            int id = reader.Ordinal(nameof(DbIrtHistory.Id));
            int peptideId = reader.Ordinal(nameof(DbIrtHistory.PeptideId));
            int irt = reader.Ordinal(nameof(DbIrtHistory.Irt));
            int saveTime = reader.Ordinal(nameof(DbIrtHistory.SaveTime));
            while (reader.Read())
            {
                histories.Add(new DbIrtHistory
                {
                    Id = reader.GetInt64(id),
                    PeptideId = reader.GetInt64(peptideId),
                    Irt = reader.GetDouble(irt),
                    SaveTime = reader.GetString(saveTime),
                });
            }
            return histories;
        }

        private static string ReadDocumentXml(SqliteConnection connection, IrtDbSchema schema)
        {
            if (!schema.DocumentXml.HasColumn(IrtDbSchema.COLUMN_XML))
                return null;
            using var command = SqliteOperations.CreateCommand(connection, schema.SelectXml);
            return Convert.ToString(command.ExecuteScalar());
        }

        private static IrtRegressionType ReadRegressionType(SqliteConnection connection, IrtDbSchema schema)
        {
            if (!schema.DocumentXml.HasColumn(IrtDbSchema.COLUMN_REGRESSION_TYPE))
                return null;
            using var command = SqliteOperations.CreateCommand(connection, schema.SelectRegressionType);
            return IrtRegressionType.FromName(Convert.ToString(command.ExecuteScalar()));
        }

        #region Property change methods

        private IrtDb Load(IProgressMonitor loadMonitor, IProgressStatus status, out IList<DbIrtPeptide> dbPeptides)
        {
            List<DbIrtPeptide> rawPeptides;
            List<DbIrtHistory> history;
            string documentXml;
            IrtRegressionType regressionType;
            using (var connection = OpenReadConnection())
            {
                var schema = new IrtDbSchema(connection.Connection);
                rawPeptides = ReadPeptides(connection.Connection, schema);
                history = ReadHistories(connection.Connection, schema);
                documentXml = ReadDocumentXml(connection.Connection, schema);
                regressionType = ReadRegressionType(connection.Connection, schema);
            }
            dbPeptides = rawPeptides;
            var result = ChangeProp(ImClone(this), im =>
            {
                im.LoadPeptides(rawPeptides, history);
                im.Redundant = history != null;
                im.DocumentXml = documentXml;
                im.RegressionType = regressionType;
            });
            // Not really possible to show progress, unless we switch to raw reading
            loadMonitor?.UpdateProgress(status.ChangePercentComplete(100));
            return result;
        }

        public IrtDb UpdatePeptides(ICollection<DbIrtPeptide> newPeptides, IProgressMonitor monitor = null)
        {
            var docType = newPeptides.Any(p => !(p?.Target?.IsProteomic ?? true))
                ? SrmDocument.DOCUMENT_TYPE.mixed
                : SrmDocument.DOCUMENT_TYPE.proteomic;

            var msg = Helpers.PeptideToMoleculeTextMapper.Translate(IrtResources.IrtDb_UpdatePeptides_Updating_peptides, docType); // Perform "peptide"->"molecule" translation as needed

            IProgressStatus status = new ProgressStatus(msg);
            monitor?.UpdateProgress(status);
            return UpdatePeptides(newPeptides, monitor, ref status);
        }

        public IrtDb UpdatePeptides(ICollection<DbIrtPeptide> newPeptides, IProgressMonitor monitor, ref IProgressStatus status)
        {
            using (var connection = OpenWriteConnection())
            using (var transaction = connection.Connection.BeginTransaction())
            {
                var schema = new IrtDbSchema(connection.Connection);
                using var delete = SqliteOperations.CreateCommand(connection.Connection, schema.DeletePeptide);
                using var insert = SqliteOperations.CreateCommand(connection.Connection, schema.InsertPeptide);
                using var update = SqliteOperations.CreateCommand(connection.Connection, schema.UpdatePeptide);

                var newTargets = newPeptides.Select(pep => pep.ModifiedTarget).ToHashSet();
                var existingPeps = new Dictionary<Target, DbIrtPeptide>();
                foreach (var pep in ReadPeptides(connection.Connection, schema))
                {
                    // Remove peptides that are no longer in the list
                    if (!newTargets.Contains(pep.ModifiedTarget))
                    {
                        DeletePeptide(delete, pep);
                        continue;
                    }

                    if (!existingPeps.TryGetValue(pep.ModifiedTarget, out var tryGetPep))
                    {
                        existingPeps[pep.ModifiedTarget] = pep;
                    }
                    else if (pep.Standard && !tryGetPep.Standard)
                    {
                        // Delete library peptide if it is also a standard
                        DeletePeptide(delete, tryGetPep);
                        existingPeps[pep.ModifiedTarget] = pep;
                    }
                }

                // Add or update peptides that have changed from the old list
                var i = 0;
                foreach (var pep in newPeptides)
                {
                    if (monitor != null)
                    {
                        if (monitor.IsCanceled)
                            return null;
                        monitor.UpdateProgress(status = status.ChangePercentComplete(i++ * 100 / newPeptides.Count));
                    }

                    if (existingPeps.TryGetValue(pep.ModifiedTarget, out var pepExisting))
                    {
                        pep.Id = pepExisting.Id;
                        if (Equals(pep, pepExisting))
                            continue;
                        pepExisting.Irt = pep.Irt;
                        pepExisting.Standard = pep.Standard;
                        pepExisting.TimeSource = pep.TimeSource;
                        SetPeptideParameters(update, pepExisting);
                        SqliteOperations.SetParameter(update, nameof(DbIrtPeptide.Id), pepExisting.Id.Value);
                        StaleRowException.ExecuteOnOneRow(update);
                    }
                    else
                    {
                        SetPeptideParameters(insert, pep);
                        pep.Id = (long) insert.ExecuteScalar();
                    }
                }

                if (schema.IsRedundant)
                    SqliteOperations.ExecuteNonQuery(connection.Connection, schema.DeleteUnusedHistories);

                transaction.Commit();
            }

            monitor?.UpdateProgress(status = status.Complete());
            return ChangeProp(ImClone(this), im => im.LoadPeptides(newPeptides, Redundant ? ReadHistories() : null));
        }

        public IrtDb AddHistories(IDictionary<Target, double> histories)
        {
            if (histories == null || histories.Count == 0)
                return this;
            else if (!Redundant)
                throw new InvalidOperationException();

            var saveTime = new TimeStampISO8601();

            if (!(histories is TargetMap<double>))
                histories = new TargetMap<double>(histories.Select(h => new KeyValuePair<Target, double>(h.Key, h.Value)));

            var newDict = new Dictionary<Target, TargetInfo>(DictLibrary.Count);
            using (var connection = OpenWriteConnection())
            using (var transaction = connection.Connection.BeginTransaction())
            {
                var schema = new IrtDbSchema(connection.Connection);
                using var insert = SqliteOperations.CreateCommand(connection.Connection, schema.InsertHistory);
                foreach (var existing in DictLibrary)
                {
                    var info = existing.Value;
                    if (histories.TryGetValue(existing.Key, out var addHistory))
                    {
                        var histObj = new DbIrtHistory(info.DbId, addHistory, saveTime);
                        SqliteOperations.SetParameter(insert, nameof(DbIrtHistory.PeptideId), histObj.PeptideId);
                        SqliteOperations.SetParameter(insert, nameof(DbIrtHistory.Irt), histObj.Irt);
                        SqliteOperations.SetParameter(insert, nameof(DbIrtHistory.SaveTime), histObj.SaveTime);
                        insert.ExecuteNonQuery();

                        info = new TargetInfo(info, addHistory);
                    }
                    newDict[existing.Key] = info;
                }
                transaction.Commit();
            }

            return ChangeProp(ImClone(this), im => DictLibrary = newDict);
        }

        private void LoadPeptides(ICollection<DbIrtPeptide> peptides, IEnumerable<DbIrtHistory> histories)
        {
            var dictStandards = new Dictionary<Target, double>();
            var dictLibrary = new Dictionary<Target, TargetInfo>(peptides.Count);

            var dictHistory = new Dictionary<long, List<DbIrtHistory>>();
            foreach (var history in histories ?? Enumerable.Empty<DbIrtHistory>())
            {
                if (!dictHistory.TryGetValue(history.PeptideId, out var list))
                    dictHistory.Add(history.PeptideId, new List<DbIrtHistory> { history });
                else
                    list.Add(history);
            }

            foreach (var pep in peptides)
            {
                try
                {
                    // Unnormalized modified sequences will not match anything.  The user interface
                    // attempts to enforce only normalized modified sequences, but this extra protection
                    // handles irtdb files created before normalization was implemented, or edited outside
                    // Skyline.
                    if (pep.Standard)
                    {
                        dictStandards.Add(pep.GetNormalizedModifiedSequence(), pep.Irt);
                    }
                    else
                    {
                        dictHistory.TryGetValue(pep.Id.Value, out var hist);
                        dictLibrary.Add(pep.GetNormalizedModifiedSequence(), new TargetInfo(pep.Id.Value, pep.Irt, hist));
                    }
                }
                catch (ArgumentException)
                {
                }
            }

            DictStandards = dictStandards;
            DictLibrary = dictLibrary;
        }

        public IrtDb SetDocumentXml(SrmDocument doc, string oldXml)
        {
            var documentXml = GenerateDocumentXml(StandardPeptides, doc, oldXml);

            using (var connection = OpenWriteConnection())
            using (var transaction = connection.Connection.BeginTransaction())
            {
                var schema = UpgradeDocumentXml(connection.Connection);
                using (var command = SqliteOperations.CreateCommand(connection.Connection, schema.UpdateXml))
                {
                    SqliteOperations.SetParameter(command, IrtDbSchema.COLUMN_XML, documentXml);
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            }

            return ChangeProp(ImClone(this), im => im.DocumentXml = documentXml);
        }

        public IrtDb SetRegressionType(IrtRegressionType regressionType)
        {
            using (var connection = OpenWriteConnection())
            using (var transaction = connection.Connection.BeginTransaction())
            {
                var schema = UpgradeDocumentXml(connection.Connection);
                using (var command = SqliteOperations.CreateCommand(connection.Connection, schema.UpdateRegressionType))
                {
                    SqliteOperations.SetParameter(command, IrtDbSchema.COLUMN_REGRESSION_TYPE, regressionType.Name);
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            }

            return ChangeProp(ImClone(this), im => im.RegressionType = regressionType);
        }

        public IrtDb SetRedundant(bool redundant)
        {
            if (redundant == Redundant)
                return this;

            using (var connection = OpenWriteConnection())
            using (var transaction = connection.Connection.BeginTransaction())
            {
                var schema = new IrtDbSchema(connection.Connection);
                if (redundant && !schema.IsRedundant)
                {
                    foreach (var sql in new IrtDbSchema().CreateHistoryStatements)
                        SqliteOperations.ExecuteNonQuery(connection.Connection, sql);
                }
                else if (!redundant && schema.IsRedundant)
                {
                    SqliteOperations.ExecuteNonQuery(connection.Connection, schema.DropHistory);
                }
                transaction.Commit();
            }

            return ChangeProp(ImClone(this), im => im.Redundant = redundant);
        }

        #endregion

        #region object overrides

        public bool Equals(IrtDb other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;
            return Equals(other._path, _path) &&
                   other._modifiedTime.Equals(_modifiedTime);
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != typeof(IrtDb)) return false;
            return Equals((IrtDb)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (_path.GetHashCode() * 397) ^ _modifiedTime.GetHashCode();
            }
        }

        #endregion

        public static IrtDb CreateIrtDb(string path)
        {
            using (var connection = SqliteOperations.OpenConnection(path, true))
            using (var transaction = connection.BeginTransaction())
            {
                var schema = new IrtDbSchema();
                schema.Create(connection);
                var versionInfo = new DbVersionInfo { SchemaVersion = SCHEMA_VERSION_CURRENT };
                using (var insert = SqliteOperations.CreateCommand(connection, schema.InsertVersionInfo))
                {
                    SqliteOperations.SetParameter(insert, nameof(DbVersionInfo.SchemaVersion), versionInfo.SchemaVersion);
                    insert.ExecuteNonQuery();
                }
                transaction.Commit();
            }

            // Use null monitor to throw on error (just created, so failure is unexpected)
            IProgressStatus status = new ProgressStatus();
            return GetIrtDb(path, null, ref status);
        }

        /// <summary>
        /// Opens an iRT database, throwing DatabaseOpeningException on error.
        /// For background loading with progress reporting, use the overload that takes IProgressMonitor.
        /// </summary>
        public static IrtDb GetIrtDb(string path)
        {
            return GetIrtDb(path, out _);
        }

        /// <summary>
        /// Opens an iRT database, throwing DatabaseOpeningException on error.
        /// For background loading with progress reporting, use the overload that takes IProgressMonitor.
        /// </summary>
        public static IrtDb GetIrtDb(string path, out IList<DbIrtPeptide> dbPeptides)
        {
            // Passing null for loadMonitor causes exceptions to be thrown directly to caller
            // (see catch block below that checks for null monitor)
            IProgressStatus status = new ProgressStatus();
            return GetIrtDb(path, null, ref status, out dbPeptides);
        }

        public static IrtDb GetIrtDb(string path, IProgressMonitor loadMonitor, ref IProgressStatus status)
        {
            return GetIrtDb(path, loadMonitor, ref status, out _);
        }

        //Throws DatabaseOpeningException
        public static IrtDb GetIrtDb(string path, IProgressMonitor loadMonitor, ref IProgressStatus status, out IList<DbIrtPeptide> dbPeptides)
        {
            status = status.ChangeMessage(string.Format(IrtResources.IrtDb_GetIrtDb_Loading_iRT_database__0_, path));
            loadMonitor?.UpdateProgress(status);

            try
            {
                if (path == null)
                    throw new DatabaseOpeningException(IrtResources.IrtDb_GetIrtDb_Database_path_cannot_be_null);

                if (!File.Exists(path))
                    throw new DatabaseOpeningException(string.Format(IrtResources.IrtDb_GetIrtDb_The_file__0__does_not_exist_, path));

                string message;
                Exception xInner;
                try
                {
                    //Check for a valid SQLite file and that it has our schema
                    //Allow only one thread at a time to read from the same path
                    return new IrtDb(path).Load(loadMonitor, status, out dbPeptides);
                }
                catch (UnauthorizedAccessException x)
                {
                    message = string.Format(IrtResources.IrtDb_GetIrtDb_You_do_not_have_privileges_to_access_the_file__0_, path);
                    xInner = x;
                }
                catch (DirectoryNotFoundException x)
                {
                    message = string.Format(IrtResources.IrtDb_GetIrtDb_The_path_containing__0__does_not_exist, path);
                    xInner = x;
                }
                catch (FileNotFoundException x)
                {
                    message = string.Format(IrtResources.IrtDb_GetIrtDb_The_file__0__could_not_be_created_Perhaps_you_do_not_have_sufficient_privileges, path);
                    xInner = x;
                }
                catch (SqliteException x)
                {
                    message = string.Format(IrtResources.IrtDb_GetIrtDb_The_file__0__is_not_a_valid_iRT_database_file, path);
                    xInner = x;
                }
                catch (Exception x)
                {
                    message = string.Format(Resources.IrtDb_GetIrtDb_The_file__0__could_not_be_opened, path);
                    xInner = x;
                }

                throw new DatabaseOpeningException(message, xInner);
            }
            catch (DatabaseOpeningException x)
            {
                // When loadMonitor is null, throw exception directly to caller.
                // When loadMonitor is provided, report error through progress system and return null.
                if (loadMonitor == null)
                    throw;
                loadMonitor.UpdateProgress(status.ChangeErrorException(x));
                dbPeptides = Array.Empty<DbIrtPeptide>();
                return null;
            }
        }

        public static string GenerateDocumentXml(IEnumerable<Target> standards, SrmDocument doc, string oldXml)
        {
            if (doc == null)
                return null;

            // Minimize document to only the peptides we need
            var minimalPeptides = standards.ToHashSet();

            var addPeptides = new Dictionary<Target, PeptideDocNode>();
            if (!string.IsNullOrEmpty(oldXml))
            {
                try
                {
                    using (var reader = new StringReader(oldXml))
                    {
                        var oldDoc = (SrmDocument)new XmlSerializer(typeof(SrmDocument)).Deserialize(reader);
                        addPeptides = oldDoc.Molecules.Where(pep => minimalPeptides.Contains(pep.ModifiedTarget))
                            .ToDictionary(pep => pep.ModifiedTarget, pep => pep.RemoveFastaSequence());
                    }
                }
                catch
                {
                    // ignored
                }
            }

            foreach (var nodePep in doc.Molecules.Where(pep => minimalPeptides.Contains(pep.ModifiedTarget)))
            {
                var addPep = nodePep.RemoveFastaSequence();
                if (addPeptides.TryGetValue(nodePep.ModifiedTarget, out var existing))
                    addPep = addPep.Merge(existing);
                addPeptides[nodePep.ModifiedTarget] = addPep;
            }

            var peptides = new List<PeptideDocNode>();
            Dictionary<Target, PeptideDocNode> standardPeps = null; // Only create this once, if necessary
            bool addedDocPeptides = false;
            foreach (var nodePep in addPeptides.Values)
            {
                // Remove MS1 transitions which can be recalculated and are not useful
                var nodePepMinimal = RemoveMs1Transitions(nodePep);
                var nodeTranGroup = nodePepMinimal.TransitionGroups.FirstOrDefault();
                if (nodeTranGroup != null)
                {
                    var transitions = nodeTranGroup.Transitions.Where(tran => tran.ResultsRank.HasValue)
                        .OrderBy(tran => tran.ResultsRank.Value)
                        .Select(tran => tran.ChangeResults(null))
                        .Cast<DocNode>().ToList();
                    if (transitions.Count < 3)
                    {
                        // CONSIDER: We could also rank by the library ranking which might
                        // allow us to get valid relative transition abundance based on a library
                        // spectrum, e.g. if the source was DDA data and only chromatograms for
                        // the precursors were extracted.
                        // Here that case is handled for the CiRT peptides where we have stored
                        // the relative transition abundance reported in the paper.
                        standardPeps ??= IrtStandard.CIRT.GetDocument().Peptides.ToDictionary(p => p.Target, p => p);
                        if (standardPeps.TryGetValue(nodePep.Target, out var nodePepStandard))
                        {
                            peptides.Add(nodePepStandard);
                            continue;
                        }
                    }

                    if (transitions.Count > 0)
                    {
                        var nodePepNew = (PeptideDocNode)nodePepMinimal.ChangeChildren(new[]
                            { nodeTranGroup.ChangeResults(null).ChangeChildren(transitions) });
                        peptides.Add(nodePepNew.ChangeResults(null));
                        addedDocPeptides = true;
                    }
                }
            }
            if (peptides.Count == 0)
                return null;
            if (peptides.Count < minimalPeptides.Count)
            {
                // If this document does not contain the full set of standard peptides, but there is a built-in IrtStandard that does have them all
                // then return null so that the built-in standard will be used instead of the incomplete document xml.
                var matchingStandard = IrtStandard.WhichStandard(minimalPeptides);
                if (matchingStandard != null)
                {
                    return null;
                }
            }


            // Empty peptide list with iRT standards name
            var nodePepGroup = new PeptideGroupDocNode(new PeptideGroup(), Annotations.EMPTY,
                Resources.IrtDb_MakeDocumentXml_iRT_standards, string.Empty,
                Array.Empty<PeptideDocNode>(), false);

            if (!addedDocPeptides)
                doc = IrtStandard.CIRT.GetDocument();   // All CiRT peptides so start with the CiRT document
            else
            {
                // Clear some settings to make the document smaller and so that they won't get imported into a document
                doc = (SrmDocument)doc.ChangeMeasuredResults(null).ChangeChildren(new[] { nodePepGroup });
                doc = doc.ChangeSettings(doc.Settings.ChangePeptideLibraries(libs =>
                    libs.ChangeLibraries(new List<LibrarySpec>(), new List<Library>())));
            }

            // Add the peptides after clearing the libraries so they preserve their library ranking
            peptides.Sort((nodePep1, nodePep2) => nodePep1.ModifiedTarget.CompareTo(nodePep2.ModifiedTarget));
            doc = (SrmDocument) doc.ChangeChildren(new []
            {
                new PeptideGroupDocNode(new PeptideGroup(), Annotations.EMPTY,
                    Resources.IrtDb_MakeDocumentXml_iRT_standards, string.Empty, peptides.ToArray(), false)
            });

            using (var writer = new XmlStringWriter())
            using (var writer2 = new XmlTextWriter(writer))
            {
                doc.Serialize(writer2, null, SkylineVersion.CURRENT, null);
                return writer.ToString();
            }
        }

        private static PeptideDocNode RemoveMs1Transitions(PeptideDocNode nodePep)
        {
            var nodeGroup = nodePep.TransitionGroups.FirstOrDefault();
            if (nodePep.TransitionGroupCount > 1)
            {
                // Take the precursor with the most peak area.
                // This assumes that they start out comparable and that removing the MS1
                // transitions may leave them with nothing to compare by.
                nodeGroup = nodePep.TransitionGroups.OrderByDescending(g =>
                    g.Transitions.Sum(t => t.GetPeakArea(-1))).First();
            }

            if (nodeGroup == null)
                return nodePep;

            var listTrans = new List<DocNode>(nodeGroup.Transitions.Where(t => !t.IsMs1));
            nodeGroup = (TransitionGroupDocNode)nodeGroup.ChangeChildrenChecked(listTrans);

            return (PeptideDocNode)nodePep.ChangeChildrenChecked(new[] { nodeGroup });
        }

        /// <summary>
        /// Gives the database the current <see cref="IrtDbSchema.DocumentXml"/> table, with its
        /// one row, and returns the schema it then has.
        /// </summary>
        private static IrtDbSchema UpgradeDocumentXml(SqliteConnection connection)
        {
            foreach (var sql in new IrtDbSchema(connection).UpgradeDocumentXmlStatements(new IrtDbSchema()))
                SqliteOperations.ExecuteNonQuery(connection, sql);
            var schema = new IrtDbSchema(connection);
            using (var count = SqliteOperations.CreateCommand(connection, schema.CountDocumentXmlRows))
            {
                if (Convert.ToInt64(count.ExecuteScalar()) == 0)
                    SqliteOperations.ExecuteNonQuery(connection, schema.InsertDocumentXmlRow);
            }
            return schema;
        }

        public static HashSet<Target> CheckForDuplicates(IEnumerable<DbIrtPeptide> standards, IEnumerable<DbIrtPeptide> library)
        {
            return standards.Select(pep => pep.ModifiedTarget)
                .Intersect(library.Select(pep => pep.ModifiedTarget)).ToHashSet();
        }

        public IrtDb RemoveDuplicateLibraryPeptides()
        {
            using (var connection = OpenWriteConnection())
            using (var transaction = connection.Connection.BeginTransaction())
            {
                var schema = new IrtDbSchema(connection.Connection);
                SqliteOperations.ExecuteNonQuery(connection.Connection, schema.DeleteLibraryPeptidesThatAreStandards);
                if (schema.IsRedundant)
                    SqliteOperations.ExecuteNonQuery(connection.Connection, schema.DeleteUnusedHistories);
                transaction.Commit();
            }
            return ChangeProp(ImClone(this), im => { im.LoadPeptides(ReadPeptides(), ReadHistories()); });
        }

        private static void DeletePeptide(SqliteCommand delete, DbIrtPeptide peptide)
        {
            SqliteOperations.SetParameter(delete, nameof(DbIrtPeptide.Id), peptide.Id.Value);
            StaleRowException.ExecuteOnOneRow(delete);
        }

        /// <summary>
        /// Sets every column of a peptide; the statement uses those the database has.
        /// </summary>
        private static void SetPeptideParameters(SqliteCommand command, DbIrtPeptide peptide)
        {
            SqliteOperations.SetParameter(command, nameof(DbIrtPeptide.PeptideModSeq), peptide.PeptideModSeq);
            SqliteOperations.SetParameter(command, nameof(DbIrtPeptide.Irt), peptide.Irt);
            SqliteOperations.SetParameter(command, nameof(DbIrtPeptide.Standard), peptide.Standard);
            SqliteOperations.SetParameter(command, nameof(DbIrtPeptide.TimeSource), peptide.TimeSource);
        }

        private class TargetInfo
        {
            public TargetInfo(long dbId, double irt, IEnumerable<DbIrtHistory> prevIrts)
            {
                DbId = dbId;
                Irt = irt;

                // SaveTimes are ISO 8601 strings, which can be sorted lexicographically.
                _prevIrts = prevIrts != null
                    ? new List<double>(prevIrts.OrderBy(hist => hist.SaveTime).Select(hist => hist.Irt))
                    : null;
            }

            public TargetInfo(TargetInfo other, double newIrt)
            {
                DbId = other.DbId;
                Irt = other.Irt;
                _prevIrts = new List<double>();
                if (other._prevIrts != null)
                    _prevIrts.AddRange(other._prevIrts);
                _prevIrts.Add(newIrt);
            }

            public long DbId { get; }
            public double Irt { get; }

            private readonly List<double> _prevIrts;
            public IEnumerable<double> PrevIrts => _prevIrts;
            public double? LatestIrt => _prevIrts != null && _prevIrts.Count > 0 ? _prevIrts.Last() : null;
        }
    }
}
