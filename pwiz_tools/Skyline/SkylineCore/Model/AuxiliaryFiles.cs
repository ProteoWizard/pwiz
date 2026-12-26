/*
 * Original authors: Clark Brace <clarkbrace@gmail.com>,
 *                   Brendan MacLean <brendanx@proteinms.net
 *                   MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2022 University of Washington - Seattle, WA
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
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model
{
    /// <summary>
    /// User choices for data source file inclusion
    /// </summary>
    public class AuxiliaryFiles
    {
        public AuxiliaryFiles(IList<FileChoice> foundFiles, IList<string> missingFiles)
        {
            FoundFiles = foundFiles;
            MissingFiles = missingFiles;
        }

        public AuxiliaryFiles(SrmDocument document, string documentPath)
        {
            // Search for files based on their expected location 
            var paths = new HashSet<string>(); // List of file paths
            var missingPaths = new HashSet<string>(); // List of missing paths
            if (document.Settings.MeasuredResults != null)
            {
                foreach (var chromatogramSet in document.Settings.MeasuredResults.Chromatograms)
                {
                    foreach (var chromFileInfo in chromatogramSet.MSDataFileInfos)
                    {
                        // Check for path validity, using our standard rules for locating data files when they aren't in current working directory
                        if (ScanProvider.FileExists(documentPath, chromFileInfo.FilePath,
                                out var path))
                        {
                            paths.Add(path);
                        }
                        else
                        {
                            missingPaths.Add(chromFileInfo.FilePath.GetFileName());
                        }
                    }
                }

                var repFiles = paths.ToList(); // Convert to list. Prevents duplicates from being present
                repFiles.Sort(NaturalFilenameComparer.Compare);
                FoundFiles = repFiles.Select(f => new FileChoice(f, true)).ToArray();

                var missingRepFiles = missingPaths.ToList(); // Convert to list. Prevents duplicates from being present
                missingRepFiles.Sort(NaturalFilenameComparer.Compare);
                MissingFiles = missingRepFiles.ToArray();
            }
        }

        public int IncludeFilesCount => FoundFiles.Count(f => f.IsIncluded);
        public int TotalFilesCount => FoundFiles.Count + MissingFiles.Count;
        public int MissingFilesCount => MissingFiles.Count;

        public IList<FileChoice> FoundFiles { get; }
        public IList<string> MissingFiles { get; }

        private IEnumerable<FileChoice> IncludeFileChoices => FoundFiles.Where(f => f.IsIncluded);

        /// <summary>
        /// The set of files and/or directories to pass to ZipFileShare.AddFile().
        /// For .wiff files this requires also including the .wiff.scan files.
        /// For now this is handled here, because this class report the size-on-disk
        /// for each FileChoice.
        /// </summary>
        public IEnumerable<string> FilesToIncludeInZip => IncludeFileChoices.SelectMany(f => f.RootFiles);

        public override string ToString()
        {
            return GetStatusText(IncludeFilesCount, TotalFilesCount, MissingFilesCount);
        }

        /// <summary>
        /// Adds to <paramref name="matchedFiles"/> the data sources in a folder which have one of the names given.
        /// </summary>
        public static void FindDataFiles(string directory, HashSet<string> namesToMatch, IList<string> matchedFiles, ILongWaitBroker longWaitBroker)
        {
            // Don't search if every spectrum source file has an exact match and an alternate match
            if (directory == null || !Directory.Exists(directory))
                return;

            if (longWaitBroker != null)
            {
                longWaitBroker.Message =
                    string.Format(Resources.ImportResultsControl_FindResultsFiles_Searching_for_matching_results_files_in__0__, directory);
            }

            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (longWaitBroker != null && longWaitBroker.IsCanceled)
                        return;

                    if (DataSourceUtil.IsDataSource(entry))
                    {
                        if (namesToMatch.Contains(Path.GetFileName(entry)))
                        {
                            matchedFiles.Add(entry);
                        }
                    }
                }
            }
            // ReSharper disable once EmptyGeneralCatchClause
            catch (Exception)
            {
                // No permissions on folder
            }
        }

        /// <summary>
        /// Gets display text about selected files. This includes the number of files the user
        /// has selected to include in the zip file in comparison to the total number of files
        /// in the document. The number of missing files is also displayed alerting the user
        /// to the fact that some files cannot be found based on the document path and the
        /// path stored at the time they were imported.
        /// CONSIDER: Sure would be nice to report the size on disk of the included files
        /// </summary>
        public static string GetStatusText(int includedFilesCount, int totalFilesCount, int missingFilesCount)
        {
            var labelText = string.Format(Resources.AuxiliaryFiles_GetStatusText__0__of__1__files_will_be_included_,
                includedFilesCount, totalFilesCount);

            if (missingFilesCount != 0)
            {
                labelText = TextUtil.SpaceSeparate(labelText, string.Format(Resources.AuxiliaryFiles_GetStatusText__0__files_have_not_been_located_,
                    missingFilesCount));
            }
            return labelText;
        }
    }

    /// <summary>
    /// Included or not included status for a file that is known to exist
    /// </summary>
    public class FileChoice
    {
        public FileChoice(string filename, bool isIncluded)
        {
            Filename = filename;
            IsIncluded = isIncluded;
        }

        public string Filename { get; }
        public bool IsIncluded { get; }

        /// <summary>
        /// The directory or set of files to be included in the ZIP file.
        /// In the case of a .wiff file this may also include the .wiff.scan
        /// file. It does not currently expand directories. This is done here
        /// because this class should include the total cost in size on disk
        /// for this choice.
        /// </summary>
        public IEnumerable<string> RootFiles => DataSourceUtil.GetCompanionFiles(Filename);
    }
}
