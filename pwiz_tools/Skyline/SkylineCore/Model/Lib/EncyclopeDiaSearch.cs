/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Security.Cryptography;
using System.Threading;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Koina.Models;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// A search of DIA files with EncyclopeDIA: Koina predicts the spectra of a FASTA file's peptides, narrow window runs
    /// make a chromatogram library of those found, and wide window runs a quantification library. Both libraries, and the
    /// predictions, which are used again, are beside the FASTA file.
    /// </summary>
    public static class EncyclopeDiaSearch
    {
        private const int SEGMENT_COUNT = 7;

        public static string GetChromLibraryPath(EncyclopeDiaSettings settings) => GetBasePath(settings) + @".elib";

        public static string GetQuantLibraryPath(EncyclopeDiaSettings settings) => GetBasePath(settings) + @"-quant.elib";

        private static string GetBasePath(EncyclopeDiaSettings settings)
        {
            string fastaFilepath = settings.FastaSettings.FastaFile.Path;
            string fastaBasename = Path.Combine(Path.GetDirectoryName(fastaFilepath) ?? string.Empty,
                Path.GetFileNameWithoutExtension(fastaFilepath));
            return fastaBasename + string.Format(@"-z{0}_nce{1}",
                settings.KoinaSettings.DefaultCharge, settings.KoinaSettings.DefaultNCE);
        }

        /// <summary>
        /// Runs the search. EncyclopeDIA must have been downloaded.
        /// </summary>
        /// <param name="settings">What to search and how</param>
        /// <param name="progressMonitor">Shows the progress of the search</param>
        /// <param name="createFilesProgressMonitor">Makes what shows the progress of the files searched at once, given in
        /// messages of the form "file::message"</param>
        /// <param name="cancellationToken">Cancels the search</param>
        /// <param name="status">The progress so far, also when the search fails</param>
        public static void Run(EncyclopeDiaSettings settings, IProgressMonitor progressMonitor,
            Func<IProgressMonitor> createFilesProgressMonitor, CancellationToken cancellationToken, ref IProgressStatus status)
        {
            status = status.ChangeSegments(0, SEGMENT_COUNT);

            string fastaFilepath = settings.FastaSettings.FastaFile.Path;
            string koinaBasename = GetBasePath(settings);
            string dlibFilepath = koinaBasename + @"-koina.dlib";

            string koinaCsvFilepath = koinaBasename + @"-koina.csv";
            EncyclopeDiaHelpers.ConvertFastaToKoinaInputCsv(fastaFilepath, koinaCsvFilepath, progressMonitor, ref status, settings.KoinaSettings);
            status = status.NextSegment();

            // hash Koina CSV input to generate blib filename (so if blib file already exists there's no need to go to Koina)
            var hasher = new BlockHash(MD5.Create());
            var hashBytes = hasher.HashFile(koinaCsvFilepath);
            var hashString = string.Join(string.Empty, hashBytes.Select(b => b.ToString(@"X")));
            string modelSuffix = Settings.Default.KoinaIntensityModel + @"-" + Settings.Default.KoinaRetentionTimeModel;
            string blibFilepath = koinaBasename + @"-koina-" + modelSuffix + @"-" + hashString + @".blib";

            if (!File.Exists(blibFilepath))
            {
                var koinaMs2Spectra = KoinaHelpers.PredictBatchesFromKoinaCsv(koinaCsvFilepath, progressMonitor, ref status, cancellationToken);
                status = status.NextSegment();
                KoinaHelpers.ExportKoinaSpectraToBlib(koinaMs2Spectra, blibFilepath, progressMonitor, ref status);
            }
            else
            {
                progressMonitor.UpdateProgress(status.ChangeMessage(string.Format(
                    LibResources.EncyclopeDiaSearch_Run_Reusing_Koina_predictions_from___0_, blibFilepath)));
                status = status.NextSegment(); // after generating koina input rows
                status = status.NextSegment(); // after intensity model
                status = status.NextSegment(); // after PredictBatchesFromKoinaCsv
            }

            status = status.NextSegment();

            EncyclopeDiaHelpers.ConvertKoinaOutputToDlib(blibFilepath, fastaFilepath, dlibFilepath, progressMonitor, ref status);
            status = status.NextSegment();

            EncyclopeDiaHelpers.Generate(dlibFilepath, GetChromLibraryPath(settings), GetQuantLibraryPath(settings),
                fastaFilepath, settings.EncyclopeDiaConfig,
                settings.NarrowWindowResultUris, settings.WideWindowResultUris,
                progressMonitor, createFilesProgressMonitor(), cancellationToken, status);
        }
    }

    /// <summary>What a search with EncyclopeDIA searches and how, as the audit log records it.</summary>
    public class EncyclopeDiaSettings : AuditLogOperationSettings<EncyclopeDiaSettings>, IAuditLogComparable
    {
        [TrackChildren]
        public ImportFastaSettings FastaSettings { get; }
        [TrackChildren]
        public EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig KoinaSettings { get; }
        [Track]
        public List<AuditLogPath> NarrowWindowResults { get; }
        [Track]
        public List<AuditLogPath> WideWindowResults { get; }
        [Track]
        public EncyclopeDiaHelpers.EncyclopeDiaConfig EncyclopeDiaConfig { get; }
        [Track]
        public AuditLogPath EncyclopeDiaChromLibrary { get; }
        [Track]
        public AuditLogPath EncyclopeDiaQuantLibrary { get; }

        public EncyclopeDiaSettings(ImportFastaSettings fastaSettings,
            EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig koinaSettings,
            IEnumerable<MsDataFileUri> narrowWindowResults,
            IEnumerable<MsDataFileUri> wideWindowResults,
            EncyclopeDiaHelpers.EncyclopeDiaConfig encyclopeDiaConfig,
            string encyclopeDiaChromLibrary,
            string encyclopeDiaQuantLibrary)
        {
            FastaSettings = fastaSettings;
            KoinaSettings = koinaSettings;
            NarrowWindowResultUris = narrowWindowResults;
            WideWindowResultUris = wideWindowResults;
            NarrowWindowResults = NarrowWindowResultUris?.Select(r => AuditLogPath.Create(r.GetFilePath())).ToList();
            WideWindowResults = WideWindowResultUris?.Select(r => AuditLogPath.Create(r.GetFilePath())).ToList();
            EncyclopeDiaConfig = encyclopeDiaConfig;
            EncyclopeDiaChromLibrary = AuditLogPath.Create(encyclopeDiaChromLibrary);
            EncyclopeDiaQuantLibrary = AuditLogPath.Create(encyclopeDiaQuantLibrary);
        }

        public IEnumerable<MsDataFileUri> NarrowWindowResultUris { get; }
        public IEnumerable<MsDataFileUri> WideWindowResultUris { get; }

        public override MessageInfo MessageInfo => new MessageInfo(MessageType.added_spectral_library,
            SrmDocument.DOCUMENT_TYPE.proteomic,
            string.Join(@", ", EncyclopeDiaChromLibrary, EncyclopeDiaQuantLibrary));

        public object GetDefaultObject(ObjectInfo<object> info)
        {

            var doc = info.OldRootObject as SrmDocument;
            if (doc == null)
                return null;

            return new EncyclopeDiaSettings(
                ImportFastaSettings.GetDefault(doc.Settings.PeptideSettings),
                new EncyclopeDiaHelpers.FastaToKoinaInputCsvConfig(),
                null,
                null,
                new EncyclopeDiaHelpers.EncyclopeDiaConfig(),
                null,
                null);
        }
    }
}
