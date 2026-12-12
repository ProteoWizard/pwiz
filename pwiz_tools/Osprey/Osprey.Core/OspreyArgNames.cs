/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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

namespace pwiz.Osprey.Core
{
    /// <summary>
    /// Names of the command-line arguments that code below the Osprey executable names in its
    /// messages. The argument declarations live in the executable's OspreyCommandArgs, which
    /// Osprey.Tasks and Osprey.IO cannot reference, so those declarations take their names
    /// from these constants and a message built with <see cref="Text(string)"/> cannot drift
    /// from what the parser accepts.
    /// </summary>
    public static class OspreyArgNames
    {
        /// <summary>The long-form prefix, the same as the shared framework's ArgumentBase.ARG_PREFIX.</summary>
        public const string PREFIX = @"--";

        public const string INPUT = @"input";
        public const string LIBRARY = @"library";
        public const string OUTPUT = @"output";
        public const string OUTPUT_DIR = @"output-dir";
        public const string CACHE_DIR = @"cache-dir";
        public const string SPECTRA_CACHE = @"spectra-cache";
        public const string DECOYS_IN_LIBRARY = @"decoys-in-library";
        public const string RESOLUTION = @"resolution";
        public const string FRAGMENT_TOLERANCE = @"fragment-tolerance";
        public const string EXPERIMENT_FDR = @"experiment-fdr";
        public const string RECONCILIATION_COMPACTION_FDR = @"reconciliation-compaction-fdr";
        public const string PROTEIN_FDR = @"protein-fdr";
        public const string PROTEIN_BOOST = @"protein-boost";
        public const string PROTEIN_BONUS = @"protein-bonus";
        public const string VALUE_ON = @"on";
        public const string VALUE_OFF = @"off";
        public const string FEATURE_SET = @"feature-set";
        public const string DECOY_PAIRING_MANIFEST = @"decoy-pairing-manifest";
        public const string TASK = @"task";
        public const string MODEL_DIAGNOSTICS = @"model-diagnostics";
        public const string KEEP_SCORES_PARQUET = @"keep-scores-parquet";
        public const string PARALLEL_FILES = @"parallel-files";
        public const string PARALLEL_FILES_CACHING = @"parallel-files-caching";
        public const string PARALLEL_FILES_SCORING = @"parallel-files-scoring";
        public const string PARALLEL_FILES_RESCORING = @"parallel-files-rescoring";
        public const string VERBOSE = @"verbose";
        public const string TRAINING_EXPORT = @"training-export";
        public const string DEMUX = @"demux";
        public const string CENTROID = @"centroid";
        public const string CENTRIX_SIGMA_MS1 = @"centrix-sigma-ms1";
        public const string CENTRIX_SIGMA_MS2 = @"centrix-sigma-ms2";
        public const string CENTRIX_SOLVER = @"centrix-solver";
        public const string FASTA = @"fasta";
        public const string PRECURSORS = @"precursors";
        public const string TRAINING_INPUT = @"training-input";
        public const string TRAINING_INPUT_LIST = @"training-input-list";
        public const string TRAINING_SEARCH = @"training-search";
        public const string TASK_FILES = @"task-files";
        public const string MODEL = @"model";
        public const string DEVICE = @"device";
        public const string TORCH_RUNTIMES = @"torch-runtimes";
        public const string INSTALL_CUDA_RUNTIME = @"install-cuda-runtime";
        public const string ENTRAPMENT = @"entrapment";
        public const string ENTRAPMENT_FASTA = @"entrapment-fasta";
        public const string ENTRAPMENT_IN_TARGETS = @"entrapment-in-targets";
        public const string STRIP_ENTRAPMENT = @"strip-entrapment";

        /// <summary>The argument as it is typed: <c>--name</c>.</summary>
        public static string Text(string name)
        {
            return PREFIX + name;
        }

        /// <summary>
        /// The argument with a value, as it is typed and as the generated help shows it:
        /// <c>--name value</c>.
        /// </summary>
        public static string Text(string name, string value)
        {
            return Text(name) + @" " + value;
        }

        /// <summary>The command-line text that selects a task: <c>--task Name</c>.</summary>
        public static string TaskText(string taskName)
        {
            return Text(TASK, taskName);
        }
    }
}
