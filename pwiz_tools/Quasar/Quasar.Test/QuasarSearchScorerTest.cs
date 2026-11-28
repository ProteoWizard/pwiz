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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Quasar Search's <see cref="Scorer"/> outside a full search: both hyperscore flavors against Rust
    /// Sage's ScoreType::score on 1015 inputs (the OpenMS one rounds ln(1 + x) to f32 as Rust's
    /// ln_1p does), the guards for non-MS2 spectra and spectra without a precursor, and what the
    /// prefilter's preliminary scoring (QuickScore) keeps. QuasarSearchGoldenTest checks QuickScore
    /// against Sage's prefiltered databases; here it is checked on a spectrum built to a known answer.
    /// </summary>
    [TestClass]
    public class QuasarSearchScorerTest
    {
        private const string BEST = @"LGEYGFQNALIVR";
        private const string PARTIAL = @"AGFAGDDAPR";
        private const string ABSENT = @"VATVSLPEK";
        private const int PARTIAL_IONS = 6;

        /// <summary>
        /// The partial match's peaks: its <see cref="PARTIAL_IONS"/> longest y ions and its y1 (R),
        /// which it shares with <see cref="BEST"/>.
        /// </summary>
        private const int PARTIAL_MATCHED = PARTIAL_IONS + 1;

        /// <summary>
        /// The X!Tandem hyperscore equals Sage's on every input. The OpenMS one equals Sage's except
        /// where Rust's f32 ln_1p, which is the C runtime's log1pf (the Windows UCRT's here, glibc's
        /// on Linux), is not the f64 ln_1p rounded to f32; there it is the latter, as Rust printed it.
        /// </summary>
        [TestMethod]
        public void TestHyperScoreMatchesSage()
        {
            var rows = QuasarSearchTestData.ReadTsv(@"hyperscore.tsv");
            Assert.AreEqual(1015, rows.Count);
            int runtimeDependent = 0;
            foreach (var row in rows)
            {
                int matchedB = QuasarSearchTestData.Int(row[@"matched_b"]);
                int matchedY = QuasarSearchTestData.Int(row[@"matched_y"]);
                float summedB = QuasarSearchTestData.FloatBits(row[@"summed_b_bits"]);
                float summedY = QuasarSearchTestData.FloatBits(row[@"summed_y_bits"]);
                string where = string.Format(CultureInfo.InvariantCulture, @"b={0} y={1} sum b={2} sum y={3}",
                    matchedB, matchedY, row[@"summed_b"], row[@"summed_y"]);
                Assert.AreEqual(row[@"sage_bits"],
                    QuasarSearchTestData.Bits(Scorer.HyperScore(ScoreType.SageHyperScore, matchedB, matchedY, summedB, summedY)),
                    @"SageHyperScore " + where);
                string expected = row[@"openms_bits"];
                if (expected != row[@"openms_f64_bits"])
                {
                    runtimeDependent++;
                    expected = row[@"openms_f64_bits"];
                }

                Assert.AreEqual(expected,
                    QuasarSearchTestData.Bits(Scorer.HyperScore(ScoreType.OpenMSHyperScore, matchedB, matchedY, summedB, summedY)),
                    @"OpenMSHyperScore " + where);
            }

            // Most of these have intensity sums below 1, where hyperscores are not compared in practice.
            Assert.AreEqual(56, runtimeDependent);
            // Sage takes ln(0!) as 1, not 0.
            Assert.AreEqual(1.0, Scorer.LnFact(0));
        }

        [TestMethod]
        public void TestScorerGuardsAndQuickScore()
        {
            var db = ThreePeptideDatabase();
            var spectrum = BestAndPartialSpectrum(db);
            RejectsNonMs2Spectra(db, spectrum);
            NoPrecursorScoresNothing(db, spectrum);
            QuickScoreKeepsTheBestInLowMemoryMode(db, spectrum);
            QuickScoreKeepsEveryCandidateOtherwise(db, spectrum);
            ScoresTheBestThenThePartialMatch(db, spectrum);
        }

        private static void RejectsNonMs2Spectra(IndexedDatabase db, ProcessedSpectrum spectrum)
        {
            var ms1 = spectrum.Clone();
            ms1.Level = 1;
            var scorer = CreateScorer(db, 1);
            Assert.ThrowsException<InvalidOperationException>(() => scorer.Score(ms1));
            Assert.ThrowsException<InvalidOperationException>(() => scorer.QuickScore(ms1, true, new bool[db.Peptides.Length]));
        }

        private static void NoPrecursorScoresNothing(IndexedDatabase db, ProcessedSpectrum spectrum)
        {
            var noPrecursor = spectrum.Clone();
            noPrecursor.Precursors = new List<Precursor>();
            foreach (bool chimera in new[] { false, true })
            {
                var scorer = CreateScorer(db, 2);
                scorer.Chimera = chimera;
                Assert.AreEqual(0, scorer.Score(noPrecursor).Count);
            }

            var keep = new bool[db.Peptides.Length];
            CreateScorer(db, 2).QuickScore(noPrecursor, false, keep);
            Assert.IsFalse(keep.Any(k => k));
        }

        /// <summary>
        /// Low-memory mode keeps the best <see cref="Scorer.ReportPsms"/> fully scored candidates
        /// with enough matched peaks.
        /// </summary>
        private static void QuickScoreKeepsTheBestInLowMemoryMode(IndexedDatabase db, ProcessedSpectrum spectrum)
        {
            CollectionAssert.AreEqual(new[] { BEST }, Kept(db, spectrum, true, 1, 4));
            CollectionAssert.AreEquivalent(new[] { BEST, PARTIAL }, Kept(db, spectrum, true, 2, 4));
            CollectionAssert.AreEquivalent(new[] { BEST, PARTIAL }, Kept(db, spectrum, true, 5, 4));
            // The partial match has too few peaks; nothing has 100.
            CollectionAssert.AreEqual(new[] { BEST }, Kept(db, spectrum, true, 2, PARTIAL_MATCHED + 1));
            Assert.AreEqual(0, Kept(db, spectrum, true, 2, 100).Length);
        }

        /// <summary>
        /// Otherwise every candidate with a matched fragment in the preliminary search is kept,
        /// however few peaks it matched; one with no fragment in the spectrum is not.
        /// </summary>
        private static void QuickScoreKeepsEveryCandidateOtherwise(IndexedDatabase db, ProcessedSpectrum spectrum)
        {
            CollectionAssert.AreEquivalent(new[] { BEST, PARTIAL }, Kept(db, spectrum, false, 1, 100));
        }

        private static void ScoresTheBestThenThePartialMatch(IndexedDatabase db, ProcessedSpectrum spectrum)
        {
            var features = CreateScorer(db, 3).Score(spectrum);
            CollectionAssert.AreEqual(new[] { BEST, PARTIAL }, features.Select(f => db[f.PeptideIdx].SequenceString).ToArray());
            Assert.AreEqual(2 * (BEST.Length - 1), features[0].MatchedPeaks);
            Assert.AreEqual(PARTIAL_MATCHED, features[1].MatchedPeaks);
            Assert.AreEqual(features[0].Hyperscore - features[1].Hyperscore, features[0].DeltaNext);
            Assert.AreEqual(features[0].Hyperscore - features[1].Hyperscore, features[1].DeltaBest);
            // The last PSM has no next one: its delta is to 0.
            Assert.AreEqual(features[1].Hyperscore, features[1].DeltaNext);
            Assert.AreEqual(2, features[1].Rank);
        }

        private static string[] Kept(IndexedDatabase db, ProcessedSpectrum spectrum, bool lowMemory, int reportPsms,
            int minMatchedPeaks)
        {
            var scorer = CreateScorer(db, reportPsms);
            scorer.MinMatchedPeaks = minMatchedPeaks;
            var keep = new bool[db.Peptides.Length];
            scorer.QuickScore(spectrum, lowMemory, keep);
            return db.Peptides.Where((_, i) => keep[i]).Select(p => p.SequenceString).ToArray();
        }

        private static IndexedDatabase ThreePeptideDatabase()
        {
            var parameters = new DatabaseParameters
            {
                BucketSize = 64,
                Enzyme = EnzymeBuilder.Default(),
                PeptideMinMass = 500.0f,
                PeptideMaxMass = 5000.0f,
                IonKinds = new List<Kind> { Kind.b, Kind.y },
                MinIonIndex = 2,
                Modifications = ResolvedModifications.Create(new Dictionary<ModificationSpecificity, ModEntry>(),
                    new Dictionary<ModificationSpecificity, List<ModEntry>>()),
                MaxVariableMods = 2,
                DecoyTag = @"rev_",
                GenerateDecoys = false,
                Fasta = @"none"
            };
            var peptides = new[] { BEST, PARTIAL, ABSENT }.Select(s => Peptide.FromDigest(new Digest(s))).ToList();
            DatabaseParameters.ReorderPeptides(peptides);
            return parameters.BuildFromPeptides(peptides);
        }

        /// <summary>
        /// Every b and y ion of <see cref="BEST"/> and the <see cref="PARTIAL_IONS"/> longest y ions of
        /// <see cref="PARTIAL"/>, singly charged, with a 2+ precursor at the best peptide's mass.
        /// </summary>
        private static ProcessedSpectrum BestAndPartialSpectrum(IndexedDatabase db)
        {
            var peaks = new List<(float Mz, float Intensity)>();
            var best = db.Peptides.Single(p => p.SequenceString == BEST);
            var partial = db.Peptides.Single(p => p.SequenceString == PARTIAL);
            foreach (var kind in db.IonKinds)
                peaks.AddRange(IonSeries.All(best, kind, db.Modifications).Select(ion => (ion.MonoisotopicMass + Mass.PROTON, 100.0f)));
            peaks.AddRange(IonSeries.All(partial, Kind.y, db.Modifications).Take(PARTIAL_IONS)
                .Select(ion => (ion.MonoisotopicMass + Mass.PROTON, 50.0f)));
            peaks.Sort((a, b) => a.Mz.CompareTo(b.Mz));
            var raw = new RawSpectrum
            {
                MsLevel = 2,
                Id = @"best-and-partial",
                Representation = Representation.centroid,
                Mz = peaks.Select(p => p.Mz).ToArray(),
                Intensity = peaks.Select(p => p.Intensity).ToArray(),
                Precursors = { new Precursor { Mz = best.Monoisotopic / 2 + Mass.PROTON, Charge = 2 } }
            };
            var spectrum = new SpectrumProcessor(150, false, 0.0f).Process(raw);
            Assert.AreEqual(peaks.Count, spectrum.Count);
            return spectrum;
        }

        /// <summary>Every peptide of the database is a candidate: a 1000 Da precursor tolerance.</summary>
        private static Scorer CreateScorer(IndexedDatabase db, int reportPsms)
        {
            return new Scorer(db)
            {
                PrecursorTol = Tolerance.Da(-1000.0f, 1000.0f),
                FragmentTol = Tolerance.Ppm(-10.0f, 10.0f),
                MaxFragmentCharge = 1,
                ReportPsms = reportPsms
            };
        }
    }
}
