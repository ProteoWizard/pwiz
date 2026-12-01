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
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.IO;
using pwiz.Quasar.Candidates;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The command line: help, version and the usage listing every argument; each argument's
    /// effect on the <see cref="QuasarSettings"/>; and the errors, with their exit codes, for an
    /// unknown argument, a missing or invalid value, a missing required argument and a run that
    /// fails.
    /// </summary>
    [TestClass]
    public class ProgramTest
    {
        private const string INPUT = @"run.raw";
        private const string CONFIG = @"search.json";

        [TestMethod]
        public void TestCommandLine()
        {
            HelpAndVersion();
            UsageListsEveryArgument();
            InputsAndOutput();
            SearchSettings();
            UnknownAndMissingArguments();
            ARunThatFailsRanWithErrors();
        }

        private static void HelpAndVersion()
        {
            // No arguments and --help both print the usage and succeed.
            foreach (var args in new[] { Array.Empty<string>(), new[] { Program.ARG_HELP }, new[] { Program.ARG_HELP_SHORT } })
            {
                var (exitCode, output, error) = Run(args);
                Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exitCode);
                Assert.AreEqual(QuasarResources.Program_Usage + Environment.NewLine, output);
                Assert.AreEqual(string.Empty, error);
            }

            // --version prints the four-part build version.
            var version = Run(new[] { Program.ARG_VERSION });
            Assert.AreEqual(Program.EXIT_CODE_SUCCESS, version.ExitCode);
            Assert.AreEqual(4, Program.Version.Split('.').Length);
            string versionLine = string.Format(QuasarResources.Program_Version__0_, Program.Version) + Environment.NewLine;
            Assert.AreEqual(versionLine, version.Output);

            // Main writes to the console.
            var console = Console.Out;
            var captured = new StringWriter();
            Console.SetOut(captured);
            try
            {
                Assert.AreEqual(Program.EXIT_CODE_SUCCESS, Program.Main(new[] { Program.ARG_VERSION }));
            }
            finally
            {
                Console.SetOut(console);
            }

            Assert.AreEqual(versionLine, captured.ToString());
        }

        /// <summary>
        /// Every argument the command line defines takes a value or is one of the three that do
        /// not, and is listed in the usage.
        /// </summary>
        private static void UsageListsEveryArgument()
        {
            var arguments = typeof(Program).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
                .Where(f => f.IsLiteral && f.Name.StartsWith(@"ARG_", StringComparison.Ordinal))
                .Select(f => (string)f.GetRawConstantValue())
                .ToList();
            var withoutValue = new[] { Program.ARG_HELP, Program.ARG_HELP_SHORT, Program.ARG_VERSION };
            CollectionAssert.AreEquivalent(arguments, Program.VALUE_ARGUMENTS.Concat(withoutValue).ToList());

            var tokens = QuasarResources.Program_Usage.Split(new[] { ' ', ',', '\r', '\n', '[', ']', '|', '<', '>' },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in arguments.Concat(new[] { Program.VALUE_ON, Program.VALUE_OFF }))
                Assert.IsTrue(tokens.Contains(token), token);
        }

        private static void InputsAndOutput()
        {
            // One input: every other setting at its default, the candidate file beside the input.
            var settings = Parse(Program.ARG_INPUT_SHORT, INPUT, Program.ARG_CONFIG_SHORT, CONFIG);
            CollectionAssert.AreEqual(new[] { INPUT }, settings.InputPaths);
            Assert.AreEqual(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(INPUT)) ?? string.Empty, @"run" + QuasarCandidates.EXT),
                settings.OutputPath);
            Assert.AreEqual(Environment.ProcessorCount, settings.Threads);
            Assert.AreEqual(CONFIG, settings.Candidates.SearchConfigPath);
            Assert.IsNull(settings.Candidates.FastaPath);

            // Several inputs, a GPF set: after one -i, or one -i each, in order.
            settings = Parse(Program.ARG_INPUT, @"gpf1.raw", @"gpf2.raw", Program.ARG_CONFIG, CONFIG, Program.ARG_INPUT_SHORT, @"gpf3.raw",
                Program.ARG_OUTPUT_SHORT, @"gpf" + QuasarCandidates.EXT);
            CollectionAssert.AreEqual(new[] { @"gpf1.raw", @"gpf2.raw", @"gpf3.raw" }, settings.InputPaths);
            Assert.AreEqual(@"gpf" + QuasarCandidates.EXT, settings.OutputPath);

            // The output is a candidate file.
            AssertInvalidValue(Program.ARG_OUTPUT, @"candidates.blib");
        }

        private static void SearchSettings()
        {
            var defaults = Parse(Program.ARG_INPUT, INPUT, Program.ARG_CONFIG, CONFIG).Candidates;
            Assert.AreEqual(RawScanSearch.DEFAULT_MAX_PRELIMINARY_HITS, defaults.MaxPreliminaryHits);
            Assert.AreEqual(HyperscoreFilter.DEFAULT_Q, defaults.FilterQ);
            Assert.IsNull(defaults.SplitBySpecificity);
            Assert.AreEqual(CandidateSettings.DEFAULT_PERSIST_REQUIRED, defaults.PersistRequired);
            Assert.AreEqual(CandidateSettings.DEFAULT_PERSIST_SPAN, defaults.PersistSpan);

            var settings = Parse(Program.ARG_INPUT, INPUT, Program.ARG_CONFIG, CONFIG, Program.ARG_FASTA, @"other.fasta",
                Program.ARG_THREADS, @"6", Program.ARG_MAX_HITS, @"512", Program.ARG_FILTER_Q, @"0.9",
                Program.ARG_SPECIFICITY_SPLIT, Program.VALUE_OFF, Program.ARG_PERSISTENT_PEAKS, @"3/5");
            Assert.AreEqual(@"other.fasta", settings.Candidates.FastaPath);
            Assert.AreEqual(6, settings.Threads);
            Assert.AreEqual(512, settings.Candidates.MaxPreliminaryHits);
            Assert.AreEqual(0.9, settings.Candidates.FilterQ);
            Assert.AreEqual(false, settings.Candidates.SplitBySpecificity);
            Assert.AreEqual(3, settings.Candidates.PersistRequired);
            Assert.AreEqual(5, settings.Candidates.PersistSpan);
            Assert.AreEqual(true, Parse(Program.ARG_INPUT, INPUT, Program.ARG_CONFIG, CONFIG, Program.ARG_SPECIFICITY_SPLIT, Program.VALUE_ON)
                .Candidates.SplitBySpecificity);
            Assert.AreEqual(0, Parse(Program.ARG_INPUT, INPUT, Program.ARG_CONFIG, CONFIG, Program.ARG_PERSISTENT_PEAKS, Program.VALUE_OFF)
                .Candidates.PersistRequired);

            foreach (string value in new[] { @"0", @"many", @"1.5" })
                AssertInvalidValue(Program.ARG_THREADS, value);
            foreach (string value in new[] { @"0", @"lots" })
                AssertInvalidValue(Program.ARG_MAX_HITS, value);
            foreach (string value in new[] { @"0", @"1.5", @"most" })
                AssertInvalidValue(Program.ARG_FILTER_Q, value);
            AssertInvalidValue(Program.ARG_SPECIFICITY_SPLIT, @"yes");
            foreach (string value in new[] { @"3/2", @"0/3", @"2", @"a/b" })
                AssertInvalidValue(Program.ARG_PERSISTENT_PEAKS, value);
        }

        private static void UnknownAndMissingArguments()
        {
            foreach (string unknown in new[] { @"--not-an-argument", @"-I", @"--rescore" })
            {
                AssertRefused(string.Format(QuasarResources.Program_Unknown_argument__0_, unknown),
                    Program.ARG_INPUT, INPUT, Program.ARG_CONFIG, CONFIG, unknown);
            }
            // A value where an argument belongs, after an argument that takes one value.
            AssertRefused(string.Format(QuasarResources.Program_Unknown_argument__0_, @"extra"),
                Program.ARG_CONFIG, CONFIG, @"extra", Program.ARG_INPUT, INPUT);

            // An argument with no value after it.
            foreach (string arg in Program.VALUE_ARGUMENTS)
                AssertRefused(string.Format(QuasarResources.Program_Missing_the_value_of__0_, arg), Program.ARG_CONFIG, CONFIG, arg);

            // No input, no configuration.
            AssertRefused(string.Format(QuasarResources.Program_Missing_argument__0_, Program.ARG_INPUT), Program.ARG_CONFIG, CONFIG);
            AssertRefused(string.Format(QuasarResources.Program_Missing_argument__0_, Program.ARG_CONFIG), Program.ARG_INPUT, INPUT);
        }

        /// <summary>A run that cannot read its configuration ran with errors, reported after the error prefix, and writes nothing.</summary>
        private static void ARunThatFailsRanWithErrors()
        {
            string folder = Path.Combine(Path.GetTempPath(), @"quasar-missing-" + Guid.NewGuid().ToString(@"N"));
            string input = Path.Combine(folder, @"run.mzML");
            var (exitCode, output, error) = Run(new[] { Program.ARG_INPUT, input, Program.ARG_CONFIG, Path.Combine(folder, CONFIG) });
            Assert.AreEqual(Program.EXIT_CODE_RAN_WITH_ERRORS, exitCode, error);
            Assert.AreEqual(string.Empty, output);
            string prefix = QuasarResources.Program_Error__0_.Substring(0, QuasarResources.Program_Error__0_.IndexOf('{'));
            var lines = error.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
            Assert.IsTrue(lines.Last().StartsWith(prefix, StringComparison.Ordinal), error);
            Assert.IsFalse(File.Exists(Path.Combine(folder, @"run" + QuasarCandidates.EXT)));
        }

        /// <summary>The settings <paramref name="args"/> give, with no error.</summary>
        private static QuasarSettings Parse(params string[] args)
        {
            var error = new StringWriter();
            var settings = Program.ParseSettings(args, error);
            Assert.AreEqual(string.Empty, error.ToString());
            Assert.IsNotNull(settings);
            return settings;
        }

        private static void AssertInvalidValue(string arg, string value)
        {
            AssertRefused(string.Format(QuasarResources.Program_Invalid_value_for__0____1_, arg, value),
                Program.ARG_INPUT, INPUT, Program.ARG_CONFIG, CONFIG, arg, value);
        }

        /// <summary>The arguments are refused before anything runs: the given error and exit code 1.</summary>
        private static void AssertRefused(string expectedError, params string[] args)
        {
            var (exitCode, output, error) = Run(args);
            Assert.AreEqual(Program.EXIT_CODE_FAILURE_TO_START, exitCode, error);
            Assert.AreEqual(string.Empty, output);
            Assert.AreEqual(expectedError + Environment.NewLine, error);
        }

        private static (int ExitCode, string Output, string Error) Run(string[] args)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            int exitCode = Program.Run(args, output, error);
            return (exitCode, output.ToString(), error.ToString());
        }
    }
}
