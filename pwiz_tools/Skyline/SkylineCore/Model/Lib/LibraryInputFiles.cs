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
using pwiz.Skyline.Model.DocSettings;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using pwiz.BiblioSpec;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// The search results a BiblioSpec library is built from: which files they can be, their score types, and what
    /// a score threshold would let in.
    /// </summary>
    public static class LibraryInputFiles
    {
        /// <summary>The ends of the names of the search results BlibBuild reads, for the UI mode.</summary>
        public static string[] Extensions =>
            ProgramContext.ModeUI == SrmDocument.DOCUMENT_TYPE.small_molecules ? EXTENSIONS_SMALL_MOL : EXTENSIONS_PEPTIDES;

        public static readonly string[] EXTENSIONS_PEPTIDES =
        {
            BiblioSpecLiteBuilder.EXT_DAT,
            BiblioSpecLiteBuilder.EXT_PEP_XML,
            BiblioSpecLiteBuilder.EXT_PEP_XML_ONE_DOT,
            BiblioSpecLiteBuilder.EXT_MZID,
            BiblioSpecLiteBuilder.EXT_MZID_GZ,
            BiblioSpecLiteBuilder.EXT_XTAN_XML,
            BiblioSpecLiteBuilder.EXT_PROTEOME_DISC,
            BiblioSpecLiteBuilder.EXT_PROTEOME_DISC_FILTERED,
            BiblioSpecLiteBuilder.EXT_PILOT,
            BiblioSpecLiteBuilder.EXT_PILOT_XML,
            BiblioSpecLiteBuilder.EXT_PRIDE_XML,
            BiblioSpecLiteBuilder.EXT_IDP_XML,
            BiblioSpecLiteBuilder.EXT_SQT,
            BiblioSpecLiteBuilder.EXT_SSL,
            BiblioSpecLiteBuilder.EXT_PERCOLATOR,
            BiblioSpecLiteBuilder.EXT_PERCOLATOR_XML,
            BiblioSpecLiteBuilder.EXT_MAX_QUANT,
            BiblioSpecLiteBuilder.EXT_WATERS_MSE,
            BiblioSpecLiteBuilder.EXT_PROXL_XML,
            BiblioSpecLiteBuilder.EXT_TSV,
            BiblioSpecLiteBuilder.EXT_MZTAB,
            BiblioSpecLiteBuilder.EXT_MZTAB_TXT,
            BiblioSpecLiteBuilder.EXT_OPEN_SWATH,
            BiblioSpecLiteBuilder.EXT_SPECLIB,
            BiblioSpecLiteBuilder.EXT_PARQUET,
        };

        public static readonly string[] EXTENSIONS_SMALL_MOL =
        {
            BiblioSpecLiteBuilder.EXT_SSL,
        };

        public static bool IsValid(string fileName, bool performDDASearch = false)
        {
            if (performDDASearch)
                return true; // these are validated in OpenFileDialog
            else
            {
                foreach (string extResult in Extensions)
                {
                    if (PathEx.HasExtension(fileName, extResult))
                        return true;
                }
            }
            return fileName.EndsWith(BiblioSpecLiteSpec.EXT);
        }

        /// <summary>True for a file which is a library already, by the end of its name.</summary>
        public static bool IsLibraryFile(string fileName)
        {
            return LibrarySpec.CreateFromPath(@"__internal__", fileName) != null;
        }

        /// <summary>Adds to the files chosen the new ones a library can be built from, and lists the ones it cannot.</summary>
        public static void Check(IEnumerable<string> inputFileNames, IEnumerable<string> fileNames, bool performDDASearch, out List<string> filesNew, out List<string> filesError)
        {
            filesNew = new List<string>(inputFileNames);
            filesError = new List<string>();
            foreach (var fileName in fileNames)
            {
                if (IsValid(fileName, performDDASearch))
                {
                    if (!filesNew.Contains(fileName))
                        filesNew.Add(fileName);
                }
                else
                {
                    if (!filesError.Contains(fileName))
                        filesError.Add(fileName);
                }
            }
        }

        /// <summary>Adds the files under a folder which a library can be built from, showing each folder looked in below a message.</summary>
        public static void Find(string dir, ICollection<string> inputFiles, string message, ILongWaitBroker broker)
        {
            broker.ProgressValue = 0;
            Find(dir, inputFiles, message, broker, 0, 100);
        }

        private static void Find(string dir, ICollection<string> inputFiles,
            string message, ILongWaitBroker broker, double start, double stop)
        {
            broker.Message = TextUtil.LineSeparate(message, PathEx.ShortenPathForDisplay(dir));

            string[] fileNames = Directory.GetFiles(dir);
            Array.Sort(fileNames);
            string[] dirs = Directory.GetDirectories(dir);
            Array.Sort(dirs);

            double startSub = start;
            double increment = (stop - start) / (dirs.Length + 1);

            const string extPep = BiblioSpecLiteBuilder.EXT_PEP_XML_ONE_DOT;
            const string extIdp = BiblioSpecLiteBuilder.EXT_IDP_XML;
            bool hasIdp = fileNames.Contains(f => PathEx.HasExtension(f, extIdp));

            foreach (string fileName in fileNames)
            {
                if (IsValid(fileName))
                {
                    // If the directory has any .idpXML files, then do not add the
                    // supporting .pepXML files.
                    if (!hasIdp || !PathEx.HasExtension(fileName, extPep))
                        inputFiles.Add(fileName);
                }
                if (broker.IsCanceled)
                    return;
            }

            startSub += increment;
            broker.ProgressValue = (int) startSub;

            foreach (string dirSub in dirs)
            {
                Find(dirSub, inputFiles, message, broker, startSub, startSub + increment);
                if (broker.IsCanceled)
                    return;
                startSub += increment;
                broker.ProgressValue = (int)startSub;
            }
        }

        /// <summary>
        /// The score types BlibBuild finds in each file, or null when canceled or none were found. Runs BlibBuild, so not for
        /// the UI thread.
        /// </summary>
        public static Dictionary<string, ScoreTypesResult> GetScoreTypes(ICollection<string> files, CancellationToken cancellationToken)
        {
            var blibBuild = new BlibBuild(null, files.ToArray());
            IProgressStatus status = new ProgressStatus();
            // A cancelable progress monitor lets teardown kill the BlibBuild subprocess (ProcessRunner honors
            // IsCanceled), so its stdin temp file is cleaned up (BlibBuild.GetScoreTypes deletes it in a finally).
            var results = blibBuild.GetScoreTypes(new SilentProgressMonitor(cancellationToken), ref status, out _);
            if (results == null)
                return null;   // canceled, or BlibBuild produced no score types

            // Match input/output files
            var filesByLength = files.OrderByDescending(s => s.Length).ToArray();
            var resultsTmp = new Dictionary<string, ScoreTypesResult>();
            foreach (var pair in results)
                resultsTmp[filesByLength.First(f => f.EndsWith(pair.Key))] = pair.Value;
            results = resultsTmp;

            return results;
        }

        public enum ScoreThresholdCheck { ok, only_perfect_scores, all_identifications, unusually_permissive }

        /// <summary>What to warn of about a threshold the user can set for a score type.</summary>
        public static ScoreThresholdCheck CheckScoreThreshold(ScoreType scoreType, double threshold)
        {
            if (!scoreType.CanSet)
                return ScoreThresholdCheck.ok;
            var probCorrect = scoreType.ProbabilityType == ScoreType.EnumProbabilityType.probability_correct;
            var probIncorrect = scoreType.ProbabilityType == ScoreType.EnumProbabilityType.probability_incorrect;
            var thresholdIsMin = threshold.Equals(scoreType.ValidRange.Min);
            var thresholdIsMax = threshold.Equals(scoreType.ValidRange.Max);
            if ((probCorrect && thresholdIsMax) || (probIncorrect && thresholdIsMin))
                return ScoreThresholdCheck.only_perfect_scores;
            if ((probCorrect && thresholdIsMin) || (probIncorrect && thresholdIsMax))
                return ScoreThresholdCheck.all_identifications;
            if (threshold < scoreType.SuggestedRange.Min || threshold > scoreType.SuggestedRange.Max)
                return ScoreThresholdCheck.unusually_permissive;
            return ScoreThresholdCheck.ok;
        }

        /// <summary>The peptides of a document, as modified and with each isotope label, which a library may be filtered for.</summary>
        public static List<Target> GetTargetPeptides(SrmDocument document)
        {
            var targets = new List<Target>();
            foreach (var nodePep in document.Peptides)
            {
                // Add light modified sequences
                targets.Add(nodePep.ModifiedTarget);
                // Add heavy modified sequences
                foreach (var nodeGroup in nodePep.TransitionGroups)
                {
                    if (nodeGroup.TransitionGroup.LabelType.IsLight)
                        continue;
                    targets.Add(document.Settings.GetModifiedSequence(nodePep.Peptide.Target,
                        nodeGroup.TransitionGroup.LabelType,
                        nodePep.ExplicitMods,
                        SequenceModFormatType.lib_precision));
                }
            }
            return targets;
        }
    }
}
