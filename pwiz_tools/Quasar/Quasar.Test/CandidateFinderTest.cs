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
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;
using pwiz.Quasar.Candidates;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The candidate file: peptide forms and their Quasar decoys, the label-symmetric pair
    /// selection, several runs' candidates merged into one .qsr, and a synthetic run end to end.
    /// </summary>
    [TestClass]
    public class CandidateFinderTest
    {
        [TestMethod]
        public void TestPeptideForms()
        {
            var form = Form(@"PEPTMIDEK", 2, (4, 15.9949));
            Assert.AreEqual(@"PEPTM[+15.99]IDEK/2", form.Key);
            // Quasar's decoy keeps the first and last residues and reverses the rest with their modifications.
            var decoy = form.Reverse();
            Assert.AreEqual(@"PEDIM[+15.99]TPEK/2", decoy.Key);
            Assert.AreEqual(form.Key, decoy.Reverse().Key);
            Assert.AreEqual(@"PEPTMLDEK", form.FoldedSequence.Replace('I', 'L'));
            Assert.IsTrue(form.TryGetAlphabaseMods(out string names, out string sites));
            Assert.AreEqual(@"Oxidation@M", names);
            Assert.AreEqual(@"5", sites);
            // A negative mass is not the positive modification of the same size: it has no name
            Assert.IsFalse(Form(@"PEPTMIDEK", 2, (4, -15.9949)).TryGetAlphabaseMods(out _, out _));
            // The key of a library entry is the form's: zero-based modification positions.
            var entry = new LibraryEntry(1, form.Sequence, form.ModifiedSequence(), (byte)form.Charge, 500.0, 10.0)
            {
                Modifications = form.ToOspreyModifications()
            };
            Assert.AreEqual(form.Key, PeptideForm.FromLibraryEntry(entry).Key);
        }

        /// <summary>
        /// A pair enters when either member is a candidate (target only, decoy only, or both); its
        /// bounds come from the best-hyperscore candidate of either member; a pair whose decoy is a
        /// target peptide, or whose target has no protein, is dropped.
        /// </summary>
        [TestMethod]
        public void TestPairSelection()
        {
            var selector = new PairSelector();
            var targetOnly = Form(@"AAGLVKR", 2);
            var decoyOnlyTarget = Form(@"CCDEFGK", 2);
            var bothTarget = Form(@"MNPQRSK", 3);
            var colliding = Form(@"ASDFGHK", 2);
            selector.Add(targetOnly, false, new[] { @"P1" }, new[] { Hit(10, 0, false) });
            selector.Add(decoyOnlyTarget.Reverse(), true, new[] { @"P2" }, new[] { Hit(12, 1, true), Hit(3, 4, true) });
            selector.Add(bothTarget, false, new[] { @"P3" }, new[] { Hit(5, 2, false) });
            selector.Add(bothTarget.Reverse(), true, new[] { @"P3" }, new[] { Hit(9, 3, true) });
            selector.Add(colliding, false, new[] { @"P4" }, new[] { Hit(20, 0, false) });
            selector.Add(Form(@"WWWWWWK", 2), false, Array.Empty<string>(), new[] { Hit(20, 0, false) });
            var targetPeptides = new HashSet<string> { targetOnly.FoldedSequence, colliding.Reverse().FoldedSequence };
            var pairs = selector.Select(i => new CandidateBounds(10 + i, 9.9 + i, 10.1 + i), targetPeptides, out var counts);

            Assert.AreEqual(5, counts.Pairs);
            Assert.AreEqual(1, counts.Collisions);
            Assert.AreEqual(1, counts.NoProtein);
            Assert.AreEqual(3, pairs.Count);
            var byTarget = pairs.ToDictionary(p => p.Target.Key);
            var pair = byTarget[targetOnly.Key];
            Assert.IsTrue(pair.TargetCandidate && !pair.DecoyCandidate);
            Assert.AreEqual(targetOnly.Reverse().Key, pair.Decoy.Key);
            Assert.AreEqual(10.0, pair.Bounds.Single().Apex);
            pair = byTarget[decoyOnlyTarget.Key];
            Assert.IsTrue(!pair.TargetCandidate && pair.DecoyCandidate);
            Assert.AreEqual(11.0, pair.Bounds.Single().Apex);
            // Both members candidates: the decoy's better hit sets the bounds the target shares.
            pair = byTarget[bothTarget.Key];
            Assert.IsTrue(pair.TargetCandidate && pair.DecoyCandidate);
            Assert.AreEqual(9.0, pair.BestHyperscore);
            Assert.IsTrue(pair.Hits[0].Decoy);
            Assert.AreEqual(13.0, pair.Bounds.Single().Apex);
        }

        /// <summary>
        /// Several runs' candidates into one file, merged by target: a target in two runs is one
        /// pair with both runs' proteins and the most specific specificity, which its decoy shares;
        /// decoys carry the decoy prefix on their proteins; a pair whose every protein is
        /// entrapment is flagged; the runs are recorded in the footer.
        /// </summary>
        [TestMethod]
        public void TestCandidateFileFromRuns()
        {
            using (var folder = new FileIoTempDir())
            {
                var shared = Form(@"ELVISLIVESK", 2, (3, 15.9949));
                shared.Specificity = PeptideSpecificity.c_term_only;
                var sharedFull = Form(@"ELVISLIVESK", 2, (3, 15.9949));
                var only = Form(@"PEPTIDEK", 2);
                only.Specificity = PeptideSpecificity.n_term_only;
                var runs = new List<(string Source, IReadOnlyList<CandidatePair> Pairs)>
                {
                    (folder.File(@"gpf1.raw"), new[] { Pair(shared, @"P1"), Pair(only, @"P2") }),
                    (folder.File(@"gpf2.raw"), new[] { Pair(sharedFull, @"P3") }),
                    (folder.File(@"gpf3.raw"), new[] { Pair(Form(@"ACDEFGHK", 2), CandidateFinder.ENTRAPMENT_PREFIX + @"A1") })
                };
                string path = folder.File(@"gpf" + QuasarCandidates.EXT);
                var log = new List<string>();
                new CandidateFinder(new CandidateSettings(), 2, log.Add).Write(path, runs);
                StringAssert.Contains(log.Single(), @"3 runs");

                var candidates = QuasarCandidates.Read(path);
                Assert.AreEqual(CandidateFinder.DECOY_PREFIX, candidates.DecoyPrefix);
                Assert.AreEqual(6, candidates.Rows.Count);
                var target = candidates.Rows[0];
                var decoy = candidates.Rows[1];
                Assert.AreEqual(1, target.Pair);
                Assert.AreEqual(1, decoy.Pair);
                Assert.IsFalse(target.Decoy);
                Assert.IsTrue(decoy.Decoy);
                Assert.AreEqual(@"ELVISLIVESK", target.Sequence);
                Assert.AreEqual(shared.Reverse().Sequence, decoy.Sequence);
                Assert.AreEqual(@"Oxidation@I", target.Mods);
                Assert.AreEqual(@"4", target.ModSites);
                Assert.AreEqual(@"15.9949", target.ModMasses);
                Assert.AreEqual(@"P1;P3", target.Proteins);
                Assert.AreEqual(CandidateFinder.DECOY_PREFIX + @"P1;" + CandidateFinder.DECOY_PREFIX + @"P3", decoy.Proteins);
                Assert.AreEqual(PeptideSpecificity.full, target.Specificity);
                Assert.AreEqual(PeptideSpecificity.full, decoy.Specificity);
                Assert.AreEqual(@"PEPTIDEK", candidates.Rows[2].Sequence);
                Assert.AreEqual(PeptideSpecificity.n_term_only, candidates.Rows[2].Specificity);
                Assert.AreEqual(PeptideSpecificity.n_term_only, candidates.Rows[3].Specificity);
                CollectionAssert.AreEqual(new[] { false, false, false, false, true, true }, candidates.Rows.Select(r => r.Entrapment).ToArray());
                StringAssert.Contains(candidates.Metadata[CandidateFinder.KEY_SOURCES], @"gpf2.raw");
                Assert.AreEqual(CandidateFinder.ENTRAPMENT_PREFIX, candidates.Metadata[CandidateFinder.KEY_ENTRAPMENT_PREFIX]);
            }
        }

        /// <summary>
        /// The synthetic run through Quasar's command line, with the database built whole and
        /// through the prefilter a protein at a time: each of its peptides is a target candidate of
        /// the .qsr, beside its decoy.
        /// </summary>
        [TestMethod]
        public void TestCandidateFinderSyntheticRun()
        {
            foreach (bool prefilter in new[] { false, true })
            {
                using (var folder = new FileIoTempDir())
                {
                    var synthetic = CreateSyntheticRun();
                    string input = folder.File(@"synthetic.mzML");
                    synthetic.Write(input);
                    string fasta = folder.File(@"synthetic.fasta");
                    File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFK\n>sp|SYN2|SYN2_HUMAN\nQTALVELLKGGGSSSWWWPPPK\n");
                    string config = folder.File(@"search.json");
                    File.WriteAllText(config, SearchConfig(fasta, prefilter));
                    var output = new StringWriter(CultureInfo.InvariantCulture);
                    var log = new StringWriter(CultureInfo.InvariantCulture);
                    int exit = Program.Run(new[] { Program.ARG_INPUT_SHORT, input, Program.ARG_CONFIG_SHORT, config, Program.ARG_THREADS, @"2" },
                        output, log);
                    Assert.AreEqual(Program.EXIT_CODE_SUCCESS, exit, log.ToString());
                    if (prefilter)
                        StringAssert.Contains(log.ToString(), string.Format(QuasarResources.RawScan_Prefilter_chunk, 2, 1, string.Empty, string.Empty, string.Empty).Split(',')[0]);
                    // The candidate file goes beside the input by default.
                    string path = folder.File(@"synthetic" + QuasarCandidates.EXT);
                    Assert.IsTrue(File.Exists(path), log.ToString());
                    var candidates = QuasarCandidates.Read(path);
                    foreach (var peptide in synthetic.Peptides)
                    {
                        var row = candidates.Rows.FirstOrDefault(r => !r.Decoy && r.Sequence == peptide.Sequence && r.Charge == 2);
                        Assert.IsNotNull(row, peptide.Sequence + Environment.NewLine + log);
                        Assert.IsTrue(candidates.Rows.Any(r => r.Decoy && r.Pair == row.Pair), peptide.Sequence);
                    }
                    StringAssert.Contains(candidates.Metadata[CandidateFinder.KEY_SOURCES], @"synthetic.mzML");
                }
            }
        }

        /// <summary>Four peptides in three windows, each its doubly charged precursor eluting in its window.</summary>
        internal static SyntheticRun CreateSyntheticRun()
        {
            return new SyntheticRun(new[] { 463.0, 488.0, 508.0 }, 60,
                new SyntheticRun.Peptide(@"AEFVEVTK", 0, 10.40, @"y4", @"y5", @"y6", @"y7", @"b6", @"b7", @"y7++", @"y6++"),
                new SyntheticRun.Peptide(@"YLYEIAR", 0, 10.50, @"y4", @"y5", @"y6", @"b4", @"b5", @"b6", @"y6++", @"y5++"),
                new SyntheticRun.Peptide(@"DLGEEHFK", 1, 10.45, @"y4", @"y5", @"y6", @"y7", @"b5", @"b6", @"y7++", @"y6++"),
                new SyntheticRun.Peptide(@"QTALVELLK", 2, 10.70, @"y4", @"y5", @"y6", @"y7", @"y8", @"b5", @"b6", @"b7", @"y8++", @"y7++"));
        }

        /// <summary>A tryptic search of <paramref name="fasta"/>; with <paramref name="prefilter"/>, its database through the prefilter a protein at a time.</summary>
        internal static string SearchConfig(string fasta, bool prefilter = false)
        {
            return @"{ ""database"": { ""bucket_size"": 8192, ""enzyme"": { ""missed_cleavages"": 0, ""min_len"": 7, ""max_len"": 30, " +
                   @"""cleave_at"": ""KR"", ""restrict"": ""P"", ""c_terminal"": true }, ""peptide_min_mass"": 500.0, ""peptide_max_mass"": 5000.0, " +
                   @"""ion_kinds"": [""b"", ""y""], ""min_ion_index"": 2, ""static_mods"": {}, ""variable_mods"": {}, ""decoy_tag"": ""rev_"", " +
                   @"""generate_decoys"": true, ""fasta"": """ + fasta.Replace(@"\", @"/") + @"""" +
                   (prefilter ? @", ""prefilter"": true, ""prefilter_chunk_size"": 1" : string.Empty) + @" }, " +
                   @"""precursor_tol"": { ""da"": [-1.6, 1.6] }, ""fragment_tol"": { ""ppm"": [-10.0, 10.0] }, ""precursor_charge"": [2, 3], " +
                   @"""isotope_errors"": [0, 0], ""deisotope"": false, ""chimera"": true, ""wide_window"": true, ""min_peaks"": 3, " +
                   @"""max_peaks"": 500, ""min_matched_peaks"": 3, ""max_fragment_charge"": 1, ""report_psms"": 10 }";
        }

        private static PeptideForm Form(string sequence, int charge, params (int Position, double Mass)[] mods)
        {
            var masses = new double[sequence.Length];
            foreach (var (position, mass) in mods)
                masses[position] = mass;
            return new PeptideForm(sequence, masses, charge);
        }

        private static CandidateHit Hit(double hyperscore, int spectrum, bool decoy)
        {
            return new CandidateHit(hyperscore, spectrum, decoy);
        }

        private static CandidatePair Pair(PeptideForm target, string protein)
        {
            return new CandidatePair(target, target.Reverse(), new[] { protein }, true, false, Array.Empty<CandidateHit>(),
                Array.Empty<CandidateBounds>());
        }
    }
}
