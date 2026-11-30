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
    /// Also every candidate the fragment index passes (ScoreAllCandidates), on that spectrum and on
    /// Quasar pseudo-spectra searched with the production settings.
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

        /// <summary>
        /// With <see cref="Scorer.PreliminaryHitsPerSpecificity"/>, <see cref="Scorer.MaxPreliminaryHits"/>
        /// applies to each <see cref="Specificity"/> on its own: a semi-specific partial match keeps a
        /// slot of its own beside the best, fully specific match, where pooled the cap of 1 keeps
        /// only the best; with both fully specific, the split changes nothing.
        /// </summary>
        [TestMethod]
        public void TestPreliminaryHitsPerSpecificity()
        {
            var db = ThreePeptideDatabase();
            var spectrum = BestAndPartialSpectrum(db);
            string[] Preliminary(bool split)
            {
                var scorer = CreateScorer(db, 1);
                scorer.MaxPreliminaryHits = 1;
                scorer.PreliminaryHitsPerSpecificity = split;
                return scorer.PreliminaryCandidates(spectrum).Select(h => db[h.Peptide].SequenceString).ToArray();
            }

            foreach (var peptide in db.Peptides)
                peptide.Specificity = peptide.SequenceString == PARTIAL ? Specificity.c_term_only : Specificity.full;
            CollectionAssert.AreEqual(new[] { BEST }, Preliminary(false));
            CollectionAssert.AreEquivalent(new[] { BEST, PARTIAL }, Preliminary(true));
            foreach (var peptide in db.Peptides)
                peptide.Specificity = Specificity.full;
            CollectionAssert.AreEqual(new[] { BEST }, Preliminary(true));
        }

        [TestMethod]
        public void TestScoreAllCandidates()
        {
            var db = ThreePeptideDatabase();
            CandidatesFollowTheTopPsm(db, BestAndPartialSpectrum(db));
            CandidatesOfWideWindowPseudoSpectra();
        }

        /// <summary>
        /// With one PSM reported, the candidates are that PSM and then the partial match; a minimum
        /// of matched peaks above the partial match's leaves the best alone. The guards are those of
        /// <see cref="Scorer.Score"/>.
        /// </summary>
        private static void CandidatesFollowTheTopPsm(IndexedDatabase db, ProcessedSpectrum spectrum)
        {
            var scorer = CreateScorer(db, 1);
            var standard = scorer.ScoreStandard(spectrum);
            var candidates = scorer.ScoreAllCandidates(spectrum);
            CollectionAssert.AreEqual(new[] { BEST }, Sequences(db, standard));
            CollectionAssert.AreEqual(new[] { BEST, PARTIAL }, Sequences(db, candidates));
            AssertCandidates(scorer, standard, candidates, spectrum.Id);
            Assert.AreEqual(PARTIAL_MATCHED, candidates[1].MatchedPeaks);

            scorer.MinMatchedPeaks = PARTIAL_MATCHED + 1;
            CollectionAssert.AreEqual(new[] { BEST }, Sequences(db, scorer.ScoreAllCandidates(spectrum)));

            var ms1 = spectrum.Clone();
            ms1.Level = 1;
            Assert.ThrowsException<InvalidOperationException>(() => scorer.ScoreAllCandidates(ms1));
            var noPrecursor = spectrum.Clone();
            noPrecursor.Precursors = new List<Precursor>();
            Assert.AreEqual(0, scorer.ScoreAllCandidates(noPrecursor).Count);
        }

        /// <summary>
        /// The 14 Quasar pseudo-spectra of QuasarSearchGoldenTest searched with the production settings
        /// (tryptic, wide window, chimeric, 10 PSMs reported). Per spectrum the candidates start with
        /// the standard search's PSMs and hold every chimeric PSM, the first of them as the best
        /// candidate. With a higher minimum of matched peaks they are the same candidates less those
        /// with fewer peaks, in the same order. <see cref="Scorer.MaxPreliminaryHits"/> at 50 gives the
        /// default candidates for 10 PSMs reported; at 5 it keeps a subset of them, and with no cap
        /// (<see cref="int.MaxValue"/>) a superset, each candidate scored the same. The counts are
        /// pinned: 76 targets and 63 decoys over the 14 spectra, 6 spectra with more candidates than
        /// the 10 PSMs reported, 55 candidates with a cap of 5; with a minimum of 3 matched peaks, 220
        /// candidates with the default cap and 262 with none (with 4, no cap adds none here).
        /// </summary>
        private static void CandidatesOfWideWindowPseudoSpectra()
        {
            var spectra = ReadPseudoSpectra(out var settings, out var db);
            var scorer = settings.CreateScorer(db);
            Assert.IsTrue(scorer.Chimera);
            Assert.IsTrue(scorer.WideWindow);
            Assert.AreEqual(10, scorer.ReportPsms);
            Assert.IsNull(scorer.MaxPreliminaryHits);
            var stricter = CreateScorer(settings, db, null, 2 * scorer.MinMatchedPeaks);
            var cappedAtDefault = CreateScorer(settings, db, 50, scorer.MinMatchedPeaks);
            var cappedAtFive = CreateScorer(settings, db, 5, scorer.MinMatchedPeaks);
            var lenient = CreateScorer(settings, db, null, 3);
            var lenientUncapped = CreateScorer(settings, db, int.MaxValue, 3);

            int targets = 0, decoys = 0, beyondReported = 0, cappedAtFiveCount = 0, lenientCount = 0, lenientUncappedCount = 0;
            foreach (var spectrum in spectra)
            {
                var candidates = ScoreChecked(scorer, spectrum);
                var chimeric = scorer.Score(spectrum);
                Assert.AreNotEqual(0, chimeric.Count, spectrum.Id);
                Assert.AreEqual(candidates[0].PeptideIdx, chimeric[0].PeptideIdx, spectrum.Id);
                Assert.AreEqual(candidates[0].Hyperscore, chimeric[0].Hyperscore, spectrum.Id);
                var forms = candidates.Select(c => (c.PeptideIdx, c.Charge)).ToHashSet();
                Assert.IsTrue(chimeric.All(psm => forms.Contains((psm.PeptideIdx, psm.Charge))), spectrum.Id);

                var strict = ScoreChecked(stricter, spectrum);
                CollectionAssert.AreEqual(candidates.Where(c => c.MatchedPeaks >= stricter.MinMatchedPeaks).Select(Key).ToArray(),
                    strict.Select(Key).ToArray(), spectrum.Id);

                CollectionAssert.AreEqual(candidates.Select(Key).ToArray(),
                    ScoreChecked(cappedAtDefault, spectrum).Select(Key).ToArray(), spectrum.Id);
                var few = ScoreChecked(cappedAtFive, spectrum);
                AssertSubset(few, candidates, spectrum.Id);
                var lenientCandidates = ScoreChecked(lenient, spectrum);
                AssertSubset(candidates, lenientCandidates, spectrum.Id);
                var lenientEvery = ScoreChecked(lenientUncapped, spectrum);
                AssertSubset(lenientCandidates, lenientEvery, spectrum.Id);

                targets += candidates.Count(c => c.Label == 1);
                decoys += candidates.Count(c => c.Label == -1);
                if (candidates.Count > scorer.ReportPsms)
                    beyondReported++;
                cappedAtFiveCount += few.Count;
                lenientCount += lenientCandidates.Count;
                lenientUncappedCount += lenientEvery.Count;
            }

            Assert.AreEqual(14, spectra.Count);
            Assert.AreEqual(76, targets);
            Assert.AreEqual(63, decoys);
            Assert.AreEqual(6, beyondReported);
            Assert.AreEqual(55, cappedAtFiveCount);
            Assert.AreEqual(220, lenientCount);
            Assert.AreEqual(262, lenientUncappedCount);
        }

        /// <summary>
        /// <see cref="Scorer.AllPrecursors"/>: a spectrum with the isolation window and precursors P1..Pn
        /// gives exactly the union of the searches of its copies (the window alone searched wide, each Pi
        /// alone searched narrowly at its charge), every feature the same and each PSM with the index of
        /// its precursor, for chimeric, standard and all-candidate scoring and both prefilters; with the
        /// window alone it is the search without the switch. On the 14 Quasar pseudo-spectra of
        /// <see cref="CandidatesOfWideWindowPseudoSpectra"/>, with candidates at the masses of each one's
        /// first chimeric PSMs (targets and decoys), the first again at another tier, and one at an
        /// arbitrary m/z; the narrow search of a candidate made from a PSM finds that PSM's peptide.
        /// </summary>
        [TestMethod]
        public void TestAllPrecursorsIsTheUnionOfCopies()
        {
            var spectra = ReadPseudoSpectra(out var settings, out var db);
            var narrowTol = Tolerance.Ppm(-10.0f, 10.0f);
            var wide = settings.CreateScorer(db);
            var all = settings.CreateScorer(db);
            all.AllPrecursors = true;
            all.CandidatePrecursorTol = narrowTol;
            var narrow = settings.CreateScorer(db);
            narrow.WideWindow = false;
            narrow.PrecursorTol = narrowTol;
            var scorers = new[] { wide, all, narrow };

            int candidateCount = 0, narrowPsms = 0, narrowCandidates = 0;
            foreach (var spectrum in spectra)
            {
                var window = spectrum.Precursors.Single();
                Assert.IsNull(window.Charge, spectrum.Id);
                var multi = spectrum.Clone();
                multi.Precursors = new List<Precursor> { window };
                var fromPsms = CandidatesFromPsms(wide.Score(spectrum), window);
                multi.Precursors.AddRange(fromPsms);
                multi.Precursors.Add(new Precursor { Mz = window.Mz + 0.123f, Charge = 3, Tier = 2 });
                candidateCount += multi.Precursors.Count - 1;

                foreach (bool chimera in new[] { true, false })
                {
                    foreach (var scorer in scorers)
                        scorer.Chimera = chimera;
                    narrowPsms += AssertUnionOfCopies(multi, all.Score, wide.Score, narrow.Score);
                    CollectionAssert.AreEqual(FeatureTexts(wide.Score(spectrum)), FeatureTexts(all.Score(spectrum)), spectrum.Id);
                }

                foreach (var scorer in scorers)
                    scorer.Chimera = true;

                narrowCandidates += AssertUnionOfCopies(multi, all.ScoreAllCandidates, wide.ScoreAllCandidates,
                    narrow.ScoreAllCandidates);
                var candidates = all.ScoreAllCandidates(multi);
                for (int i = 0; i < fromPsms.Count; i++)
                {
                    int index = i + 1;
                    var candidate = fromPsms[i];
                    Assert.IsTrue(candidates.Any(c => c.PrecursorIndex == index && c.Charge == candidate.Charge &&
                                                      Math.Abs(c.CalcMass / c.Charge + Mass.PROTON - candidate.Mz) < 1e-3), spectrum.Id);
                }

                foreach (bool lowMemory in new[] { true, false })
                {
                    var expected = new bool[db.Peptides.Length];
                    for (int i = 0; i < multi.Precursors.Count; i++)
                        (i == 0 ? wide : narrow).QuickScore(CopyWith(multi, i), lowMemory, expected);
                    var actual = new bool[db.Peptides.Length];
                    all.QuickScore(multi, lowMemory, actual);
                    CollectionAssert.AreEqual(expected, actual, spectrum.Id);
                }
            }

            Assert.AreEqual(14, spectra.Count);
            Assert.AreEqual(74, candidateCount);
            // Over the chimeric and the standard search.
            Assert.AreEqual(138, narrowPsms);
            Assert.AreEqual(71, narrowCandidates);
        }

        /// <summary>
        /// Asserts that <paramref name="all"/> on <paramref name="multi"/> gives the PSMs of
        /// <paramref name="wide"/> on a copy with its first precursor alone followed by those of
        /// <paramref name="narrow"/> on a copy with each other precursor alone, and returns how many
        /// came from the other precursors.
        /// </summary>
        private static int AssertUnionOfCopies(ProcessedSpectrum multi, Func<ProcessedSpectrum, List<Feature>> all,
            Func<ProcessedSpectrum, List<Feature>> wide, Func<ProcessedSpectrum, List<Feature>> narrow)
        {
            var expected = new List<string>();
            int fromCandidates = 0;
            for (int i = 0; i < multi.Precursors.Count; i++)
            {
                var copyFeatures = (i == 0 ? wide : narrow)(CopyWith(multi, i));
                Assert.IsTrue(copyFeatures.All(f => f.PrecursorIndex == 0), multi.Id);
                expected.AddRange(copyFeatures.Select(f => FeatureText(f, i)));
                if (i > 0)
                    fromCandidates += copyFeatures.Count;
            }

            CollectionAssert.AreEqual(expected, all(multi).Select(f => FeatureText(f, f.PrecursorIndex)).ToList(), multi.Id);
            return fromCandidates;
        }

        /// <summary>A copy of <paramref name="spectrum"/> with its precursor <paramref name="index"/> alone.</summary>
        private static ProcessedSpectrum CopyWith(ProcessedSpectrum spectrum, int index)
        {
            var copy = spectrum.Clone();
            copy.Precursors = new List<Precursor> { spectrum.Precursors[index] };
            return copy;
        }

        /// <summary>
        /// Tier 1 candidates at the m/z of the first four distinct (peptide mass, charge) of the PSMs,
        /// with the window's isolation offsets as Quasar writes them, and the first again as tier 2.
        /// </summary>
        private static List<Precursor> CandidatesFromPsms(List<Feature> psms, Precursor window)
        {
            var candidates = psms.Select(f => (f.CalcMass, f.Charge)).Distinct().Take(4)
                .Select(c => new Precursor
                {
                    Mz = c.CalcMass / c.Charge + Mass.PROTON,
                    Charge = c.Charge,
                    Tier = 1,
                    IsolationWindow = window.IsolationWindow
                }).ToList();
            if (candidates.Count > 0)
            {
                var first = candidates[0];
                candidates.Add(new Precursor { Mz = first.Mz, Charge = first.Charge, Tier = 2, IsolationWindow = window.IsolationWindow });
            }

            return candidates;
        }

        private static List<string> FeatureTexts(IEnumerable<Feature> features)
        {
            return features.Select(f => FeatureText(f, f.PrecursorIndex)).ToList();
        }

        /// <summary>Every feature of a PSM but its scorer-wide PSM id, with <paramref name="precursorIndex"/> as its precursor.</summary>
        private static string FeatureText(Feature feature, int precursorIndex)
        {
            var values = typeof(Feature).GetProperties()
                .Where(p => p.Name != nameof(Feature.PsmId) && p.Name != nameof(Feature.PrecursorIndex))
                .Select(p => p.Name + @"=" + Convert.ToString(p.GetValue(feature), CultureInfo.InvariantCulture));
            return precursorIndex.ToString(CultureInfo.InvariantCulture) + @" " + string.Join(@" ", values);
        }

        /// <summary>The 14 Quasar pseudo-spectra of QuasarSearchGoldenTest, processed, with the production settings and database.</summary>
        private static List<ProcessedSpectrum> ReadPseudoSpectra(out SearchSettings settings, out IndexedDatabase db)
        {
            settings = SearchSettings.Read(SmallRaw.TestDataPath(@"QuasarSearch", @"tryptic-wide.json"));
            settings.Database.Fasta = SmallRaw.TestDataPath(@"QuasarSearch", @"quasar-slice.fasta");
            var parameters = settings.Database.MakeParameters();
            var processor = settings.CreateSpectrumProcessor();
            var spectra = SageMzml.Read(SmallRaw.TestDataPath(@"QuasarSearch", @"quasar-slice.mzML"))
                .Where(s => s.MsLevel != 1).Select(processor.Process).Where(settings.IsSearchable).ToList();
            db = parameters.Build(Fasta.Read(parameters.Fasta, parameters.DecoyTag, parameters.GenerateDecoys));
            return spectra;
        }

        /// <summary>A scorer of the settings with its own cap on preliminary hits and minimum of matched peaks.</summary>
        private static Scorer CreateScorer(SearchSettings settings, IndexedDatabase db, int? maxPreliminaryHits,
            int minMatchedPeaks)
        {
            var scorer = settings.CreateScorer(db);
            scorer.MaxPreliminaryHits = maxPreliminaryHits;
            scorer.MinMatchedPeaks = minMatchedPeaks;
            return scorer;
        }

        /// <summary>The spectrum's candidates, checked against the standard search as <see cref="AssertCandidates"/> does.</summary>
        private static List<Feature> ScoreChecked(Scorer scorer, ProcessedSpectrum spectrum)
        {
            var candidates = scorer.ScoreAllCandidates(spectrum);
            AssertCandidates(scorer, scorer.ScoreStandard(spectrum), candidates, spectrum.Id);
            return candidates;
        }

        /// <summary>Every candidate of <paramref name="subset"/> is in <paramref name="superset"/>, scored the same.</summary>
        private static void AssertSubset(IEnumerable<Feature> subset, IEnumerable<Feature> superset, string where)
        {
            var keys = superset.Select(Key).ToHashSet();
            Assert.IsTrue(subset.All(c => keys.Contains(Key(c))), where);
        }

        /// <summary>
        /// The candidates start with the standard search's PSMs, every one of them unless fewer passed;
        /// they are ranked by hyperscore from 1, number at most the preliminary hits fully scored
        /// (max(50, 2 x report PSMs), or the scorer's cap), and each matches at least the minimum of
        /// b and y peaks.
        /// </summary>
        private static void AssertCandidates(Scorer scorer, List<Feature> standard, List<Feature> candidates, string where)
        {
            Assert.AreEqual(Math.Min(scorer.ReportPsms, candidates.Count), standard.Count, where);
            Assert.IsTrue(candidates.Count <= (scorer.MaxPreliminaryHits ?? Math.Max(50, 2 * scorer.ReportPsms)), where);
            for (int i = 0; i < standard.Count; i++)
            {
                Assert.AreEqual(Key(standard[i]), Key(candidates[i]), where);
                Assert.AreEqual(standard[i].DeltaNext, candidates[i].DeltaNext, where);
                Assert.AreEqual(standard[i].DeltaBest, candidates[i].DeltaBest, where);
                Assert.AreEqual(standard[i].Poisson, candidates[i].Poisson, where);
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                Assert.AreEqual(i + 1, candidates[i].Rank, where);
                Assert.IsTrue(candidates[i].MatchedPeaks >= scorer.MinMatchedPeaks, where);
                if (i > 0)
                    Assert.IsTrue(candidates[i].Hyperscore <= candidates[i - 1].Hyperscore, where);
            }
        }

        /// <summary>What identifies a fully scored candidate: its peptide form, charge, label, hyperscore and matched peaks.</summary>
        private static (uint, int, int, double, int) Key(Feature feature)
        {
            return (feature.PeptideIdx, feature.Charge, feature.Label, feature.Hyperscore, feature.MatchedPeaks);
        }

        private static string[] Sequences(IndexedDatabase db, IEnumerable<Feature> features)
        {
            return features.Select(f => db[f.PeptideIdx].SequenceString).ToArray();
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
