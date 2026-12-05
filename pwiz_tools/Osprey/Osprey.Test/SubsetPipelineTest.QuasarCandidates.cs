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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.BiblioSpec.IO;
using pwiz.CarafeSharp.Proteome;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// The one command over Quasar's candidate file (.qsr) in place of a FASTA: the same phases as a
    /// tuned FASTA run - the training library (the candidates but the entrapment ones), the tuning
    /// runs' search, the tuning, the library from the tuned models, the output's search - each
    /// current on a second run, and a library phase run alone as a cluster node runs it.
    /// </summary>
    public partial class SubsetPipelineTest
    {
        private const string CANDIDATES_FILE = @"subset-candidates" + QuasarCandidates.EXT;

        [TestMethod, DoNotParallelize]
        public void TestSubsetQuasarCandidatesTuned()
        {
            var inputs = DataInputs().ToArray();
            var candidates = WriteSubsetCandidates(out string candidatesPath);
            int pairs = candidates.Rows.Count / 2;
            int entrapmentPairs = candidates.Rows.Count(r => r.Entrapment && !r.Decoy);
            Assert.IsTrue(entrapmentPairs > 0 && entrapmentPairs < pairs);

            string workDir = CreateDir(@"quasar-candidates-tuned");
            var products = new TunedProducts(workDir);
            // What runs is checked, not what passes (see ReportAllArgs)
            var args = CandidateArgs(candidatesPath, workDir, inputs).Concat(ReportAllArgs()).ToArray();
            using (ShortFineTune())
            {
                // Cold: every phase runs, as a tuned FASTA run's do.
                string log = RunOsprey(args, Verifier(false));
                AssertTunedPhases(log, Array.Empty<string>(), TUNING_PHASES, false, true);
                // The training library holds the candidates but the entrapment pairs, the library
                // every pair, each paired as the file pairs it (a DecoyPairs row per member).
                Assert.AreEqual(2 * (pairs - entrapmentPairs), BlibComparer.CountWhere(products.TrainingLibrary, @"DecoyPairs", @"1 = 1"));
                Assert.AreEqual(2 * pairs, BlibComparer.CountWhere(products.Library, @"DecoyPairs", @"1 = 1"));
                Assert.AreEqual(inputs.Length, BlibComparer.CountRows(products.Output, @"SpectrumSourceFiles"));
                Assert.IsTrue(File.Exists(products.Model), products.Model);

                // Warm: every phase is current, both searches included.
                var before = products.Hashes();
                string warm = RunOsprey(args, Verifier(false));
                AssertTunedPhases(warm, TUNING_PHASES, Array.Empty<string>(), true, false);
                CollectionAssert.AreEqual(before, products.Hashes());

                // A library phase as a cluster node runs it: that phase alone, and its files named
                // to a --task-files query, the candidate file among them.
                string nodeDir = CreateDir(@"quasar-candidates-node");
                var nodeArgs = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, LibraryBuildWorkflow.PREDICT_TRAINING_LIBRARY_TASK }
                    .Concat(CandidateArgs(candidatesPath, nodeDir, inputs)).ToArray();
                string query = RunOsprey(nodeArgs.Concat(new[] { OspreyCommandArgs.ARG_TASK_FILES.ArgumentText }).ToArray(), Verifier(false));
                StringAssert.Contains(query, candidatesPath);
                string node = RunOsprey(nodeArgs, Verifier(false));
                CollectionAssert.AreEqual(new[] { LibraryBuildWorkflow.PREDICT_TRAINING_LIBRARY_TASK }, TaskNames(node, @"starting"), node);
                Assert.AreEqual(2 * (pairs - entrapmentPairs), BlibComparer.CountWhere(new TunedProducts(nodeDir).TrainingLibrary, @"DecoyPairs", @"1 = 1"));
            }
        }

        /// <summary>
        /// With <c>--ccs</c> the candidates' library keeps the CCS the prediction made: every
        /// target and decoy of the paired library has its 1/K0 and CCS, not the zeros of a library
        /// predicted without it.
        /// </summary>
        [TestMethod, DoNotParallelize]
        public void TestSubsetQuasarCandidatesCcs()
        {
            var inputs = DataInputs().ToArray();
            var candidates = WriteSubsetCandidates(out string candidatesPath);
            int trainingPairs = candidates.Rows.Count(r => !r.Entrapment && !r.Decoy);
            string workDir = CreateDir(@"quasar-candidates-ccs");
            var args = new[] { OspreyCommandArgs.ARG_TASK.ArgumentText, LibraryBuildWorkflow.PREDICT_TRAINING_LIBRARY_TASK }
                .Concat(CandidateArgs(candidatesPath, workDir, inputs))
                .Concat(new[] { CarafeCommandLine.ARG_CCS.ArgumentText }).ToArray();
            RunOsprey(args, Verifier(false));
            string library = new TunedProducts(workDir).TrainingLibrary;
            Assert.AreEqual(2 * trainingPairs, BlibComparer.CountRows(library, @"RefSpectra"));
            Assert.AreEqual(2 * trainingPairs, BlibComparer.CountWhere(library, @"RefSpectra",
                @"ionMobilityType = " + BlibWriter.ION_MOBILITY_TYPE_INVERSE_K0 +
                @" AND ionMobility > 0.4 AND ionMobility < 2.0 AND collisionalCrossSectionSqA > 200"));
        }

        /// <summary>
        /// The one command over a candidate file: the inputs, the candidates in place of a FASTA and
        /// its digest options, every input a tuning run.
        /// </summary>
        private IEnumerable<string> CandidateArgs(string candidatesPath, string workDir, IEnumerable<string> inputs)
        {
            var inputList = inputs.ToList();
            return InputArgs(inputList).Concat(new[]
            {
                OspreyCommandArgs.ARG_PRECURSORS.ArgumentText, candidatesPath,
                OspreyCommandArgs.ARG_OUTPUT.ArgumentText, Path.Combine(workDir, BLIB_FILE),
                OspreyCommandArgs.ARG_WORK_DIR.ArgumentText, workDir,
                OspreyCommandArgs.ARG_DEVICE.ArgumentText, @"cpu",
                OspreyCommandArgs.ARG_TRAINING_INPUT.ArgumentText
            }).Concat(inputList).Concat(CommonArgs());
        }

        /// <summary>
        /// A candidate file of the subset library's targets as Quasar writes one: each target, at
        /// charge 2 and 3, with its pseudo-reversed decoy (first and last residues kept, the
        /// modifications moving with their residues), and every eighth pair an entrapment one. Both
        /// charges, so the tuning runs' search, at its fixed 1%, has more than the subset library's
        /// few hundred targets: with them alone it sits at the 100-target floor of a 1% q and passes nothing.
        /// </summary>
        private QuasarCandidates WriteSubsetCandidates(out string path)
        {
            var targets = LibraryLoader.Load(new OspreyConfig
            {
                LibrarySource = LibrarySource.FromPath(Path.Combine(_dataDir, LIBRARY_FILE)),
                FragmentTolerance = FragmentToleranceConfig.UnitResolution(0.5),
            }, null, null).Where(e => !e.IsDecoy && e.Sequence.Length > 3).ToList();
            var rows = new List<QuasarCandidate>();
            var seen = new HashSet<string>();
            foreach (var target in targets.SelectMany(t => new[] { 2, 3 }.Select(z => (Entry: t, Charge: z))))
            {
                var masses = new double[target.Entry.Sequence.Length];
                foreach (var mod in target.Entry.Modifications)
                    masses[mod.Position] += mod.MassDelta;
                if (masses.Any(m => m != 0 && ModName(m) == null) || !seen.Add(target.Entry.ModifiedSequence + @"/" + target.Charge))
                    continue;
                var residues = target.Entry.Sequence.ToCharArray();
                var decoyMasses = (double[])masses.Clone();
                Array.Reverse(residues, 1, residues.Length - 2);
                Array.Reverse(decoyMasses, 1, decoyMasses.Length - 2);
                int pair = rows.Count / 2 + 1;
                bool entrapment = pair % 8 == 0;
                string protein = (entrapment ? @"ENTRAP_" : string.Empty) + string.Join(@";", target.Entry.ProteinIds);
                rows.Add(CandidateRow(pair, false, entrapment, target.Entry.Sequence, masses, target.Charge, protein));
                rows.Add(CandidateRow(pair, true, entrapment, new string(residues), decoyMasses, target.Charge, @"decoy_" + protein));
            }
            var candidates = new QuasarCandidates(Array.Empty<string>(),
                new Dictionary<string, string> { { QuasarCandidates.KEY_DECOY_PREFIX, @"decoy_" } }, rows);
            path = Path.Combine(_testDir, CANDIDATES_FILE);
            candidates.Write(path);
            return candidates;
        }

        private static QuasarCandidate CandidateRow(int pair, bool decoy, bool entrapment, string sequence, double[] masses, int charge, string proteins)
        {
            var sites = Enumerable.Range(0, masses.Length).Where(i => masses[i] != 0).ToList();
            return new QuasarCandidate
            {
                Pair = pair,
                Decoy = decoy,
                Entrapment = entrapment,
                Sequence = sequence,
                Mods = string.Join(@";", sites.Select(i => ModName(masses[i]) + sequence[i])),
                ModSites = string.Join(@";", sites.Select(i => (i + 1).ToString(CultureInfo.InvariantCulture))),
                ModMasses = string.Join(@";", sites.Select(i => masses[i].ToString(@"R", CultureInfo.InvariantCulture))),
                Charge = charge,
                Proteins = proteins,
                Specificity = PeptideSpecificity.full
            };
        }

        /// <summary>The alphabase name of a modification, without its residue; null for one the test does not name.</summary>
        private static string ModName(double mass)
        {
            if (Math.Abs(mass - 57.02146) < 0.01)
                return @"Carbamidomethyl@";
            if (Math.Abs(mass - 15.99491) < 0.01)
                return @"Oxidation@";
            return null;
        }
    }
}
