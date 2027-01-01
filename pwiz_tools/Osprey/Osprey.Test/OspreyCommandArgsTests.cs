/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.CarafeSharp.Proteome;
using pwiz.Common.CommandLine;
using pwiz.Osprey.Core;
using pwiz.Osprey.FDR;
using pwiz.Osprey.IO;
using pwiz.Osprey.Tasks;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Tests for the declarative <see cref="OspreyCommandArgs"/> model: that it reproduces the
    /// former hand-rolled switch's <see cref="OspreyConfig"/> population, that every argument is
    /// grouped and documented (drift killer), that short aliases equal their long forms, and that
    /// the generated help renders in each format. End-to-end CLI behavior is gated separately by
    /// the Stellar regression.
    /// </summary>
    [TestClass]
    public class OspreyCommandArgsTests
    {
        // OspreyCommandArgs renders --help at 78 columns.
        private const int HELP_WIDTH = 78;

        /// <summary>
        /// Parses tokens built from the Argument instances (<c>ARG_THREADS + 8</c>), split
        /// into argv the way a shell would by <see cref="ArgTokens.Split"/>.
        /// </summary>
        private static OspreyConfig Parse(params string[] args)
        {
            return OspreyCommandArgs.ParseArgs(ArgTokens.Split(args));
        }

        /// <summary>
        /// --input-list exists because the command line is a bounded resource: the 446-run CHS
        /// invocation is 28,621 of the 32,767 characters CreateProcess accepts, so -i hits a
        /// hard wall near 512 files. Everything here is one method because the parts are one
        /// behaviour - a listed path must be indistinguishable from an -i path afterwards.
        ///
        /// The two throw cases carry the most weight. A missing or empty list resolving to an
        /// empty input set would be a fast, successful-looking run that produces an empty blib,
        /// with the operator's whole cohort named in the file that was not read.
        /// </summary>
        [TestMethod]
        public void TestInputListExpansion()
        {
            string listPath = Path.Combine(Path.GetTempPath(),
                @"osprey-input-list-" + Guid.NewGuid().ToString(@"N") + @".txt");
            try
            {
                File.WriteAllLines(listPath, new[]
                {
                    @"# a comment line",
                    @"a.mzML",
                    string.Empty,
                    @"   b.mzML   ",   // surrounding whitespace is trimmed
                    @"# trailing comment"
                });

                // Listed paths land in InputFiles exactly as -i would have placed them.
                CollectionAssert.AreEqual(new[] { @"a.mzML", @"b.mzML" },
                    Parse(OspreyCommandArgs.ARG_INPUT_LIST + listPath).InputFiles.ToArray());

                // Composable with -i, and ORDER is preserved: -i first, then the list. Input
                // order is not decorative - FirstJoin is order-sensitive and file indices
                // follow this list.
                CollectionAssert.AreEqual(new[] { @"z.mzML", @"a.mzML", @"b.mzML" },
                    Parse(OspreyCommandArgs.ARG_INPUT + @"z.mzML", OspreyCommandArgs.ARG_INPUT_LIST + listPath).InputFiles.ToArray());

                // Composable with itself, the same way repeated -i is.
                CollectionAssert.AreEqual(new[] { @"a.mzML", @"b.mzML", @"a.mzML", @"b.mzML" },
                    Parse(OspreyCommandArgs.ARG_INPUT_LIST + listPath, OspreyCommandArgs.ARG_INPUT_LIST + listPath).InputFiles.ToArray());

                // --training-input-list is the same list for the tuning runs, after any --training-input.
                CollectionAssert.AreEqual(new[] { @"t.mzML", @"a.mzML", @"b.mzML" },
                    Parse(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_TRAINING_INPUT + @"t.mzML",
                        OspreyCommandArgs.ARG_TRAINING_INPUT_LIST + listPath).LibraryBuild.TrainingInputs.ToArray());

                // A list that names nothing is fatal, not an empty cohort.
                File.WriteAllLines(listPath, new[] { @"# nothing but a comment", string.Empty });
                Assert.ThrowsException<InvalidDataException>(() => Parse(OspreyCommandArgs.ARG_INPUT_LIST + listPath));
            }
            finally
            {
                File.Delete(listPath);
            }

            // A missing list is fatal too - the path is the operator's whole input set.
            Assert.ThrowsException<FileNotFoundException>(
                () => Parse(OspreyCommandArgs.ARG_INPUT_LIST + Path.Combine(Path.GetTempPath(), @"osprey-no-such-list.txt")));
        }

        [TestMethod]
        public void TestPrecursorsArg()
        {
            // --precursors enables the library build without a FASTA; the phase is Program's to set
            // from --task, and the rules (the phase required, no FASTA beside it) are its too.
            var config = Parse(OspreyCommandArgs.ARG_PRECURSORS + @"input.tsv", OspreyCommandArgs.ARG_OUTPUT + @"out.blib");
            Assert.AreEqual(@"input.tsv", config.LibraryBuild.PrecursorTablePath);
            Assert.IsNull(config.LibraryBuild.FastaPath);
            Assert.IsTrue(config.LibraryBuild.Enabled);
            Assert.AreEqual(0, config.LibraryBuild.OptionsWithoutFasta.Count);
            // A saved model and the device apply to the table's prediction as to a FASTA's
            config = Parse(OspreyCommandArgs.ARG_PRECURSORS + @"input.tsv", OspreyCommandArgs.ARG_MODEL + @"m.model.zip", OspreyCommandArgs.ARG_DEVICE + @"cpu");
            Assert.AreEqual(@"m.model.zip", config.LibraryBuild.ModelPath);
            Assert.AreEqual(@"cpu", config.LibraryBuild.Device);
            Assert.AreEqual(0, config.LibraryBuild.OptionsWithoutFasta.Count);
            Assert.AreEqual(0, config.LibraryBuild.DigestOptionsWithPrecursors.Count);
            // A digest option is recorded by name, for Program to refuse: a table is not digested
            config = Parse(OspreyCommandArgs.ARG_PRECURSORS + @"input.tsv", CarafeCommandLine.ARG_MISS_C + @"0", CarafeCommandLine.ARG_NCE + @"28");
            CollectionAssert.AreEqual(new[] { CarafeCommandLine.ARG_MISS_C.ArgumentText }, config.LibraryBuild.DigestOptionsWithPrecursors);
        }

        /// <summary>
        /// The libraries predict the CCS with <c>--ccs</c>, and without it when timsTOF runs are
        /// among the inputs or the tuning runs; a .d that is not timsTOF (Agilent) leaves it off, and
        /// so does a <c>-tf</c> that predicts no CCS, rather than refusing a run nobody asked it of.
        /// </summary>
        [TestMethod]
        public void TestTimsTofPredictsIonMobility()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"osprey-tims-" + Guid.NewGuid().ToString(@"N"));
            string tims = Path.Combine(dir, @"tims.d");
            string agilent = Path.Combine(dir, @"agilent.d");
            Directory.CreateDirectory(tims);
            Directory.CreateDirectory(agilent);
            File.WriteAllText(Path.Combine(tims, SpectrumFileReader.TIMS_TOF_DATABASE), string.Empty);
            try
            {
                Assert.IsTrue(SpectrumFileReader.IsTimsTof(tims));
                Assert.IsTrue(SpectrumFileReader.IsTimsTof(tims + Path.DirectorySeparatorChar));
                Assert.IsFalse(SpectrumFileReader.IsTimsTof(agilent));
                Assert.IsFalse(SpectrumFileReader.IsTimsTof(@"run.mzML"));

                // Quasar's candidates: on for timsTOF, off for another .d, on for any run with --ccs
                Assert.IsTrue(Library(OspreyCommandArgs.ARG_PRECURSORS + @"c.qsr", OspreyCommandArgs.ARG_INPUT + tims).Library.PredictIonMobility);
                Assert.IsFalse(Library(OspreyCommandArgs.ARG_PRECURSORS + @"c.qsr", OspreyCommandArgs.ARG_INPUT + agilent).Library.PredictIonMobility);
                Assert.IsTrue(Library(OspreyCommandArgs.ARG_PRECURSORS + @"c.qsr", OspreyCommandArgs.ARG_INPUT + agilent,
                    CarafeCommandLine.ARG_CCS.ArgumentText).Library.PredictIonMobility);

                // A FASTA tuned on timsTOF runs: the tuning library and the tuned one both
                var tuned = Library(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_INPUT + @"run.mzML",
                    OspreyCommandArgs.ARG_TRAINING_INPUT + tims);
                Assert.IsTrue(tuned.Library.PredictIonMobility);
                Assert.IsTrue(tuned.Training.Library.PredictIonMobility);
                Assert.IsFalse(Library(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_INPUT + @"run.mzML",
                    OspreyCommandArgs.ARG_TRAINING_INPUT + agilent).Training.Library.PredictIonMobility);

                // -tf rt predicts no CCS: the tuned library goes without it, and the run is not refused
                tuned = Library(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_INPUT + tims,
                    OspreyCommandArgs.ARG_TRAINING_INPUT + tims, CarafeCommandLine.ARG_TF + @"rt");
                Assert.IsTrue(tuned.Library.PredictIonMobility);
                Assert.IsFalse(tuned.Training.Library.PredictIonMobility);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static LibraryBuildSettings Library(params string[] args)
        {
            OspreyCommandArgs.ParseArgs(ArgTokens.Split(args), out var librarySettings);
            return librarySettings;
        }

        [TestMethod]
        public void TestArgToConfigMapping()
        {
            // General I/O. -i is variadic (no on-disk check at parse); -l/-o just record paths.
            var io = Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML", @"b.mzML", OspreyCommandArgs.ARG_LIBRARY + @"ref.blib", OspreyCommandArgs.ARG_OUTPUT + @"out.blib");
            CollectionAssert.AreEqual(new[] { @"a.mzML", @"b.mzML" }, io.InputFiles.ToArray());
            Assert.AreEqual(@"ref.blib", io.LibrarySource.Path);
            Assert.AreEqual(@"out.blib", io.OutputBlib);

            // The command line is kept as one line of text for the library's LibMetadata, with
            // an argument quoted only when a shell would need it.
            Assert.AreEqual(string.Join(@" ", @"Osprey", OspreyCommandArgs.ARG_INPUT.ArgumentText, @"a.mzML", @"b.mzML",
                OspreyCommandArgs.ARG_LIBRARY.ArgumentText, @"ref.blib", OspreyCommandArgs.ARG_OUTPUT.ArgumentText, @"out.blib"), io.CommandLine);
            var spaced = OspreyCommandArgs.ParseArgs(new[] { OspreyCommandArgs.ARG_OUTPUT.ArgumentText, @"out dir\x.blib" });
            Assert.AreEqual(@"Osprey " + OspreyCommandArgs.ARG_OUTPUT.ArgumentText + @" ""out dir\x.blib""", spaced.CommandLine);
            Assert.AreEqual(@"""say \""hi\""""", CommandLineText.Quote(@"say ""hi"""));
            Assert.AreEqual(@"""""", CommandLineText.Quote(string.Empty));
            // Backslashes before the closing quote or an embedded quote are doubled, so the text parses back.
            Assert.AreEqual(@"""C:\out dir\\""", CommandLineText.Quote(@"C:\out dir\"));
            Assert.AreEqual(@"""a\\\""b c""", CommandLineText.Quote(@"a\""b c"));

            // --work-dir fans out to both; an explicit --output-dir / --cache-dir overrides one.
            var work = Parse(OspreyCommandArgs.ARG_WORK_DIR + @"w");
            Assert.AreEqual(@"w", work.OutputDir);
            Assert.AreEqual(@"w", work.CacheDir);
            var workOverrideOut = Parse(OspreyCommandArgs.ARG_WORK_DIR + @"w", OspreyCommandArgs.ARG_OUTPUT_DIR + @"o");
            Assert.AreEqual(@"o", workOverrideOut.OutputDir);
            Assert.AreEqual(@"w", workOverrideOut.CacheDir);
            var workOverrideCache = Parse(OspreyCommandArgs.ARG_WORK_DIR + @"w", OspreyCommandArgs.ARG_CACHE_DIR + @"c");
            Assert.AreEqual(@"w", workOverrideCache.OutputDir);
            Assert.AreEqual(@"c", workOverrideCache.CacheDir);

            // Resolution + tolerance, including the unit-resolution injected defaults.
            Assert.AreEqual(ResolutionMode.HRAM, Parse(OspreyCommandArgs.ARG_RESOLUTION + @"hram").ResolutionMode);
            var unit = Parse(OspreyCommandArgs.ARG_RESOLUTION + @"unit");
            Assert.AreEqual(ResolutionMode.UnitResolution, unit.ResolutionMode);
            Assert.AreEqual(ToleranceUnit.Mz, unit.FragmentTolerance.Unit);
            Assert.AreEqual(0.5, unit.FragmentTolerance.Tolerance);
            Assert.AreEqual(ToleranceUnit.Mz, unit.PrecursorTolerance.Unit);
            Assert.AreEqual(1.0, unit.PrecursorTolerance.Tolerance);
            Assert.AreEqual(20.0, Parse(OspreyCommandArgs.ARG_FRAGMENT_TOLERANCE + 20.0).FragmentTolerance.Tolerance);
            Assert.AreEqual(ToleranceUnit.Ppm, Parse(OspreyCommandArgs.ARG_FRAGMENT_UNIT + @"ppm").FragmentTolerance.Unit);
            Assert.AreEqual(ToleranceUnit.Mz, Parse(OspreyCommandArgs.ARG_FRAGMENT_UNIT + @"mz").FragmentTolerance.Unit);
            // th and da are accepted aliases the declared value list does not name. The token
            // builder enforces the list (Skyline's tests pin that), so an unlisted value the
            // PARSER accepts is passed as its own token, here and for the warn-and-default
            // cases below.
            Assert.AreEqual(ToleranceUnit.Mz, Parse(OspreyCommandArgs.ARG_FRAGMENT_UNIT, @"th").FragmentTolerance.Unit);
            Assert.AreEqual(ToleranceUnit.Mz, Parse(OspreyCommandArgs.ARG_FRAGMENT_UNIT, @"da").FragmentTolerance.Unit);
            Assert.IsFalse(Parse(OspreyCommandArgs.ARG_NO_PREFILTER).PrefilterEnabled);
            // An argument after a bool-assigning handler still applies. Both once ended the parse
            // silently (the assignment's value became the handler's return), dropping --perf-stats
            // and --threads given after them.
            var afterNoPrefilter = Parse(OspreyCommandArgs.ARG_NO_PREFILTER, OspreyCommandArgs.ARG_THREADS + 8);
            Assert.IsFalse(afterNoPrefilter.PrefilterEnabled);
            Assert.AreEqual(8, afterNoPrefilter.NThreads);
            var afterCacheOff = Parse(OspreyCommandArgs.ARG_SPECTRA_CACHE + OspreyArgNames.VALUE_OFF, OspreyCommandArgs.ARG_PERF_STATS);
            Assert.IsFalse(afterCacheOff.SpectraCache);
            Assert.IsTrue(afterCacheOff.PerfStats);
            // No spectra cache is written unless asked for.
            Assert.IsFalse(Parse().SpectraCache);
            Assert.AreEqual(OspreyArgNames.VALUE_OFF, OspreyCommandArgs.ARG_SPECTRA_CACHE.DefaultValue());
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_SPECTRA_CACHE + OspreyArgNames.VALUE_ON).SpectraCache);

            // FDR + protein inference, including warn-and-default enums.
            // A number renders the way Osprey parses it - invariant culture, see the static
            // constructor - so 0.05 is "0.05" under any locale.
            Assert.AreEqual(0.05, Parse(OspreyCommandArgs.ARG_RUN_FDR + 0.05).RunFdr);
            Assert.AreEqual(0.02, Parse(OspreyCommandArgs.ARG_EXPERIMENT_FDR + 0.02).ExperimentFdr);
            Assert.AreEqual(0.01, Parse(OspreyCommandArgs.ARG_PROTEIN_FDR + 0.01).ProteinFdr);
            Assert.AreEqual(8, Parse(OspreyCommandArgs.ARG_THREADS + 8).NThreads);
            // The classifier is no argument's value: the parse copies it from OSPREY_FDR_MODEL,
            // read once at process start (the parse itself is pinned in CoreTypesTest). The
            // environment cannot be varied here, so the value is passed in, and followed into the
            // training config: #4491 was gbdt silently training the SVM, and a check that the
            // config merely echoes the environment passes with the assignment deleted.
            AssertClassifierReachesTraining(FdrClassifier.Gbdt, true, OspreyEnvironment.GbtMaxIterations);
            AssertClassifierReachesTraining(FdrClassifier.LinearSvm, false, 10);
            Assert.AreEqual(FdrLevel.Peptide, Parse(OspreyCommandArgs.ARG_FDR_LEVEL + @"peptide").FdrLevel);
            Assert.AreEqual(FdrLevel.Precursor, Parse(OspreyCommandArgs.ARG_FDR_LEVEL, @"bogus").FdrLevel);     // warn -> default unchanged
            Assert.AreEqual(SharedPeptideMode.Razor, Parse(OspreyCommandArgs.ARG_SHARED_PEPTIDES + @"razor").SharedPeptides);
            Assert.AreEqual(SharedPeptideMode.All, Parse(OspreyCommandArgs.ARG_SHARED_PEPTIDES, @"bogus").SharedPeptides); // warn -> default
            // --protein-boost: best, bonus and off are its values. Absent, the resolution chooses (best
            // at both resolutions), so it declares no single default and is the legacy off until
            // a resolution is applied; given, it stands whatever the resolution. The classifier
            // follows the resolution the same way when OSPREY_FDR_MODEL is unset.
            Assert.AreEqual(ProteinBoost.off, io.ProteinBoost, @"the boost is off until a resolution is applied");
            Assert.AreEqual(ResolutionDefaults.LEGACY.ProteinBoost, io.ProteinBoost);
            Assert.IsNull(OspreyCommandArgs.ARG_PROTEIN_BOOST.DefaultValue);
            string hramArg = OspreyCommandArgs.ARG_RESOLUTION + OspreyCommandArgs.RESOLUTION_HRAM;
            string unitArg = OspreyCommandArgs.ARG_RESOLUTION + OspreyCommandArgs.RESOLUTION_UNIT;
            Assert.AreEqual(ProteinBoost.best, Parse(hramArg).ProteinBoost);
            Assert.AreEqual(ProteinBoost.best, Parse(unitArg).ProteinBoost);
            Assert.AreEqual(ProteinBoost.off, Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"off", hramArg).ProteinBoost);
            Assert.AreEqual(ProteinBoost.bonus, Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"bonus", hramArg).ProteinBoost);
            Assert.AreEqual(ProteinBoost.off, Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"off", unitArg).ProteinBoost);
            Assert.AreEqual(FdrClassifier.Gbdt, OspreyCommandArgs.ParseArgs(ArgTokens.Split(hramArg), null).FdrClassifier);
            Assert.AreEqual(FdrClassifier.Gbdt, OspreyCommandArgs.ParseArgs(ArgTokens.Split(unitArg), null).FdrClassifier);
            Assert.AreEqual(FdrClassifier.LinearSvm,
                OspreyCommandArgs.ParseArgs(ArgTokens.Split(hramArg), FdrClassifier.LinearSvm).FdrClassifier,
                @"OSPREY_FDR_MODEL=svm stands at HRAM");
            Assert.AreEqual(FdrClassifier.LinearSvm,
                OspreyCommandArgs.ParseArgs(ArgTokens.Split(unitArg), FdrClassifier.LinearSvm).FdrClassifier,
                @"OSPREY_FDR_MODEL=svm stands at unit resolution");
            Assert.AreEqual(ProteinBoost.off, Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"OFF").ProteinBoost);
            // Off must not end the parse: the arguments after it still apply.
            var offThenThreads = Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"off", OspreyCommandArgs.ARG_THREADS + 8);
            Assert.IsFalse(offThenThreads.ProteinBest);
            Assert.AreEqual(8, offThenThreads.NThreads);
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"best").ProteinBest);
            // The second pass is the transfer whatever the boost.
            Assert.AreEqual(OspreyEnvironment.PASS2_QVALUE_TRANSFER, Parse(unitArg).Pass2QValue);
            Assert.AreEqual(OspreyEnvironment.PASS2_QVALUE_TRANSFER, Parse(hramArg).Pass2QValue);
            Assert.AreEqual(OspreyEnvironment.PASS2_QVALUE_TRANSFER, offThenThreads.Pass2QValue);
            Assert.ThrowsException<ValueInvalidException>(() => OspreyCommandArgs.ARG_PROTEIN_BOOST + @"max");
            // The removed protein-compact second pass took its value with it.
            Assert.ThrowsException<ValueInvalidException>(() => OspreyCommandArgs.ARG_PROTEIN_BOOST + @"compact");
            Assert.ThrowsException<ValueInvalidException>(() => OspreyCommandArgs.ARG_PROTEIN_BOOST + OspreyArgNames.VALUE_ON);
            // --protein-bonus: how strongly bonus boosts, 1-10, default 6 (weight 0.005 per step); the
            // bounds are the measured range, so a value outside them is a usage error, not a clamp.
            Assert.AreEqual(OspreyConfig.PROTEIN_BONUS_DEFAULT_LEVEL, io.ProteinBonusLevel);
            Assert.IsFalse(io.ProteinBonusLevelGiven);
            var bonus8 = Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"bonus", OspreyCommandArgs.ARG_PROTEIN_BONUS + 8);
            Assert.AreEqual(8, bonus8.ProteinBonusLevel);
            Assert.IsTrue(bonus8.ProteinBonusLevelGiven);
            Assert.AreEqual(0.04, OspreyEnvironment.ProteinBonusWeight(bonus8));
            // Given alone, --protein-bonus implies bonus, which the resolution's default does not replace;
            // an explicit --protein-boost stands in either order, and Program refuses best or off at startup.
            var bonusAlone = Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS + 8, hramArg);
            Assert.AreEqual(ProteinBoost.bonus, bonusAlone.ProteinBoost);
            Assert.IsFalse(bonusAlone.ProteinBoostGiven);
            Assert.AreEqual(0.04, OspreyEnvironment.ProteinBonusWeight(bonusAlone));
            Assert.AreEqual(ProteinBoost.bonus, Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS + 8, unitArg).ProteinBoost);
            Assert.AreEqual(ProteinBoost.bonus, Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS + 8).ProteinBoost);
            var bestThenBonus = Parse(OspreyCommandArgs.ARG_PROTEIN_BOOST + @"best", OspreyCommandArgs.ARG_PROTEIN_BONUS + 8, hramArg);
            var bonusThenOff = Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS + 8, OspreyCommandArgs.ARG_PROTEIN_BOOST + @"off", hramArg);
            Assert.AreEqual(ProteinBoost.best, bestThenBonus.ProteinBoost);
            Assert.AreEqual(ProteinBoost.off, bonusThenOff.ProteinBoost);
            StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(bestThenBonus),
                OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, ProteinBoost.best.ToString()));
            StringAssert.Contains(OspreyEnvironment.ValidateProteinBonusSettings(bonusThenOff),
                OspreyArgNames.Text(OspreyArgNames.PROTEIN_BOOST, ProteinBoost.off.ToString()));
            Assert.IsNull(OspreyEnvironment.ValidateProteinBonusSettings(bonusAlone));
            Assert.AreEqual(1, Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS + 1).ProteinBonusLevel);
            Assert.AreEqual(10, Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS + 10).ProteinBonusLevel);
            foreach (string bad in new[] { @"0", @"11", @"0.03", @"high" })
                Assert.ThrowsException<ArgumentException>(() => Parse(OspreyCommandArgs.ARG_PROTEIN_BONUS.ArgumentText, bad), bad);

            // FDRBench: --fdrbench records the path, --fdrbench-per-run is a flat flag,
            // --fdrbench-pass selects the pass(es) as a bitmask (default 2; 1, 2, or both;
            // an unlisted value throws).
            Assert.AreEqual(@"fb.tsv", Parse(OspreyCommandArgs.ARG_FDRBENCH + @"fb.tsv").OutputFdrBench);
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_FDRBENCH_PER_RUN).FdrBenchPerRun);
            Assert.AreEqual(OspreyConfig.FDRBENCH_PASS_2, Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").FdrBenchPass); // default
            Assert.AreEqual(OspreyConfig.FDRBENCH_PASS_1, Parse(OspreyCommandArgs.ARG_FDRBENCH_PASS + 1).FdrBenchPass);
            Assert.AreEqual(OspreyConfig.FDRBENCH_PASS_2, Parse(OspreyCommandArgs.ARG_FDRBENCH_PASS + 2).FdrBenchPass);
            Assert.AreEqual(OspreyConfig.FDRBENCH_PASS_1 | OspreyConfig.FDRBENCH_PASS_2,
                Parse(OspreyCommandArgs.ARG_FDRBENCH_PASS + @"both").FdrBenchPass);
            Assert.ThrowsException<ArgumentException>(() => Parse(OspreyCommandArgs.ARG_FDRBENCH_PASS, @"3"));

            // Decoys. --decoy-method chooses swap or reverse and records that it was given. Not
            // given, generated decoys are swapped and a library build's predicted decoys reversed.
            var defaultDecoys = Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML");
            Assert.AreEqual(DecoyMethod.Swap, defaultDecoys.DecoyMethod);
            Assert.AreEqual(DecoyMethod.Reverse, defaultDecoys.LibraryBuildDecoyMethod);
            Assert.IsFalse(defaultDecoys.DecoyMethodGiven);
            var swap = Parse(OspreyCommandArgs.ARG_DECOY_METHOD + OspreyCommandArgs.DECOY_METHOD_SWAP);
            Assert.AreEqual(DecoyMethod.Swap, swap.DecoyMethod);
            Assert.AreEqual(DecoyMethod.Swap, swap.LibraryBuildDecoyMethod);
            Assert.IsTrue(swap.DecoyMethodGiven);
            Assert.AreEqual(DecoyMethod.Reverse, Parse(OspreyCommandArgs.ARG_DECOY_METHOD + OspreyCommandArgs.DECOY_METHOD_REVERSE).DecoyMethod);
            Assert.ThrowsException<ArgumentException>(() => Parse(OspreyCommandArgs.ARG_DECOY_METHOD, @"shuffle"));
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY).DecoysInLibrary);
            Assert.AreEqual(@"m.tsv", Parse(OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY, OspreyCommandArgs.ARG_DECOY_PAIRING_MANIFEST + @"m.tsv").DecoyPairingManifestPath);
            Assert.IsFalse(Parse(OspreyCommandArgs.ARG_DECOYS_IN_LIBRARY).StripEntrapment);
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_STRIP_ENTRAPMENT).StripEntrapment);

            // Library build: entrapment placed on target proteins is a ratio of its own beside --entrapment's.
            var entrapment = Parse(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_ENTRAPMENT + @"0.1",
                OspreyCommandArgs.ARG_ENTRAPMENT_IN_TARGETS + @"0.2").LibraryBuild;
            Assert.IsTrue(entrapment.Entrapment);
            Assert.AreEqual(0.1, entrapment.EntrapmentRatio);
            Assert.AreEqual(0.2, entrapment.EntrapmentInTargetsRatio);
            Assert.IsNull(Parse(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_ENTRAPMENT).LibraryBuild.EntrapmentInTargetsRatio);
            Assert.ThrowsException<ArgumentException>(() => Parse(OspreyCommandArgs.ARG_FASTA + @"p.fasta", OspreyCommandArgs.ARG_ENTRAPMENT_IN_TARGETS + @"x"));

            // Training export: off by default, and each setting lands where the task reads it.
            var noExport = Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").TrainingExport;
            Assert.IsFalse(noExport.Enabled);
            Assert.IsNull(noExport.MaxQ);
            Assert.IsNull(noExport.ClaimantQ);
            Assert.IsFalse(noExport.WriteXics);
            Assert.AreEqual(0.01, noExport.EffectiveMaxQ(0.01));
            Assert.AreEqual(TrainingExportConfig.DEFAULT_CLAIMANT_Q, noExport.EffectiveClaimantQ);
            var export = Parse(OspreyCommandArgs.ARG_TRAINING_EXPORT, OspreyCommandArgs.ARG_TRAINING_EXPORT_MAX_Q + 0.05,
                OspreyCommandArgs.ARG_TRAINING_EXPORT_CLAIMANT_Q + 0.02, OspreyCommandArgs.ARG_TRAINING_EXPORT_XICS).TrainingExport;
            Assert.IsTrue(export.Enabled);
            Assert.AreEqual(0.05, export.EffectiveMaxQ(0.01));
            Assert.AreEqual(0.02, export.EffectiveClaimantQ);
            Assert.IsTrue(export.WriteXics);

            // Performance: --parallel-files has an OPTIONAL value. Absent =
            // sequential default; no value = auto; <N> = explicit. The optional
            // value must not swallow the following flag.
            Assert.AreEqual(FileParallelismMode.Sequential, Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").FileParallelism.Mode);
            Assert.AreEqual(FileParallelismMode.Auto, Parse(OspreyCommandArgs.ARG_PARALLEL_FILES).FileParallelism.Mode);
            var explicitN = Parse(OspreyCommandArgs.ARG_PARALLEL_FILES + 4).FileParallelism;
            Assert.AreEqual(FileParallelismMode.Explicit, explicitN.Mode);
            Assert.AreEqual(4, explicitN.Count);
            // 0 is the natural "off": one file at a time, explicitly (consumed as a value, no stray
            // warning), so the OSPREY_MAX_PARALLEL_FILES cap cannot override it as it does the default.
            var zeroN = Parse(OspreyCommandArgs.ARG_PARALLEL_FILES + 0).FileParallelism;
            Assert.AreEqual(FileParallelismMode.Explicit, zeroN.Mode);
            Assert.AreEqual(1, zeroN.Count);
            var autoThenInput = Parse(OspreyCommandArgs.ARG_PARALLEL_FILES, OspreyCommandArgs.ARG_INPUT + @"a.mzML");
            Assert.AreEqual(FileParallelismMode.Auto, autoThenInput.FileParallelism.Mode);
            CollectionAssert.AreEqual(new[] { @"a.mzML" }, autoThenInput.InputFiles.ToArray());

            // Per-stage overrides take the same three forms. Precedence per stage: its own flag,
            // else --parallel-files, else the sequential default - and the request names the
            // argument that decided it, for the stage's log line.
            AssertStageRequests(Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML"),
                (FileParallelismMode.Sequential, 0, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Sequential, 0, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Sequential, 0, OspreyArgNames.PARALLEL_FILES));
            AssertStageRequests(Parse(OspreyCommandArgs.ARG_PARALLEL_FILES + 4),
                (FileParallelismMode.Explicit, 4, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Explicit, 4, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Explicit, 4, OspreyArgNames.PARALLEL_FILES));
            // Every stage flag takes the optional-value form: bare, each is auto rather than
            // demanding a value, even when the next token is another of them.
            AssertStageRequests(Parse(OspreyCommandArgs.ARG_PARALLEL_FILES_CACHING, OspreyCommandArgs.ARG_PARALLEL_FILES_SCORING,
                    OspreyCommandArgs.ARG_PARALLEL_FILES_RESCORING),
                (FileParallelismMode.Auto, 0, OspreyArgNames.PARALLEL_FILES_CACHING),
                (FileParallelismMode.Auto, 0, OspreyArgNames.PARALLEL_FILES_SCORING),
                (FileParallelismMode.Auto, 0, OspreyArgNames.PARALLEL_FILES_RESCORING));
            // A stage flag alone leaves the others on the default.
            var stageOnly = Parse(OspreyCommandArgs.ARG_PARALLEL_FILES_SCORING + 3,
                OspreyCommandArgs.ARG_PARALLEL_FILES_RESCORING, OspreyCommandArgs.ARG_INPUT + @"a.mzML");
            AssertStageRequests(stageOnly,
                (FileParallelismMode.Sequential, 0, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Explicit, 3, OspreyArgNames.PARALLEL_FILES_SCORING),
                (FileParallelismMode.Auto, 0, OspreyArgNames.PARALLEL_FILES_RESCORING));
            CollectionAssert.AreEqual(new[] { @"a.mzML" }, stageOnly.InputFiles.ToArray());
            // Stage flags override the shared one in either order, and 0 is one file at a time for
            // a stage too - an override, not a fall-through to the shared count.
            AssertStageRequests(Parse(OspreyCommandArgs.ARG_PARALLEL_FILES_CACHING + 16, OspreyCommandArgs.ARG_PARALLEL_FILES + 4,
                    OspreyCommandArgs.ARG_PARALLEL_FILES_RESCORING + 0),
                (FileParallelismMode.Explicit, 16, OspreyArgNames.PARALLEL_FILES_CACHING),
                (FileParallelismMode.Explicit, 4, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Explicit, 1, OspreyArgNames.PARALLEL_FILES_RESCORING));
            AssertStageRequests(Parse(OspreyCommandArgs.ARG_PARALLEL_FILES, OspreyCommandArgs.ARG_PARALLEL_FILES_CACHING + 8),
                (FileParallelismMode.Explicit, 8, OspreyArgNames.PARALLEL_FILES_CACHING),
                (FileParallelismMode.Auto, 0, OspreyArgNames.PARALLEL_FILES),
                (FileParallelismMode.Auto, 0, OspreyArgNames.PARALLEL_FILES));

            // --task is resolved in Main, so ParseArgs alone leaves SelectedTask null but must
            // accept both --task forms without throwing.
            // The joined --task=Name form too (see OspreyCommandArgsTests.TestNameEqualsValueForm).
            Assert.IsNull(Parse(OspreyCommandArgs.ARG_TASK.ArgumentText + @"=" + SecondPassFdrTask.TASK_NAME, OspreyCommandArgs.ARG_LIBRARY + @"ref.blib", OspreyCommandArgs.ARG_OUTPUT + @"out.blib").SelectedTask);

            // Logging: --timestamp / --memstamp / --diskstamp are value-less flags (default off);
            // --log-file takes a path.
            Assert.IsFalse(Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").IsTimeStamped);
            Assert.IsFalse(Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").IsMemStamped);
            Assert.IsNull(Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").LogFilePath);
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_TIMESTAMP).IsTimeStamped);
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_MEMSTAMP).IsMemStamped);
            Assert.IsFalse(Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").IsDiskStamped);
            Assert.IsTrue(Parse(OspreyCommandArgs.ARG_DISKSTAMP).IsDiskStamped);
            Assert.AreEqual(@"run.log", Parse(OspreyCommandArgs.ARG_LOG_FILE + @"run.log").LogFilePath);
        }

        private static void AssertClassifierReachesTraining(FdrClassifier fdrModel, bool expectTrees,
            int expectMaxIterations)
        {
            var config = OspreyCommandArgs.ParseArgs(ArgTokens.Split(new[] { OspreyCommandArgs.ARG_INPUT + @"a.mzML" }),
                fdrModel);
            Assert.AreEqual(fdrModel, config.FdrClassifier);
            var percConfig = PercolatorEngine.BuildProjectionPercolatorConfig(config, null, null);
            Assert.AreEqual(expectTrees, percConfig.UseGradientBoostedTrees);
            Assert.AreEqual(expectMaxIterations, percConfig.MaxIterations);
        }

        /// <summary>
        /// Every value a user can mistype must arrive at Main's parse sink as one of the three
        /// types it treats as a usage error, so the operator gets the flag's name and no stack.
        /// Numeric options used to reach int.Parse directly: `--threads bad` threw
        /// FormatException, which that filter does not name, so a typo was reported as an
        /// unhandled fatal error - "Input string was not in a correct format." over a stack
        /// through the parser. The assertions below are the contract Program.Main's
        /// `when (ex is ArgumentException || ex is FileNotFoundException || ex is InvalidDataException)`
        /// filter reads; adding a numeric option without ParseInt / ParseDouble breaks it.
        ///
        /// <para>A REMOVED argument lands there too, as any unknown one does. --fdr-method went
        /// with no alias (#4543): accepting it silently would leave a script that passes
        /// <c>--fdr-method gbdt</c> training the linear SVM with no sign it asked for anything
        /// else, the #4491 failure by another route.</para>
        /// </summary>
        [TestMethod]
        public void TestBadOptionValuesAreUsageErrors()
        {
            // --fdr-method is rejected exactly the way an argument that never existed is: same
            // exception type, same message but for the name, whatever value follows.
            const string removedArg = @"--fdr-method";
            const string neverArg = @"--no-such-argument";
            string neverMessage = Assert.ThrowsException<UnknownArgumentException>(
                () => OspreyCommandArgs.ParseArgs(new[] { neverArg })).Message;
            foreach (var removedValue in new[] { @"gbdt", @"percolator", @"simple" })
            {
                var removed = Assert.ThrowsException<UnknownArgumentException>(
                    () => OspreyCommandArgs.ParseArgs(new[] { removedArg, removedValue }), removedValue);
                Assert.AreEqual(neverMessage.Replace(neverArg, removedArg), removed.Message);
            }
            Assert.IsFalse(OspreyCommandArgs.AllArguments.Any(a => a.ArgumentText == removedArg),
                string.Format(@"{0} must not be declared, or it reappears in {1}",
                    removedArg, OspreyCommandArgs.ARG_HELP.ArgumentText));

            var argThreads = OspreyCommandArgs.ARG_THREADS;
            foreach (var badValue in new[] { @"bad", @"1.5", @"99999999999999999999", string.Empty })
            {
                var threads = Assert.ThrowsException<ArgumentException>(
                    () => Parse(argThreads + badValue), argThreads + badValue);
                StringAssert.Contains(threads.Message, argThreads.ArgumentText);
            }

            // --parallel-files cannot reach that path with a bad value and must not: its value is
            // OPTIONAL, so the lookahead consumes only a digits-only token that fits an int and
            // otherwise leaves the token alone (auto mode). Its ParseInt is the belt to that
            // lookahead's braces, which is why only --threads is swept above.
            var argParallelFiles = OspreyCommandArgs.ARG_PARALLEL_FILES;
            Assert.AreEqual(FileParallelismMode.Auto,
                Parse(argParallelFiles + @"bad", OspreyCommandArgs.ARG_INPUT + @"a.mzML").FileParallelism.Mode);

            // The good values still parse, including the two --parallel-files spellings.
            Assert.AreEqual(8, Parse(argThreads + 8).NThreads);
            Assert.AreEqual(1, Parse(argParallelFiles + 0).FileParallelism.Count);
            Assert.AreEqual(FileParallelismMode.Auto, Parse(argParallelFiles).FileParallelism.Mode);
            Assert.AreEqual(4, Parse(argParallelFiles + 4).FileParallelism.Count);
        }

        /// <summary>
        /// The tokens these tests hand the parser are built from the Argument instances, so
        /// the contract behind that is pinned here rather than assumed: the + operator joins
        /// with the host's separator (a space, the same one the usage text renders) and the
        /// test-side split keeps a value containing spaces whole; a number renders the way
        /// the HOST parses (Osprey: invariant; a host that leaves the provider unset gets the
        /// current culture); the same operator renders Skyline's --name=value when the host
        /// separator says so; and an argument can never be a flag's value, a value outside a
        /// fixed list, another argument's value, or
        /// null. Mutates two process-wide settings, so it must not share a process slice with
        /// another test building tokens.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestArgumentTokensFromInstances()
        {
            var argThreads = OspreyCommandArgs.ARG_THREADS;
            string flagOnly = argThreads;
            Assert.AreEqual(argThreads.ArgumentText, flagOnly);
            Assert.AreEqual(argThreads.ArgumentText + @" 8", argThreads + 8);
            Assert.AreEqual(argThreads + @"8", argThreads + 8);
            Assert.AreEqual(@"-" + OspreyCommandArgs.ARG_INPUT.ShortName, OspreyCommandArgs.ARG_INPUT.ShortArgumentText);
            Assert.IsNull(argThreads.ShortArgumentText, @"an argument without a short name has no short spelling");

            const string spacedPath = @"C:\my dir\run.log";
            Assert.AreEqual(spacedPath, Parse(OspreyCommandArgs.ARG_LOG_FILE + spacedPath).LogFilePath);

            // A comma-decimal culture built rather than looked up by name, so the assertions
            // do not depend on ICU data being present on the agent. CurrentCulture is
            // per-thread; the separator and the format provider are process-wide.
            var commaDecimal = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            commaDecimal.NumberFormat.NumberDecimalSeparator = @",";
            var argTolerance = OspreyCommandArgs.ARG_FRAGMENT_TOLERANCE;
            var osprey = ArgUsage.Current;
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = commaDecimal;
                // Osprey parses invariantly, so it renders invariantly whatever the thread's culture.
                Assert.AreEqual(argTolerance.ArgumentText + @" 0.5", argTolerance + 0.5);
                Assert.AreEqual(0.5, Parse(argTolerance + 0.5).FragmentTolerance.Tolerance);

                // A host that parses in the current culture leaves the provider unset and gets
                // the value the way its user would type it.
                ArgUsage.Install(new ArgUsageSettings { Grammar = osprey.Grammar, Provider = osprey.Provider, ArgumentValueSeparator = osprey.ArgumentValueSeparator });
                Assert.AreEqual(argTolerance.ArgumentText + @" 0,5", argTolerance + 0.5);

                ArgUsage.Install(new ArgUsageSettings { Grammar = osprey.Grammar, Provider = osprey.Provider, ValueFormatProvider = osprey.ValueFormatProvider });
                Assert.AreEqual(argThreads.ArgumentText + @"=8", argThreads + 8);
            }
            finally
            {
                ArgUsage.Install(osprey);
                System.Threading.Thread.CurrentThread.CurrentCulture = culture;
            }

            Assert.ThrowsException<ValueUnexpectedException>(() => OspreyCommandArgs.ARG_TIMESTAMP + 1);
            Assert.ThrowsException<ValueInvalidException>(() => OspreyCommandArgs.ARG_FDR_LEVEL + @"bogus");
            Assert.ThrowsException<ArgumentException>(() => argThreads + OspreyCommandArgs.ARG_INPUT);
            Assert.ThrowsException<ArgumentNullException>(() => OspreyCommandArgs.ARG_LIBRARY + null);
        }

        /// <summary>
        /// Osprey's grammar is <c>--name value</c>, and it also takes Skyline's
        /// <c>--name=value</c> for every argument with a value. Both forms parse to the same
        /// config, and Program's early reads of --task and --culture (FindValue) go through the
        /// same splitting, so they cannot disagree with the parser about either form.
        /// </summary>
        [TestMethod]
        public void TestNameEqualsValueForm()
        {
            var argThreads = OspreyCommandArgs.ARG_THREADS;
            Assert.AreEqual(Parse(argThreads + 8).NThreads, ParseInline(argThreads, 8).NThreads);
            Assert.AreEqual(Parse(OspreyCommandArgs.ARG_FDR_LEVEL + @"peptide").FdrLevel,
                ParseInline(OspreyCommandArgs.ARG_FDR_LEVEL, @"peptide").FdrLevel);
            var argParallelFiles = OspreyCommandArgs.ARG_PARALLEL_FILES;
            Assert.AreEqual(4, ParseInline(argParallelFiles, 4).FileParallelism.Count);
            Assert.AreEqual(1, ParseInline(argParallelFiles, 0).FileParallelism.Count);
            // An inline value is explicit, so it is that argument's value or an error - never
            // auto mode with the value left over as a positional token, which is what the
            // optional-value lookahead does with a spaced "--parallel-files bad".
            foreach (var badValue in new[] { @"bad", @"-3", @"1.5" })
            {
                var invalid = Assert.ThrowsException<ArgumentException>(() => ParseInline(argParallelFiles, badValue));
                Assert.AreEqual(ArgUsage.Provider.ValueInvalidMessage(argParallelFiles.ArgumentText, badValue, null),
                    invalid.Message);
            }
            CollectionAssert.AreEqual(new[] { @"a.mzML" }, ParseInline(OspreyCommandArgs.ARG_INPUT, @"a.mzML").InputFiles.ToArray());
            // Only the first '=' separates; the rest belongs to the value.
            Assert.AreEqual(@"a=b.blib", ParseInline(OspreyCommandArgs.ARG_OUTPUT, @"a=b.blib").OutputBlib);

            // An empty value is a missing value, reported as it is for the spaced form.
            var argOutput = OspreyCommandArgs.ARG_OUTPUT;
            var missing = Assert.ThrowsException<ValueMissingException>(() => ParseInline(argOutput, string.Empty));
            Assert.AreEqual(ArgUsage.Provider.ValueMissingMessage(argOutput.ArgumentText), missing.Message);
            // A flag takes no value in either form.
            Assert.ThrowsException<ValueUnexpectedException>(() => ParseInline(OspreyCommandArgs.ARG_VERBOSE, 1));

            // --task: the tokenizer consumes both forms, and FindValue reads both the same way.
            var argTask = OspreyCommandArgs.ARG_TASK;
            string taskName = FirstPassFdrTask.TASK_NAME;
            ParseInline(argTask, taskName);
            Parse(argTask + taskName);
            Assert.AreEqual(taskName, OspreyCommandArgs.FindValue(ArgTokens.Split(argTask + taskName), argTask));
            Assert.AreEqual(taskName, OspreyCommandArgs.FindValue(new[] { InlineToken(argTask, taskName) }, argTask));
            Assert.IsNull(OspreyCommandArgs.FindValue(ArgTokens.Split(argThreads + 8), argTask));
            string noTaskName = string.Format(OspreyResources.Program_Run__0__requires_a_task_name___1___,
                argTask.ArgumentText, string.Join(@", ", argTask.Values));
            Assert.AreEqual(noTaskName, Assert.ThrowsException<ValueMissingException>(
                () => OspreyCommandArgs.FindValue(new[] { InlineToken(argTask, string.Empty) }, argTask)).Message);
            Assert.AreEqual(noTaskName, Assert.ThrowsException<ValueMissingException>(
                () => OspreyCommandArgs.FindValue(new[] { argTask.ArgumentText }, argTask)).Message);
            Assert.AreEqual(noTaskName, Assert.ThrowsException<ValueMissingException>(
                () => Parse(argTask)).Message);
        }

        private static OspreyConfig ParseInline(OspreyArgument arg, object value)
        {
            return OspreyCommandArgs.ParseArgs(new[] { InlineToken(arg, value) });
        }

        /// <summary>The single-token <c>--name=value</c> spelling of an argument and its value.</summary>
        private static string InlineToken(OspreyArgument arg, object value)
        {
            return string.Format(CultureInfo.InvariantCulture, @"{0}={1}", arg.ArgumentText, value);
        }

        [TestMethod]
        public void TestVariadicInputAccumulates()
        {
            // -i consumes the run of non-flag tokens and stops at the next flag.
            var config = Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML", @"b.mzML", OspreyCommandArgs.ARG_THREADS + 2);
            CollectionAssert.AreEqual(new[] { @"a.mzML", @"b.mzML" }, config.InputFiles.ToArray());
            Assert.AreEqual(2, config.NThreads);
        }

        [TestMethod]
        public void TestShortAliasEqualsLongForm()
        {
            CollectionAssert.AreEqual(
                Parse(OspreyCommandArgs.ARG_INPUT.ShortArgumentText, @"a.mzML").InputFiles.ToArray(),
                Parse(OspreyCommandArgs.ARG_INPUT + @"a.mzML").InputFiles.ToArray());
            Assert.AreEqual(
                Parse(OspreyCommandArgs.ARG_LIBRARY.ShortArgumentText, @"ref.blib").LibrarySource.Path,
                Parse(OspreyCommandArgs.ARG_LIBRARY + @"ref.blib").LibrarySource.Path);
            Assert.AreEqual(
                Parse(OspreyCommandArgs.ARG_OUTPUT.ShortArgumentText, @"out.blib").OutputBlib,
                Parse(OspreyCommandArgs.ARG_OUTPUT + @"out.blib").OutputBlib);
        }

        [TestMethod]
        public void TestEveryArgIsGroupedAndDescribed()
        {
            // Drift killer: every argument DECLARED on OspreyCommandArgs (every static
            // OspreyArgument field, whether or not anything lists it) belongs to exactly one help
            // group, and every non-internal one has usage text in OspreyCommandArgUsage.resx under
            // the key derived from its name. AllArguments is built FROM the groups, so it cannot
            // see an argument that was declared and never grouped - hence the reflection.
            var groups = OspreyCommandArgs.UsageBlocks.OfType<ArgumentGroup<OspreyCommandArgs>>().ToList();

            var seen = new Dictionary<string, int>();
            foreach (var group in groups)
                foreach (var arg in group.Args)
                {
                    seen.TryGetValue(arg.Name, out int count);
                    seen[arg.Name] = count + 1;
                }

            var declared = typeof(OspreyCommandArgs)
                .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(f => typeof(OspreyArgument).IsAssignableFrom(f.FieldType))
                .Select(f => (OspreyArgument) f.GetValue(null))
                .ToList();
            // The hosted CarafeSharp declarations are listed, not declared one by one: they are
            // counted against CarafeSharp's lists, and described by CarafeSharp's text.
            var hosted = OspreyCommandArgs.HostedArguments.ToList();
            Assert.AreEqual(OspreyCommandArgs.AllArguments.Count(a => !a.IsHosted), declared.Count,
                @"Every declared argument must be in a help group");
            Assert.AreEqual(CarafeCommandLine.HostedDigestArguments.Count + CarafeCommandLine.HostedPredictionArguments.Count +
                            CarafeCommandLine.HostedTrainingArguments.Count, hosted.Count);
            Assert.AreEqual(hosted.Count, OspreyCommandArgs.AllArguments.Count(a => a.IsHosted));
            foreach (var arg in hosted)
            {
                seen.TryGetValue(arg.Name, out int groupCount);
                Assert.AreEqual(1, groupCount, string.Format(@"Hosted argument {0} must be in exactly one group", arg.Name));
                Assert.IsNull(OspreyCommandArgUsage.ResourceManager.GetString(OspreyCommandArgs.UsageKey(arg.Name)),
                    string.Format(@"Hosted argument {0} is described by CarafeSharp, not OspreyCommandArgUsage.resx", arg.Name));
                Assert.AreEqual(CarafeCommandLine.GetUsageText(arg.Name), ArgUsage.Provider.GetDescription(arg.Name), arg.Name);
                Assert.IsFalse(string.IsNullOrEmpty(ArgUsage.Provider.GetDescription(arg.Name)), arg.Name);
                Assert.IsFalse(declared.Any(d => d.Name == arg.Name), string.Format(@"{0} is both Osprey's and CarafeSharp's", arg.Name));
            }

            var usageKeys = new HashSet<string>();
            foreach (var arg in declared)
            {
                seen.TryGetValue(arg.Name, out int groupCount);
                Assert.AreEqual(1, groupCount, string.Format(@"Argument {0} must be in exactly one group", arg.Name));
                // An internal argument (--culture) is never shown in help, so it has no text to drift.
                if (arg.InternalUse)
                    continue;
                string key = OspreyCommandArgs.UsageKey(arg.Name);
                usageKeys.Add(key);
                Assert.IsFalse(string.IsNullOrEmpty(OspreyCommandArgUsage.ResourceManager.GetString(key)),
                    string.Format(@"Argument {0} has no usage text {1} in OspreyCommandArgUsage.resx", arg.Name, key));
                // Formats with the argument's DescriptionArgs, so a placeholder with no value throws here.
                string description = ArgUsage.Provider.GetDescription(arg.Name);
                Assert.IsFalse(string.IsNullOrEmpty(description),
                    string.Format(@"Argument {0} has no description", arg.Name));
            }

            // Code below the executable spells argument text from OspreyArgNames, whose names the
            // declarations use; the prefix is the one thing that could still differ.
            Assert.AreEqual(OspreyCommandArgs.ARG_TASK.ArgumentText, OspreyArgNames.Text(OspreyArgNames.TASK));

            // A property's label is under its usage key with the property suffix, for every one
            // of Osprey's own arguments that is a property (a hosted one is labeled by CarafeSharp).
            var propertyKeys = new HashSet<string>();
            foreach (var arg in declared.Where(a => a.PropertyName != null))
            {
                string key = OspreyCommandArgs.UsageKey(arg.Name) + CarafeCommandLine.PROPERTY_SUFFIX;
                propertyKeys.Add(key);
                Assert.IsFalse(string.IsNullOrEmpty(OspreyCommandArgUsage.ResourceManager.GetString(key)),
                    string.Format(@"Property {0} has no label {1} in OspreyCommandArgUsage.resx", arg.Name, key));
                Assert.AreEqual(OspreyCommandArgUsage.ResourceManager.GetString(key), arg.PropertyName());
            }

            // And no orphans: every usage string belongs to a declared, non-internal argument, and
            // every label to a property.
            var resourceSet = OspreyCommandArgUsage.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, true);
            Assert.IsNotNull(resourceSet);
            foreach (DictionaryEntry entry in resourceSet)
            {
                string key = (string) entry.Key;
                bool isLabel = key.EndsWith(CarafeCommandLine.PROPERTY_SUFFIX);
                Assert.IsTrue(isLabel ? propertyKeys.Contains(key) : usageKeys.Contains(key),
                    string.Format(@"OspreyCommandArgUsage.resx key {0} matches no argument", key));
            }
        }

        /// <summary>
        /// The properties a host builds its settings page from (<c>--help properties</c>): every
        /// argument that is a setting of a run is one, with a label, a description, a scope and a
        /// type, a default that is one of a list's values or a number within its range, and the
        /// arguments that are not settings - inputs, outputs, commands, internal switches - are
        /// exactly the ones listed here, so a new argument must be declared one or the other.
        /// </summary>
        [TestMethod]
        public void TestPropertiesExport()
        {
            var notProperties = new[]
            {
                OspreyArgNames.INPUT, @"input-list", OspreyArgNames.LIBRARY, OspreyArgNames.OUTPUT, @"work-dir",
                OspreyArgNames.OUTPUT_DIR, @"export-library", OspreyArgNames.FASTA, OspreyArgNames.PRECURSORS,
                OspreyArgNames.TRAINING_INPUT, OspreyArgNames.TRAINING_INPUT_LIST, OspreyArgNames.MODEL,
                OspreyArgNames.TORCH_RUNTIMES, OspreyArgNames.INSTALL_CUDA_RUNTIME, OspreyArgNames.ENTRAPMENT,
                OspreyArgNames.ENTRAPMENT_FASTA, OspreyArgNames.ENTRAPMENT_IN_TARGETS, OspreyArgNames.TASK, OspreyArgNames.TRAINING_SEARCH,
                OspreyArgNames.TASK_FILES, @"timestamp", @"memstamp", @"diskstamp", @"log-file", @"help", @"help-env", @"version", @"culture",
                OspreyArgNames.CHECK_FOR_UPDATES, OspreyArgNames.UPDATE, OspreyArgNames.UPDATE_NOTICE,
                // Developer options and outputs a user of a host's settings page has no use for
                OspreyArgNames.DECOY_PAIRING_MANIFEST, OspreyArgNames.TRAINING_EXPORT, @"training-export-claimant-q",
                @"training-export-xics", @"perf-stats", OspreyArgNames.KEEP_SCORES_PARQUET,
                // CarafeSharp's, hosted: the training seed
                CarafeCommandLine.ARG_SEED.Name,
            };
            var all = OspreyCommandArgs.AllArguments.ToList();
            CollectionAssert.AreEquivalent(notProperties, all.Where(a => a.PropertyName == null).Select(a => a.Name).ToList(),
                @"An argument is a setting (Scope) or is listed here as none");
            var properties = all.Where(a => a.PropertyName != null).ToList();
            Assert.IsTrue(properties.All(a => a.Scope.HasValue));
            // A hosted argument that is a setting is labeled by CarafeSharp, and one that is not has no label there
            foreach (var arg in all.Where(a => a.IsHosted))
                Assert.AreEqual(CarafeCommandLine.GetPropertyName(arg.Name), arg.PropertyName?.Invoke(), arg.Name);

            string json;
            using (var writer = new StringWriter())
            {
                OspreyCommandArgs.PrintUsage(OspreyProperties.HELP_FORMAT, writer);
                json = writer.ToString();
            }
            Assert.AreEqual(OspreyProperties.Generate(), json);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            Assert.AreEqual(@"Osprey", root.GetProperty(OspreyProperties.FIELD_TOOL).GetString());
            Assert.AreEqual(OspreyVersion.DisplayVersion, root.GetProperty(OspreyProperties.FIELD_VERSION).GetString());
            var exported = root.GetProperty(OspreyProperties.FIELD_PROPERTIES).EnumerateArray().ToList();
            Assert.AreEqual(properties.Count, exported.Count);
            var types = Enum.GetNames(typeof(ArgumentPropertyType));
            var scopes = Enum.GetNames(typeof(OspreyPropertyScope));
            foreach (var element in exported)
            {
                string name = element.GetProperty(OspreyProperties.FIELD_NAME).GetString();
                var arg = properties.First(a => a.Name == name);
                Assert.IsFalse(string.IsNullOrEmpty(element.GetProperty(OspreyProperties.FIELD_LABEL).GetString()), name);
                Assert.IsFalse(string.IsNullOrEmpty(element.GetProperty(OspreyProperties.FIELD_DESCRIPTION).GetString()), name);
                Assert.IsFalse(string.IsNullOrEmpty(element.GetProperty(OspreyProperties.FIELD_GROUP).GetString()), name);
                CollectionAssert.Contains(scopes, element.GetProperty(OspreyProperties.FIELD_SCOPE).GetString(), name);
                string type = element.GetProperty(OspreyProperties.FIELD_TYPE).GetString();
                CollectionAssert.Contains(types, type, name);
                Assert.AreEqual(arg.EffectivePropertyType.ToString(), type, name);
                bool hasDefault = element.TryGetProperty(OspreyProperties.FIELD_DEFAULT, out var defaultElement);
                string defaultValue = hasDefault ? defaultElement.GetString() : null;
                bool hasValues = element.TryGetProperty(OspreyProperties.FIELD_VALUES, out var valuesElement);
                Assert.AreEqual(type == ArgumentPropertyType.list.ToString(), hasValues, name);
                if (hasValues)
                {
                    var values = valuesElement.EnumerateArray().Select(v => v.GetString()).ToList();
                    CollectionAssert.AreEqual(arg.Values, values, name);
                    if (hasDefault)
                        CollectionAssert.Contains(values, defaultValue, name);
                }
                bool hasMin = element.TryGetProperty(OspreyProperties.FIELD_MIN, out var minElement);
                bool hasMax = element.TryGetProperty(OspreyProperties.FIELD_MAX, out var maxElement);
                bool isNumber = type == ArgumentPropertyType.number.ToString() || type == ArgumentPropertyType.integer.ToString();
                Assert.IsTrue(isNumber || !(hasMin || hasMax), name + @": a range needs a number");
                if (isNumber && hasDefault)
                {
                    Assert.IsTrue(double.TryParse(defaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double d), name);
                    Assert.IsTrue(!hasMin || d >= minElement.GetDouble(), name);
                    Assert.IsTrue(!hasMax || d <= maxElement.GetDouble(), name);
                }
                if (type == ArgumentPropertyType.flag.ToString())
                    Assert.IsFalse(hasDefault, name + @": a flag has no default to name");
                Assert.AreEqual(arg.OptionalValue, element.TryGetProperty(OspreyProperties.FIELD_OPTIONAL, out _), name);
            }
            // The export follows the UI culture: a translated language keeps every label (English
            // until translated, since the resources fall back), and the culture is recorded.
            using (new CultureScope(CultureInfo.GetCultureInfo(@"ja")))
            {
                using var jaDocument = JsonDocument.Parse(OspreyProperties.Generate());
                Assert.AreEqual(@"ja", jaDocument.RootElement.GetProperty(OspreyProperties.FIELD_CULTURE).GetString());
                Assert.AreEqual(exported.Count, jaDocument.RootElement.GetProperty(OspreyProperties.FIELD_PROPERTIES).GetArrayLength());
            }
        }

        /// <summary>
        /// The help is laid out to the width of the terminal it is shown in, and to the
        /// default width anywhere else or in a terminal too narrow for its tables.
        /// </summary>
        [TestMethod]
        public void TestHelpWidth()
        {
            Assert.AreEqual(OspreyCommandArgs.DEFAULT_USAGE_WIDTH, OspreyCommandArgs.GetUsageWidth(null));
            Assert.AreEqual(119, OspreyCommandArgs.GetUsageWidth(120));
            Assert.AreEqual(OspreyCommandArgs.DEFAULT_USAGE_WIDTH, OspreyCommandArgs.GetUsageWidth(OspreyCommandArgs.MIN_USAGE_WIDTH));

            const int wide = 119;
            int MaxLineLength(string usage) => usage.Split('\n').Max(line => line.TrimEnd('\r').Length);
            int defaultLength = MaxLineLength(OspreyCommandArgs.BuildUsage(null, OspreyCommandArgs.DEFAULT_USAGE_WIDTH));
            int wideLength = MaxLineLength(OspreyCommandArgs.BuildUsage(null, wide));
            Assert.IsTrue(defaultLength <= OspreyCommandArgs.DEFAULT_USAGE_WIDTH, defaultLength.ToString());
            Assert.IsTrue(wideLength > OspreyCommandArgs.DEFAULT_USAGE_WIDTH && wideLength <= wide, wideLength.ToString());
        }

        [TestMethod]
        public void TestHelpRendering()
        {
            // Default (no format): unicode tables, like Skyline. Every group title and a
            // representative arg present, and box-drawing borders (not lower-128 ascii).
            string defaultHelp = OspreyCommandArgs.BuildUsage(null);
            foreach (var title in new[] { OspreyResources.OspreyCommandArgs_Group_General_IO,
                OspreyResources.OspreyCommandArgs_Group_Scoring_Tolerance, OspreyResources.OspreyCommandArgs_Group_FDR_Protein_Inference,
                OspreyResources.OspreyCommandArgs_Group_Decoys, OspreyResources.OspreyCommandArgs_Group_Performance,
                OspreyResources.OspreyCommandArgs_Group_Distributed_HPC, OspreyResources.OspreyCommandArgs_Group_Logging,
                OspreyResources.OspreyCommandArgs_Group_Diagnostics_Info })
                StringAssert.Contains(defaultHelp, title);
            StringAssert.Contains(defaultHelp, OspreyCommandArgs.ARG_INPUT.ArgumentText);
            StringAssert.Contains(defaultHelp, OspreyCommandArgs.ARG_PARALLEL_FILES.ArgumentText);
            StringAssert.Contains(defaultHelp, OspreyCommandArgs.ARG_TIMESTAMP.ArgumentText);
            StringAssert.Contains(defaultHelp, OspreyCommandArgs.ARG_HELP.ArgumentText);
            StringAssert.Contains(defaultHelp, ArgUsage.Provider.ArgumentHeader);
            Assert.IsTrue(defaultHelp.Contains('│') || defaultHelp.Contains('─'),
                @"default help should use unicode box-drawing borders");

            // "unicode" is an explicit alias for the default.
            Assert.AreEqual(defaultHelp, OspreyCommandArgs.BuildUsage(@"unicode"));

            // ascii on request: lower-128 borders only (no box-drawing).
            string ascii = OspreyCommandArgs.BuildUsage(@"ascii");
            StringAssert.Contains(ascii, OspreyCommandArgs.ARG_INPUT.ArgumentText);
            Assert.IsTrue(ascii.Contains('+'), @"ascii help should use '+' corner borders");
            Assert.IsFalse(ascii.Contains('│') || ascii.Contains('─'),
                @"ascii help must not contain unicode box-drawing characters");

            // sections: one section title per line, nothing else.
            string sections = OspreyCommandArgs.BuildUsage(@"sections");
            foreach (var title in new[] { OspreyResources.OspreyCommandArgs_Group_General_IO, OspreyResources.OspreyCommandArgs_Group_Diagnostics_Info })
                StringAssert.Contains(sections, title);
            Assert.IsFalse(sections.Contains(OspreyCommandArgs.ARG_INPUT.ArgumentText), @"sections should list titles only");

            // section filter: only the matching group.
            string filtered = OspreyCommandArgs.BuildUsage(OspreyResources.OspreyCommandArgs_Group_Decoys);
            StringAssert.Contains(filtered, OspreyCommandArgs.ARG_DECOY_PAIRING_MANIFEST.ArgumentText);
            Assert.IsFalse(filtered.Contains(OspreyCommandArgs.ARG_RUN_FDR.ArgumentText), @"section filter should show only the matched group");
            // The enzyme and modification tables come with the digest section that refers to them.
            string digest = OspreyCommandArgs.BuildUsage(OspreyResources.OspreyCommandArgs_Group_Library_Digest);
            StringAssert.Contains(digest, EnzymeTable.All.Last().Name);
            StringAssert.Contains(digest, CarafeModification.TopModifications.Last().Name);

            // unknown section: a helpful message, no crash.
            Assert.AreEqual(string.Format(OspreyResources.OspreyCommandArgs_BuildUsage_No_help_section_matching___0___found__Use__1__to_list_available_sections_,
                    @"NoSuchSection", OspreyCommandArgs.ARG_HELP.ArgumentText + @" sections") + Environment.NewLine,
                OspreyCommandArgs.BuildUsage(@"NoSuchSection"));

            // Japanese and Chinese: a CJK character fills two console columns, so every line must fit
            // the table width in display columns, and a flag inside CJK text (which has no spaces to
            // break at) must never be split across lines, where a user copying it gets a broken one.
            foreach (var language in new[] { @"ja", @"zh-Hans" })
            {
                string localized;
                using (new CultureScope(CultureInfo.GetCultureInfo(language)))
                    localized = OspreyCommandArgs.BuildUsage(null);
                foreach (var line in localized.Split('\n').Select(l => l.TrimEnd('\r')))
                {
                    Assert.IsTrue(ConsoleTable.DisplayWidth(line) <= HELP_WIDTH,
                        string.Format(@"{0} help line is {1} columns wide: {2}", language, ConsoleTable.DisplayWidth(line), line));
                }
                foreach (var arg in OspreyCommandArgs.AllArguments.Where(a => !a.InternalUse))
                    StringAssert.Contains(localized, arg.ArgumentText, language);
            }

            // html: well-formed-ish document with a table.
            string html = OspreyCommandArgs.GenerateUsageHtml();
            StringAssert.Contains(html, @"<html>");
            StringAssert.Contains(html, @"<table>");
            StringAssert.Contains(html, @"</html>");
        }

        /// <summary>
        /// The published command-line usage page is generated from the argument declarations, so it
        /// can never silently drift from the code. This regenerates it and compares it
        /// (line-ending agnostic) against the committed copy under
        /// <c>Documentation/Help/en/CommandLine.html</c>. The test is self-updating: when they
        /// differ it overwrites the committed file with the freshly generated content and then
        /// fails, so the fix is simply to review and commit the regenerated file. (CI fails the same
        /// way, flagging an argument or generated-prose change that was not regenerated.) As in
        /// Skyline's Documentation/Help, there is one page per shipped language: en, ja, zh-Hans.
        /// </summary>
        [TestMethod]
        public void TestCommandLineHelpDocumentation()
        {
            // Each page is generated in its own language, whatever culture the suite runs in.
            var rewritten = new List<string>();
            foreach (var language in new[] { @"en", @"ja", @"zh-Hans" })
            {
                string path = UpdateHelpPage(language);
                if (path != null)
                    rewritten.Add(path);
            }
            // Out of date (or missing): the pages were rewritten; fail so the developer reviews and
            // commits them. Re-running after the commit passes.
            Assert.AreEqual(0, rewritten.Count,
                @"Command-line help pages were out of date or missing and were regenerated; review and commit: " +
                string.Join(@", ", rewritten));
        }

        /// <summary>
        /// Regenerates Documentation/Help/&lt;language&gt;/CommandLine.html when its content differs
        /// from the committed page, returning its path, or null when it is up to date.
        /// </summary>
        private static string UpdateHelpPage(string language)
        {
            string generated;
            using (new CultureScope(CultureInfo.GetCultureInfo(language)))
            {
                generated = OspreyCommandArgs.GenerateUsageHtml();
            }
            string committedPath = Path.Combine(FindOspreySourceRoot(),
                @"Documentation", @"Help", language, @"CommandLine.html");

            // Compare EOL-agnostically: GenerateUsageHtml builds with Environment.NewLine, which
            // differs between the Windows (net472) and Linux (net8.0) test runs, and git may rewrite
            // the file's line endings on checkout. A content (not byte) match is what we care about,
            // and it keeps a pure EOL difference from triggering a spurious rewrite.
            string committed = File.Exists(committedPath) ? File.ReadAllText(committedPath) : null;
            if (committed != null && NormalizeEol(committed) == NormalizeEol(generated))
                return null;

            string committedDir = Path.GetDirectoryName(committedPath);
            if (!string.IsNullOrEmpty(committedDir))
                Directory.CreateDirectory(committedDir);
            File.WriteAllText(committedPath, generated);
            return committedPath;
        }

        private static string NormalizeEol(string s)
        {
            return s.Replace("\r\n", "\n").Replace("\r", "\n");
        }

        /// <summary>
        /// Walk up from the test assembly to the Osprey source root (the
        /// <c>Osprey.sln</c>-bearing directory). Mirrors CodeInspectionTest.
        /// </summary>
        private static string FindOspreySourceRoot()
        {
            string dir = Path.GetDirectoryName(typeof(OspreyCommandArgsTests).Assembly.Location);
            while (!string.IsNullOrEmpty(dir))
            {
                if (Directory.Exists(Path.Combine(dir, @"Osprey")) &&
                    Directory.Exists(Path.Combine(dir, @"Osprey.Test")) &&
                    File.Exists(Path.Combine(dir, @"Osprey.sln")))
                {
                    return dir;
                }
                dir = Path.GetDirectoryName(dir);
            }
            throw new InvalidOperationException(
                @"Could not locate Osprey source root from test assembly location.");
        }

        /// <summary>
        /// Checks the request each per-file stage resolves from, in stage order (caching,
        /// scoring, re-scoring): its mode, explicit count, and the argument that decided it.
        /// </summary>
        private static void AssertStageRequests(OspreyConfig config,
            params (FileParallelismMode Mode, int Count, string ArgName)[] expectedByStage)
        {
            var stages = new[] { FileStage.Caching, FileStage.Scoring, FileStage.Rescoring };
            Assert.AreEqual(stages.Length, expectedByStage.Length);
            for (int i = 0; i < stages.Length; i++)
            {
                var request = config.GetFileParallelism(stages[i], out string argName);
                string stageText = stages[i].ToString();
                Assert.AreEqual(expectedByStage[i].Mode, request.Mode, stageText);
                Assert.AreEqual(expectedByStage[i].Count, request.Count, stageText);
                Assert.AreEqual(expectedByStage[i].ArgName, argName, stageText);
            }
        }
    }
}
