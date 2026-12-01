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
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Core;
using pwiz.Osprey.IO;
using pwiz.Quasar.Features.Data;
using pwiz.Quasar.IO;
using pwiz.Quasar.Rescoring;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Candidate rescoring (doc 13): the peptide forms and their Quasar decoys, the label-symmetric
    /// pair selection, the predicted library that grows across runs (reuse, CCS only for
    /// ion-mobility runs, Osprey's reader),
    /// and Osprey's scoring at a pair's bounds on a synthetic window.
    /// </summary>
    [TestClass]
    public class RescoringTest
    {
        private static readonly Dictionary<char, double> RESIDUE_MASSES = new Dictionary<char, double>
        {
            { 'G', 57.02146 }, { 'A', 71.03711 }, { 'S', 87.03203 }, { 'P', 97.05276 }, { 'V', 99.06841 }, { 'T', 101.04768 },
            { 'C', 103.00919 }, { 'L', 113.08406 }, { 'I', 113.08406 }, { 'N', 114.04293 }, { 'D', 115.02694 }, { 'Q', 128.05858 },
            { 'K', 128.09496 }, { 'E', 129.04259 }, { 'M', 131.04049 }, { 'H', 137.05891 }, { 'F', 147.06841 }, { 'R', 156.10111 },
            { 'Y', 163.06333 }, { 'W', 186.07931 }
        };

        private const double PROTON = 1.007276;
        private const double WATER = 18.010565;

        [TestMethod]
        public void TestRescoringPeptideForms()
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
            // The key of a library entry is the form's: zero-based modification positions.
            var entry = Entry(form, 1, false, @"P1");
            Assert.AreEqual(form.Key, PeptideForm.FromLibraryEntry(entry).Key);
        }

        /// <summary>
        /// --rescore needs the model and Osprey to predict with; --rescore-top-k takes one cap or
        /// several, each a variant with outputs named by its cap, the library seeded once.
        /// </summary>
        [TestMethod]
        public void TestRescoringCommandLine()
        {
            var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.IsNull(Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw", Program.ARG_RESCORE, @"search.json" }, error));
            StringAssert.Contains(error.ToString(), Program.ARG_RESCORE_MODEL);
            // Writing the candidates stops before any prediction, so needs neither the model nor Osprey
            var candidates = Program.ParseSettings(new[]
            {
                Program.ARG_INPUT, @"run.raw", Program.ARG_SEARCH, @"raw", Program.ARG_RESCORE, @"search.json",
                Program.ARG_RESCORE_PAIRS_OUT, @"run" + QuasarCandidates.EXT
            }, error);
            Assert.IsNotNull(candidates, error.ToString());
            Assert.IsTrue(QuasarCandidates.IsCandidateFile(candidates.Rescore.PairsOutPath));
            // Several runs (a GPF set) make one candidate file, and only that
            var gpf = Program.ParseSettings(new[]
            {
                Program.ARG_INPUT, @"gpf1.raw", Program.ARG_INPUT, @"gpf2.raw", Program.ARG_SEARCH, @"raw", Program.ARG_RESCORE, @"search.json",
                Program.ARG_RESCORE_PAIRS_OUT, @"gpf" + QuasarCandidates.EXT
            }, error);
            Assert.IsNotNull(gpf, error.ToString());
            CollectionAssert.AreEqual(new[] { @"gpf1.raw", @"gpf2.raw" }, gpf.InputPaths);
            Assert.AreEqual(@"gpf1.raw", gpf.InputPath);
            error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.IsNull(Program.ParseSettings(new[]
            {
                Program.ARG_INPUT, @"gpf1.raw", Program.ARG_INPUT, @"gpf2.raw", Program.ARG_SEARCH, @"raw", Program.ARG_RESCORE, @"search.json",
                Program.ARG_RESCORE_PAIRS_OUT, @"pairs.tsv"
            }, error));
            StringAssert.Contains(error.ToString(), QuasarCandidates.EXT);
            var common = new[]
            {
                Program.ARG_INPUT, @"run.raw", Program.ARG_RESCORE, @"search.json", Program.ARG_RESCORE_MODEL, @"model.zip",
                Program.ARG_RESCORE_OSPREY, @"Osprey.exe"
            };
            var settings = Program.ParseSettings(common, error);
            Assert.AreEqual(RescoreSettings.DEFAULT_TOP_K, settings.Rescore.Variants().Single().TopK);
            Assert.IsNull(Program.ParseSettings(common.Concat(new[] { Program.ARG_RESCORE_TOP_K, @"ten" }).ToArray(), error));
            settings = Program.ParseSettings(common.Concat(new[]
            {
                Program.ARG_RESCORE_TOP_K, @"0,10,5", Program.ARG_RESCORE_CACHE_SEED, @"seed.blib"
            }).ToArray(), error);
            var variants = settings.Rescore.Variants().ToList();
            CollectionAssert.AreEqual(new[] { 0, 10, 5 }, variants.Select(v => v.TopK).ToList());
            CollectionAssert.AreEqual(new[] { @".all", @".top10", @".top5" }, variants.Select(v => v.OutputSuffix).ToList());
            CollectionAssert.AreEqual(new[] { @"seed.blib", null, null }, variants.Select(v => v.CacheSeedPath).ToList());
            Assert.IsNull(Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw" }, error).Rescore);
        }

        /// <summary>
        /// A pair enters when either member is a candidate (target only, decoy only, or both); its
        /// bounds come from the best-hyperscore candidate of either member; a pair whose decoy is a
        /// target peptide, or whose target has no protein, is dropped.
        /// </summary>
        [TestMethod]
        public void TestRescoringPairSelection()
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
            Assert.AreEqual(12.9, pair.Bounds.Single().Start, 1e-12);
            Assert.AreEqual(13.1, pair.Bounds.Single().End, 1e-12);
        }

        /// <summary>
        /// The predicted library grows across runs: a second run predicts nothing it holds, the
        /// library reopens in Osprey's LibraryLoader with every decoy paired to its target, and CCS
        /// is predicted only when a run asks for it, filling in the entries that lack it.
        /// </summary>
        [TestMethod]
        public void TestRescoringPredictionLibraryReuse()
        {
            using (var folder = new FileIoTempDir())
            {
                var forms = new[] { Form(@"AAGLVKR", 2), Form(@"CCDEFGK", 2), Form(@"MNPQRSK", 3, (0, 15.9949)) };
                var requests = forms.SelectMany(f => new[]
                {
                    new PredictionRequest(f, @"P1"),
                    new PredictionRequest(f.Reverse(), CandidateRescoring.DECOY_PREFIX + @"P1")
                }).ToList();
                var predictor = new FakePredictor();
                var cache = new PredictionCache(folder.Path, predictor, 2);
                var first = cache.Get(requests, false);
                Assert.AreEqual(6, first.Count);
                Assert.AreEqual(6, cache.Predicted);
                Assert.AreEqual(0, cache.Reused);
                Assert.IsTrue(File.Exists(cache.LibraryPath));

                // A second run (a new cache object, as a new process) predicts nothing it holds.
                predictor.Requested.Clear();
                var cache2 = new PredictionCache(folder.Path, predictor, 2);
                var second = cache2.Get(requests.Take(4).Concat(new[] { new PredictionRequest(Form(@"YYYTTTK", 2), @"P2") }).ToList(), false);
                Assert.AreEqual(4, cache2.Reused);
                Assert.AreEqual(1, cache2.Predicted);
                CollectionAssert.AreEqual(new[] { @"YYYTTTK/2" }, predictor.Requested);
                Assert.AreEqual(first[forms[0].Key].Entry.RetentionTime, second[forms[0].Key].Entry.RetentionTime);
                CollectionAssert.AreEqual(first[forms[1].Key].Entry.Fragments.Select(f => f.Mz).ToList(),
                    second[forms[1].Key].Entry.Fragments.Select(f => f.Mz).ToList());

                // Osprey's own loader reads the library, decoys paired with their targets, once the
                // run's delta is merged into it.
                Assert.AreEqual(1, cache2.DeltaPaths().Count);
                cache2.Compact();
                Assert.AreEqual(0, cache2.DeltaPaths().Count);
                var config = new OspreyConfig { LibrarySource = LibrarySource.FromPath(cache.LibraryPath), DecoysInLibrary = true };
                var loaded = LibraryLoader.Load(config, OspreyLog.None, _ => { });
                Assert.AreEqual(7, loaded.Count);
                var decoys = loaded.Where(e => e.IsDecoy).ToList();
                Assert.AreEqual(3, decoys.Count);
                foreach (var decoy in decoys)
                {
                    var target = loaded.Single(e => !e.IsDecoy && (e.Id & ~LibraryEntry.DECOY_ID_BIT) == (decoy.Id & ~LibraryEntry.DECOY_ID_BIT));
                    Assert.AreEqual(PeptideForm.FromLibraryEntry(target).Reverse().Key, PeptideForm.FromLibraryEntry(decoy).Key);
                }

                // An ion-mobility run needs CCS: entries without it are predicted again with it, once.
                predictor.Requested.Clear();
                var withCcs = new PredictionCache(folder.Path, predictor, 2).Get(requests, true);
                Assert.AreEqual(6, predictor.Requested.Count);
                Assert.IsTrue(withCcs.Values.All(p => p.HasCcs));
                predictor.Requested.Clear();
                var again = new PredictionCache(folder.Path, predictor, 2);
                again.Get(requests, true);
                Assert.AreEqual(0, predictor.Requested.Count);
                Assert.AreEqual(6, again.Reused);
                // The CCS sits in the run's delta until the deltas are merged into the library.
                Assert.AreEqual(6, PredictionCache.ReadIonMobility(again.DeltaPaths().Single()).Count);
                again.Compact();
                Assert.AreEqual(6, PredictionCache.ReadIonMobility(cache.LibraryPath).Count);
            }
        }

        /// <summary>
        /// The multi-run library: each run's pairs written to a TSV and read back, merged by target
        /// (a target in two runs is one pair with both proteins), then predicted and written as one
        /// Osprey library holding every target and its decoy, the decoys under the decoy prefix.
        /// Each pair keeps its specificity, the most specific of a target in several runs, and the
        /// library gives the target and its decoy a PeptideSpecificity row when it is not fully
        /// specific; a pair file from before the specificity column reads as fully specific.
        /// </summary>
        [TestMethod]
        public void TestRescoringLibraryFromPairs()
        {
            using (var folder = new FileIoTempDir())
            {
                var shared = Form(@"ELVISLIVESK", 2, (3, 15.9949));
                shared.Specificity = PeptideSpecificity.c_term_only;
                var sharedFull = Form(@"ELVISLIVESK", 2, (3, 15.9949));
                var only = Form(@"PEPTIDEK", 2);
                only.Specificity = PeptideSpecificity.n_term_only;
                string first = folder.File(@"run1.pairs.tsv");
                string second = folder.File(@"run2.pairs.tsv");
                CandidateRescoring.WritePairs(first, new[] { Pair(shared, @"P1"), Pair(only, @"P2") });
                CandidateRescoring.WritePairs(second, new[] { Pair(sharedFull, @"P3") });
                var merged = CandidateRescoring.ReadPairs(new[] { first, second });
                Assert.AreEqual(2, merged.Count);
                Assert.AreEqual(shared.Key, merged[0].Target.Key);
                Assert.AreEqual(shared.Reverse().Key, merged[0].Decoy.Key);
                CollectionAssert.AreEqual(new[] { @"P1", @"P3" }, merged[0].Proteins);
                Assert.AreEqual(PeptideSpecificity.full, merged[0].Target.Specificity);
                Assert.AreEqual(PeptideSpecificity.full, merged[0].Decoy.Specificity);
                Assert.AreEqual(PeptideSpecificity.n_term_only, merged[1].Target.Specificity);
                Assert.AreEqual(PeptideSpecificity.n_term_only, merged[1].Decoy.Specificity);

                // Before the column: every pair fully specific.
                string old = folder.File(@"old.pairs.tsv");
                File.WriteAllLines(old, File.ReadLines(first).Select(line => line.Substring(0, line.LastIndexOf('\t'))));
                Assert.IsTrue(CandidateRescoring.ReadPairs(new[] { old }).All(pair => pair.Target.Specificity == PeptideSpecificity.full));

                string library = folder.File(@"union.blib");
                var predictor = new FakePredictor();
                var settings = new RescoreSettings { LibraryFromPairs = new[] { first, second }, CacheDirectory = folder.File(@"cache"), Predictor = predictor };
                new CandidateRescoring(settings, 2, _ => { }).BuildLibrary(library);
                Assert.AreEqual(4, predictor.Requested.Count);
                using (var connection = new SQLiteConnection(@"Data Source=" + library))
                {
                    connection.Open();
                    Assert.AreEqual(4L, Scalar(connection, @"SELECT COUNT(*) FROM RefSpectra"));
                    Assert.AreEqual(2L, Scalar(connection, @"SELECT COUNT(DISTINCT r.id) FROM RefSpectra r JOIN RefSpectraProteins rp ON rp.RefSpectraId = r.id " +
                                                           @"JOIN Proteins p ON p.id = rp.ProteinId WHERE p.accession LIKE '" + CandidateRescoring.DECOY_PREFIX + @"%'"));
                    Assert.AreEqual(2L, Scalar(connection, @"SELECT COUNT(*) FROM PeptideSpecificity s JOIN RefSpectra r ON r.id = s.RefSpectraID " +
                                                           @"WHERE s.Specificity = 2 AND r.peptideSeq IN ('PEPTIDEK', 'PEDITPEK')"));
                    Assert.AreEqual(2L, Scalar(connection, @"SELECT COUNT(*) FROM PeptideSpecificity"));
                }

                // The same pairs, unpredicted, as Quasar's candidate file, an entrapment pair added;
                // -o *.qsr needs neither the model nor Osprey.
                string entrapment = folder.File(@"run3.pairs.tsv");
                CandidateRescoring.WritePairs(entrapment, new[] { Pair(Form(@"ACDEFGHK", 2), CandidateRescoring.ENTRAPMENT_PREFIX + @"A1") });
                string candidatesPath = folder.File(@"candidates" + QuasarCandidates.EXT);
                var error = new StringWriter(CultureInfo.InvariantCulture);
                var candidateSettings = Program.ParseSettings(new[]
                {
                    Program.ARG_RESCORE_LIBRARY_FROM, string.Join(@",", first, second, entrapment), Program.ARG_OUTPUT, candidatesPath
                }, error);
                Assert.IsNotNull(candidateSettings, error.ToString());
                new CandidateRescoring(candidateSettings.Rescore, 2, _ => { }).WriteCandidates(candidatesPath);
                var candidates = QuasarCandidates.Read(candidatesPath);
                Assert.AreEqual(CandidateRescoring.DECOY_PREFIX, candidates.DecoyPrefix);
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
                Assert.AreEqual(CandidateRescoring.DECOY_PREFIX + @"P1;" + CandidateRescoring.DECOY_PREFIX + @"P3", decoy.Proteins);
                Assert.AreEqual(PeptideSpecificity.full, decoy.Specificity);
                Assert.AreEqual(PeptideSpecificity.n_term_only, candidates.Rows[2].Specificity);
                CollectionAssert.AreEqual(new[] { false, false, false, false, true, true }, candidates.Rows.Select(r => r.Entrapment).ToArray());

                // Several runs' candidates, straight from their searches, into one file: merged by
                // target as the pair files are.
                string runsPath = folder.File(@"runs" + QuasarCandidates.EXT);
                var runs = new List<(string Source, IReadOnlyList<RescorePair> Pairs)>
                {
                    (folder.File(@"gpf1.raw"), new[] { Pair(Form(@"ELVISLIVESK", 2, (3, 15.9949)), @"P1"), Pair(Form(@"PEPTIDEK", 2), @"P2") }),
                    (folder.File(@"gpf2.raw"), new[] { Pair(Form(@"ELVISLIVESK", 2, (3, 15.9949)), @"P3") }),
                };
                new CandidateRescoring(new RescoreSettings(), 2, _ => { }).WriteCandidates(runsPath, runs);
                var fromRuns = QuasarCandidates.Read(runsPath);
                Assert.AreEqual(4, fromRuns.Rows.Count);
                Assert.AreEqual(@"P1;P3", fromRuns.Rows[0].Proteins);
                Assert.AreEqual(@"PEPTIDEK", fromRuns.Rows[2].Sequence);
                StringAssert.Contains(fromRuns.Metadata[CandidateRescoring.KEY_SOURCES], @"gpf2.raw");
            }
        }

        private static RescorePair Pair(PeptideForm target, string protein)
        {
            return new RescorePair(target, target.Reverse(), new[] { protein }, true, false, Array.Empty<CandidateHit>(), Array.Empty<CandidateBounds>());
        }

        private static long Scalar(SQLiteConnection connection, string sql)
        {
            using (var command = new SQLiteCommand(sql, connection))
                return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Osprey's coelution scoring at caller-supplied bounds on a synthetic window: the entry's
        /// fragments elute strongly at 10 min and weakly at 12 min; with its bounds on the weaker
        /// peak it is scored there, target and decoy at the same bounds. Without bounds (raw-scan
        /// mode with --rescore-peaks osprey) Osprey detects the peaks in the RT window around the
        /// predicted RT itself and picks the stronger one, at 10 min.
        /// </summary>
        [TestMethod]
        public void TestRescoringScoresAtTheGivenBounds()
        {
            var form = Form(@"ELVISLIVESK", 2);
            var decoyForm = form.Reverse();
            var target = Entry(form, 1, false, @"P1", 11.0);
            var decoy = Entry(decoyForm, 1 | LibraryEntry.DECOY_ID_BIT, true, CandidateRescoring.DECOY_PREFIX + @"P1", 11.0);
            double center = Math.Round(target.PrecursorMz);
            var scans = new List<SpectrumData>();
            for (int i = 0; i < 400; i++)
            {
                double rt = 8.0 + i * 0.01;
                double signal = 1e5 * Math.Exp(-Math.Pow((rt - 10.0) / 0.05, 2)) + 2e4 * Math.Exp(-Math.Pow((rt - 12.0) / 0.05, 2));
                var peaks = target.Fragments.Select(f => (f.Mz, signal * f.RelativeIntensity + 10.0)).OrderBy(p => p.Mz).ToList();
                scans.Add(Scan(i, rt, center, peaks));
            }
            var run = new RunData(@"synthetic.mzML", null, new List<SpectrumData>(),
                new[] { new WindowScans(0, center, 10.0, 10.0, scans) });
            var bounds = (Apex: 12.0, Start: 11.9, End: 12.1);
            var overrides = new Dictionary<uint, (double Apex, double Start, double End)> { { target.Id, bounds }, { decoy.Id, bounds } };
            var rescoring = new CandidateRescoring(new RescoreSettings(), 2, _ => { });
            var scored = rescoring.Score(new List<LibraryEntry> { target, decoy }, overrides, new ResidentSpectra(run),
                RescoreCalibration.Uncalibrated(), CandidateRescoring.OspreyConfiguration(2), @"synthetic");
            Assert.AreEqual(2, scored.Count);
            foreach (var entry in scored)
            {
                Assert.AreEqual(12.0, entry.ApexRt, 0.011, entry.IsDecoy ? @"decoy" : @"target");
                Assert.IsTrue(entry.StartRt >= 11.89 && entry.EndRt <= 12.11);
            }
            var scoredTarget = scored.Single(e => !e.IsDecoy);
            var scoredDecoy = scored.Single(e => e.IsDecoy);
            Assert.IsTrue(scoredTarget.CoelutionSum > scoredDecoy.CoelutionSum);
        }

        /// <summary>
        /// Without bounds (raw-scan mode with --rescore-peaks osprey), Osprey detects the peaks in the
        /// RT window around the predicted RT itself and scores the one it picks: here the entry's
        /// fragments elute strongly at 10 min and weakly at 12 min, both inside the uncalibrated
        /// window (Osprey's fallback tolerance around 11 min), and the strong peak is chosen.
        /// </summary>
        [TestMethod]
        public void TestRescoringOspreyPicksThePeak()
        {
            var form = Form(@"ELVISLIVESK", 2);
            var target = Entry(form, 1, false, @"P1", 11.0);
            var decoy = Entry(form.Reverse(), 1 | LibraryEntry.DECOY_ID_BIT, true, CandidateRescoring.DECOY_PREFIX + @"P1", 11.0);
            double center = Math.Round(target.PrecursorMz);
            var scans = new List<SpectrumData>();
            for (int i = 0; i < 600; i++)
            {
                double rt = 8.0 + i * 0.01;
                double signal = 1e5 * Math.Exp(-Math.Pow((rt - 10.0) / 0.05, 2)) + 2e4 * Math.Exp(-Math.Pow((rt - 12.0) / 0.05, 2));
                var peaks = target.Fragments.Select(f => (f.Mz, signal * f.RelativeIntensity + 10.0)).OrderBy(p => p.Mz).ToList();
                scans.Add(Scan(i, rt, center, peaks));
            }
            var run = new RunData(@"synthetic.mzML", null, new List<SpectrumData>(),
                new[] { new WindowScans(0, center, 10.0, 10.0, scans) });
            var rescoring = new CandidateRescoring(new RescoreSettings(), 2, _ => { });
            var picked = rescoring.Score(new List<LibraryEntry> { target, decoy }, null, new ResidentSpectra(run),
                RescoreCalibration.Uncalibrated(), CandidateRescoring.OspreyConfiguration(2), @"synthetic");
            var pickedTarget = picked.Single(e => !e.IsDecoy);
            Assert.AreEqual(10.0, pickedTarget.ApexRt, 0.011);
            Assert.IsTrue(pickedTarget.StartRt < 10.0 && pickedTarget.EndRt > 10.0);
        }

        /// <summary>
        /// The synthetic run through Quasar with rescoring: each of its peptides is scored, at its
        /// own cluster. Each window holds its peptide's doubly charged precursor.
        /// </summary>
        [TestMethod]
        public void TestRescoringSyntheticRun()
        {
            using (var folder = new FileIoTempDir())
            {
                var synthetic = SyntheticRun();
                string input = folder.File(@"synthetic.mzML");
                synthetic.Write(input);
                string fasta = folder.File(@"synthetic.fasta");
                File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFKQTALVELLKGGGSSSWWWPPPK\n");
                string config = folder.File(@"search.json");
                File.WriteAllText(config, SearchConfig(fasta));
                string output = folder.File(@"synthetic.quasar.mzML");
                var log = new StringWriter(CultureInfo.InvariantCulture);
                var settings = new PipelineSettings
                {
                    InputPath = input,
                    OutputPath = output,
                    Threads = 2,
                    Rescore = new RescoreSettings
                    {
                        SearchConfigPath = config,
                        CacheDirectory = folder.File(@"library"),
                        Predictor = new FakePredictor(),
                        TopK = 0
                    }
                };
                new QuasarPipeline(settings, log).Run();
                string tsv = folder.File(@"synthetic" + CandidateRescoring.EXT_TSV);
                Assert.IsTrue(File.Exists(tsv), log.ToString());
                Assert.IsTrue(File.Exists(folder.File(@"synthetic" + CandidateRescoring.EXT_BLIB)), log.ToString());
                var rows = File.ReadAllLines(tsv).Skip(1).Select(line => line.Split('\t')).ToList();
                foreach (var peptide in synthetic.Peptides)
                {
                    var row = rows.FirstOrDefault(r => r[1] == @"1" && r[3] == peptide.Sequence);
                    Assert.IsNotNull(row, peptide.Sequence + Environment.NewLine + log);
                    double apex = double.Parse(row[7], CultureInfo.InvariantCulture);
                    Assert.AreEqual(peptide.Shape.Mode, apex, 0.05, peptide.Sequence);
                }
            }
        }

        /// <summary>Four peptides in three windows, each its doubly charged precursor eluting in its window.</summary>
        internal static PipelineSyntheticRun SyntheticRun()
        {
            return new PipelineSyntheticRun(false, new[] { 463.0, 488.0, 508.0 }, 60,
                new PipelineSyntheticRun.Peptide(@"AEFVEVTK", 0, 10.40, @"y4", @"y5", @"y6", @"y7", @"b6", @"b7", @"y7++", @"y6++"),
                new PipelineSyntheticRun.Peptide(@"YLYEIAR", 0, 10.50, @"y4", @"y5", @"y6", @"b4", @"b5", @"b6", @"y6++", @"y5++"),
                new PipelineSyntheticRun.Peptide(@"DLGEEHFK", 1, 10.45, @"y4", @"y5", @"y6", @"y7", @"b5", @"b6", @"y7++", @"y6++"),
                new PipelineSyntheticRun.Peptide(@"QTALVELLK", 2, 10.70, @"y4", @"y5", @"y6", @"y7", @"y8", @"b5", @"b6", @"b7", @"y8++", @"y7++"));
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

        /// <summary>A library entry with the form's singly charged b and y ions (from b2 and y2), equal intensities, and an RT from its residues.</summary>
        private static LibraryEntry Entry(PeptideForm form, uint id, bool decoy, string proteins, double? rt = null)
        {
            var residueMasses = form.Sequence.Select((c, i) => RESIDUE_MASSES[c] + form.ModMasses[i]).ToArray();
            double neutral = residueMasses.Sum() + WATER;
            var fragments = new List<LibraryFragment>();
            for (int k = 2; k < residueMasses.Length; k++)
            {
                double b = residueMasses.Take(k).Sum() + PROTON;
                double y = residueMasses.Skip(residueMasses.Length - k).Sum() + WATER + PROTON;
                fragments.Add(Fragment(b, IonType.B, k, 1.0f));
                fragments.Add(Fragment(y, IonType.Y, k, 1.0f));
            }
            return new LibraryEntry(id, form.Sequence, form.ModifiedSequence(), (byte)form.Charge,
                (neutral + form.Charge * PROTON) / form.Charge, rt ?? form.Sequence.Sum(c => c % 7))
            {
                Modifications = form.ToOspreyModifications(),
                Fragments = fragments.OrderBy(f => f.Mz).ToArray(),
                ProteinIds = proteins.Split(';'),
                IsDecoy = decoy
            };
        }

        private static LibraryFragment Fragment(double mz, IonType ionType, int ordinal, float intensity)
        {
            return new LibraryFragment
            {
                Mz = mz,
                RelativeIntensity = intensity,
                Annotation = new FragmentAnnotation { IonType = ionType, Ordinal = (byte)ordinal, Charge = 1 }
            };
        }

        private static SpectrumData Scan(int index, double rt, double target, List<(double Mz, double Intensity)> peaks)
        {
            var mz = peaks.Select(p => p.Mz).ToArray();
            var intensity = peaks.Select(p => p.Intensity).ToArray();
            var header = new ScanHeader(index, 2, rt, 20f, target, target - 10.0, target + 10.0, intensity.Sum(), mz[0],
                (float)intensity.Max(), mz.Length, Polarity.positive, true);
            return new SpectrumData(header, mz, intensity, new SpectrumDetails { NativeId = @"scan=" + index });
        }

        /// <summary>A predictor computing each form's b and y ions, recording what it is asked for.</summary>
        internal sealed class FakePredictor : IPrecursorPredictor
        {
            public List<string> Requested { get; } = new List<string>();

            public string Identity => @"fake-predictor";

            public List<PredictedPrecursor> Predict(IReadOnlyList<PredictionRequest> requests, string workDirectory, bool withCcs)
            {
                var result = new List<PredictedPrecursor>();
                foreach (var request in requests)
                {
                    Requested.Add(request.Form.Key);
                    var entry = Entry(request.Form, 0, false, request.Proteins);
                    result.Add(withCcs ? new PredictedPrecursor(entry, 0.9, 400.0 + request.Form.Sequence.Length) : new PredictedPrecursor(entry));
                }
                return result;
            }
        }
    }
}
