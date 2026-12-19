/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com>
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
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// What Run Peptide Search does after the search, without asking the user anything: builds the
    /// document library from the search results, calibrates its retention times to an iRT standard,
    /// adds it to the document, then adds the proteins from the FASTA (with protein association
    /// and iRT standards) or, for feature detection, the detected features. Every choice is
    /// made up front in <see cref="Options"/>. Nothing here changes global settings or the Skyline
    /// document; <see cref="Result"/> says what the caller must apply.
    /// </summary>
    public class RunPeptideSearchPipeline
    {
        public const int DEFAULT_CIRT_PEPTIDES = 10;

        public class Options
        {
            public bool IsFeatureDetection { get; set; }
            public double CutoffScore { get; set; }
            public bool IncludeAmbiguousMatches { get; set; }

            /// <summary>
            /// Replace the document library rather than add the new results to it, when the document has one.
            /// </summary>
            public bool OverwriteDocumentLibrary { get; set; }

            /// <summary>
            /// The search wrote a finished library (one file for all the runs), which becomes the document
            /// library as it is, in place of a library BiblioSpec builds from the results.
            /// </summary>
            public bool SearchResultIsLibrary { get; set; }

            /// <summary>
            /// The iRT standard to calibrate the library to; null or empty for none.
            /// </summary>
            public IrtStandard IrtStandard { get; set; }

            /// <summary>
            /// How many CiRT peptides become the standard when the library holds enough of them.
            /// </summary>
            public int CirtPeptideCount { get; set; } = DEFAULT_CIRT_PEPTIDES;

            public bool RecalibrateIrtStandard { get; set; }

            /// <summary>
            /// The FASTA the proteins come from; ignored for feature detection.
            /// </summary>
            public string FastaPath { get; set; }

            /// <summary>
            /// A FASTA of the target proteins to add, when it differs from the searched FASTA.
            /// </summary>
            public string FastaTargetsPath { get; set; }

            /// <summary>
            /// Where the proteins go in the document; null for the end.
            /// </summary>
            public IdentityPath InsertPath { get; set; }

            /// <summary>
            /// Drops imported peptides whose library q-values miss the cutoff; null for none.
            /// </summary>
            public GlobalQValueFilter QValueFilter { get; set; }

            public ProteinAssociation.ParsimonySettings ParsimonySettings { get; set; } = ProteinAssociation.ParsimonySettings.DEFAULT;
            public bool RequirePrecursorTransition { get; set; }
        }

        public class Result
        {
            public SrmDocument Document { get; set; }
            public LibrarySpec LibrarySpec { get; set; }
            public string AmbiguousMatchesMessage { get; set; }

            /// <summary>
            /// The standard the library was calibrated to, or the requested one when it was not.
            /// </summary>
            public IrtStandard IrtStandard { get; set; }

            /// <summary>
            /// True when the requested standard was "Auto", several known standards matched the
            /// library and the one with the most peptides was used.
            /// </summary>
            public bool IrtStandardChosen { get; set; }

            /// <summary>
            /// The library peptides given iRT values; zero when the library was not calibrated.
            /// </summary>
            public int IrtPeptideCount { get; set; }

            /// <summary>
            /// The per-run regressions the library was calibrated with; null when it was not.
            /// </summary>
            public ProcessedIrtAverages IrtCalibration { get; set; }

            /// <summary>
            /// The predictor using the calibrated library, already in <see cref="Document"/>, which the
            /// caller saves to the settings lists; null when the library was not calibrated.
            /// </summary>
            public RetentionTimeRegression RetentionTimePredictor { get; set; }

            public AssociateProteinsResults ProteinAssociation { get; set; }

            /// <summary>
            /// True when feature detection found no features to add.
            /// </summary>
            public bool NoFeaturesDetected { get; set; }
        }

        private readonly ImportPeptideSearch _importPeptideSearch;
        private readonly LibraryManager _libraryManager;
        private readonly Options _options;
        private LibrarySpec _docLibSpec; // The library this run built and loaded
        private SetAsideLibrary _setAside; // The document library this run replaces, until the caller keeps the result
        private string _restoreError; // Why the library this run replaced could not be put back

        public RunPeptideSearchPipeline(ImportPeptideSearch importPeptideSearch, LibraryManager libraryManager, Options options)
        {
            _importPeptideSearch = importPeptideSearch;
            _libraryManager = libraryManager;
            _options = options;
        }

        /// <summary>
        /// Releases the library a run built when no document uses it, because the run failed or was
        /// canceled, so running again can rebuild it. A document library the run replaced goes back
        /// in its place.
        /// </summary>
        /// <returns>A message for the user when the replaced library could not be put back, or null</returns>
        public string ReleaseLibrary()
        {
            if (_docLibSpec != null)
                _importPeptideSearch.ReleasePeptideSearchLibrary(_libraryManager, _docLibSpec);
            _docLibSpec = null;
            RestoreSetAside();
            var restoreError = _restoreError;
            _restoreError = null;
            return restoreError;
        }

        private void RestoreSetAside()
        {
            if (_setAside == null)
                return;
            _restoreError = _setAside.Restore();
            _setAside = null;
        }

        /// <summary>
        /// Deletes the document library the run replaced, once the caller has given the document the
        /// library the run built. <see cref="ReleaseLibrary"/> then leaves both alone.
        /// </summary>
        public void KeepLibrary()
        {
            _docLibSpec = null;
            _setAside?.Discard();
            _setAside = null;
        }

        /// <summary>
        /// Runs every step after the search on the calling thread. Throws when a step fails, with a
        /// message for the user.
        /// </summary>
        public Result Run(SrmDocument document, string documentPath, IProgressMonitor monitor, CancellationToken cancellationToken)
        {
            var result = new Result { IrtStandard = _options.IrtStandard };
            var existingLibraries = document.Settings.PeptideSettings.Libraries;

            var docLibSpec = BuildLibrary(document, documentPath, monitor, result);
            cancellationToken.ThrowIfCancellationRequested();
            result.LibrarySpec = docLibSpec;

            if (!_options.IsFeatureDetection)
                CalibrateIrts(docLibSpec, monitor, result);
            cancellationToken.ThrowIfCancellationRequested();

            var docNew = _importPeptideSearch.AddDocumentSpectralLibrary(document, docLibSpec);
            if (docNew == null)
                throw new InvalidDataException(string.Format(ModelResources.ImportPeptideSearch_Failed_to_build_the_library__0__, docLibSpec.Name));
            // Before the FASTA import, whose iRT standard handling reads the standard peptides from it
            if (result.RetentionTimePredictor != null)
                docNew = ImportPeptideSearch.ChangeRetentionTimePredictor(docNew, result.RetentionTimePredictor);

            if (_options.IsFeatureDetection)
            {
                var docFeatures = ImportPeptideSearch.AddDetectedFeatures(docNew, existingLibraries, monitor,
                    new ProgressStatus(ModelResources.ImportPeptideSearch_Adding_detected_features_to_document));
                result.NoFeaturesDetected = docFeatures == null;
                result.Document = docFeatures ?? docNew;
                return result;
            }

            result.Document = AddProteins(docNew, monitor, cancellationToken, result);
            return result;
        }

        private LibrarySpec BuildLibrary(SrmDocument document, string documentPath, IProgressMonitor monitor, Result result)
        {
            // Otherwise the builder adds the new results to the document's library. The library set aside
            // stays until the caller keeps the result (KeepLibrary) and goes back when the build or any
            // later step fails (ReleaseLibrary), so the document never refers to a library that is gone.
            if (_options.OverwriteDocumentLibrary)
                _setAside = new SetAsideLibrary(document, _libraryManager, BiblioSpecLiteSpec.GetLibraryFileName(documentPath));
            try
            {
                return _options.SearchResultIsLibrary && !_options.IsFeatureDetection
                    ? InstallSearchLibrary(document, documentPath, monitor)
                    : BuildLibraryFiles(document, documentPath, monitor, result);
            }
            catch
            {
                RestoreSetAside();
                throw;
            }
        }

        /// <summary>
        /// A library the search wrote is copied into place as the document library, leaving the search's
        /// own file for a run with the same inputs to install again without searching again, and loaded.
        /// </summary>
        private LibrarySpec InstallSearchLibrary(SrmDocument document, string documentPath, IProgressMonitor monitor)
        {
            string docBlibPath = BiblioSpecLiteSpec.GetLibraryFileName(documentPath);
            ImportPeptideSearch.ReleaseDocumentLibrary(document, _libraryManager);
            File.Copy(_importPeptideSearch.SearchFilenames.Single(), docBlibPath, true);
            // A redundant library left by an earlier BiblioSpec build is not this library's
            FileEx.SafeDelete(BiblioSpecLiteSpec.GetRedundantName(docBlibPath), true);

            var docLibSpec = new BiblioSpecLiteSpec(Path.GetFileNameWithoutExtension(documentPath), docBlibPath)
                .ChangeDocumentLibrary(true);
            if (!_importPeptideSearch.LoadPeptideSearchLibrary(_libraryManager, docLibSpec, monitor))
                throw new InvalidDataException(string.Format(ModelResources.ImportPeptideSearch_Failed_to_build_the_library__0__, docLibSpec.Name));
            _docLibSpec = docLibSpec;
            return docLibSpec;
        }

        private LibrarySpec BuildLibraryFiles(SrmDocument document, string documentPath, IProgressMonitor monitor, Result result)
        {
            var thresholdsByFile = _importPeptideSearch.SearchFilenames.ToDictionary(f => f, f => _options.CutoffScore);
            var builder = _importPeptideSearch.GetLibBuilder(document, documentPath, _options.IncludeAmbiguousMatches,
                _options.IsFeatureDetection);
            builder.ScoreThresholdsByFile = thresholdsByFile;

            ImportPeptideSearch.ClosePeptideSearchLibraryStreams(document);
            var container = new MemoryDocumentContainer();
            container.SetDocument(document, container.Document);
            var buildState = new LibraryManager.BuildState(null, null);
            if (!_libraryManager.BuildLibraryBackground(container, builder, monitor, buildState))
                throw new InvalidDataException(string.Format(ModelResources.ImportPeptideSearch_Failed_to_build_the_library__0__, Path.GetFileName(BiblioSpecLiteSpec.GetLibraryFileName(documentPath))));
            result.AmbiguousMatchesMessage = builder.AmbiguousMatchesMessage;

            var docLibSpec = _options.IsFeatureDetection ? builder.LibrarySpec : builder.LibrarySpec.ChangeDocumentLibrary(true);
            if (!_importPeptideSearch.LoadPeptideSearchLibrary(_libraryManager, docLibSpec, monitor))
                throw new InvalidDataException(string.Format(ModelResources.ImportPeptideSearch_Failed_to_build_the_library__0__, docLibSpec.Name));
            _docLibSpec = docLibSpec;
            return docLibSpec;
        }

        /// <summary>
        /// The files of the document's library, moved aside while a new library is built in their place.
        /// </summary>
        private sealed class SetAsideLibrary
        {
            private const string SET_ASIDE_EXT = @".overwritten";

            private readonly string[] _libraryPaths;
            private readonly List<string> _paths = new List<string>(); // The library files moved aside

            /// <summary>
            /// Moves the library files aside, or none of them: when one cannot be moved, those already
            /// moved go back before the error is thrown. A file an earlier run set aside and could
            /// not put back is the only copy of that library, so it stops the run rather than be deleted.
            /// </summary>
            public SetAsideLibrary(SrmDocument document, LibraryManager libraryManager, string docBlibPath)
            {
                _libraryPaths = new[] { docBlibPath, BiblioSpecLiteSpec.GetRedundantName(docBlibPath) };
                ImportPeptideSearch.ReleaseDocumentLibrary(document, libraryManager);
                try
                {
                    foreach (var path in _libraryPaths)
                    {
                        if (File.Exists(path + SET_ASIDE_EXT))
                            throw new IOException(string.Format(ModelResources.RunPeptideSearchPipeline_SetAsideLibrary_The_file__0__holds_a_library_that_an_earlier_run_replaced_and_could_not_restore__Move_or_delete_it_before_overwriting_the_library_again_, path + SET_ASIDE_EXT));
                        if (!File.Exists(path))
                            continue;
                        File.Move(path, path + SET_ASIDE_EXT);
                        _paths.Add(path);
                    }
                }
                catch
                {
                    MoveBack();
                    throw;
                }
            }

            public void Discard()
            {
                foreach (var path in _paths)
                    FileEx.SafeDelete(path + SET_ASIDE_EXT, true);
            }

            /// <summary>
            /// Deletes the library files the run wrote in place of the ones set aside, including a
            /// redundant library the document did not have, and moves the set-aside files back.
            /// </summary>
            /// <returns>A message for the user when a file could not be moved back, or null</returns>
            public string Restore()
            {
                try
                {
                    foreach (var path in _libraryPaths)
                        FileEx.SafeDelete(path);
                }
                catch (Exception x)
                {
                    // The failure of the run is the error to report
                    Messages.WriteAsyncDebugMessage(@"Failed to delete the library the run built: {0}", x.Message);
                }
                return MoveBack();
            }

            private string MoveBack()
            {
                string error = null;
                foreach (var path in _paths)
                {
                    try
                    {
                        File.Move(path + SET_ASIDE_EXT, path);
                    }
                    catch (Exception x)
                    {
                        // Keep going: each file moved back is one the user does not have to recover
                        Messages.WriteAsyncDebugMessage(@"Failed to restore the document library: {0}", x.Message);
                        error = TextUtil.LineSeparate(error ?? string.Empty,
                            string.Format(ModelResources.RunPeptideSearchPipeline_SetAsideLibrary_Failed_to_restore_the_library__0___It_remains_in_the_file__1__,
                                path, path + SET_ASIDE_EXT), x.Message).Trim();
                    }
                }
                return error;
            }
        }

        private void CalibrateIrts(LibrarySpec docLibSpec, IProgressMonitor monitor, Result result)
        {
            // The FASTA import uses the requested standard even when the library is not calibrated
            _importPeptideSearch.IrtStandard = _options.IrtStandard;
            var library = _importPeptideSearch.DocLib;
            if (!LibraryIrtCalibration.CanCalibrate(library, _options.IrtStandard))
                return;

            var calibration = new LibraryIrtCalibration(library, docLibSpec, _options.IrtStandard, IrtRegressionType.DEFAULT);
            calibration.LoadRetentionTimes(monitor);
            int? numCirt = null;
            bool standardChosen = false;
            if (calibration.UsesCirtPeptides)
            {
                numCirt = Math.Min(_options.CirtPeptideCount, calibration.CirtPeptides.Length);
            }
            else if (calibration.NeedsStandardChoice)
            {
                calibration.ChooseStandard(ChooseStandard(calibration.AutoStandards));
                standardChosen = true;
            }

            try
            {
                calibration.ProcessRetentionTimes(numCirt, monitor);
            }
            catch (Exception x)
            {
                throw new IOException(TextUtil.LineSeparate(
                    Resources.BuildPeptideSearchLibraryControl_AddIrtLibraryTable_An_error_occurred_while_processing_retention_times_, x.Message), x);
            }

            if (!calibration.HasCalibratedPeptides)
                return;

            calibration.CreateIrtDb(_options.RecalibrateIrtStandard, monitor);
            result.IrtStandard = calibration.Standard;
            result.IrtStandardChosen = standardChosen;
            result.IrtPeptideCount = calibration.Processed.DbIrtPeptides.Count();
            result.IrtCalibration = calibration.Processed;
            result.RetentionTimePredictor = ImportPeptideSearch.CreateRetentionTimePredictor(docLibSpec);
            _importPeptideSearch.IrtStandard = calibration.Standard;
        }

        /// <summary>
        /// Names the FASTA entry of an iRT standard peptide added to the searched FASTA.
        /// </summary>
        public const string IRT_PROTEIN_PREFIX = @"iRT_";

        /// <summary>
        /// What is at the path the FASTA with the iRT standard's peptides is written to.
        /// </summary>
        public enum SearchFastaFile
        {
            /// <summary>Nothing</summary>
            none,
            /// <summary>The FASTA to search, as it would be written again</summary>
            current,
            /// <summary>A FASTA Skyline wrote for an earlier search</summary>
            earlier,
            /// <summary>A file Skyline did not write</summary>
            other
        }

        /// <summary>
        /// The FASTA the engine searches, so it can find the iRT standard peptides the library is
        /// calibrated with: <paramref name="fastaPath"/> with an entry for each peptide of the standard
        /// it does not already hold, written to <paramref name="searchFastaPath"/> (only when that file
        /// differs, so an engine that caches by the FASTA's time sees no change). For Automatic, the
        /// peptides of every known standard, so the library can show which one the sample has. The FASTA
        /// itself when the standard adds nothing: none, or peptides the FASTA already holds, like the
        /// endogenous CiRT peptides. Whatever is at <paramref name="searchFastaPath"/> is replaced.
        /// </summary>
        public static string GetSearchFasta(string fastaPath, IrtStandard standard, string searchFastaPath)
        {
            var monitor = new SilentProgressMonitor();
            var entries = GetSearchFastaEntries(fastaPath, standard, monitor);
            if (entries == null)
                return fastaPath;
            if (GetSearchFastaFile(searchFastaPath, fastaPath, entries, monitor) != SearchFastaFile.current)
                WriteSearchFasta(fastaPath, entries, searchFastaPath, monitor);
            return searchFastaPath;
        }

        /// <summary>
        /// The entries <see cref="GetSearchFasta"/> adds to <paramref name="fastaPath"/>, or null when it
        /// adds none. A missing FASTA adds none, and is left for the search to report.
        /// </summary>
        public static byte[] GetSearchFastaEntries(string fastaPath, IrtStandard standard, IProgressMonitor monitor)
        {
            if (standard == null || standard.IsEmpty || !File.Exists(fastaPath))
                return null;
            var standards = standard.IsAuto
                ? IrtStandard.ALL.Where(knownStandard => !knownStandard.IsEmpty && !knownStandard.IsAuto)
                : new[] { standard };
            // Each peptide named by the first standard that has it
            var missingPeptides = standards.SelectMany(knownStandard => knownStandard.Peptides
                    .Where(peptide => peptide.ModifiedTarget.IsProteomic)
                    .Select(peptide => (Sequence: FastaSequence.StripModifications(peptide.ModifiedTarget.Sequence), Standard: knownStandard.Name)))
                .GroupBy(peptide => peptide.Sequence).Select(group => group.First()).ToList();
            // A line at a time, since a FASTA may be gigabytes
            IProgressStatus status = new ProgressStatus(string.Format(
                ModelResources.RunPeptideSearchPipeline_GetSearchFastaEntries_Looking_for_the_iRT_standard_peptides_in__0_,
                Path.GetFileName(fastaPath)));
            using (var stream = File.OpenRead(fastaPath))
            using (var reader = new StreamReader(stream))
            {
                foreach (var sequence in ReadFastaSequences(reader))
                {
                    missingPeptides.RemoveAll(peptide => sequence.IndexOf(peptide.Sequence, StringComparison.Ordinal) >= 0);
                    if (missingPeptides.Count == 0)
                        return null;
                    status = UpdateProgress(monitor, status, stream.Position, stream.Length);
                }
            }

            var entries = new StringBuilder();
            if (!EndsWithNewline(fastaPath))
                entries.AppendLine();
            foreach (var peptide in missingPeptides)
            {
                entries.Append(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX).Append(IRT_PROTEIN_PREFIX).Append(peptide.Sequence)
                    .Append(' ').AppendLine(peptide.Standard);
                entries.AppendLine(peptide.Sequence);
            }
            return Encoding.UTF8.GetBytes(entries.ToString());
        }

        /// <summary>
        /// What is at <paramref name="searchFastaPath"/>: nothing, the FASTA to search as it would be
        /// written, one Skyline wrote for an earlier search (it ends with an iRT standard peptide's entry),
        /// or a file Skyline did not write.
        /// </summary>
        public static SearchFastaFile GetSearchFastaFile(string searchFastaPath, string fastaPath, byte[] entries, IProgressMonitor monitor)
        {
            if (!File.Exists(searchFastaPath))
                return SearchFastaFile.none;
            if (IsFastaWithEntries(searchFastaPath, fastaPath, entries, monitor))
                return SearchFastaFile.current;
            return EndsWithIrtEntry(searchFastaPath) ? SearchFastaFile.earlier : SearchFastaFile.other;
        }

        /// <summary>
        /// Writes <paramref name="fastaPath"/> followed by <paramref name="entries"/> to
        /// <paramref name="searchFastaPath"/>, replacing whatever is there.
        /// </summary>
        public static void WriteSearchFasta(string fastaPath, byte[] entries, string searchFastaPath, IProgressMonitor monitor)
        {
            IProgressStatus status = new ProgressStatus(string.Format(ModelResources.RunPeptideSearchPipeline_WriteSearchFasta_Writing__0_,
                Path.GetFileName(searchFastaPath)));
            using (var fileSaver = new FileSaver(searchFastaPath))
            {
                using (var fasta = File.OpenRead(fastaPath))
                using (var searchFasta = new FileStream(fileSaver.SafeName, FileMode.Create, FileAccess.Write))
                {
                    var buffer = new byte[1 << 16];
                    int count;
                    while ((count = fasta.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        searchFasta.Write(buffer, 0, count);
                        status = UpdateProgress(monitor, status, fasta.Position, fasta.Length);
                    }
                    searchFasta.Write(entries, 0, entries.Length);
                }
                fileSaver.Commit();
            }
        }

        /// <summary>
        /// Reports the percent of a file read, when it changes, and stops when the user cancels.
        /// </summary>
        private static IProgressStatus UpdateProgress(IProgressMonitor monitor, IProgressStatus status, long position, long length)
        {
            if (monitor.IsCanceled)
                throw new OperationCanceledException();
            int percent = length > 0 ? (int) (position * 100 / length) : 100;
            if (percent != status.PercentComplete)
                monitor.UpdateProgress(status = status.ChangePercentComplete(percent));
            return status;
        }

        /// <summary>
        /// True when the last entry of a FASTA is one <see cref="WriteSearchFasta"/> adds: an iRT standard
        /// peptide named after its sequence. Reads only the end of the file.
        /// </summary>
        private static bool EndsWithIrtEntry(string path)
        {
            string tail;
            using (var stream = File.OpenRead(path))
            {
                const int tailLength = 1024;
                stream.Seek(Math.Max(0, stream.Length - tailLength), SeekOrigin.Begin);
                var buffer = new byte[tailLength];
                tail = Encoding.UTF8.GetString(buffer, 0, stream.Read(buffer, 0, buffer.Length));
            }
            int headerStart = tail.LastIndexOf(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX + IRT_PROTEIN_PREFIX, StringComparison.Ordinal);
            if (headerStart < 0)
                return false;
            var lines = tail.Substring(headerStart).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length != 2)
                return false;
            string name = lines[0].Substring(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX.Length).Split(' ')[0];
            return name == IRT_PROTEIN_PREFIX + lines[1].Trim();
        }

        /// <summary>
        /// The sequence of each entry of a FASTA, without whitespace or a terminal '*'.
        /// </summary>
        private static IEnumerable<string> ReadFastaSequences(TextReader reader)
        {
            var sequence = new StringBuilder();
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith(PeptideGroupBuilder.PROTEIN_SPEC_PREFIX))
                {
                    if (sequence.Length > 0)
                        yield return sequence.ToString();
                    sequence.Clear();
                    continue;
                }
                foreach (char c in line)
                {
                    if (!char.IsWhiteSpace(c) && c != '*')
                        sequence.Append(char.ToUpperInvariant(c));
                }
            }
            if (sequence.Length > 0)
                yield return sequence.ToString();
        }

        private static bool EndsWithNewline(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length == 0)
                    return true;
                stream.Seek(-1, SeekOrigin.End);
                return stream.ReadByte() == '\n';
            }
        }

        /// <summary>
        /// True when <paramref name="searchFastaPath"/> is already <paramref name="fastaPath"/> followed by
        /// <paramref name="entryBytes"/>, read a buffer at a time.
        /// </summary>
        private static bool IsFastaWithEntries(string searchFastaPath, string fastaPath, byte[] entryBytes, IProgressMonitor monitor)
        {
            if (!File.Exists(searchFastaPath))
                return false;
            using (var searchFasta = File.OpenRead(searchFastaPath))
            using (var fasta = File.OpenRead(fastaPath))
            {
                if (searchFasta.Length != fasta.Length + entryBytes.Length)
                    return false;
                IProgressStatus status = new ProgressStatus(string.Format(
                    ModelResources.RunPeptideSearchPipeline_IsFastaWithEntries_Comparing__0__with__1_,
                    Path.GetFileName(searchFastaPath), Path.GetFileName(fastaPath)));
                var buffer = new byte[1 << 16];
                var searchBuffer = new byte[Math.Max(buffer.Length, entryBytes.Length)];
                int count;
                while ((count = fasta.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (!ReadFully(searchFasta, searchBuffer, count) || !StartsEqual(buffer, searchBuffer, count))
                        return false;
                    status = UpdateProgress(monitor, status, fasta.Position, fasta.Length);
                }
                return ReadFully(searchFasta, searchBuffer, entryBytes.Length) &&
                       StartsEqual(entryBytes, searchBuffer, entryBytes.Length);
            }
        }

        private static bool StartsEqual(byte[] bytes1, byte[] bytes2, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (bytes1[i] != bytes2[i])
                    return false;
            }
            return true;
        }

        private static bool ReadFully(Stream stream, byte[] buffer, int count)
        {
            int total = 0, read;
            while (total < count && (read = stream.Read(buffer, total, count - total)) > 0)
                total += read;
            return total == count;
        }

        /// <summary>
        /// Of several known standards whose peptides are all in the library, the one with the most peptides.
        /// </summary>
        public static IrtStandard ChooseStandard(IEnumerable<IrtStandard> standards)
        {
            return standards.OrderByDescending(standard => standard.Peptides.Count).First();
        }

        private SrmDocument AddProteins(SrmDocument document, IProgressMonitor monitor, CancellationToken cancellationToken, Result result)
        {
            var irtStandard = _importPeptideSearch.IrtStandard;
            var docImport = ImportPeptideSearch.PrepareImportFasta(document);
            var fastaPath = string.IsNullOrEmpty(_options.FastaTargetsPath) ? _options.FastaPath : _options.FastaTargetsPath;
            List<PeptideGroupDocNode> newPeptideGroups;
            try
            {
                // The import reports each protein it adds, which belongs in a status line, not the run log
                var importMonitor = new StepProgressMonitor(monitor,
                    string.Format(Resources.CommandLine_ImportFasta_Importing_FASTA_file__0____, Path.GetFileName(fastaPath)));
                docImport = ImportPeptideSearch.ImportFasta(docImport, fastaPath, irtStandard, importMonitor, _options.InsertPath,
                    out _, out _, out newPeptideGroups);
            }
            catch (Exception x) when (!(x is OperationCanceledException))
            {
                throw new IOException(string.Format(Resources.SkylineWindow_ImportFastaFile_Failed_reading_the_file__0__1__,
                    fastaPath, x.Message), x);
            }
            if (!newPeptideGroups.Any())
                throw new InvalidDataException(Resources.ImportFastaControl_ImportFasta_Importing_the_FASTA_did_not_create_any_target_proteins_);

            // Before protein association, so its peptide counts see only what passed
            if (_options.QValueFilter != null)
                docImport = _options.QValueFilter.FilterDocument(docImport, newPeptideGroups);

            cancellationToken.ThrowIfCancellationRequested();
            var parameters = new AssociateProteinsResults.Parameters(docImport)
                .ChangeFastaFilePath(_options.FastaPath)
                .ChangeIrtStandard(irtStandard)
                .ChangeSharedPeptides(_options.ParsimonySettings.SharedPeptides)
                .ChangeParsimonySettings(_options.ParsimonySettings);
            var status = new ProgressStatus(string.Format(Resources.CommandLine_AssociateProteins_Associating_peptides_with_proteins_from_FASTA_file__0_,
                Path.GetFileName(_options.FastaPath)));
            monitor.UpdateProgress(status);
            var association = AssociateProteinsResults.Calculate(parameters, cancellationToken,
                percent => monitor.UpdateProgress(status.ChangePercentComplete(percent)));
            if (association.IsErrorResult)
                throw new InvalidDataException(association.ErrorMessage, association.ErrorException);
            if (association.DocumentFinal == null)
                throw new InvalidDataException(Resources.ImportFastaControl_ImportFasta_The_document_does_not_contain_any_peptides_);
            result.ProteinAssociation = association;

            var docFinal = association.DocumentFinal;
            if (_options.RequirePrecursorTransition &&
                !docFinal.PeptideTransitions.Any(nodeTran => nodeTran.Transition.IonType == IonType.precursor))
            {
                throw new InvalidDataException(ModelResources.ImportPeptideSearch_The_document_must_contain_at_least_one_precursor_transition_in_order_to_proceed_);
            }
            return docFinal;
        }

        /// <summary>
        /// Reports a step under its own message, passing on only the percent complete of the messages
        /// the step posts, so a step that posts one per item does not fill the run log.
        /// </summary>
        private class StepProgressMonitor : IProgressMonitor
        {
            private readonly IProgressMonitor _monitor;
            private IProgressStatus _status;

            public StepProgressMonitor(IProgressMonitor monitor, string message)
            {
                _monitor = monitor;
                _status = new ProgressStatus(message);
                _monitor.UpdateProgress(_status);
            }

            public bool IsCanceled => _monitor.IsCanceled;

            public bool HasUI => _monitor.HasUI;

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                if (status.IsError || status.IsCanceled)
                    return _monitor.UpdateProgress(status);
                _status = _status.ChangePercentComplete(status.PercentComplete);
                return _monitor.UpdateProgress(_status);
            }
        }
    }
}
