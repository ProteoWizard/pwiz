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
using pwiz.Quasar.Core.Clustering;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The command line: help, version and the usage listing every argument; each argument's
    /// effect on the <see cref="PipelineSettings"/>; and the errors, with their exit codes, for
    /// an unknown argument, a missing or invalid value, a missing required argument and a run
    /// that fails.
    /// </summary>
    [TestClass]
    public class ProgramTest
    {
        private const string INPUT = @"run.mzML";

        [TestMethod]
        public void TestCommandLine()
        {
            HelpAndVersion();
            UsageListsEveryArgument();
            InputAndOutput();
            Windows();
            Threads();
            Traces();
            TemplateGroupSettings();
            PostGroupArguments();
            Features();
            Resolution();
            MzTolerance();
            HardklorCorrelation();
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
        /// Every argument the command line defines is parsed (it takes a value or is one of the
        /// four that do not) and is listed in the usage, as are the values of --features and
        /// --resolution.
        /// </summary>
        private static void UsageListsEveryArgument()
        {
            var arguments = typeof(Program).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
                .Where(f => f.IsLiteral && f.Name.StartsWith(@"ARG_", StringComparison.Ordinal))
                .Select(f => (string)f.GetRawConstantValue())
                .ToList();
            Assert.AreEqual(34, arguments.Count);
            var withoutValue = new[]
            {
                Program.ARG_HELP, Program.ARG_HELP_SHORT, Program.ARG_VERSION, Program.ARG_TRACES_ONLY, Program.ARG_REFIT_TEMPLATES,
                Program.ARG_TEMPLATE_GROUPS
            };
            CollectionAssert.AreEquivalent(arguments, Program.VALUE_ARGUMENTS.Concat(withoutValue).ToList());

            var tokens = QuasarResources.Program_Usage.Split(new[] { ' ', '\r', '\n', '[', ']', '|', '<', '>' },
                StringSplitOptions.RemoveEmptyEntries);
            var expected = arguments.Concat(new[] { Program.FEATURES_ALL, Program.FEATURES_UNASSIGNED })
                .Concat(Enum.GetNames<InstrumentResolution>()).Concat(Enum.GetNames<TemplateLinkage>());
            foreach (string token in expected)
                Assert.IsTrue(tokens.Contains(token), token);
        }

        private static void InputAndOutput()
        {
            // Only an input: every other setting at its default, the output beside the input.
            var settings = Parse(Program.ARG_INPUT_SHORT, INPUT);
            Assert.AreEqual(INPUT, settings.InputPath);
            Assert.AreEqual(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(INPUT)) ?? string.Empty, @"run" + Program.EXT_OUTPUT),
                settings.OutputPath);
            Assert.IsNull(settings.FirstWindow);
            Assert.IsNull(settings.LastWindow);
            Assert.AreEqual(Environment.ProcessorCount, settings.Threads);
            Assert.IsNull(settings.SaveTracesDirectory);
            Assert.IsFalse(settings.TracesOnly);
            Assert.IsFalse(settings.RefitTemplates);
            Assert.IsFalse(settings.TemplateGroups);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_GROUP_NULL_QUANTILE, settings.TemplateGroupQuantile);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_GROUP_THRESHOLD_FACTOR, settings.TemplateGroupCap);
            Assert.AreEqual(TemplateLinkage.complete, settings.TemplateGroupLinkage);
            Assert.IsNull(settings.OspreyBlibPath);
            Assert.AreEqual(InstrumentResolution.auto, settings.Resolution);
            Assert.AreEqual(PipelineSettings.DEFAULT_UNIT_MZ_TOLERANCE, settings.UnitMzTolerance);
            Assert.IsNull(settings.HardklorCorrelation);

            string input = Path.Combine(@"data", @"run.raw");
            Assert.AreEqual(Path.Combine(Path.GetFullPath(@"data"), @"run" + Program.EXT_OUTPUT),
                Parse(Program.ARG_INPUT, input).OutputPath);
            foreach (string outputArg in new[] { Program.ARG_OUTPUT, Program.ARG_OUTPUT_SHORT })
            {
                settings = Parse(Program.ARG_INPUT, input, outputArg, @"out.mzML");
                Assert.AreEqual(input, settings.InputPath);
                Assert.AreEqual(@"out.mzML", settings.OutputPath);
            }
        }

        private static void Windows()
        {
            foreach (var (value, first, last) in new[] { (@"3", 3, 3), (@"2-5", 2, 5), (@"0-0", 0, 0) })
            {
                var settings = Parse(Program.ARG_INPUT, INPUT, Program.ARG_WINDOWS, value);
                Assert.AreEqual(first, settings.FirstWindow);
                Assert.AreEqual(last, settings.LastWindow);
            }

            foreach (string value in new[] { @"a", @"2-", @"-2", @"2-5-7", @"5-2", @"+3", @"1.5", @" 3", string.Empty })
                AssertInvalidValue(Program.ARG_WINDOWS, value);
        }

        private static void Threads()
        {
            Assert.AreEqual(4, Parse(Program.ARG_INPUT, INPUT, Program.ARG_THREADS, @"4").Threads);
            foreach (string value in new[] { @"0", @"-1", @"x", @"2.5" })
                AssertInvalidValue(Program.ARG_THREADS, value);
        }

        private static void Traces()
        {
            var settings = Parse(Program.ARG_TRACES_ONLY, Program.ARG_INPUT, INPUT, Program.ARG_SAVE_TRACES, @"traces");
            Assert.IsTrue(settings.TracesOnly);
            Assert.AreEqual(@"traces", settings.SaveTracesDirectory);
            Assert.IsFalse(Parse(Program.ARG_INPUT, INPUT, Program.ARG_SAVE_TRACES, @"traces").TracesOnly);
            Assert.IsTrue(Parse(Program.ARG_REFIT_TEMPLATES, Program.ARG_INPUT, INPUT).RefitTemplates);
            var grouped = Parse(Program.ARG_INPUT, INPUT, Program.ARG_TEMPLATE_GROUPS);
            Assert.IsTrue(grouped.TemplateGroups);
            Assert.IsFalse(grouped.RefitTemplates);
        }

        /// <summary>
        /// The grouping's strictness: the null quantile in (0, 1], the cap as a positive multiple of the
        /// membership threshold, and the linkage; each turns grouping on.
        /// </summary>
        private static void TemplateGroupSettings()
        {
            var quantile = Parse(Program.ARG_INPUT, INPUT, Program.ARG_TEMPLATE_GROUP_QUANTILE, @"0.25");
            Assert.AreEqual(0.25, quantile.TemplateGroupQuantile);
            Assert.IsTrue(quantile.TemplateGroups);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_GROUP_THRESHOLD_FACTOR, quantile.TemplateGroupCap);
            Assert.AreEqual(1.0, Parse(Program.ARG_INPUT, INPUT, Program.ARG_TEMPLATE_GROUP_QUANTILE, @"1").TemplateGroupQuantile);
            foreach (string value in new[] { @"0", @"1.5", @"-0.1", @"NaN", @"x" })
                AssertInvalidValue(Program.ARG_TEMPLATE_GROUP_QUANTILE, value);

            var cap = Parse(Program.ARG_INPUT, INPUT, Program.ARG_TEMPLATE_GROUP_CAP, @"4", Program.ARG_TEMPLATE_GROUP_QUANTILE, @"1");
            Assert.AreEqual(4.0, cap.TemplateGroupCap);
            Assert.AreEqual(1.0, cap.TemplateGroupQuantile);
            Assert.IsTrue(cap.TemplateGroups);
            Assert.AreEqual(0.5, Parse(Program.ARG_INPUT, INPUT, Program.ARG_TEMPLATE_GROUP_CAP, @"0.5").TemplateGroupCap);
            foreach (string value in new[] { @"0", @"-1", @"Infinity", @"NaN", @"x" })
                AssertInvalidValue(Program.ARG_TEMPLATE_GROUP_CAP, value);

            foreach (var linkage in Enum.GetValues<TemplateLinkage>())
            {
                var settings = Parse(Program.ARG_INPUT, INPUT, Program.ARG_TEMPLATE_GROUP_LINKAGE, linkage.ToString());
                Assert.AreEqual(linkage, settings.TemplateGroupLinkage);
                Assert.IsTrue(settings.TemplateGroups);
            }

            foreach (string value in new[] { @"Single", @"1", @"average" })
                AssertInvalidValue(Program.ARG_TEMPLATE_GROUP_LINKAGE, value);
        }

        /// <summary>
        /// Post-fit groups use the apex rule by default; --post-groups names the rule, the form and width turn on
        /// the apex rule when it is off, and the quantile chooses the co-elution rule unless --post-groups names
        /// apex. The precursor copies are off by default.
        /// </summary>
        private static void PostGroupArguments()
        {
            var defaults = Parse(Program.ARG_INPUT, INPUT).PostGroups;
            Assert.IsTrue(defaults.IsOn);
            Assert.AreEqual(PostGroupRule.apex, defaults.Rule);
            Assert.AreEqual(PostGroupSettings.DEFAULT_RULE, defaults.Rule);
            Assert.AreEqual(PostGroupForm.neighborhood, defaults.Form);
            Assert.AreEqual(PostGroupSettings.DEFAULT_WIDTH, defaults.Width);
            Assert.AreEqual(PostGroupSettings.DEFAULT_NULL_QUANTILE, defaults.NullQuantile);
            foreach (var rule in Enum.GetValues<PostGroupRule>())
                Assert.AreEqual(rule, Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUPS, rule.ToString()).PostGroups.Rule);
            foreach (string value in new[] { @"Apex", @"1", @"on" })
                AssertInvalidValue(Program.ARG_POST_GROUPS, value);

            var seeded = Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUP_FORM, @"seeded").PostGroups;
            Assert.AreEqual(PostGroupForm.seeded, seeded.Form);
            Assert.AreEqual(PostGroupRule.apex, seeded.Rule);
            foreach (string value in new[] { @"Seeded", @"0", @"pairs" })
                AssertInvalidValue(Program.ARG_POST_GROUP_FORM, value);

            var width = Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUPS, @"coelution", Program.ARG_POST_GROUP_WIDTH, @"0.5").PostGroups;
            Assert.AreEqual(0.5, width.Width);
            Assert.AreEqual(PostGroupRule.coelution, width.Rule);
            Assert.AreEqual(PostGroupRule.apex, Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUP_WIDTH, @"2").PostGroups.Rule);
            Assert.AreEqual(PostGroupRule.apex,
                Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUPS, @"off", Program.ARG_POST_GROUP_WIDTH, @"2").PostGroups.Rule);
            foreach (string value in new[] { @"0", @"-1", @"Infinity", @"NaN", @"x" })
                AssertInvalidValue(Program.ARG_POST_GROUP_WIDTH, value);

            var quantile = Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUP_QUANTILE, @"0.1").PostGroups;
            Assert.AreEqual(0.1, quantile.NullQuantile);
            Assert.AreEqual(PostGroupRule.coelution, quantile.Rule);
            // The quantile replaces the default apex rule, wherever the width is given, and turns on a rule given off.
            Assert.AreEqual(PostGroupRule.coelution, Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUP_WIDTH, @"2",
                Program.ARG_POST_GROUP_QUANTILE, @"0.1").PostGroups.Rule);
            Assert.AreEqual(PostGroupRule.coelution, Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUP_QUANTILE, @"0.1",
                Program.ARG_POST_GROUP_WIDTH, @"2").PostGroups.Rule);
            Assert.AreEqual(PostGroupRule.coelution, Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUPS, @"off",
                Program.ARG_POST_GROUP_QUANTILE, @"0.1").PostGroups.Rule);
            // A rule --post-groups names keeps its own, before or after the quantile.
            Assert.AreEqual(PostGroupRule.apex,
                Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUP_QUANTILE, @"1", Program.ARG_POST_GROUPS, @"apex").PostGroups.Rule);
            Assert.AreEqual(PostGroupRule.apex,
                Parse(Program.ARG_INPUT, INPUT, Program.ARG_POST_GROUPS, @"apex", Program.ARG_POST_GROUP_QUANTILE, @"1").PostGroups.Rule);
            foreach (string value in new[] { @"0", @"1.5", @"-0.1", @"NaN", @"x" })
                AssertInvalidValue(Program.ARG_POST_GROUP_QUANTILE, value);

            // The precursor copies: off by default, listing the candidates in the clusters' own spectra; on writes
            // the copies.
            Assert.IsFalse(Parse(Program.ARG_INPUT, INPUT).PrecursorCopies);
            Assert.IsTrue(Parse(Program.ARG_INPUT, INPUT, Program.ARG_PRECURSOR_COPIES, Program.VALUE_ON).PrecursorCopies);
            Assert.IsFalse(Parse(Program.ARG_INPUT, INPUT, Program.ARG_PRECURSOR_COPIES, Program.VALUE_OFF).PrecursorCopies);
            foreach (string value in new[] { @"true", @"OFF", @"" })
                AssertInvalidValue(Program.ARG_PRECURSOR_COPIES, value);
        }

        /// <summary>Osprey's blib means --features unassigned, unless --features all says otherwise; unassigned needs the blib.</summary>
        private static void Features()
        {
            const string blib = @"osprey.blib";
            Assert.AreEqual(blib, Parse(Program.ARG_INPUT, INPUT, Program.ARG_OSPREY_BLIB, blib).OspreyBlibPath);
            Assert.AreEqual(blib, Parse(Program.ARG_INPUT, INPUT, Program.ARG_FEATURES, Program.FEATURES_UNASSIGNED,
                Program.ARG_OSPREY_BLIB, blib).OspreyBlibPath);
            Assert.IsNull(Parse(Program.ARG_INPUT, INPUT, Program.ARG_OSPREY_BLIB, blib, Program.ARG_FEATURES,
                Program.FEATURES_ALL).OspreyBlibPath);
            Assert.IsNull(Parse(Program.ARG_INPUT, INPUT, Program.ARG_FEATURES, Program.FEATURES_ALL).OspreyBlibPath);
            AssertRefused(string.Format(QuasarResources.Program_Missing_argument__0_, Program.ARG_OSPREY_BLIB),
                Program.ARG_INPUT, INPUT, Program.ARG_FEATURES, Program.FEATURES_UNASSIGNED);
            foreach (string value in new[] { @"none", @"All" })
                AssertInvalidValue(Program.ARG_FEATURES, value);
        }

        private static void Resolution()
        {
            foreach (var resolution in Enum.GetValues<InstrumentResolution>())
                Assert.AreEqual(resolution, Parse(Program.ARG_INPUT, INPUT, Program.ARG_RESOLUTION, resolution.ToString()).Resolution);
            foreach (string value in new[] { @"Unit", @"1", @"fast" })
                AssertInvalidValue(Program.ARG_RESOLUTION, value);
        }

        private static void MzTolerance()
        {
            Assert.AreEqual(0.5, Parse(Program.ARG_INPUT, INPUT, Program.ARG_MZ_TOLERANCE, @"0.5").UnitMzTolerance);
            Assert.AreEqual(0.1, Parse(Program.ARG_INPUT, INPUT, Program.ARG_MZ_TOLERANCE, @"1e-1").UnitMzTolerance);
            foreach (string value in new[] { @"0", @"-0.2", @"NaN", @"Infinity", @"x", @"0,5" })
                AssertInvalidValue(Program.ARG_MZ_TOLERANCE, value);
        }

        private static void HardklorCorrelation()
        {
            Assert.AreEqual(0.95, Parse(Program.ARG_INPUT, INPUT, Program.ARG_HARDKLOR_CORRELATION, @"0.95").HardklorCorrelation);
            Assert.AreEqual(1.0, Parse(Program.ARG_INPUT, INPUT, Program.ARG_HARDKLOR_CORRELATION, @"1").HardklorCorrelation);
            foreach (string value in new[] { @"0", @"1.5", @"-0.5", @"NaN", @"x" })
                AssertInvalidValue(Program.ARG_HARDKLOR_CORRELATION, value);
        }

        private static void UnknownAndMissingArguments()
        {
            foreach (string unknown in new[] { @"--not-an-argument", @"extra", @"-I" })
            {
                AssertRefused(string.Format(QuasarResources.Program_Unknown_argument__0_, unknown),
                    Program.ARG_INPUT, INPUT, unknown);
            }

            // An argument with no value after it.
            foreach (string arg in Program.VALUE_ARGUMENTS)
            {
                var args = arg == Program.ARG_INPUT || arg == Program.ARG_INPUT_SHORT
                    ? new[] { arg }
                    : new[] { Program.ARG_INPUT, INPUT, arg };
                AssertRefused(string.Format(QuasarResources.Program_Missing_the_value_of__0_, arg), args);
            }

            // No input.
            AssertRefused(string.Format(QuasarResources.Program_Missing_argument__0_, Program.ARG_INPUT),
                Program.ARG_THREADS, @"2");
        }

        /// <summary>A run that cannot read its input ran with errors, reported after the error prefix.</summary>
        private static void ARunThatFailsRanWithErrors()
        {
            string missing = Path.Combine(Path.GetTempPath(), @"quasar-missing-" + Guid.NewGuid().ToString(@"N") + @".mzML");
            var (exitCode, output, error) = Run(new[] { Program.ARG_INPUT, missing });
            Assert.AreEqual(Program.EXIT_CODE_RAN_WITH_ERRORS, exitCode, error);
            Assert.AreEqual(string.Empty, output);
            string prefix = QuasarResources.Program_Error__0_.Substring(0, QuasarResources.Program_Error__0_.IndexOf('{'));
            var lines = error.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(string.Format(QuasarResources.Pipeline_Reading__0_, missing), lines.First());
            Assert.IsTrue(lines.Last().StartsWith(prefix, StringComparison.Ordinal), error);
            Assert.IsFalse(File.Exists(Path.ChangeExtension(missing, Program.EXT_OUTPUT)));
        }

        /// <summary>The settings <paramref name="args"/> give, with no error and the command line recorded.</summary>
        private static PipelineSettings Parse(params string[] args)
        {
            var error = new StringWriter();
            var settings = Program.ParseSettings(args, error);
            Assert.AreEqual(string.Empty, error.ToString());
            Assert.IsNotNull(settings);
            Assert.AreEqual(string.Join(@" ", args), settings.CommandLine);
            return settings;
        }

        private static void AssertInvalidValue(string arg, string value)
        {
            AssertRefused(string.Format(QuasarResources.Program_Invalid_value_for__0____1_, arg, value),
                Program.ARG_INPUT, INPUT, arg, value);
        }

        /// <summary>
        /// <paramref name="args"/> give no settings and report <paramref name="expectedError"/>;
        /// the command line reports it too and fails to start.
        /// </summary>
        private static void AssertRefused(string expectedError, params string[] args)
        {
            var error = new StringWriter();
            Assert.IsNull(Program.ParseSettings(args, error));
            Assert.AreEqual(expectedError + Environment.NewLine, error.ToString());
            var run = Run(args);
            Assert.AreEqual(Program.EXIT_CODE_FAILURE_TO_START, run.ExitCode);
            Assert.AreEqual(string.Empty, run.Output);
            Assert.AreEqual(expectedError + Environment.NewLine, run.Error);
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
