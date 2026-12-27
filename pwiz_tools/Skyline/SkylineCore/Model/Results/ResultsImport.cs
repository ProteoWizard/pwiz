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
using pwiz.Skyline.Model.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Whether chromatograms can be extracted around the predicted retention times the full-scan settings ask for.
    /// </summary>
    public enum RetentionTimeFilterCheck
    {
        /// <summary>The settings do not ask for that, or what they need is there.</summary>
        ok,
        /// <summary>Nothing predicts retention times.</summary>
        no_prediction_algorithm,
        /// <summary>The predictor has not been calibrated, so chromatograms would span the whole gradient.</summary>
        not_calibrated,
        /// <summary>The user is to choose the replicates to predict from.</summary>
        choose_replicates
    }

    /// <summary>
    /// The replicates chosen to predict retention times from, as the audit log records them.
    /// </summary>
    public class ChooseSchedulingReplicatesSettings : AuditLogOperationSettings<ChooseSchedulingReplicatesSettings>
    {
        public ChooseSchedulingReplicatesSettings(List<string> replicateNames)
        {
            ReplicateNames = replicateNames;
        }

        [Track]
        public List<string> ReplicateNames { get; private set; }
    }

    /// <summary>
    /// What Import Results does to a document, for any user interface: names a replicate for each file chosen,
    /// finds the prefix and suffix the names share, and adds the replicates to the document, whose results
    /// loader then reads them into the results cache.
    /// </summary>
    public static class ResultsImport
    {
        /// <summary>The shortest prefix or suffix of replicate names worth offering to remove.</summary>
        public const int MIN_COMMON_PREFIX_LENGTH = 3;

        /// <summary>
        /// Whether chromatograms would be extracted from Waters files which may need lockmass correction. This opens
        /// each Waters file.
        /// </summary>
        public static bool IsLockMassCorrectionCandidate(SrmDocument document, IEnumerable<KeyValuePair<string, MsDataFileUri[]>> namedResults)
        {
            return document.Settings.TransitionSettings.FullScan.IsEnabled &&
                   namedResults.Any(namedResult => namedResult.Value.Any(file => file.IsWatersLockmassCorrectionCandidate()));
        }

        /// <summary>
        /// The files with the lockmass correction given for those which may need it, and with none for the others.
        /// Null parameters are for no correction.
        /// </summary>
        public static List<KeyValuePair<string, MsDataFileUri[]>> ChangeLockMassParameters(
            IEnumerable<KeyValuePair<string, MsDataFileUri[]>> namedResults, LockMassParameters lockMassParameters)
        {
            bool isEmpty = lockMassParameters == null || lockMassParameters.IsEmpty;
            return namedResults.Select(namedResult => new KeyValuePair<string, MsDataFileUri[]>(namedResult.Key,
                namedResult.Value.Select(file => file.ChangeLockMassParameters(
                    isEmpty || !file.IsWatersLockmassCorrectionCandidate() ? LockMassParameters.EMPTY : lockMassParameters)).ToArray())).ToList();
        }

        private static readonly string[] SUFFIX_COMMON_CONCENTRATIONS =
        {
            @"amol", @"fmol", @"pmol", @"nmol", @"umol", @"mol"
        };

        /// <summary>
        /// Whether to ask the user to add decoys before importing results, to train a peak scoring model with.
        /// </summary>
        public static bool ShouldPromptForDecoys(SrmDocument doc)
        {
            if (!Equals(doc.Settings.TransitionSettings.FullScan.AcquisitionMethod,
                    FullScanAcquisitionMethod.DIA))
            {
                // Only prompt to add decoys if the acquisition method is DIA
                return false;
            }
            if (doc.Settings.HasResults)
            {
                // If the document already has results, then it's too late to add decoys
                return false;
            }

            if (doc.PeptideGroups.Any(nodePepGroup => nodePepGroup.IsDecoy))
            {
                // If the document already has decoys, then don't offer to add decoys
                return false;
            }

            if (!doc.Peptides.Where(pepDocNode => null == pepDocNode.GlobalStandardType).Skip(20).Any())
            {
                // If there are not at least 20 ordinary peptides in the document, then don't offer to
                // add decoys. AutoTrainModelFunctionalTest has 24 peptides and expects to be prompted.
                return false;
            }

            if (doc.Settings.PeptideSettings.Libraries.AnyExplicitPeakBounds())
            {
                // Training a peak scoring model does not work if Skyline did not do its own
                // peak detection
                return false;
            }

            return true;
        }

        /// <summary>
        /// What to tell the user about the iRT standard peptides the document lacks, or null when it has them all.
        /// Unless <paramref name="canImport"/>, too many are missing to import results; otherwise the message
        /// asks whether to continue.
        /// </summary>
        public static string CheckIrtStandards(SrmDocument document, out bool canImport)
        {
            canImport = true;
            var existingPeptides = new LibKeyIndex(document.Molecules.Select(pep => new LibKey(pep.ModifiedTarget, Adduct.EMPTY).LibraryKey));
            var missingIrtPeptides = RCalcIrt.IrtPeptides(document)
                .Where(target => !existingPeptides.ItemsMatching(new LibKey(target, Adduct.EMPTY).LibraryKey, false).Any()).ToArray();
            if (!missingIrtPeptides.Any())
                return null;

            var numStandards = RCalcIrt.IrtPeptides(document).Count();
            var numDocument = numStandards - missingIrtPeptides.Length;
            var numRequired = RCalcIrt.MinStandardCount(numStandards);
            var message = TextUtil.LineSeparate(
                SkylineResources.SkylineWindow_ImportResults_The_following_iRT_standard_peptides_are_missing_from_the_document_,
                string.Empty,
                TextUtil.LineSeparate(missingIrtPeptides.Select(t => t.ToString())),
                string.Empty,
                string.Format(SkylineResources.SkylineWindow_ImportResults_With__0__standard_peptides___1__are_required_with_a_correlation_of__2__,
                    numStandards, numRequired, RCalcIrt.MIN_IRT_TO_TIME_CORRELATION));
            canImport = numDocument >= numRequired;
            if (!canImport)
            {
                return TextUtil.LineSeparate(
                    message,
                    numDocument > 0
                        ? string.Format(Resources.SkylineWindow_ImportResults_The_document_only_contains__0__of_these_iRT_standard_peptides_, numDocument)
                        : Resources.SkylineWindow_ImportResults_The_document_does_not_contain_any_of_these_iRT_standard_peptides_,
                    string.Empty,
                    Resources.SkylineWindow_ImportResults_Add_missing_iRT_standard_peptides_to_your_document_or_change_the_retention_time_predictor_);
            }
            var numExceptions = numDocument - numRequired;
            return TextUtil.LineSeparate(
                message,
                string.Format(Resources.SkylineWindow_ImportResults_The_document_contains__0__of_these_iRT_standard_peptides_, numDocument),
                numExceptions > 0
                    ? string.Format(Resources.SkylineWindow_ImportResults_A_maximum_of__0__may_be_missing_and_or_outliers_for_a_successful_import_, numExceptions)
                    : Resources.SkylineWindow_ImportResults_None_may_be_missing_or_outliers_for_a_successful_import_,
                string.Empty,
                SkylineResources.SkylineWindow_ImportResults_Do_you_want_to_continue_);
        }

        /// <summary>
        /// The question to ask the user when the document's decoys no longer match its targets: whether to generate
        /// new ones. Null when they match, or there are none.
        /// </summary>
        public static string CheckDecoysMatch(SrmDocument document)
        {
            var decoyGroup = document.PeptideGroups.FirstOrDefault(group => group.IsDecoy);
            if (decoyGroup == null)
                return null;
            decoyGroup.CheckDecoys(document, out var numNoSource, out var numWrongTransitionCount, out var proportionDecoysMatch);
            bool matching = decoyGroup.ProportionDecoysMatch.HasValue
                ? !(proportionDecoysMatch < decoyGroup.ProportionDecoysMatch) // proportion of decoys matching targets has not decreased since generation
                : !(proportionDecoysMatch <= 0.99); // over 99% of decoys must match targets if proportion is not set
            if (matching)
                return null;

            var sb = new StringBuilder();
            sb.AppendLine(decoyGroup.PeptideCount == 1
                ? SkylineResources.SkylineWindow_ImportResults_The_document_contains_a_decoy_that_does_not_match_the_targets_
                : string.Format(Resources.SkylineWindow_ImportResults_The_document_contains_decoys_that_do_not_match_the_targets__Out_of__0__decoys_, decoyGroup.PeptideCount));

            sb.AppendLine(string.Empty);
            if (numNoSource == 1)
                sb.AppendLine(Resources.SkylineWindow_ImportResults_1_decoy_does_not_have_a_matching_target);
            else if (numNoSource > 1)
                sb.AppendLine(string.Format(Resources.SkylineWindow_ImportResults__0__decoys_do_not_have_a_matching_target, numNoSource));
            if (numWrongTransitionCount == 1)
                sb.AppendLine(Resources.SkylineWindow_ImportResults_1_decoy_does_not_have_the_same_number_of_transitions_as_its_matching_target);
            else if (numWrongTransitionCount > 0)
                sb.AppendLine(string.Format(Resources.SkylineWindow_ImportResults__0__decoys_do_not_have_the_same_number_of_transitions_as_their_matching_targets, numWrongTransitionCount));
            sb.AppendLine(string.Empty);
            sb.AppendLine(SkylineResources.SkylineWindow_ImportResults_Do_you_want_to_generate_new_decoys_or_continue_with_the_current_decoys_);
            return sb.ToString();
        }

        /// <summary>
        /// Whether the document's results cache has results which the document does not, so that the user should be
        /// asked to save it before importing more.
        /// </summary>
        public static bool HasOtherCachedResults(SrmDocument document, string documentFilePath)
        {
            if (!document.Settings.HasResults)
                return File.Exists(ChromatogramCache.FinalPathForName(documentFilePath, null));
            var measuredResults = document.Settings.MeasuredResults;
            return measuredResults.CachedFilePaths.Select(path => path.GetLocation())
                .Except(measuredResults.MSDataFilePaths.Select(path => path.GetLocation())).Any();
        }

        /// <summary>
        /// Has a peak scoring model trained once the results of a DIA document with decoys are imported.
        /// </summary>
        public static SrmDocument ChangeAutoTrain(SrmDocument document)
        {
            if (!Equals(document.Settings.TransitionSettings.FullScan.AcquisitionMethod, FullScanAcquisitionMethod.DIA) ||
                !document.Molecules.Any(molecule => molecule.IsDecoy))
            {
                return document;
            }
            return document.ChangeSettings(document.Settings.ChangePeptideIntegration(integration =>
                integration.ChangeAutoTrain(PeptideIntegration.AutoTrainType.default_model)));
        }

        /// <summary>
        /// Whether the retention times that chromatogram extraction is filtered by can be predicted, and from what.
        /// </summary>
        public static RetentionTimeFilterCheck CheckRetentionTimeFilter(SrmDocument document)
        {
            var settings = document.Settings;
            var fullScan = settings.TransitionSettings.FullScan;
            if (!fullScan.IsEnabled || fullScan.RetentionTimeFilterType != RetentionTimeFilterType.scheduling_windows)
                return RetentionTimeFilterCheck.ok;
            if (!fullScan.IsEnabledMsMs && !document.MoleculeTransitions.Any(transition => transition.IsMs1))
                return RetentionTimeFilterCheck.ok;
            var prediction = settings.PeptideSettings.Prediction;
            if (prediction.RetentionTime != null && prediction.RetentionTime.IsAutoCalculated)
                return RetentionTimeFilterCheck.ok;
            bool canChooseReplicates = settings.HasResults && settings.MeasuredResults.Chromatograms.Any() && prediction.UseMeasuredRTs;
            if (prediction.RetentionTime == null)
            {
                // If there are any explicit retention times assume this filtering will be meaningful
                if (document.Molecules.Any(m => m.ExplicitRetentionTime != null))
                    return RetentionTimeFilterCheck.ok;
                return canChooseReplicates ? RetentionTimeFilterCheck.choose_replicates : RetentionTimeFilterCheck.no_prediction_algorithm;
            }
            if (canChooseReplicates)
                return RetentionTimeFilterCheck.choose_replicates;
            return prediction.RetentionTime.IsUsable ? RetentionTimeFilterCheck.ok : RetentionTimeFilterCheck.not_calibrated;
        }

        /// <summary>
        /// Predicts retention times from the replicates with these names, and no others.
        /// </summary>
        public static SrmDocument ChangeRetentionTimeFilterReplicates(SrmDocument document, ICollection<string> replicateNames)
        {
            var measuredResults = document.Settings.MeasuredResults;
            var chromatogramSets = measuredResults.Chromatograms.ToArray();
            for (int i = 0; i < chromatogramSets.Length; i++)
            {
                bool useForFilter = replicateNames.Contains(chromatogramSets[i].Name);
                if (useForFilter != chromatogramSets[i].UseForRetentionTimeFilter)
                    chromatogramSets[i] = chromatogramSets[i].ChangeUseForRetentionTimeFilter(useForFilter);
            }
            return document.ChangeMeasuredResults(measuredResults.ChangeChromatograms(chromatogramSets));
        }

        /// <summary>
        /// The paths of the replicates' files which are neither where they were imported from nor in the folder of
        /// the document, and so cannot be imported again.
        /// </summary>
        public static string[] FindMissingFiles(string documentFilePath, IEnumerable<ChromatogramSet> chromatogramSets)
        {
            string cachePath = ChromatogramCache.FinalPathForName(documentFilePath, null);
            return chromatogramSets.SelectMany(set => set.MSDataFilePaths).OfType<MsDataFilePath>()
                .GroupBy(path => path.FilePath)
                .Where(group => ChromatogramSet.GetExistingDataFilePath(cachePath, group.First()) == null)
                .Select(group => group.Key).OrderBy(path => path).ToArray();
        }

        /// <summary>
        /// Removes the chromatograms of replicates from the document's results cache, so that the results loader
        /// imports them again. The results without those chromatograms, still with every replicate.
        /// </summary>
        public static MeasuredResults RemoveFromCache(MeasuredResults results, ICollection<ChromatogramSet> reimport,
            string documentFilePath, IStreamManager streamManager, ILongWaitBroker longWaitBroker)
        {
            var remaining = results.Chromatograms.Where(chrom => !reimport.Contains(chrom)).ToArray();
            var resultsNew = results.ChangeChromatograms(remaining);
            if (remaining.Length > 0)
            {
                // Optimize the cache using this reduced set to remove their data from the cache
                resultsNew = resultsNew.OptimizeCache(documentFilePath, streamManager, longWaitBroker);
            }
            else
            {
                // Or remove the cache entirely, if everything is being reimported
                foreach (var readStream in results.ReadStreams)
                    readStream.CloseStream();
                FileEx.SafeDelete(ChromatogramCache.FinalPathForName(documentFilePath, null));
            }
            return resultsNew.ChangeChromatograms(results.Chromatograms);
        }

        /// <summary>
        /// The document with the results <see cref="RemoveFromCache"/> gave, for the loader to import what they lack.
        /// </summary>
        public static SrmDocument ChangeToReimport(SrmDocument document, MeasuredResults resultsNew, ICollection<ChromatogramSet> reimport)
        {
            document = document.ChangeMeasuredResults(resultsNew);
            return resultsNew.Chromatograms.All(reimport.Contains) ? document.ForgetOriginalMoleculeTargets() : document;
        }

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
        /// One replicate for each file, named by the sample it holds when it is one of several in a file, or else
        /// by the file without its extension, as "Add single-injection
        /// replicates in files" names them.
        /// </summary>
        public static KeyValuePair<string, MsDataFileUri[]>[] ReplicatePerFile(IEnumerable<MsDataFileUri> dataSources)
        {
            return dataSources.Select(dataSource =>
                new KeyValuePair<string, MsDataFileUri[]>(dataSource.GetSampleOrFileName(), new[] { dataSource })).ToArray();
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
