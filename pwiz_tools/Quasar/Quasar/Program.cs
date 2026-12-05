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
using pwiz.Quasar.Candidates;

namespace pwiz.Quasar
{
    /// <summary>
    /// Command-line entry point for Quasar: searches one or more DIA runs against a FASTA with its
    /// enzyme and variable modifications, and writes the peptides with any chance of detection, with
    /// their decoys, as a candidate file (<c>.qsr</c>) for Osprey.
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
        internal const string ARG_CONFIG = @"--config";
        internal const string ARG_CONFIG_SHORT = @"-c";
        internal const string ARG_FASTA = @"--fasta";
        internal const string ARG_THREADS = @"--threads";
        internal const string ARG_MAX_HITS = @"--max-hits";
        internal const string ARG_FILTER_Q = @"--filter-q";
        internal const string ARG_SPECIFICITY_SPLIT = @"--specificity-split";
        internal const string ARG_PERSISTENT_PEAKS = @"--persistent-peaks";
        internal const string VALUE_ON = @"on";
        internal const string VALUE_OFF = @"off";

        /// <summary>The arguments followed by a value; <see cref="ARG_INPUT"/> may be followed by several.</summary>
        internal static readonly string[] VALUE_ARGUMENTS =
        {
            ARG_INPUT, ARG_INPUT_SHORT, ARG_OUTPUT, ARG_OUTPUT_SHORT, ARG_CONFIG, ARG_CONFIG_SHORT, ARG_FASTA, ARG_THREADS,
            ARG_MAX_HITS, ARG_FILTER_Q, ARG_SPECIFICITY_SPLIT, ARG_PERSISTENT_PEAKS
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
                error.WriteLine(QuasarResources.Program_Version__0_, Version);
                new CandidateFinder(settings.Candidates, settings.Threads, error.WriteLine).Run(settings.InputPaths, settings.OutputPath);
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
        /// The settings <paramref name="args"/> give, with the candidate file beside the first
        /// input when none is named; null when an argument is unknown, lacks its value or has a
        /// value it cannot take, or a required one is missing, each reported on <paramref name="error"/>.
        /// </summary>
        internal static QuasarSettings ParseSettings(string[] args, TextWriter error)
        {
            var settings = new QuasarSettings();
            var candidates = settings.Candidates;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (Array.IndexOf(VALUE_ARGUMENTS, arg) < 0)
                {
                    error.WriteLine(QuasarResources.Program_Unknown_argument__0_, arg);
                    return null;
                }
                if (i + 1 >= args.Length || IsArgument(args[i + 1]))
                {
                    error.WriteLine(QuasarResources.Program_Missing_the_value_of__0_, arg);
                    return null;
                }
                string value = args[++i];
                switch (arg)
                {
                    case ARG_INPUT:
                    case ARG_INPUT_SHORT:
                        // -i a.raw b.raw c.raw, as Osprey takes its runs, or -i once per run
                        settings.InputPaths.Add(value);
                        while (i + 1 < args.Length && !IsArgument(args[i + 1]))
                            settings.InputPaths.Add(args[++i]);
                        break;
                    case ARG_OUTPUT:
                    case ARG_OUTPUT_SHORT:
                        if (!QuasarCandidates.IsCandidateFile(value))
                            return Invalid(error, arg, value);
                        settings.OutputPath = value;
                        break;
                    case ARG_CONFIG:
                    case ARG_CONFIG_SHORT:
                        candidates.SearchConfigPath = value;
                        break;
                    case ARG_FASTA:
                        candidates.FastaPath = value;
                        break;
                    case ARG_THREADS:
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int threads) || threads < 1)
                            return Invalid(error, arg, value);
                        settings.Threads = threads;
                        break;
                    case ARG_MAX_HITS:
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int hits) || hits < 1)
                            return Invalid(error, arg, value);
                        candidates.MaxPreliminaryHits = hits;
                        break;
                    case ARG_FILTER_Q:
                        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double q) || q <= 0 || q > 1)
                            return Invalid(error, arg, value);
                        candidates.FilterQ = q;
                        break;
                    case ARG_SPECIFICITY_SPLIT:
                        if (value != VALUE_ON && value != VALUE_OFF)
                            return Invalid(error, arg, value);
                        candidates.SplitBySpecificity = value == VALUE_ON;
                        break;
                    case ARG_PERSISTENT_PEAKS:
                        if (value == VALUE_OFF)
                        {
                            candidates.PersistRequired = 0;
                            break;
                        }
                        if (!TryParsePersistence(value, out int required, out int span))
                            return Invalid(error, arg, value);
                        candidates.PersistRequired = required;
                        candidates.PersistSpan = span;
                        break;
                }
            }

            if (settings.InputPaths.Count == 0)
            {
                error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_INPUT);
                return null;
            }
            if (candidates.SearchConfigPath == null)
            {
                error.WriteLine(QuasarResources.Program_Missing_argument__0_, ARG_CONFIG);
                return null;
            }
            string first = settings.InputPaths[0];
            settings.OutputPath ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(first)) ?? string.Empty,
                Path.GetFileNameWithoutExtension(first) + QuasarCandidates.EXT);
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

        private static bool IsArgument(string text)
        {
            return text.Length > 1 && text[0] == '-';
        }

        private static QuasarSettings Invalid(TextWriter error, string arg, string value)
        {
            error.WriteLine(QuasarResources.Program_Invalid_value_for__0____1_, arg, value);
            return null;
        }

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
    }
}
