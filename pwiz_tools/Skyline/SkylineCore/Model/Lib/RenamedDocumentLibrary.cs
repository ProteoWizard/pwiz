/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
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
using System.IO;
using System.Linq;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// Holds the copied but not yet committed document-specific spectral library files produced for a
    /// "Save As", together with the document whose library settings and precursor spectrum header info
    /// have been renamed to match the new file name. <see cref="Commit"/> renames the copied files into
    /// place and must be called only after the .sky file has been written successfully. Disposing without
    /// committing deletes the copied files.
    /// </summary>
    public sealed class RenamedDocumentLibrary : IDisposable
    {
        private readonly List<FileSaver> _fileSavers;

        private RenamedDocumentLibrary(SrmDocument document, IEnumerable<FileSaver> fileSavers)
        {
            Document = document;
            _fileSavers = fileSavers.ToList();
        }

        /// <summary>
        /// The document renamed to reference the copied library by its new name.
        /// </summary>
        public SrmDocument Document { get; }

        public void Commit()
        {
            foreach (var fileSaver in _fileSavers)
                fileSaver.Commit();
        }

        public void Dispose()
        {
            foreach (var fileSaver in _fileSavers)
                fileSaver.Dispose();
        }

        /// <summary>
        /// If the document has a document-specific spectral library and this is a "Save As" to a new
        /// name, copies the library files to the new name and returns a <see cref="RenamedDocumentLibrary"/>
        /// holding the copied (not yet committed) files together with the document renamed to reference
        /// the library by its new name. Returns null when there is no library to rename.
        /// The caller must <see cref="Commit"/> the returned object only after the .sky file has been
        /// written successfully; disposing it without committing deletes the copied files, so cancelling
        /// or failing the save leaves the library files unchanged.
        /// </summary>
        public static RenamedDocumentLibrary CopyForSaveAs(SrmDocument document, string newDocFilePath)
        {
            var libraries = document.Settings.PeptideSettings.Libraries;
            if (!libraries.HasDocumentLibrary)
                return null;

            // Copy from the file the document library spec names. For a document opened from disk
            // this is the library beside the current .sky file, but a document built in memory may
            // hold a document library written somewhere else.
            string oldDocLibFile = libraries.LibrarySpecs.FirstOrDefault(spec => spec != null && spec.IsDocumentLibrary)?.FilePath;
            string oldRedundantDocLibFile = BiblioSpecLiteSpec.GetRedundantName(oldDocLibFile);
            string newDocLibFile = BiblioSpecLiteSpec.GetLibraryFileName(newDocFilePath);
            // If the files for the library do not exist on disk, or the library is already
            // at the new name, there is nothing to copy.
            if (!File.Exists(oldDocLibFile) ||
                string.Equals(Path.GetFullPath(oldDocLibFile), Path.GetFullPath(newDocLibFile), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var fileSavers = new List<FileSaver>();
            try
            {
                var saverLib = new FileSaver(newDocLibFile);
                fileSavers.Add(saverLib);
                saverLib.CopyFile(oldDocLibFile);
                if (File.Exists(oldRedundantDocLibFile))
                {
                    var saverRedundant = new FileSaver(BiblioSpecLiteSpec.GetRedundantName(newDocFilePath));
                    fileSavers.Add(saverRedundant);
                    saverRedundant.CopyFile(oldRedundantDocLibFile);
                }
            }
            catch
            {
                foreach (var fileSaver in fileSavers)
                    fileSaver.Dispose();
                throw;
            }

            // Rename the document library settings to point to the new library, and rename the library
            // on each precursor's spectrum header info to match. The caller applies the document to
            // what it shows only after the .sky file has been written successfully.
            return new RenamedDocumentLibrary(ChangeDocumentLibraryName(document, newDocFilePath), fileSavers);
        }

        /// <summary>
        /// Returns a copy of <paramref name="document"/> whose document-specific spectral library
        /// has been renamed for the new document path. Both the library settings and the library
        /// name stored on each precursor's spectrum header info are updated, so that the saved
        /// document is self-consistent and does not require a slow settings update when re-opened.
        /// </summary>
        public static SrmDocument ChangeDocumentLibraryName(SrmDocument document, string newDocFilePath)
        {
            var oldName = document.Settings.PeptideSettings.Libraries.LibrarySpecs
                .FirstOrDefault(spec => spec != null && spec.IsDocumentLibrary)?.Name;
            var newName = BiblioSpecLiteSpec.GetDocumentLibrarySpec(newDocFilePath).Name;
            var docNew = document.ChangeSettingsNoDiff(document.Settings.ChangeDocumentLibraryPath(newDocFilePath));
            if (oldName == null || Equals(oldName, newName))
                return docNew;

            return (SrmDocument) docNew.ChangeAll(node =>
            {
                if (node is TransitionGroupDocNode nodeGroup && nodeGroup.LibInfo != null &&
                    Equals(nodeGroup.LibInfo.LibraryName, oldName))
                {
                    return nodeGroup.ChangeLibInfo(nodeGroup.LibInfo.ChangeLibraryName(newName));
                }
                return node;
            }, (int) SrmDocument.Level.TransitionGroups);
        }
    }
}
