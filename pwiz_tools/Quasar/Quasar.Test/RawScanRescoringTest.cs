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
using pwiz.Quasar.Rescoring;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The raw-scan rescoring mode (doc 13, <c>--search raw</c>): the per-charge hyperscore
    /// filter, runs of consecutive candidate scans and the label-blind choice of a pair's run, the
    /// widened bounds, and a synthetic run end to end, with and without the prefilter.
    /// </summary>
    [TestClass]
    public class RawScanRescoringTest
    {
        /// <summary>
        /// The q at a score is the decoys over the targets at or above it (ties sharing it), made
        /// monotone, separately per charge; the cut keeps every PSM at or above one score per
        /// charge, targets and decoys alike.
        /// </summary>
        [TestMethod]
        public void TestRawScanHyperscoreFilter()
        {
            // Charge 2, best first: T T T D T D T D D T. Running D/T at each PSM:
            // 0 0 0 1/3 1/4 2/4 2/5 3/5 4/5 4/6; monotone q: 0 0 0 .25 .25 .4 .4 .6 .6667 .6667.
            var scores = new[] { 50f, 45f, 40f, 35f, 30f, 25f, 20f, 15f, 10f, 5f };
            var decoys = new[] { false, false, false, true, false, true, false, true, true, false };
            AssertThreshold(scores, decoys, 0.3, 30f, 4, 1);
            AssertThreshold(scores, decoys, 0.5, 20f, 5, 2);
            AssertThreshold(scores, decoys, 0.7, 5f, 6, 4);
            AssertThreshold(scores, decoys, 0.0, 40f, 3, 0);
            // A tie shares the q of its last member: a decoy tied with the third target counts against it.
            var tied = new[] { 50f, 45f, 40f, 40f, 30f };
            var tiedDecoys = new[] { false, false, false, true, false };
            AssertThreshold(tied, tiedDecoys, 0.0, 45f, 2, 0);
            AssertThreshold(tied, tiedDecoys, 0.5, 30f, 4, 1);
            // Only decoys: nothing passes.
            AssertThreshold(new[] { 9f, 8f }, new[] { true, true }, 0.7, float.PositiveInfinity, 0, 0);

            // Per charge: the same scores at charge 3 with every PSM a decoy keep nothing there.
            var filter = new HyperscoreFilter();
            for (int i = 0; i < scores.Length; i++)
            {
                filter.Add(2, scores[i], decoys[i]);
                filter.Add(3, scores[i], true);
            }
            filter.Compute(0.5);
            Assert.AreEqual(2, filter.Summary.Count);
            Assert.AreEqual(20f, filter.Summary[0].Threshold);
            Assert.IsTrue(filter.Passes(2, 20f) && filter.Passes(2, 25f) && !filter.Passes(2, 19.9f));
            Assert.IsFalse(filter.Passes(3, 50f));
            Assert.IsFalse(filter.Passes(4, 50f));

            // Per specificity: semi-specific decoys at charge 2 leave the fully specific threshold
            // where it was and keep nothing of their own group.
            var split = new HyperscoreFilter();
            for (int i = 0; i < scores.Length; i++)
            {
                split.Add(2, scores[i], decoys[i]);
                split.Add(2, Search.Specificity.c_term_only, scores[i] + 1f, true);
            }
            split.Compute(0.5);
            Assert.AreEqual(2, split.Summary.Count);
            Assert.AreEqual(Search.Specificity.full, split.Summary[0].Specificity);
            Assert.AreEqual(20f, split.Summary[0].Threshold);
            Assert.AreEqual(Search.Specificity.c_term_only, split.Summary[1].Specificity);
            Assert.IsTrue(split.Passes(2, Search.Specificity.full, 20f));
            Assert.IsFalse(split.Passes(2, Search.Specificity.c_term_only, 60f));
            Assert.IsFalse(split.Passes(2, Search.Specificity.n_term_only, 60f));
        }

        /// <summary>
        /// Candidate scans of a form in a window at most two searched scans apart are one run: its
        /// apex the best scan's time, its bounds the first and last scans'. A form keeps its best
        /// run (hyperscore, then scans); the pair takes the better of its members' runs whatever
        /// their labels, and is scored at it widened to the apex plus and minus half the peak width.
        /// </summary>
        [TestMethod]
        public void TestRawScanRunsAndPairs()
        {
            // Window 0 has searched scans at positions 0..9 (one per 0.01 min from 10 min); window 1 likewise.
            var scans = new List<SearchedScan>();
            for (int w = 0; w < 2; w++)
            {
                for (int p = 0; p < 10; p++)
                    scans.Add(new SearchedScan(w, p, 10.0 + 0.01 * p));
            }
            const uint target = 1, decoy = 2, other = 3;
            var candidates = new List<RawCandidate>
            {
                // Target, charge 2: scans 0, 2 (gap 2: one run) and 5, 6 (a second run, best 30).
                new RawCandidate(0, target, 2, false, 10f),
                new RawCandidate(2, target, 2, false, 12f),
                new RawCandidate(5, target, 2, false, 30f),
                new RawCandidate(6, target, 2, false, 20f),
                // The same target at charge 3 is another form.
                new RawCandidate(1, target, 3, false, 40f),
                // Its decoy, charge 2: one run of 3 scans (7, 8, 9) with best 25.
                new RawCandidate(9, decoy, 2, true, 22f),
                new RawCandidate(7, decoy, 2, true, 25f),
                new RawCandidate(8, decoy, 2, true, 24f),
                // Another peptide in window 1 at scans 3 and 4 and at scan 0 of window 1 (index 10): two runs, same hyperscore,
                // the one with more scans kept.
                new RawCandidate(13, other, 2, false, 15f),
                new RawCandidate(14, other, 2, false, 15f),
                new RawCandidate(10, other, 2, false, 9f)
            };
            var collapser = new ScanRuns();
            var runs = collapser.BestRuns(candidates, scans);
            Assert.AreEqual(6, collapser.Runs);
            Assert.AreEqual(2, collapser.SingleScanRuns);
            Assert.AreEqual(4, runs.Count);
            var targetRun = runs.Single(r => r.Peptide == target && r.Charge == 2);
            Assert.AreEqual(30f, targetRun.Hyperscore);
            Assert.AreEqual(2, targetRun.ScanCount);
            Assert.AreEqual(10.05, targetRun.Apex, 1e-9);
            Assert.AreEqual(10.05, targetRun.Start, 1e-9);
            Assert.AreEqual(10.06, targetRun.End, 1e-9);
            var decoyRun = runs.Single(r => r.Peptide == decoy);
            Assert.IsTrue(decoyRun.Decoy);
            Assert.AreEqual(3, decoyRun.ScanCount);
            Assert.AreEqual(10.07, decoyRun.Apex, 1e-9);
            Assert.AreEqual(10.09, decoyRun.End, 1e-9);
            var otherRun = runs.Single(r => r.Peptide == other);
            Assert.AreEqual(2, otherRun.ScanCount);
            Assert.AreEqual(1, otherRun.Window);

            // The pair of the target and its decoy takes the target's run (30 beats 25); were the
            // decoy's run better, the target would be scored at it too.
            var form = new PeptideForm(@"ELVISLIVESK", new double[11], 2);
            for (int round = 0; round < 2; round++)
            {
                var decoyRunHere = round == 0 ? decoyRun : new ScanRun
                {
                    Peptide = decoy, Charge = 2, Decoy = true, Hyperscore = 35f, Apex = 12.0, Start = 11.99, End = 12.01, ScanCount = 3
                };
                var pairRuns = new List<ScanRun> { targetRun, decoyRunHere };
                var selector = new PairSelector();
                selector.Add(form, false, new[] { @"P1" }, new[] { new CandidateHit(targetRun.Hyperscore, 0, false) });
                selector.Add(form.Reverse(), true, new[] { @"P1" }, new[] { new CandidateHit(decoyRunHere.Hyperscore, 1, true) });
                var pairs = selector.Select(i => pairRuns[i].Bounds, new HashSet<string>(), out _);
                var bounds = pairs.Single().Bounds.Single();
                var expected = round == 0 ? targetRun : decoyRunHere;
                Assert.AreEqual(expected.Apex, bounds.Apex, 1e-12);
                Assert.AreEqual(expected.Start, bounds.Start, 1e-12);
                Assert.AreEqual(round == 1, pairs.Single().Hits[0].Decoy);
            }

            // Widened: a short run grows to the apex +- the half width; a longer side stays.
            var widened = ScanRuns.Widen(new CandidateBounds(10.0, 9.99, 10.2), 0.067);
            Assert.AreEqual(10.0, widened.Apex);
            Assert.AreEqual(10.0 - 0.067, widened.Start, 1e-12);
            Assert.AreEqual(10.2, widened.End, 1e-12);
            var unchanged = ScanRuns.Widen(new CandidateBounds(10.0, 9.8, 10.2), 0.067);
            Assert.AreEqual(9.8, unchanged.Start, 1e-12);
            Assert.AreEqual(10.2, unchanged.End, 1e-12);
        }

        /// <summary>
        /// The synthetic run through Quasar in raw-scan mode: each peptide is found from its raw
        /// scans and scored near its own apex, at bounds at least the measured peak width wide; the
        /// same with the database built through the prefilter in chunks of one protein.
        /// </summary>
        [TestMethod]
        public void TestRawScanSyntheticRun()
        {
            var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.IsNull(Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw", Program.ARG_SEARCH, Program.SEARCH_RAW }, error));
            StringAssert.Contains(error.ToString(), Program.ARG_RESCORE);
            Assert.IsNull(Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw", Program.ARG_SEARCH, @"scans" }, error));
            var parsed = Program.ParseSettings(new[]
            {
                Program.ARG_INPUT, @"run.raw", Program.ARG_SEARCH, Program.SEARCH_RAW, Program.ARG_RESCORE, @"search.json",
                Program.ARG_RESCORE_MODEL, @"model.zip", Program.ARG_RESCORE_OSPREY, @"Osprey.exe", Program.ARG_RESCORE_MAX_HITS, @"64",
                Program.ARG_RESCORE_FILTER_Q, @"0.5", Program.ARG_RESCORE_PEAK_WIDTH, @"0.2",
                Program.ARG_RESCORE_PERSISTENT_PEAKS, Program.VALUE_OFF, Program.ARG_RESCORE_PEAKS, Program.PEAKS_RUN
            }, error);
            Assert.IsTrue(parsed.Rescore.RawScans);
            Assert.AreEqual(0, parsed.Rescore.PersistRequired);
            Assert.IsFalse(parsed.Rescore.OspreyPeaks);
            Assert.IsNull(Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw", Program.ARG_RESCORE, @"search.json",
                Program.ARG_SEARCH, Program.SEARCH_RAW, Program.ARG_RESCORE_PERSISTENT_PEAKS, @"3/2" }, error));
            Assert.AreEqual(64, parsed.Rescore.MaxPreliminaryHits);
            Assert.AreEqual(0.5, parsed.Rescore.FilterQ);
            Assert.IsNull(parsed.Rescore.SplitBySpecificity);
            foreach (string value in new[] { Program.VALUE_ON, Program.VALUE_OFF })
            {
                var split = Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw", Program.ARG_RESCORE, @"search.json",
                    Program.ARG_RESCORE_MODEL, @"model.zip", Program.ARG_RESCORE_OSPREY, @"Osprey.exe",
                    Program.ARG_SEARCH, Program.SEARCH_RAW, Program.ARG_RESCORE_SPECIFICITY_SPLIT, value }, error);
                Assert.AreEqual(value == Program.VALUE_ON, split.Rescore.SplitBySpecificity);
            }
            Assert.IsNull(Program.ParseSettings(new[] { Program.ARG_INPUT, @"run.raw", Program.ARG_RESCORE, @"search.json",
                Program.ARG_RESCORE_MODEL, @"model.zip", Program.ARG_RESCORE_OSPREY, @"Osprey.exe",
                Program.ARG_SEARCH, Program.SEARCH_RAW, Program.ARG_RESCORE_SPECIFICITY_SPLIT, @"yes" }, error));
            Assert.AreEqual(0.2, parsed.Rescore.PeakWidth);

            foreach (bool prefilter in new[] { false, true })
            {
                using (var folder = new FileIoTempDir())
                {
                    var synthetic = RescoringTest.SyntheticRun();
                    string input = folder.File(@"synthetic.mzML");
                    synthetic.Write(input);
                    string fasta = folder.File(@"synthetic.fasta");
                    File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFK\n>sp|SYN2|SYN2_HUMAN\nQTALVELLKGGGSSSWWWPPPK\n");
                    string config = folder.File(@"search.json");
                    File.WriteAllText(config, RescoringTest.SearchConfig(fasta, prefilter));
                    var log = new StringWriter(CultureInfo.InvariantCulture);
                    var settings = new PipelineSettings
                    {
                        InputPath = input,
                        OutputPath = folder.File(@"synthetic.quasar.mzML"),
                        Threads = 2,
                        Rescore = new RescoreSettings
                        {
                            SearchConfigPath = config,
                            CacheDirectory = folder.File(@"library"),
                            Predictor = new RescoringTest.FakePredictor(),
                            RawScans = true,
                            // 8 library entries are too few for Percolator once each decoy picks its own
                            // peak; Osprey's peak picking is tested in RescoringTest.TestRescoringOspreyPicksThePeak.
                            OspreyPeaks = false
                        }
                    };
                    new QuasarPipeline(settings, log).Run();
                    Assert.IsFalse(File.Exists(settings.OutputPath), log.ToString());
                    if (prefilter)
                        StringAssert.Contains(log.ToString(), string.Format(QuasarResources.RawScan_Prefilter_chunk, 2, 1, string.Empty, string.Empty, string.Empty).Split(',')[0]);
                    string tsv = folder.File(@"synthetic" + CandidateRescoring.EXT_TSV);
                    Assert.IsTrue(File.Exists(tsv), log.ToString());
                    Assert.IsTrue(File.Exists(folder.File(@"synthetic" + CandidateRescoring.EXT_BLIB)), log.ToString());
                    var rows = File.ReadAllLines(tsv).Skip(1).Select(line => line.Split('\t')).ToList();
                    foreach (var peptide in synthetic.Peptides)
                    {
                        var row = rows.FirstOrDefault(r => r[1] == @"1" && r[3] == peptide.Sequence);
                        Assert.IsNotNull(row, peptide.Sequence + Environment.NewLine + log);
                        double apex = double.Parse(row[7], CultureInfo.InvariantCulture);
                        double start = double.Parse(row[8], CultureInfo.InvariantCulture);
                        double end = double.Parse(row[9], CultureInfo.InvariantCulture);
                        Assert.AreEqual(peptide.Shape.Mode, apex, 0.05, peptide.Sequence + Environment.NewLine + log);
                        Assert.IsTrue(end - start >= 0.02, peptide.Sequence + Environment.NewLine + log);
                    }
                }
            }
        }

        /// <summary>
        /// The chunked search (prefilter, one protein per chunk) gives the whole-database search's
        /// candidates: the same scans, forms, charges, labels and hyperscores, with a form shared by
        /// two proteins (so found in two chunks) held once.
        /// </summary>
        [TestMethod]
        public void TestRawScanChunkedEqualsWhole()
        {
            using (var folder = new FileIoTempDir())
            {
                var synthetic = RescoringTest.SyntheticRun();
                string input = folder.File(@"synthetic.mzML");
                synthetic.Write(input);
                string fasta = folder.File(@"synthetic.fasta");
                File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFK\n>sp|SYN2|SYN2_HUMAN\nQTALVELLKGGGSSSWWWPPPK\n" +
                                         ">sp|SYN3|SYN3_HUMAN\nMGGRAEFVEVTKQTALVELLK\n");
                var run = IO.RunReader.Read(input);
                var results = new List<HashSet<string>>();
                foreach (bool prefilter in new[] { false, true })
                {
                    string config = folder.File(prefilter ? @"chunked.json" : @"whole.json");
                    File.WriteAllText(config, RescoringTest.SearchConfig(fasta, prefilter));
                    var log = new StringWriter(CultureInfo.InvariantCulture);
                    var search = new RawScanSearch(Search.SearchSettings.Read(config), 2, s => log.WriteLine(s)) { FilterQ = 1.0 };
                    var candidates = search.Run(run, folder.File(@"work"));
                    Assert.AreNotEqual(0, candidates.Count, log.ToString());
                    Assert.AreEqual(prefilter ? 3 : 0, search.PrefilterChunks);
                    var keys = new HashSet<string>(candidates.Select(c => string.Join(@"|", c.Spectrum,
                        search.Peptides[c.Peptide].ToString(search.Modifications), c.Charge, c.Decoy,
                        c.Hyperscore.ToString(@"R", CultureInfo.InvariantCulture))));
                    Assert.AreEqual(candidates.Count, keys.Count, @"a form held twice for one scan and charge");
                    results.Add(keys);
                }
                Assert.IsTrue(results[0].SetEquals(results[1]),
                    string.Join(Environment.NewLine, results[0].Except(results[1]).Take(5)) + Environment.NewLine + @"--" + Environment.NewLine +
                    string.Join(Environment.NewLine, results[1].Except(results[0]).Take(5)));
            }
        }

        /// <summary>
        /// Split by specificity, a semi-specific search keeps at most its preliminary-hit cap of each
        /// specificity per scan (TestPreliminaryHitsPerSpecificity shows a second class getting its
        /// own slot; this synthetic run has fully specific candidates only), its filter groups carry
        /// their specificity, and the chunked search still finds what the whole-database search
        /// finds. Only a semi-specific digest is split by default.
        /// </summary>
        [TestMethod]
        public void TestRawScanSpecificitySplit()
        {
            using (var folder = new FileIoTempDir())
            {
                var synthetic = RescoringTest.SyntheticRun();
                string input = folder.File(@"synthetic.mzML");
                synthetic.Write(input);
                string fasta = folder.File(@"synthetic.fasta");
                File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFK\n>sp|SYN2|SYN2_HUMAN\nQTALVELLKGGGSSSWWWPPPK\n" +
                                         ">sp|SYN3|SYN3_HUMAN\nMGGRAEFVEVTKQTALVELLK\n");
                var run = IO.RunReader.Read(input);
                const int cap = 1;
                var results = new List<HashSet<string>>();
                foreach (bool prefilter in new[] { false, true })
                {
                    string config = folder.File(prefilter ? @"chunked.json" : @"whole.json");
                    File.WriteAllText(config, RescoringTest.SearchConfig(fasta, prefilter)
                        .Replace(@"""c_terminal"": true", @"""c_terminal"": true, ""semi_enzymatic"": true"));
                    var settings = Search.SearchSettings.Read(config);
                    Assert.IsTrue(RawScanSearch.IsSemiSpecific(settings));
                    var log = new StringWriter(CultureInfo.InvariantCulture);
                    var search = new RawScanSearch(settings, 2, s => log.WriteLine(s))
                    {
                        FilterQ = 1.0, MaxPreliminaryHits = cap, SplitBySpecificity = true
                    };
                    var candidates = search.Run(run, folder.File(@"work"));
                    Assert.AreNotEqual(0, candidates.Count, log.ToString());
                    foreach (var scan in candidates.GroupBy(c => c.Spectrum))
                    {
                        foreach (var group in scan.GroupBy(c => search.Peptides[c.Peptide].Specificity))
                            Assert.IsTrue(group.Count() <= cap, @"more than the cap of one specificity in a scan");
                    }
                    Assert.IsTrue(search.Filter.Summary.Any(g => g.Specificity == Search.Specificity.full));
                    results.Add(new HashSet<string>(candidates.Select(c => string.Join(@"|", c.Spectrum,
                        search.Peptides[c.Peptide].ToString(search.Modifications), search.Peptides[c.Peptide].Specificity, c.Charge,
                        c.Decoy, c.Hyperscore.ToString(@"R", CultureInfo.InvariantCulture)))));
                }
                Assert.IsTrue(results[0].SetEquals(results[1]),
                    string.Join(Environment.NewLine, results[0].Except(results[1]).Take(5)) + Environment.NewLine + @"--" + Environment.NewLine +
                    string.Join(Environment.NewLine, results[1].Except(results[0]).Take(5)));

                string tryptic = folder.File(@"tryptic.json");
                File.WriteAllText(tryptic, RescoringTest.SearchConfig(fasta));
                Assert.IsFalse(RawScanSearch.IsSemiSpecific(Search.SearchSettings.Read(tryptic)));
            }
        }

        /// <summary>
        /// The tryptic raw-scan index defaults: a fully tryptic digest gets the y-only index and the
        /// preliminary minimum of 3; a semi-specific digest, or a configuration that sets
        /// index_ion_kinds, keeps its own; a configured min_preliminary_matched is kept. The raw-scan
        /// options default to 2-of-3 persistent peaks and Osprey's peak picking.
        /// </summary>
        [TestMethod]
        public void TestRawScanTrypticDefaults()
        {
            using (var folder = new FileIoTempDir())
            {
                string fasta = folder.File(@"synthetic.fasta");
                File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFK\n");
                string tryptic = RescoringTest.SearchConfig(fasta);
                var cases = new (string Config, bool Applied, int? Minimum)[]
                {
                    (tryptic, true, RawScanSearch.TRYPTIC_MIN_PRELIMINARY_MATCHED),
                    (tryptic.Replace(@"""c_terminal"": true", @"""c_terminal"": true, ""semi_enzymatic"": true"), false, null),
                    (tryptic.Replace(@"""database"": {", @"""database"": { ""index_ion_kinds"": [""b"", ""y""],"), false, null),
                    (@"{ ""min_preliminary_matched"": 5, " + tryptic.TrimStart().Substring(1), true, 5)
                };
                for (int i = 0; i < cases.Length; i++)
                {
                    string path = folder.File(@"config" + i + @".json");
                    File.WriteAllText(path, cases[i].Config);
                    var settings = Search.SearchSettings.Read(path);
                    Assert.AreEqual(cases[i].Applied, RawScanSearch.ApplyTrypticIndexDefaults(settings), i.ToString(CultureInfo.InvariantCulture));
                    Assert.AreEqual(cases[i].Minimum, settings.MinPreliminaryMatched, i.ToString(CultureInfo.InvariantCulture));
                    if (cases[i].Applied)
                        CollectionAssert.AreEqual(new[] { Search.Kind.y }, settings.Database.IndexIonKinds);
                }
            }
            var defaults = new RescoreSettings();
            Assert.IsTrue(defaults.OspreyPeaks);
            Assert.AreEqual(2, defaults.PersistRequired);
            Assert.AreEqual(3, defaults.PersistSpan);
        }

        /// <summary>
        /// A y-only index (index_ion_kinds) holds only y fragments yet full scoring still matches b
        /// and y; min_preliminary_matched drops hits with too few index matches before full scoring.
        /// </summary>
        [TestMethod]
        public void TestRawScanYIndex()
        {
            using (var folder = new FileIoTempDir())
            {
                var synthetic = RescoringTest.SyntheticRun();
                string input = folder.File(@"synthetic.mzML");
                synthetic.Write(input);
                string fasta = folder.File(@"synthetic.fasta");
                File.WriteAllText(fasta, ">sp|SYN1|SYN1_HUMAN\nMKAEFVEVTKYLYEIARDLGEEHFK\n>sp|SYN2|SYN2_HUMAN\nQTALVELLKGGGSSSWWWPPPK\n");
                var run = IO.RunReader.Read(input);
                string baseConfig = RescoringTest.SearchConfig(fasta);
                string yConfig = baseConfig.Replace(@"""database"": {", @"""database"": { ""index_ion_kinds"": [""y""],");
                Assert.AreNotEqual(baseConfig, yConfig);

                var counts = new List<int>();
                foreach (int minimum in new[] { 0, 3, 1000 })
                {
                    string config = folder.File(@"y" + minimum + @".json");
                    File.WriteAllText(config, @"{ ""min_preliminary_matched"": " + minimum + @", " + yConfig.TrimStart().Substring(1));
                    var settings = Search.SearchSettings.Read(config);
                    Assert.AreEqual(minimum, settings.MinPreliminaryMatched);
                    var parameters = settings.Database.MakeParameters();
                    CollectionAssert.AreEqual(new[] { Search.Kind.y }, parameters.IndexIonKinds);
                    CollectionAssert.AreEqual(new[] { Search.Kind.b, Search.Kind.y }, parameters.IonKinds);
                    var database = parameters.Build(Search.Fasta.Read(parameters.Fasta, parameters.DecoyTag, parameters.GenerateDecoys));
                    Assert.AreEqual(database.Peptides.Sum(p => (long)Math.Max(0, p.Sequence.Length - 1 - parameters.MinIonIndex)), database.Size);

                    var log = new StringWriter(CultureInfo.InvariantCulture);
                    var search = new RawScanSearch(settings, 2, s => log.WriteLine(s)) { FilterQ = 1.0 };
                    var candidates = search.Run(run, folder.File(@"work" + minimum));
                    counts.Add(candidates.Count);
                    if (minimum == 1000)
                        continue;
                    foreach (var peptide in synthetic.Peptides)
                    {
                        Assert.IsTrue(candidates.Any(c => !c.Decoy && search.Peptides[c.Peptide].ToString() == peptide.Sequence),
                            peptide.Sequence + Environment.NewLine + log);
                    }
                }
                Assert.IsTrue(counts[0] >= counts[1], string.Join(@",", counts));
                Assert.AreEqual(0, counts[2]);
            }
        }

        /// <summary>
        /// Persistent peaks: a peak seen in 3 of 4 consecutive scans stays in each scan that has it,
        /// a peak seen in one scan (or in 2 of 4) goes, and the kept peaks are cut to the most intense.
        /// </summary>
        [TestMethod]
        public void TestPersistentPeaks()
        {
            Assert.IsTrue(PersistentPeaks.Persists(new[] { true, false, true, true }, 0, 3, 4));
            Assert.IsFalse(PersistentPeaks.Persists(new[] { true, false, false, true }, 0, 3, 4));
            Assert.IsTrue(PersistentPeaks.Persists(new[] { false, false, true, true, true }, 4, 3, 4));
            Assert.IsFalse(PersistentPeaks.Persists(new[] { true, true, false, false, false, true }, 5, 3, 4));

            // Peak 500 in scans 0, 2, 3 (3 of 4); 700 only in scan 1; 900 in scans 0 and 3 (2 of 4).
            var scans = new[]
            {
                Scan(new[] { 500f, 900f }, new[] { 10f, 20f }),
                Scan(new[] { 500.0001f + 1f, 700f }, new[] { 10f, 30f }),
                Scan(new[] { 500.002f }, new[] { 10f }),
                Scan(new[] { 499.998f, 900.001f, 950f }, new[] { 10f, 20f, 5f })
            };
            var filtered = PersistentPeaks.Filter(scans, 3, 4, Search.Tolerance.Ppm(-10f, 10f), 500, 2);
            CollectionAssert.AreEqual(new[] { 500f }, filtered[0].Masses);
            Assert.AreEqual(0, filtered[1].Masses.Length);
            CollectionAssert.AreEqual(new[] { 500.002f }, filtered[2].Masses);
            CollectionAssert.AreEqual(new[] { 499.998f }, filtered[3].Masses);
            Assert.AreEqual(scans[0].TotalIonCurrent, filtered[0].TotalIonCurrent);

            var capped = PersistentPeaks.Filter(new[] { scans[0], scans[0], scans[0] }, 2, 3, Search.Tolerance.Ppm(-10f, 10f), 1, 2);
            CollectionAssert.AreEqual(new[] { 900f }, capped[1].Masses);
        }

        private static Search.ProcessedSpectrum Scan(float[] masses, float[] intensities)
        {
            return new Search.ProcessedSpectrum
            {
                Level = 2,
                Masses = masses,
                Intensities = intensities,
                Charges = new byte[masses.Length],
                TotalIonCurrent = intensities.Sum()
            };
        }

        private static void AssertThreshold(float[] scores, bool[] decoys, double q, float threshold, int targets, int decoyCount)
        {
            var summary = HyperscoreFilter.Compete(scores.ToArray(), decoys.ToArray(), q);
            Assert.AreEqual(threshold, summary.Threshold, q.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual(targets, summary.KeptTargets, q.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual(decoyCount, summary.KeptDecoys, q.ToString(CultureInfo.InvariantCulture));
        }
    }
}
