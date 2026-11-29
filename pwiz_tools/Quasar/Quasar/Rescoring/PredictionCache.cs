/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.Data;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>A precursor to predict: its form and the protein text of the precursor table.</summary>
    public readonly struct PredictionRequest
    {
        public PredictionRequest(PeptideForm form, string proteins)
        {
            Form = form;
            Proteins = proteins;
        }

        public PeptideForm Form { get; }
        public string Proteins { get; }
    }

    /// <summary>
    /// A predicted precursor: its library entry (fragments and RT) and, when the prediction
    /// included it, its ion mobility and CCS. A run without ion mobility never reads them.
    /// </summary>
    public sealed class PredictedPrecursor
    {
        public PredictedPrecursor(LibraryEntry entry, double? ionMobility = null, double? ccs = null)
        {
            Entry = entry;
            IonMobility = ionMobility;
            Ccs = ccs;
        }

        public LibraryEntry Entry { get; }
        public double? IonMobility { get; }
        public double? Ccs { get; }
        public bool HasCcs => Ccs.HasValue;
    }

    /// <summary>Predicts spectra and RT, and CCS when asked, for precursors.</summary>
    public interface IPrecursorPredictor
    {
        /// <summary>A text naming the model and every setting that changes a prediction: the library's identity.</summary>
        string Identity { get; }

        /// <summary>
        /// Predicts <paramref name="requests"/>, working in <paramref name="workDirectory"/>; with
        /// <paramref name="withCcs"/> each precursor's CCS too (a run with ion mobility needs it).
        /// </summary>
        List<PredictedPrecursor> Predict(IReadOnlyList<PredictionRequest> requests, string workDirectory, bool withCcs);
    }

    /// <summary>
    /// The predicted library rescoring searches, kept as a BiblioSpec library that grows across
    /// runs (doc 13, "Prediction cost and caching"): one blib per predictor identity in the cache
    /// folder, <c>quasar-library.&lt;hash&gt;.blib</c>, holding targets and their decoys with the
    /// <c>DecoyPairs</c> table (Osprey's library contract, Osprey doc 24), so Osprey and Skyline read
    /// it. Each run looks its precursors up by <see cref="PeptideForm.Key"/>, predicts only the
    /// missing ones and appends them; results are reported in a separate blib.
    ///
    /// <para>CCS is predicted only for a run with ion mobility (timsTOF): an entry without CCS
    /// (null in <c>RefSpectra.collisionalCrossSectionSqA</c>) is complete for a run without ion
    /// mobility, and for a run with it counts as missing, is predicted again with its CCS and
    /// replaces the entry without it.</para>
    ///
    /// <para>Appends and concurrency: a run never rewrites the library. It writes what it predicted
    /// as a delta blib of its own (<c>quasar-library.&lt;hash&gt;.delta-&lt;time&gt;-&lt;pid&gt;.blib</c>,
    /// written to a temporary name and moved into place, so a reader sees it whole or not at all),
    /// and readers read the library and then every delta, a later record of a key replacing an
    /// earlier one. Parallel runs therefore never write the same file. Once more than
    /// <see cref="MAX_DELTAS"/> deltas exist, the run that wrote the last one merges them into the
    /// library under an exclusive lock file (<c>&lt;library&gt;.lock</c>, opened with no sharing,
    /// retried while another run holds it): the library and the deltas are read again, the merged
    /// library is written to a temporary file with Osprey's <see cref="LibraryBlibWriter"/> and
    /// moved over the library, and the merged deltas are deleted (a delta still open in a reader is
    /// left and merged again later, which changes nothing). Within a delta a decoy is paired with
    /// its target when both were predicted together, as the selection always asks for them.</para>
    /// </summary>
    public sealed class PredictionCache
    {
        public const string LIBRARY_SOURCE = @"Quasar rescoring predictions";

        /// <summary>Deltas beyond this many are merged into the library.</summary>
        public const int MAX_DELTAS = 8;

        /// <summary>How long a run waits for another run's lock or reader before giving up.</summary>
        private static readonly TimeSpan LOCK_TIMEOUT = TimeSpan.FromMinutes(30);

        private readonly string _directory;
        private readonly IPrecursorPredictor _predictor;
        private readonly int _threads;

        public PredictionCache(string directory, IPrecursorPredictor predictor, int threads)
        {
            _directory = directory;
            _predictor = predictor;
            _threads = Math.Max(1, threads);
            Directory.CreateDirectory(directory);
            LibraryPath = Path.Combine(directory, @"quasar-library." + Hash(predictor.Identity) + LibrarySource.EXT_BLIB);
        }

        /// <summary>The predicted library of this predictor.</summary>
        public string LibraryPath { get; }

        public int Reused { get; private set; }
        public int Predicted { get; private set; }
        public int Missing { get; private set; }
        public TimeSpan ReadTime { get; private set; }
        public TimeSpan PredictTime { get; private set; }
        public TimeSpan WriteTime { get; private set; }

        /// <summary>
        /// The predicted entries of <paramref name="requests"/>, by key: from the library when held
        /// (with CCS when <paramref name="withCcs"/>), else predicted now and appended to it. A
        /// precursor the predictor gives nothing for is left out.
        /// </summary>
        public Dictionary<string, PredictedPrecursor> Get(IReadOnlyList<PredictionRequest> requests, bool withCcs)
        {
            var clock = Stopwatch.StartNew();
            var wanted = new HashSet<string>(requests.Select(r => r.Form.Key), StringComparer.Ordinal);
            var held = ReadAll(withCcs);
            var found = new Dictionary<string, PredictedPrecursor>(StringComparer.Ordinal);
            foreach (var pair in held)
            {
                if (wanted.Contains(pair.Key) && (!withCcs || pair.Value.HasCcs))
                    found.Add(pair.Key, pair.Value);
            }
            held = null;
            ReadTime = clock.Elapsed;
            Reused = found.Count;
            var missing = requests.Where(r => !found.ContainsKey(r.Form.Key))
                .GroupBy(r => r.Form.Key).Select(g => g.First()).ToList();
            Predicted = 0;
            PredictTime = WriteTime = TimeSpan.Zero;
            if (missing.Count > 0)
            {
                clock.Restart();
                string work = Path.Combine(_directory,
                    @"work-" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + @"-" +
                    DateTime.Now.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(work);
                var predicted = _predictor.Predict(missing, work, withCcs);
                var missingKeys = new HashSet<string>(missing.Select(r => r.Form.Key), StringComparer.Ordinal);
                var added = new Dictionary<string, PredictedPrecursor>(StringComparer.Ordinal);
                foreach (var precursor in predicted)
                {
                    string key = PeptideForm.FromLibraryEntry(precursor.Entry).Key;
                    if (missingKeys.Remove(key))
                    {
                        found[key] = precursor;
                        added[key] = precursor;
                    }
                }
                PredictTime = clock.Elapsed;
                clock.Restart();
                Append(added);
                WriteTime = clock.Elapsed;
                Predicted = added.Count;
                TryDelete(work);
            }
            Missing = requests.Count(r => !found.ContainsKey(r.Form.Key));
            return found;
        }

        /// <summary>
        /// Adds the entries of a library predicted elsewhere by the same model (with its
        /// <c>DecoyPairs</c>) that this library does not hold; returns how many.
        /// </summary>
        public int Seed(string blibPath)
        {
            var seed = Read(blibPath, true);
            var held = ReadAll(false);
            var added = seed.Where(p => !held.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            Append(added);
            return added.Count;
        }

        /// <summary>The library's delta files, oldest first.</summary>
        public IReadOnlyList<string> DeltaPaths()
        {
            string pattern = Path.GetFileNameWithoutExtension(LibraryPath) + @".delta-*" + LibrarySource.EXT_BLIB;
            return Directory.GetFiles(_directory, pattern).OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        /// <summary>Every entry of the library and then of its deltas, by key, a later record replacing an earlier one.</summary>
        public Dictionary<string, PredictedPrecursor> ReadAll(bool withCcs)
        {
            return ReadAll(withCcs, DeltaPaths());
        }

        /// <summary>
        /// Every entry of the library at <paramref name="path"/>, by key, read with Osprey's
        /// <see cref="BlibLoader"/>; with <paramref name="withCcs"/> each entry's ion mobility and
        /// CCS from <c>RefSpectra</c> when it has them. Empty when there is no library yet.
        /// </summary>
        public Dictionary<string, PredictedPrecursor> Read(string path, bool withCcs)
        {
            var result = new Dictionary<string, PredictedPrecursor>(StringComparer.Ordinal);
            if (!File.Exists(path))
                return result;
            var entries = new BlibLoader(new FragmentToleranceConfig { Tolerance = 20.0, Unit = ToleranceUnit.Ppm }, _threads).Load(path);
            var ionMobility = withCcs ? ReadIonMobility(path) : null;
            foreach (var entry in entries)
            {
                var precursor = ionMobility != null && ionMobility.TryGetValue((entry.ModifiedSequence, entry.Charge), out var im)
                    ? new PredictedPrecursor(entry, im.IonMobility, im.Ccs)
                    : new PredictedPrecursor(entry);
                result[PeptideForm.FromLibraryEntry(entry).Key] = precursor;
            }
            return result;
        }

        /// <summary>Each precursor's ion mobility and CCS from a library's RefSpectra, where it has a CCS.</summary>
        public static Dictionary<(string, byte), (double IonMobility, double Ccs)> ReadIonMobility(string blib)
        {
            var result = new Dictionary<(string, byte), (double IonMobility, double Ccs)>();
            using (var connection = new SQLiteConnection(@"Data Source=" + blib + @";Read Only=True"))
            {
                connection.Open();
                using (var command = new SQLiteCommand(
                           @"SELECT peptideModSeq, precursorCharge, ionMobility, collisionalCrossSectionSqA FROM RefSpectra", connection))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        if (reader.IsDBNull(3) || reader.GetDouble(3) <= 0)
                            continue;
                        result[(reader.GetString(0), (byte)reader.GetInt32(1))] =
                            (reader.IsDBNull(2) ? 0.0 : reader.GetDouble(2), reader.GetDouble(3));
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// Appends <paramref name="added"/> (replacing held entries of the same key, which is how
        /// CCS is filled in) as a delta of this run, then merges the deltas once there are too many.
        /// The first entries of a library are written as the library itself.
        /// </summary>
        private void Append(Dictionary<string, PredictedPrecursor> added)
        {
            if (added.Count == 0)
                return;
            string pid = Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
            if (!File.Exists(LibraryPath))
            {
                using (AcquireLock())
                {
                    if (!File.Exists(LibraryPath))
                    {
                        string first = LibraryPath + @"." + pid + @".tmp";
                        Write(first, added);
                        MoveWithRetry(first, LibraryPath);
                        return;
                    }
                }
            }
            string delta = Path.Combine(_directory, Path.GetFileNameWithoutExtension(LibraryPath) + @".delta-" +
                DateTime.UtcNow.ToString(@"yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + @"-" + pid + LibrarySource.EXT_BLIB);
            string temporary = delta + @".tmp";
            Write(temporary, added);
            MoveWithRetry(temporary, delta);
            if (DeltaPaths().Count > MAX_DELTAS)
                Compact();
        }

        /// <summary>Merges the deltas into the library, under the library's lock.</summary>
        public void Compact()
        {
            using (AcquireLock())
            {
                var deltas = DeltaPaths();
                if (deltas.Count == 0)
                    return;
                var merged = ReadAll(true, deltas);
                string temporary = LibraryPath + @"." + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + @".tmp";
                TryDelete(temporary);
                Write(temporary, merged);
                MoveWithRetry(temporary, LibraryPath);
                foreach (string delta in deltas)
                    TryDelete(delta);
            }
        }

        private Dictionary<string, PredictedPrecursor> ReadAll(bool withCcs, IEnumerable<string> deltas)
        {
            var result = Read(LibraryPath, withCcs);
            foreach (string delta in deltas)
            {
                foreach (var pair in Read(delta, withCcs))
                    result[pair.Key] = pair.Value;
            }
            return result;
        }

        /// <summary>
        /// Writes <paramref name="precursors"/> as a library: each target with its pseudo-reversed
        /// decoy as a pair (ids k and k | <see cref="LibraryEntry.DECOY_ID_BIT"/>, one pairing id),
        /// a precursor without its partner unpaired; then the ion mobility and CCS of those that have them.
        /// </summary>
        private void Write(string path, Dictionary<string, PredictedPrecursor> precursors)
        {
            var entries = new List<LibraryEntry>(precursors.Count);
            var withCcs = new List<(LibraryEntry Entry, double IonMobility, double Ccs)>();
            uint next = 1;
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in precursors.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (written.Contains(key))
                    continue;
                var precursor = precursors[key];
                bool decoy = IsDecoy(precursor.Entry);
                var partnerKey = PeptideForm.FromLibraryEntry(precursor.Entry).Reverse().Key;
                precursors.TryGetValue(partnerKey, out var partner);
                if (partner != null && (IsDecoy(partner.Entry) == decoy || written.Contains(partnerKey)))
                    partner = null;
                uint id = next++;
                var target = decoy ? partner : precursor;
                var decoyPrecursor = decoy ? precursor : partner;
                if (target != null)
                {
                    entries.Add(Copy(target.Entry, id, false));
                    written.Add(PeptideForm.FromLibraryEntry(target.Entry).Key);
                    if (target.HasCcs)
                        withCcs.Add((entries[entries.Count - 1], target.IonMobility ?? 0.0, target.Ccs.Value));
                }
                if (decoyPrecursor != null)
                {
                    entries.Add(Copy(decoyPrecursor.Entry, id | LibraryEntry.DECOY_ID_BIT, true));
                    written.Add(PeptideForm.FromLibraryEntry(decoyPrecursor.Entry).Key);
                    if (decoyPrecursor.HasCcs)
                        withCcs.Add((entries[entries.Count - 1], decoyPrecursor.IonMobility ?? 0.0, decoyPrecursor.Ccs.Value));
                }
            }
            LibraryBlibWriter.Write(path, entries, LIBRARY_SOURCE, _threads, new[] { CandidateRescoring.DECOY_PREFIX });
            if (withCcs.Count > 0)
                WriteIonMobility(path, withCcs);
        }

        /// <summary>Sets the ion mobility and CCS columns of the given precursors (1/K0 in Vs/cm^2).</summary>
        private static void WriteIonMobility(string path, List<(LibraryEntry Entry, double IonMobility, double Ccs)> values)
        {
            using (var connection = new SQLiteConnection(@"Data Source=" + path))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                using (var command = new SQLiteCommand(
                           @"UPDATE RefSpectra SET ionMobility = @im, collisionalCrossSectionSqA = @ccs, ionMobilityType = 2 " +
                           @"WHERE peptideModSeq = @seq AND precursorCharge = @z", connection, transaction))
                {
                    var im = command.Parameters.Add(@"@im", DbType.Double);
                    var ccs = command.Parameters.Add(@"@ccs", DbType.Double);
                    var seq = command.Parameters.Add(@"@seq", DbType.String);
                    var z = command.Parameters.Add(@"@z", DbType.Int32);
                    foreach (var value in values)
                    {
                        im.Value = value.IonMobility;
                        ccs.Value = value.Ccs;
                        seq.Value = value.Entry.ModifiedSequence;
                        z.Value = (int)value.Entry.Charge;
                        command.ExecuteNonQuery();
                    }
                    transaction.Commit();
                }
            }
        }

        private static bool IsDecoy(LibraryEntry entry)
        {
            return entry.IsDecoy || entry.ProteinIds.Any(p => p.StartsWith(CandidateRescoring.DECOY_PREFIX, StringComparison.OrdinalIgnoreCase));
        }

        private static LibraryEntry Copy(LibraryEntry entry, uint id, bool decoy)
        {
            return new LibraryEntry(id, entry.Sequence, entry.ModifiedSequence, entry.Charge, entry.PrecursorMz, entry.RetentionTime)
            {
                Modifications = entry.Modifications,
                Fragments = entry.Fragments,
                ProteinIds = entry.ProteinIds,
                GeneNames = entry.GeneNames,
                IsDecoy = decoy,
                PairingId = id & ~LibraryEntry.DECOY_ID_BIT
            };
        }

        private IDisposable AcquireLock()
        {
            string lockPath = LibraryPath + @".lock";
            var clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                        FileOptions.DeleteOnClose);
                }
                catch (IOException) when (clock.Elapsed < LOCK_TIMEOUT)
                {
                    Thread.Sleep(1000);
                }
            }
        }

        private static void MoveWithRetry(string source, string destination)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    File.Move(source, destination, true);
                    return;
                }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && clock.Elapsed < LOCK_TIMEOUT)
                {
                    Thread.Sleep(1000);
                }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
                else if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // A leftover work file costs disk only.
            }
        }

        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                return string.Concat(bytes.Take(8).Select(b => b.ToString(@"x2", CultureInfo.InvariantCulture)));
            }
        }
    }
}
