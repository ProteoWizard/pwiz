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
using System;
using System.Collections.Generic;
using System.Linq;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// What Import Results does to a document, for any user interface: names a replicate for each file chosen,
    /// finds the prefix and suffix the names share, and adds the replicates to the document, whose results
    /// loader then reads them into the results cache.
    /// </summary>
    public static class ResultsImport
    {
        /// <summary>The shortest prefix or suffix of replicate names worth offering to remove.</summary>
        public const int MIN_COMMON_PREFIX_LENGTH = 3;

        private static readonly string[] SUFFIX_COMMON_CONCENTRATIONS =
        {
            @"amol", @"fmol", @"pmol", @"nmol", @"umol", @"mol"
        };

        /// <summary>The prefix the names share, if long enough to be worth removing, else empty.</summary>
        public static string GetCommonPrefix(IEnumerable<string> names)
        {
            return names.GetCommonPrefix(MIN_COMMON_PREFIX_LENGTH);
        }

        /// <summary>
        /// The suffix the names share, if long enough to be worth removing, else empty. A concentration the
        /// names end with, as "_10fmol", is not part of it.
        /// </summary>
        public static string GetCommonSuffix(IEnumerable<string> names)
        {
            string suffix = names.GetCommonSuffix(MIN_COMMON_PREFIX_LENGTH);
            // Ignore common concentration suffixes
            string prefixOfSuffix = SUFFIX_COMMON_CONCENTRATIONS.FirstOrDefault(s => suffix.Contains(s));
            if (prefixOfSuffix != null)
            {
                int start = suffix.IndexOf(prefixOfSuffix, StringComparison.Ordinal);
                if (IsNumericOrSeparator(suffix.Substring(0, start)))
                    suffix = suffix.Substring(start + prefixOfSuffix.Length);
            }
            return suffix;
        }

        /// <summary>
        /// One replicate for each file, named by the file without its extension, as "Add single-injection
        /// replicates in files" names them.
        /// </summary>
        public static KeyValuePair<string, MsDataFileUri[]>[] ReplicatePerFile(IEnumerable<MsDataFileUri> dataSources)
        {
            return dataSources.Select(dataSource =>
                new KeyValuePair<string, MsDataFileUri[]>(dataSource.GetFileNameWithoutExtension(), new[] { dataSource })).ToArray();
        }

        /// <summary>
        /// The document with the replicates <paramref name="namedResults"/> names added to its results, or, for
        /// a name it already has, with the files added to that replicate. The cache file of a replicate that is
        /// new is deleted first, so none left from before is read in its place.
        /// </summary>
        /// <param name="doc">The document to add results to</param>
        /// <param name="documentFilePath">The document's file, beside which the results cache goes</param>
        /// <param name="namedResults">The replicates to add, each with its name and its files</param>
        /// <param name="optimize">The optimization the files were acquired for, as ExportOptimize names it</param>
        /// <param name="disableJoining">True to keep each file's results in a cache file of its own</param>
        public static SrmDocument AddResults(SrmDocument doc, string documentFilePath,
            IList<KeyValuePair<string, MsDataFileUri[]>> namedResults, string optimize, bool disableJoining)
        {
            OptimizableRegression optimizationFunction = doc.Settings.TransitionSettings.Prediction.GetOptimizeFunction(optimize);

            if (namedResults.Count == 1)
                return AddResults(doc, documentFilePath, namedResults[0].Key, namedResults[0].Value, optimizationFunction, disableJoining);

            // Add all chosen files as separate result sets.
            var results = doc.Settings.MeasuredResults;
            var listChrom = new List<ChromatogramSet>();
            if (results != null)
                listChrom.AddRange(results.Chromatograms);

            foreach (var namedResult in namedResults)
            {
                string nameResult = namedResult.Key;

                // Skip results that have already been loaded.
                if (GetChromatogramByName(nameResult, results) != null)
                    continue;

                // Delete caches that will be overwritten
                FileEx.SafeDelete(ChromatogramCache.FinalPathForName(documentFilePath, nameResult));

                listChrom.Add(new ChromatogramSet(nameResult, namedResult.Value, Annotations.EMPTY, optimizationFunction));
            }

            var arrayChrom = listChrom.ToArray();
            if (arrayChrom.Length == 0)
            {
                results = null;
            }
            else
            {
                if (results == null)
                {
                    results = new MeasuredResults(arrayChrom);
                }
                else
                {
                    results = results.ChangeChromatograms(arrayChrom);
                }
            }

            if (results != null && disableJoining)
                results = results.ChangeIsJoiningDisabled(true);

            return doc.ChangeMeasuredResults(results);
        }

        private static SrmDocument AddResults(SrmDocument doc, string documentFilePath, string nameResult,
            IEnumerable<MsDataFileUri> dataSources, OptimizableRegression optimizationFunction, bool disableJoining)
        {
            var results = doc.Settings.MeasuredResults;
            var chrom = GetChromatogramByName(nameResult, results);
            if (chrom == null)
            {
                // If the chromatogram, is not in the current set, then delete the cache
                // file to make sure it is not on disk before starting.
                FileEx.SafeDelete(ChromatogramCache.FinalPathForName(documentFilePath, nameResult), true);

                chrom = new ChromatogramSet(nameResult, dataSources, Annotations.EMPTY, optimizationFunction);

                if (results == null)
                    results = new MeasuredResults(new[] { chrom });
                else
                {
                    // Add the new result to the end.
                    var listChrom = new List<ChromatogramSet>(results.Chromatograms) { chrom };
                    results = results.ChangeChromatograms(listChrom.ToArray());
                }
            }
            else
            {
                // Append to an existing chromatogram set
                var dataFilePaths = new List<MsDataFileUri>(chrom.MSDataFilePaths);
                foreach (var sourcePath in dataSources)
                {
                    if (!dataFilePaths.Contains(sourcePath))
                        dataFilePaths.Add(sourcePath);
                }
                // If no new paths added, just return without changing.
                if (dataFilePaths.Count == chrom.FileCount)
                    return doc;

                int replaceIndex = results.Chromatograms.IndexOf(chrom);
                var arrayChrom = results.Chromatograms.ToArray();
                arrayChrom[replaceIndex] = chrom.ChangeMSDataFilePaths(dataFilePaths);

                results = results.ChangeChromatograms(arrayChrom);
            }

            if (results != null && disableJoining)
                results = results.ChangeIsJoiningDisabled(true);

            return doc.ChangeMeasuredResults(results);
        }

        /// <summary>
        /// What the user chose in Import Results, as the audit log records it: the files, how they become
        /// replicates, and the entry that says how many files were imported.
        /// </summary>
        public class ImportResultsSettings : AuditLogOperationSettings<ImportResultsSettings>, IAuditLogComparable
        {
            public static ImportResultsSettings EMPTY = new ImportResultsSettings(null, false, false, false, string.Empty, false,
                () => ExportOptimize.NONE, MultiFileLoader.ImportResultsSimultaneousFileOptions.one_at_a_time, null, null);

            private readonly Func<string> _optimizeFunc;

            public ImportResultsSettings(List<string> fileNames, bool singleInjectionReplicates, bool multiInjectionReplicates,
                bool addNewReplicate, string replicateName, bool addToExistingReplicate, Func<string> optimizeFunc,
                MultiFileLoader.ImportResultsSimultaneousFileOptions fileImportOption, string prefix, string suffix)
            {
                FileNames = fileNames == null
                    ? new List<AuditLogPath>()
                    : fileNames.Select(AuditLogPath.Create).ToList();
                SingleInjectionReplicates = singleInjectionReplicates;
                MultiInjectionReplicates = multiInjectionReplicates;
                AddNewReplicate = addNewReplicate;
                ReplicateName = replicateName;
                AddToExistingReplicate = addToExistingReplicate;
                _optimizeFunc = optimizeFunc;
                FileImportOption = fileImportOption;
                Prefix = prefix;
                Suffix = suffix;
            }

            protected override AuditLogEntry CreateEntry(SrmDocumentPair docPair)
            {
                var entry = AuditLogEntry.CreateCountChangeEntry(MessageType.imported_result,
                    MessageType.imported_results, docPair.NewDocumentType, FileNames, MessageArgs.DefaultSingular, null);

                return entry.Merge(base.CreateEntry(docPair), false);
            }

            [Track]
            public List<AuditLogPath> FileNames { get; private set; }
            [Track]
            public bool SingleInjectionReplicates { get; private set; }
            [Track]
            public bool MultiInjectionReplicates { get; private set; }
            [Track]
            public bool AddNewReplicate { get; private set; }
            [Track]
            public string ReplicateName { get; private set; }
            [Track]
            public bool AddToExistingReplicate { get; private set; }
            [Track]
            public string Optimization { get {return _optimizeFunc();} }
            [Track(ignoreDefaultParent:true)]
            public MultiFileLoader.ImportResultsSimultaneousFileOptions FileImportOption { get; private set; }
            [Track]
            public string Prefix { get; private set; }
            [Track]
            public string Suffix { get; private set; }

            public object GetDefaultObject(ObjectInfo<object> info)
            {
                return EMPTY;
            }
        }

        private static ChromatogramSet GetChromatogramByName(string name, MeasuredResults results)
        {
            return results?.Chromatograms.FirstOrDefault(set => Equals(name, set.Name));
        }

        private static bool IsNumericOrSeparator(string s)
        {
            const string allowedChars = "0123456789.-_";
            return s.All(c => allowedChars.Contains(c));
        }
    }
}
