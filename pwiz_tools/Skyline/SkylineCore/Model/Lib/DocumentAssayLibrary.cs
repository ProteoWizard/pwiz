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
using System.IO;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib.BlibData;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// The spectral library, kept beside the document's file and named for it, of the relative transition
    /// intensities imported with the document's transition lists.
    /// </summary>
    public class DocumentAssayLibrary
    {
        public DocumentAssayLibrary(string documentPath)
        {
            var documentLibraryPath = BiblioSpecLiteSpec.GetLibraryFileName(documentPath);
            // ReSharper disable once AssignNullToNotNullAttribute
            FilePath = Path.Combine(Path.GetDirectoryName(documentLibraryPath),
                Path.GetFileNameWithoutExtension(documentLibraryPath) + BiblioSpecLiteSpec.ASSAY_NAME + BiblioSpecLiteSpec.EXT);
            Name = Path.GetFileNameWithoutExtension(documentPath) + BiblioSpecLiteSpec.ASSAY_NAME;
        }

        public string FilePath { get; }
        public string Name { get; }

        /// <summary>The place of the library among those of <paramref name="document"/>, or -1 when it does not use it.</summary>
        public int IndexInDocument(SrmDocument document)
        {
            return document.Settings.PeptideSettings.Libraries.LibrarySpecs.IndexOf(spec => spec != null && spec.FilePath == FilePath);
        }

        /// <summary>
        /// The spectra for a new library: <paramref name="spectra"/> without duplicates, and, when the document uses the
        /// library already, the spectra it has for other precursors. The library is closed, so it can be replaced.
        /// </summary>
        public List<SpectrumMzInfo> MergeSpectra(SrmDocument document, List<SpectrumMzInfo> spectra)
        {
            spectra = SpectrumMzInfo.RemoveDuplicateSpectra(spectra);
            int indexOldLibrary = IndexInDocument(document);
            if (indexOldLibrary == -1)
                return spectra;
            var libraries = document.Settings.PeptideSettings.Libraries;
            var libraryOld = libraries.GetLibrary(libraries.LibrarySpecs[indexOldLibrary].Name);
            var additionalSpectra = SpectrumMzInfo.RemoveDuplicateSpectra(SpectrumMzInfo.GetInfoFromLibrary(libraryOld));
            spectra = SpectrumMzInfo.MergeWithOverwrite(spectra, additionalSpectra);
            foreach (var stream in libraryOld.ReadStreams)
                stream.CloseStream();
            return spectra;
        }

        public void Delete()
        {
            FileEx.SafeDelete(FilePath);
            FileEx.SafeDelete(Path.ChangeExtension(FilePath, BiblioSpecLiteSpec.EXT_REDUNDANT));
        }

        /// <summary>
        /// Writes <paramref name="spectra"/> to a new library and returns the document using it, in place of the one at
        /// <paramref name="indexOldLibrary"/> unless that is -1. Returns null when cancelled.
        /// </summary>
        public SrmDocument Create(SrmDocument document, List<SpectrumMzInfo> spectra, int indexOldLibrary,
            IProgressMonitor progressMonitor, out BiblioSpecLiteSpec librarySpec, out BiblioSpecLiteLibrary library)
        {
            var spec = librarySpec = new BiblioSpecLiteSpec(Name, FilePath);
            IProgressStatus status = new ProgressStatus(Resources.BlibDb_CreateLibraryFromSpectra_Creating_spectral_library_for_imported_transition_list);
            using (var blibDb = BlibDb.CreateBlibDb(FilePath))
            {
                library = blibDb.CreateLibraryFromSpectra(spec, spectra, Name, progressMonitor, ref status);
            }
            if (library == null)
                return null;
            var libraryNew = library;
            var newSettings = document.Settings.ChangePeptideLibraries(libs => libs.ChangeLibrary(libraryNew, spec, indexOldLibrary));
            progressMonitor.UpdateProgress(status = status.ChangeMessage(SkylineResources.SkylineWindow_ImportMassList_Finishing_up_import).ChangePercentComplete(0));
            return document.ChangeSettings(newSettings, new SrmSettingsChangeMonitor(progressMonitor,
                Resources.LibraryManager_LoadBackground_Updating_library_settings_for__0_, status));
        }
    }
}
