/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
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
using System.Globalization;
using System.IO;
using pwiz.Osprey.IO;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Rescoring;

namespace pwiz.Quasar
{
    /// <summary>
    /// Command-line entry point for Quasar: Stages 1 to 4 of the spec, from a raw file or mzML
    /// to a pseudo-spectrum mzML.
    /// </summary>
    public static class Program
    {
        // Exit codes, as Skyline's and Osprey's command lines define them.
        internal const int EXIT_CODE_SUCCESS = 0;
        internal const int EXIT_CODE_FAILURE_TO_START = 1;
        internal const int EXIT_CODE_RAN_WITH_ERRORS = 2;

        internal const string ARG_HELP = @"--help";
        internal const string ARG_HELP_SHORT = @"-h";
        internal const string ARG_VERSION = @"--version";
        internal const string ARG_INPUT = @"--input";
        internal const string ARG_INPUT_SHORT = @"-i";
        internal const string ARG_OUTPUT = @"--output";
        internal const string ARG_OUTPUT_SHORT = @"-o";
        internal const string ARG_WINDOWS = @"--windows";
        internal const string ARG_THREADS = @"--threads";
        internal const string ARG_SAVE_TRACES = @"--save-traces";
        internal const string ARG_TRACES_ONLY = @"--traces-only";
        internal const string ARG_FEATURES = @"--features";
        internal const string ARG_OSPREY_BLIB = @"--osprey-blib";
        internal const string ARG_RESOLUTION = @"--resolution";
        internal const string ARG_MZ_TOLERANCE = @"--mz-tolerance";
        internal const string ARG_HARDKLOR_CORRELATION = @"--hardklor-correlation";
        internal const string ARG_REFIT_TEMPLATES = @"--refit-templates";
        internal const string ARG_TEMPLATE_GROUPS = @"--template-groups";
        internal const string ARG_TEMPLATE_GROUP_QUANTILE = @"--template-group-quantile";
        internal const string ARG_TEMPLATE_GROUP_CAP = @"--template-group-cap";
        internal const string ARG_TEMPLATE_GROUP_LINKAGE = @"--template-group-linkage";
        internal const string ARG_POST_GROUPS = @"--post-groups";
        internal const string ARG_POST_GROUP_FORM = @"--post-group-form";
        internal const string ARG_POST_GROUP_WIDTH = @"--post-group-width";
        internal const string ARG_POST_GROUP_QUANTILE = @"--post-group-quantile";
        internal const string ARG_PRECURSOR_COPIES = @"--precursor-copies";
        internal const string ARG_RESCORE = @"--rescore";
        internal const string ARG_RESCORE_FASTA = @"--rescore-fasta";
        internal const string ARG_RESCORE_MODEL = @"--rescore-model";
        internal const string ARG_RESCORE_OSPREY = @"--rescore-osprey";
        internal const string ARG_RESCORE_CACHE = @"--rescore-cache";
        internal const string ARG_RESCORE_CACHE_SEED = @"--rescore-cache-seed";
        internal const string ARG_RESCORE_CALIBRATION = @"--rescore-calibration";
        internal const string ARG_RESCORE_TOP_K = @"--rescore-top-k";
        internal const string ARG_SEARCH = @"--search";
        internal const string ARG_RESCORE_MAX_HITS = @"--rescore-max-hits";
        internal const string ARG_RESCORE_FILTER_Q = @"--rescore-filter-q";
        internal const string ARG_RESCORE_SPECIFICITY_SPLIT = @"--rescore-specificity-split";
        internal const string ARG_RESCORE_PEAK_WIDTH = @"--rescore-peak-width";
        internal const string ARG_RESCORE_PERSISTENT_PEAKS = @"--rescore-persistent-peaks";
        internal const string ARG_RESCORE_DUMP_PRELIMINARY = @"--rescore-dump-preliminary";
        internal const string ARG_RESCORE_PEAKS = @"--rescore-peaks";
        internal const string ARG_RESCORE_PAIRS_OUT = @"--rescore-pairs-out";
        internal const string ARG_RESCORE_LIBRARY_FROM = @"--rescore-library-from";
        internal const string PEAKS_OSPREY = @"osprey";
        internal const string PEAKS_RUN = @"run";
        internal const string SEARCH_RAW = @"raw";
        internal const string SEARCH_CLUSTER = @"cluster";
        internal const string VALUE_ON = @"on";
        internal const string VALUE_OFF = @"off";
        internal const string FEATURES_ALL = @"all";
        internal const string FEATURES_UNASSIGNED = @"unassigned";

        /// <summary>The output extension when no output is named.</summary>
        internal const string EXT_OUTPUT = @".quasar.mzML";

        /// <summary>
        /// The arguments followed by a value; <see cref="ARG_TRACES_ONLY"/>, <see cref="ARG_REFIT_TEMPLATES"/> and
        /// <see cref="ARG_TEMPLATE_GROUPS"/> are the switches without one. The three template-group settings each
        /// also turn on <see cref="ARG_TEMPLATE_GROUPS"/>. The post-group form and width turn on the apex rule when
        /// <see cref="ARG_POST_GROUPS"/> is off; the quantile chooses the co-elution rule unless
        /// <see cref="ARG_POST_GROUPS"/> names apex.
        /// </summary>
        internal static readonly string[] VALUE_ARGUMENTS =
        {
            ARG_INPUT, ARG_INPUT_SHORT, ARG_OUTPUT, ARG_OUTPUT_SHORT, ARG_WINDOWS, ARG_THREADS, ARG_SAVE_TRACES,
            ARG_FEATURES, ARG_OSPREY_BLIB, ARG_RESOLUTION, ARG_MZ_TOLERANCE, ARG_HARDKLOR_CORRELATION,
            ARG_TEMPLATE_GROUP_QUANTILE, ARG_TEMPLATE_GROUP_CAP, ARG_TEMPLATE_GROUP_LINKAGE, ARG_POST_GROUPS,
            ARG_POST_GROUP_FORM, ARG_POST_GROUP_WIDTH, ARG_POST_GROUP_QUANTILE, ARG_PRECURSOR_COPIES, ARG_RESCORE,
            ARG_RESCORE_FASTA, ARG_RESCORE_MODEL, ARG_RESCORE_OSPREY, ARG_RESCORE_CACHE, ARG_RESCORE_CACHE_SEED,
            ARG_RESCORE_CALIBRATION, ARG_RESCORE_TOP_K, ARG_SEARCH, ARG_RESCORE_MAX_HITS, ARG_RESCORE_FILTER_Q,
            ARG_RESCORE_PEAK_WIDTH, ARG_RESCORE_PERSISTENT_PEAKS, ARG_RESCORE_DUMP_PRELIMINARY,
            ARG_RESCORE_PEAKS, ARG_RESCORE_PAIRS_OUT, ARG_RESCORE_LIBRARY_FROM, ARG_RESCORE_SPECIFICITY_SPLIT
        };

        public static int Main(string[] args)
        {
            return Run(args, Console.Out, Console.Error);
        }

        /// <summary>Runs the command line with its output sent to the given writers.</summary>
        internal static int Run(string[] args, TextWriter output, TextWriter error)
        {
            if (args.Length == 0 || args[0] == ARG_HELP || args[0] == ARG_HELP_SHORT)
            {
                output.WriteLine(QuasarResources.Program_Usage);
                return EXIT_CODE_SUCCESS;
            }

            if (args[0] == ARG_VERSION)
            {
                output.WriteLine(QuasarResources.Program_Version__0_, Version);
                return EXIT_CODE_SUCCESS;
            }

            var settings = ParseSettings(args, error);
            if (settings == null)
                return EXIT_CODE_FAILURE_TO_START;
            try
            {
                new QuasarPipeline(settings, error).Run();
                return EXIT_CODE_SUCCESS;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is NotSupportedException ||
                                       ex is UnauthorizedAccessException)
            {
                error.WriteLine(QuasarResources.Program_Error__0_, ex.Message);
                return EXIT_CODE_RAN_WITH_ERRORS;
            }
        }

        /// <summary>
        /// The pipeline settings <paramref name="args"/> give, with the output beside the input when
        /// none is named; null when an argument is unknown, lacks its value or has a value it cannot
        /// take, or a required one is missing, each reported on <paramref name="error"/>.
        /// </summary>
        internal static PipelineSettings ParseSettings(string[] args, TextWriter error)
        {
            var settings = new PipelineSettings { CommandLine = string.Join(@" ", args) };
            string features = null;
            string ospreyBlib = null;
            bool postGroupRuleGiven = false;
            var rescore = new RescoreSettings();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == ARG_TRACES_ONLY)
                {
                    settings.TracesOnly = true;
                    continue;
                }

                if (arg == ARG_REFIT_TEMPLATES)
                {
                    settings.RefitTemplates = true;
                    continue;
                }

                if (arg == ARG_TEMPLATE_GROUPS)
                {
                    settings.TemplateGroups = true;
                    continue;
                }

                if (Array.IndexOf(VALUE_ARGUMENTS, arg) < 0)
                {
                    error.WriteLine(QuasarResources.Program_Unknown_argument__0_, arg);
                    return null;
                }

                if (i + 1 == args.Length)
                {
                    error.WriteLine(QuasarResources.Program_Missing_the_value_of__0_, arg);
                    return null;
                }

                string value = args[++i];
                bool valid = true;
                switch (arg)
                {
                    case ARG_INPUT:
                    case ARG_INPUT_SHORT:
                        settings.InputPaths.Add(value);
                        break;
                    case ARG_OUTPUT:
                    case ARG_OUTPUT_SHORT:
                        settings.OutputPath = value;
                        break;
                    case ARG_WINDOWS:
                        valid = TryParseRange(value, out int first, out int last);
                        settings.FirstWindow = first;
                        settings.LastWindow = last;
                        break;
                    case ARG_THREADS:
                        valid = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int threads) &&
                                threads > 0;
                        settings.Threads = threads;
                        break;
                    case ARG_SAVE_TRACES:
                        settings.SaveTracesDirectory = value;
                        break;
                    case ARG_FEATURES:
                        valid = value == FEATURES_ALL || value == FEATURES_UNASSIGNED;
                        features = value;
                        break;
                    case ARG_OSPREY_BLIB:
                        ospreyBlib = value;
                        break;
                    case ARG_RESOLUTION:
                        // Only the names: Enum.TryParse also takes numbers, and "1" is not a resolution.
                        valid = Enum.TryParse(value, false, out InstrumentResolution resolution) &&
                                Enum.GetName(resolution) == value;
                        settings.Resolution = resolution;
                        break;
                    case ARG_MZ_TOLERANCE:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double mzTolerance) &&
                                mzTolerance > 0.0 && double.IsFinite(mzTolerance);
                        settings.UnitMzTolerance = mzTolerance;
                        break;
                    case ARG_HARDKLOR_CORRELATION:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double correlation) &&
                                correlation > 0.0 && correlation <= 1.0;
                        settings.HardklorCorrelation = correlation;
                        break;
                    // Each grouping setting turns grouping on, which would otherwise ignore it.
                    case ARG_TEMPLATE_GROUP_QUANTILE:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double quantile) &&
                                quantile > 0.0 && quantile <= 1.0;
                        settings.TemplateGroupQuantile = quantile;
                        settings.TemplateGroups = true;
                        break;
                    case ARG_TEMPLATE_GROUP_CAP:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double cap) &&
                                cap > 0.0 && double.IsFinite(cap);
                        settings.TemplateGroupCap = cap;
                        settings.TemplateGroups = true;
                        break;
                    case ARG_TEMPLATE_GROUP_LINKAGE:
                        valid = Enum.TryParse(value, false, out TemplateLinkage linkage) && Enum.GetName(linkage) == value;
                        settings.TemplateGroupLinkage = linkage;
                        settings.TemplateGroups = true;
                        break;
                    case ARG_POST_GROUPS:
                        valid = Enum.TryParse(value, false, out PostGroupRule rule) && Enum.GetName(rule) == value;
                        settings.PostGroups.Rule = rule;
                        postGroupRuleGiven = true;
                        break;
                    // The form and width need a rule (apex unless one is on), the quantile the co-elution rule: it
                    // replaces the default apex rule, but not one --post-groups gives.
                    case ARG_POST_GROUP_FORM:
                        valid = Enum.TryParse(value, false, out PostGroupForm form) && Enum.GetName(form) == value;
                        settings.PostGroups.Form = form;
                        TurnOnPostGroups(settings, PostGroupRule.apex, false);
                        break;
                    case ARG_POST_GROUP_WIDTH:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double width) &&
                                width > 0.0 && double.IsFinite(width);
                        settings.PostGroups.Width = width;
                        TurnOnPostGroups(settings, PostGroupRule.apex, false);
                        break;
                    case ARG_POST_GROUP_QUANTILE:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double groupQuantile) &&
                                groupQuantile > 0.0 && groupQuantile <= 1.0;
                        settings.PostGroups.NullQuantile = groupQuantile;
                        TurnOnPostGroups(settings, PostGroupRule.coelution, !postGroupRuleGiven);
                        break;
                    case ARG_PRECURSOR_COPIES:
                        valid = value == VALUE_ON || value == VALUE_OFF;
                        settings.PrecursorCopies = value == VALUE_ON;
                        break;
                    case ARG_RESCORE:
                        rescore.SearchConfigPath = value;
                        break;
                    case ARG_RESCORE_FASTA:
                        rescore.FastaPath = value;
                        break;
                    case ARG_RESCORE_MODEL:
                        rescore.ModelPath = value;
                        break;
                    case ARG_RESCORE_OSPREY:
                        rescore.OspreyExe = value;
                        break;
                    case ARG_RESCORE_CACHE:
                        rescore.CacheDirectory = value;
                        break;
                    case ARG_RESCORE_CACHE_SEED:
                        rescore.CacheSeedPath = value;
                        break;
                    case ARG_RESCORE_CALIBRATION:
                        rescore.CalibrationPath = value;
                        break;
                    case ARG_RESCORE_TOP_K:
                        // 0 takes every candidate; several caps, comma-separated, are rescored in turn.
                        valid = TryParseCaps(value, out int[] caps);
                        rescore.TopKVariants = caps;
                        break;
                    case ARG_SEARCH:
                        valid = value == SEARCH_RAW || value == SEARCH_CLUSTER;
                        rescore.RawScans = value == SEARCH_RAW;
                        break;
                    case ARG_RESCORE_MAX_HITS:
                        valid = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int maxHits) && maxHits > 0;
                        rescore.MaxPreliminaryHits = maxHits;
                        break;
                    case ARG_RESCORE_FILTER_Q:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double filterQ) &&
                                filterQ > 0.0 && filterQ <= 1.0;
                        rescore.FilterQ = filterQ;
                        break;
                    case ARG_RESCORE_PEAK_WIDTH:
                        valid = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double peakWidth) &&
                                peakWidth >= 0.0 && double.IsFinite(peakWidth);
                        rescore.PeakWidth = peakWidth;
                        break;
                    case ARG_RESCORE_SPECIFICITY_SPLIT:
                        valid = value == VALUE_ON || value == VALUE_OFF;
                        rescore.SplitBySpecificity = value == VALUE_ON;
                        break;
                    case ARG_RESCORE_PERSISTENT_PEAKS:
                        // k/n: a peak is kept when k of some n consecutive scans of its window have it.
                        int required = 0, span = 0;
                        valid = value == VALUE_OFF || TryParsePersistence(value, out required, out span);
                        rescore.PersistRequired = required;
                        rescore.PersistSpan = span;
                        break;
                    case ARG_RESCORE_PAIRS_OUT:
                        valid = value.Length > 0;
                        rescore.PairsOutPath = value;
                        break;
                    case ARG_RESCORE_LIBRARY_FROM:
                        // Comma-separated pair TSVs; with -o the library to write, and no -i.
                        rescore.LibraryFromPairs = Array.FindAll(value.Split(','), p => p.Length > 0);
                        valid = rescore.LibraryFromPairs.Count > 0;
                        break;
                    case ARG_RESCORE_PEAKS:
                        valid = value == PEAKS_OSPREY || value == PEAKS_RUN;
                        rescore.OspreyPeaks = value == PEAKS_OSPREY;
                        break;
                    case ARG_RESCORE_DUMP_PRELIMINARY:
                        valid = value.Length > 0;
                        rescore.DumpPrefix = value;
                        break;
                }

                if (!valid)
                {
                    error.WriteLine(QuasarResources.Program_Invalid_value_for__0____1_, arg, value);
                    return null;
                }
            }

            // Building a library from pair files reads no run: it needs only -o and the predictor.
            if (rescore.LibraryFromPairs != null)
            {
                if (string.IsNullOrEmpty(settings.OutputPath))
                {
                    error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_OUTPUT);
                    return null;
                }
                // A candidate file is written unpredicted.
                if (!QuasarCandidates.IsCandidateFile(settings.OutputPath) && (rescore.ModelPath == null || rescore.OspreyExe == null))
                {
                    error.WriteLine(QuasarResources.Program_Missing_argument__0_, rescore.ModelPath == null ? ARG_RESCORE_MODEL : ARG_RESCORE_OSPREY);
                    return null;
                }
                settings.Rescore = rescore;
                return settings;
            }

            if (string.IsNullOrEmpty(settings.InputPath))
            {
                error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_INPUT);
                return null;
            }
            // Several runs make one candidate file; every other output is a run's own.
            if (settings.InputPaths.Count > 1 && !(rescore.RawScans && QuasarCandidates.IsCandidateFile(rescore.PairsOutPath)))
            {
                error.WriteLine(QuasarResources.Program_Several_inputs_need__0__raw_and__1__with_a__2__file_,
                    ARG_SEARCH, ARG_RESCORE_PAIRS_OUT, QuasarCandidates.EXT);
                return null;
            }

            // Osprey's blib means --features unassigned unless --features all says otherwise.
            bool unassigned = features == FEATURES_UNASSIGNED || (features == null && ospreyBlib != null);
            if (unassigned && ospreyBlib == null)
            {
                error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_OSPREY_BLIB);
                return null;
            }
            settings.OspreyBlibPath = unassigned ? ospreyBlib : null;

            // Rescoring needs its search configuration, and the model and Osprey to predict with; the
            // raw-scan search is a rescoring.
            if (rescore.RawScans && rescore.SearchConfigPath == null)
            {
                error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_RESCORE);
                return null;
            }
            if (rescore.SearchConfigPath != null)
            {
                // Writing the candidates (--rescore-pairs-out) stops before any prediction.
                if (rescore.PairsOutPath == null && rescore.ModelPath == null)
                {
                    error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_RESCORE_MODEL);
                    return null;
                }
                if (rescore.PairsOutPath == null && rescore.OspreyExe == null)
                {
                    error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_RESCORE_OSPREY);
                    return null;
                }
                settings.Rescore = rescore;
            }

            settings.OutputPath ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings.InputPath)) ?? string.Empty,
                Path.GetFileNameWithoutExtension(settings.InputPath) + EXT_OUTPUT);
            return settings;
        }

        /// <summary>The build version, YEAR.ORDINAL.BRANCH.DOY.</summary>
        internal static string Version
        {
            get
            {
                var version = typeof(Program).Assembly.GetName().Version;
                return version == null ? string.Empty : version.ToString(4);
            }
        }

        /// <summary>
        /// Sets the post-group rule to <paramref name="rule"/> when it is off, or whatever it is when
        /// <paramref name="replace"/> is true.
        /// </summary>
        private static void TurnOnPostGroups(PipelineSettings settings, PostGroupRule rule, bool replace)
        {
            if (replace || !settings.PostGroups.IsOn)
                settings.PostGroups.Rule = rule;
        }

        /// <summary>Parses "12" or "12-20" as an inclusive window index range; the last may not precede the first.</summary>
        /// <summary>Parses k/n (k of n consecutive scans), 1 &lt;= k &lt;= n.</summary>
        private static bool TryParsePersistence(string text, out int required, out int span)
        {
            required = span = 0;
            var parts = text.Split('/');
            return parts.Length == 2 &&
                   int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out required) &&
                   int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out span) &&
                   required >= 1 && required <= span;
        }

        private static bool TryParseCaps(string text, out int[] caps)
        {
            caps = null;
            var parts = text.Split(',');
            var values = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                    return false;
            }
            caps = values;
            return true;
        }

        private static bool TryParseRange(string text, out int first, out int last)
        {
            first = last = 0;
            if (string.IsNullOrEmpty(text))
                return false;
            var parts = text.Split('-');
            if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out first))
                return false;
            last = first;
            return parts.Length == 1 ||
                   (int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out last) && last >= first);
        }
    }
}
