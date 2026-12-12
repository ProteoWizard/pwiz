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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Quasar's candidate file (.qsr): every column and score round-trips with the footer, a file
    /// without rows still reads, the precursor table CarafeSharp predicts is written from the rows
    /// kept, and the predicted entries are paired as the file pairs them (decoy bit, pairing id,
    /// proteins, specificity), a pair with a member not predicted left out.
    /// </summary>
    [TestClass]
    public class QuasarCandidatesTest
    {
        private const string TAB = "\t";

        [TestMethod]
        public void TestQuasarCandidates()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"osprey_qsr_" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            try
            {
                var candidates = Candidates();
                string path = Path.Combine(dir, @"candidates" + QuasarCandidates.EXT);
                Assert.IsTrue(QuasarCandidates.IsCandidateFile(path));
                Assert.IsFalse(QuasarCandidates.IsCandidateFile(Path.Combine(dir, @"precursors.tsv")));
                candidates.Write(path);
                AssertRoundTrip(candidates, QuasarCandidates.Read(path));
                AssertPrecursorTable(candidates, Path.Combine(dir, @"training.tsv"));
                AssertPairing(candidates);
                AssertEmptyFile(Path.Combine(dir, @"other" + QuasarCandidates.EXT));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static QuasarCandidates Candidates()
        {
            var rows = new List<QuasarCandidate>
            {
                Row(1, false, false, @"PEPTMIDEK", @"Oxidation@M", @"5", @"15.994915", 2, @"P1;P2", PeptideSpecificity.full, 31.5f),
                Row(1, true, false, @"PEDIMTPEK", @"Oxidation@M", @"5", @"15.994915", 2, @"decoy_P1;decoy_P2", PeptideSpecificity.full, 12.25f),
                Row(2, false, true, @"ACDEFGHK", @"Carbamidomethyl@C", @"2", @"57.021464", 3, @"ENTRAP_A1", PeptideSpecificity.c_term_only, float.NaN),
                Row(2, true, true, @"AHGFEDCK", @"Carbamidomethyl@C", @"7", @"57.021464", 3, @"decoy_ENTRAP_A1", PeptideSpecificity.c_term_only, 2f),
                Row(3, false, false, @"LLSSAAR", string.Empty, string.Empty, string.Empty, 2, @"P3", PeptideSpecificity.n_term_only, 8f),
                Row(3, true, false, @"LASSALR", string.Empty, string.Empty, string.Empty, 2, @"decoy_P3", PeptideSpecificity.n_term_only, 7f),
            };
            var metadata = new Dictionary<string, string> { { QuasarCandidates.KEY_DECOY_PREFIX, @"decoy_" }, { @"quasar.sources", @"a.tsv" } };
            return new QuasarCandidates(new[] { @"hyperscore" }, metadata, rows);
        }

        private static QuasarCandidate Row(int pair, bool decoy, bool entrapment, string sequence, string mods, string sites,
            string masses, int charge, string proteins, PeptideSpecificity specificity, float hyperscore)
        {
            return new QuasarCandidate
            {
                Pair = pair, Decoy = decoy, Entrapment = entrapment, Sequence = sequence, Mods = mods, ModSites = sites,
                ModMasses = masses, Charge = charge, Proteins = proteins, Specificity = specificity, Scores = new[] { hyperscore }
            };
        }

        private static void AssertRoundTrip(QuasarCandidates written, QuasarCandidates read)
        {
            CollectionAssert.AreEqual(new[] { @"hyperscore" }, read.ScoreNames.ToArray());
            Assert.AreEqual(@"decoy_", read.DecoyPrefix);
            Assert.AreEqual(@"a.tsv", read.Metadata[@"quasar.sources"]);
            Assert.AreEqual(@"1", read.Metadata[QuasarCandidates.KEY_FORMAT_VERSION]);
            Assert.AreEqual(written.Rows.Count, read.Rows.Count);
            for (int i = 0; i < written.Rows.Count; i++)
            {
                var e = written.Rows[i];
                var a = read.Rows[i];
                Assert.AreEqual(e.Pair, a.Pair);
                Assert.AreEqual(e.Decoy, a.Decoy);
                Assert.AreEqual(e.Entrapment, a.Entrapment);
                Assert.AreEqual(e.Sequence, a.Sequence);
                Assert.AreEqual(e.Mods, a.Mods);
                Assert.AreEqual(e.ModSites, a.ModSites);
                Assert.AreEqual(e.ModMasses, a.ModMasses);
                Assert.AreEqual(e.Charge, a.Charge);
                Assert.AreEqual(e.Proteins, a.Proteins);
                Assert.AreEqual(e.Specificity, a.Specificity);
                Assert.AreEqual(e.Key, a.Key);
                CollectionAssert.AreEqual(e.Scores, a.Scores);
            }
        }

        private static void AssertPrecursorTable(QuasarCandidates candidates, string path)
        {
            Assert.AreEqual(4, candidates.WritePrecursorTable(path, row => !row.Entrapment));
            var lines = File.ReadAllLines(path);
            Assert.AreEqual(string.Join(TAB, @"sequence", @"mods", @"mod_sites", @"charge", @"protein_id"), lines[0]);
            Assert.AreEqual(string.Join(TAB, @"PEPTMIDEK", @"Oxidation@M", @"5", @"2", @"P1;P2"), lines[1]);
            Assert.AreEqual(string.Join(TAB, @"LASSALR", string.Empty, string.Empty, @"2", @"decoy_P3"), lines[4]);
            Assert.AreEqual(5, lines.Length);
        }

        private static void AssertPairing(QuasarCandidates candidates)
        {
            // Predicted entries keyed as the rows are: a mass to 0.01 Da, so the unimod mass the
            // prediction writes matches the mass Quasar searched with. Pair 3's decoy is not predicted.
            var predicted = new[]
            {
                Entry(@"PEDIMTPEK", 2, (4, 15.9949146)),
                Entry(@"PEPTMIDEK", 2, (4, 15.9949146)),
                Entry(@"ACDEFGHK", 3, (1, 57.02146)),
                Entry(@"AHGFEDCK", 3, (6, 57.02146)),
                Entry(@"LLSSAAR", 2),
            };
            var library = candidates.PairPredicted(predicted, row => true);
            Assert.AreEqual(4, library.Count);
            var target = library.Single(e => e.Sequence == @"PEPTMIDEK");
            var decoy = library.Single(e => e.Sequence == @"PEDIMTPEK");
            Assert.IsFalse(target.IsDecoy);
            Assert.IsTrue(decoy.IsDecoy);
            Assert.AreEqual(1u, target.Id);
            Assert.AreEqual(1u | LibraryEntry.DECOY_ID_BIT, decoy.Id);
            Assert.AreEqual(target.PairingId, decoy.PairingId);
            CollectionAssert.AreEqual(new[] { @"P1", @"P2" }, target.ProteinIds.ToArray());
            CollectionAssert.AreEqual(new[] { @"decoy_P1", @"decoy_P2" }, decoy.ProteinIds.ToArray());
            Assert.AreEqual(PeptideSpecificity.c_term_only, library.Single(e => e.Sequence == @"AHGFEDCK").Specificity);
            // Entrapment by its flag, for both members: Quasar's ENTRAP_ prefix is not FDRBench's marker
            Assert.IsTrue(library.Where(e => e.Sequence == @"ACDEFGHK" || e.Sequence == @"AHGFEDCK").All(e => e.IsEntrapment));
            Assert.IsFalse(target.IsEntrapment || decoy.IsEntrapment);
            Assert.IsFalse(library.Any(e => e.Sequence == @"LLSSAAR"));
            // The training library leaves the entrapment pairs out
            Assert.AreEqual(2, candidates.PairPredicted(predicted, row => !row.Entrapment).Count);
        }

        private static LibraryEntry Entry(string sequence, byte charge, params (int Position, double Mass)[] mods)
        {
            return new LibraryEntry(0, sequence, sequence, charge, 500, 10)
            {
                Modifications = mods.Select(m => new Modification { Position = m.Position, MassDelta = m.Mass }).ToList(),
                Fragments = new List<LibraryFragment>()
            };
        }

        private static void AssertEmptyFile(string path)
        {
            new QuasarCandidates(Array.Empty<string>(), null, new List<QuasarCandidate>()).Write(path);
            var read = QuasarCandidates.Read(path);
            Assert.AreEqual(0, read.Rows.Count);
            Assert.IsNull(read.DecoyPrefix);
        }
    }
}
