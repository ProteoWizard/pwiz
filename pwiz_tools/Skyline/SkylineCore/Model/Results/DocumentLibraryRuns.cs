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
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lib.Midas;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The runs, by the paths of their files, whose spectra are in the libraries which belong to a document: its document
    /// library and its MIDAS libraries. They can be removed from the libraries, with or without the replicates of the
    /// document measured in the same runs.
    /// </summary>
    public static class DocumentLibraryRuns
    {
        public static IList<LibrarySpec> GetDocumentLibrarySpecs(SrmSettings settings)
        {
            return settings.PeptideSettings.Libraries.LibrarySpecs.Where(IsDocumentLibrary).ToList();
        }

        private static bool IsDocumentLibrary(LibrarySpec librarySpec)
        {
            return librarySpec != null && (librarySpec.IsDocumentLibrary || librarySpec is MidasLibSpec);
        }

        /// <summary>The runs of those of the libraries which are loaded.</summary>
        public static IList<string> GetRuns(IEnumerable<LibrarySpec> librarySpecs, LibraryManager libraryManager)
        {
            return librarySpecs.Select(libraryManager.TryGetLibrary).Where(library => library != null)
                .SelectMany(library => library.LibraryFiles.FilePaths).ToList();
        }

        /// <summary>The runs with the names of the files of the replicates.</summary>
        public static IList<string> FindRunsOfReplicates(IEnumerable<string> runs, IEnumerable<ChromatogramSet> replicates)
        {
            var fileNames = replicates.SelectMany(replicate => replicate.MSDataFileInfos)
                .Select(fileInfo => fileInfo.FilePath.GetFileNameWithoutExtension()).ToList();
            return runs.Where(run => fileNames.Any(fileName =>
                MeasuredResults.IsBaseNameMatch(fileName, Path.GetFileNameWithoutExtension(run)))).ToList();
        }

        /// <summary>The replicates of the document with a file named as one of the runs.</summary>
        public static IList<ChromatogramSet> FindReplicatesOfRuns(MeasuredResults results, IEnumerable<string> runs)
        {
            if (results == null)
                return Array.Empty<ChromatogramSet>();
            return runs.Select(run => results.FindMatchingMSDataFile(MsDataFileUri.Parse(run))?.Chromatograms)
                .Where(replicate => replicate != null).Distinct().ToList();
        }

        /// <summary>
        /// Removes runs from the files of the libraries of a document. When this returns true the libraries have to be
        /// loaded again, which <see cref="UnloadLibraries"/> makes happen.
        /// </summary>
        public static bool RemoveRuns(SrmSettings settings, string[] runs, IProgressMonitor progressMonitor)
        {
            bool removed = false;
            var libraries = settings.PeptideSettings.Libraries;
            if (libraries.TryGetDocumentLibrary(out var documentLibrary))
            {
                try
                {
                    documentLibrary.DeleteDataFiles(runs, progressMonitor);
                    removed = true;
                }
                catch (Exception x)
                {
                    throw new IOException(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ManageResults_Failed_to_remove_library_runs_from_the_document_library_, x.Message));
                }
            }

            foreach (var midasLibrary in libraries.MidasLibraries)
            {
                try
                {
                    midasLibrary.RemoveResultsFiles(runs);
                    removed = true;
                }
                catch (Exception x)
                {
                    throw new IOException(TextUtil.LineSeparate(SkylineResources.SkylineWindow_ManageResults_Failed_to_remove_library_runs_from_the_MIDAS_library_, x.Message));
                }
            }
            return removed;
        }

        /// <summary>The document with the libraries which belong to it not loaded, so that they are read again.</summary>
        public static SrmDocument UnloadLibraries(SrmDocument document, LibraryManager libraryManager)
        {
            var librarySpecs = GetDocumentLibrarySpecs(document.Settings);
            libraryManager.ReleaseLibraries(librarySpecs.ToArray());
            return document.ChangeSettings(document.Settings.ChangePeptideLibraries(libraries => libraries.ChangeLibraries(
                libraries.Libraries.Select((library, i) => IsDocumentLibrary(libraries.LibrarySpecs[i]) ? null : library).ToArray())));
        }

        /// <summary>The document without the libraries which belong to it.</summary>
        public static SrmDocument RemoveLibraries(SrmDocument document)
        {
            return document.ChangeSettings(document.Settings.ChangePeptideLibraries(libraries =>
            {
                var kept = Enumerable.Range(0, libraries.LibrarySpecs.Count).Where(i => !IsDocumentLibrary(libraries.LibrarySpecs[i])).ToList();
                return libraries.ChangeDocumentLibrary(false).ChangeLibraries(
                    kept.Select(i => libraries.LibrarySpecs[i]).ToArray(), kept.Select(i => libraries.Libraries[i]).ToArray());
            }));
        }

        /// <summary>Deletes the files of the libraries which belong to the document at a path.</summary>
        public static void DeleteLibraryFiles(string documentFilePath)
        {
            string libraryPath = BiblioSpecLiteSpec.GetLibraryFileName(documentFilePath);
            FileEx.SafeDelete(libraryPath);
            FileEx.SafeDelete(BiblioSpecLiteSpec.GetRedundantName(libraryPath));
            FileEx.SafeDelete(MidasLibSpec.GetLibraryFileName(documentFilePath));
        }

        /// <summary>
        /// The document with these as its replicates, or without results when there are none. Their files are no longer
        /// marked as having MIDAS spectra if their runs were removed.
        /// </summary>
        public static SrmDocument ChangeReplicates(SrmDocument document, IEnumerable<ChromatogramSet> replicates, IEnumerable<string> removedRuns)
        {
            var results = document.Settings.MeasuredResults;
            var newReplicates = MidasLibrary.UnflagFiles(replicates, removedRuns.Select(Path.GetFileName)).ToArray();
            if (results == null && newReplicates.Length == 0 || ArrayUtil.ReferencesEqual(results?.Chromatograms, newReplicates))
                return document;
            MeasuredResults newResults = null;
            if (newReplicates.Length > 0)
                newResults = results?.ChangeChromatograms(newReplicates) ?? new MeasuredResults(newReplicates);
            document = document.ChangeMeasuredResults(newResults);
            document.ValidateResults();
            return document;
        }
    }
}
