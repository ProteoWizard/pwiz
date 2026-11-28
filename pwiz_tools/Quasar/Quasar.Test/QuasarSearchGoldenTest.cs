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
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Quasar Search held to the values Rust Sage (maccoss/sage f55630c, the CLI with
    /// --annotate-matches) wrote for small fixed inputs: Sage's own test spectrum, and 14 Quasar
    /// pseudo-spectra (Astral window 81) searched tryptic, semi-tryptic and non-specific, in
    /// wide-window and chimeric mode and with isotope errors; with the OpenMS hyperscore, every
    /// charge tried over a known one, fragments up to 2+ and seven ion types; with a Da fragment
    /// tolerance (also searched as the equivalent m/z tolerance); and through Sage's database
    /// prefilter, with and without its low-memory mode. Every case checks the database size
    /// (peptides and fragments, as Sage logs them), every PSM (peptide with its modifications,
    /// proteins, rank, masses, charge, digest fields, hyperscore and the other features) and every
    /// matched fragment (type, ordinal, charge, calculated and observed m/z, intensity).
    /// TestData/QuasarSearch/README.md says how the expected files were made.
    /// </summary>
    [TestClass]
    public class QuasarSearchGoldenTest
    {
        [TestMethod]
        public void TestSageGoldenSearches()
        {
            RunGoldenCase(@"sage-test", @"Q99536.fasta", @"LQSRPAAPPAPGPGQLTLR.mzML");
            RunGoldenCase(@"tryptic-wide", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"semi-wide", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"tryptic-narrow-iso", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"nonspecific-wide", @"nonspecific.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"openms-override", @"Q99536.fasta", @"LQSRPAAPPAPGPGQLTLR.mzML");
            RunGoldenCase(@"da-chimera", @"quasar-slice.fasta", @"quasar-slice.mzML");
            // The same search with its Da tolerance read as m/z (Th): every peak is singly charged
            // (no deisotoping) and fragments are tried at charge 1 only, so the windows and the
            // PSMs are Sage's, and the Th errors follow from Sage's masses and matched fragments.
            RunGoldenCase(@"da-chimera", @"quasar-slice.fasta", @"quasar-slice.mzML", true);
            RunGoldenCase(@"prefilter", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"prefilter-low-memory", @"quasar-slice.fasta", @"quasar-slice.mzML");
        }

        private static string DataPath(string name)
        {
            return SmallRaw.TestDataPath(@"QuasarSearch", name);
        }

        private static void RunGoldenCase(string name, string fastaName, string mzmlName, bool asMzTolerance = false)
        {
            var settings = SearchSettings.Read(DataPath(name + @".json"));
            settings.Database.Fasta = DataPath(fastaName);
            settings.AnnotateMatches = true;
            if (asMzTolerance)
            {
                Assert.AreEqual(ToleranceUnit.da, settings.FragmentTol.Unit, name);
                settings.FragmentTol = Tolerance.Mz(settings.FragmentTol.Lo, settings.FragmentTol.Hi);
            }

            var parameters = settings.Database.MakeParameters();
            var processor = settings.CreateSpectrumProcessor();
            var spectra = SageMzml.Read(DataPath(mzmlName)).Where(s => s.MsLevel != 1).Select(processor.Process)
                .Where(settings.IsSearchable).ToList();
            var golden = GoldenTable.Read(DataPath(name + @".golden.tsv"));
            var fasta = Fasta.Read(parameters.Fasta, parameters.DecoyTag, parameters.GenerateDecoys);
            var db = parameters.Prefilter
                ? BuildPrefiltered(settings, parameters, fasta, spectra, golden.Prefiltered, name)
                : parameters.Build(fasta);
            Assert.AreEqual(golden.Peptides, db.Peptides.Length, name);
            Assert.AreEqual(golden.Fragments, db.Fragments.Length, name);

            var scorer = settings.CreateScorer(db);
            var features = spectra.SelectMany(scorer.Score)
                .OrderBy(f => f.SpecId, StringComparer.Ordinal).ThenBy(f => f.Rank).ToList();
            Assert.AreEqual(golden.Rows.Count, features.Count, name);
            var fragmentRows = GoldenTable.Read(DataPath(name + @".fragments.tsv"), false).Rows;
            int fragmentRow = 0;
            for (int i = 0; i < features.Count; i++)
            {
                var feature = features[i];
                var row = golden.Rows[i];
                string where = string.Format(CultureInfo.InvariantCulture, @"{0} {1} rank {2}", name, row[@"scannr"], row[@"rank"]);
                AssertFeature(db, feature, row, where);
                var psmFragments = new List<Dictionary<string, string>>();
                foreach (var fragment in Matched(feature))
                {
                    Assert.IsTrue(fragmentRow < fragmentRows.Count, where);
                    var expected = fragmentRows[fragmentRow++];
                    AssertFragment(fragment, expected, row, where);
                    psmFragments.Add(expected);
                }

                if (asMzTolerance)
                {
                    AssertMzErrors(feature, row, psmFragments, where);
                }
                else
                {
                    Assert.IsNull(feature.FragmentMzError, where);
                    Assert.IsNull(feature.PrecursorMzError, where);
                }
            }

            Assert.AreEqual(fragmentRows.Count, fragmentRow, name);
        }

        /// <summary>
        /// Sage's database prefilter (sage-cli runner.rs, prefilter_peptides): the FASTA in chunks,
        /// each chunk's database searched with the preliminary score alone (QuickScore, keeping
        /// one more PSM per spectrum than reported, as Sage's runner does), and the peptides any
        /// spectrum kept merged into the database that is searched. Checks how many peptides each
        /// chunk kept against Sage's log.
        /// </summary>
        private static IndexedDatabase BuildPrefiltered(SearchSettings settings, DatabaseParameters parameters, Fasta fasta,
            List<ProcessedSpectrum> spectra, IList<int> expectedKept, string name)
        {
            parameters.AutoCalculatePrefilterChunkSize(fasta);
            Assert.IsTrue(parameters.PrefilterChunkSize < fasta.Targets.Count, name);
            var kept = new List<Peptide>();
            var keptPerChunk = new List<int>();
            foreach (var chunk in fasta.IterChunks(parameters.PrefilterChunkSize))
            {
                var chunkDb = parameters.Build(chunk);
                var scorer = settings.CreateScorer(chunkDb);
                scorer.ReportPsms = settings.ReportPsms + 1;
                var keep = new bool[chunkDb.Peptides.Length];
                foreach (var spectrum in spectra)
                    scorer.QuickScore(spectrum, parameters.PrefilterLowMemory, keep);
                var peptides = chunkDb.Peptides.Where((_, i) => keep[i]).ToList();
                keptPerChunk.Add(peptides.Count);
                kept.AddRange(peptides);
            }

            CollectionAssert.AreEqual(expectedKept.ToArray(), keptPerChunk.ToArray(), name);
            DatabaseParameters.ReorderPeptides(kept);
            return parameters.BuildFromPeptides(kept);
        }

        /// <summary>
        /// The Th errors of a PSM searched with an m/z tolerance, from Sage's values: the precursor's
        /// (expmass - calcmass - isotope error) / charge, in f32 as Quasar Search computes it, and the
        /// intensity-weighted mean absolute m/z error of Sage's matched fragments (all singly
        /// charged), to within the f32 rounding of those m/z values.
        /// </summary>
        private static void AssertMzErrors(Feature feature, Dictionary<string, string> row,
            List<Dictionary<string, string>> fragments, string where)
        {
            Assert.IsNotNull(feature.PrecursorMzError, where);
            Assert.IsNotNull(feature.FragmentMzError, where);
            float precursorError = (Float(row, @"expmass") - Float(row, @"calcmass") - Float(row, @"isotope_error")) /
                                   Int(row, @"charge");
            Assert.AreEqual(precursorError, feature.PrecursorMzError.Value, where);

            double weightedError = 0, totalIntensity = 0;
            foreach (var fragment in fragments)
            {
                Assert.AreEqual(1, Int(fragment, @"fragment_charge"), where);
                double intensity = Float(fragment, @"fragment_intensity");
                weightedError += intensity * Math.Abs(Float(fragment, @"fragment_mz_experimental") -
                                                      Float(fragment, @"fragment_mz_calculated"));
                totalIntensity += intensity;
            }

            Assert.AreEqual(weightedError / totalIntensity, feature.FragmentMzError.Value, 1e-4, where);
        }

        private static void AssertFeature(IndexedDatabase db, Feature feature, Dictionary<string, string> row, string where)
        {
            var peptide = db[feature.PeptideIdx];
            Assert.AreEqual(row[@"scannr"], feature.SpecId, where);
            Assert.AreEqual(Int(row, @"rank"), feature.Rank, where);
            Assert.AreEqual(row[@"peptide"], peptide.ToString(db.Modifications), where);
            Assert.AreEqual(row[@"proteins"], peptide.ProteinsString(db.DecoyTag, db.GenerateDecoys), where);
            Assert.AreEqual(Int(row, @"num_proteins"), peptide.Proteins.Length, where);
            Assert.AreEqual(Int(row, @"label"), feature.Label, where);
            Assert.AreEqual(Float(row, @"expmass"), feature.ExpMass, where);
            Assert.AreEqual(Float(row, @"calcmass"), feature.CalcMass, where);
            Assert.AreEqual(Int(row, @"charge"), feature.Charge, where);
            Assert.AreEqual(Int(row, @"peptide_len"), feature.PeptideLen, where);
            Assert.AreEqual(Int(row, @"missed_cleavages"), feature.MissedCleavages, where);
            Assert.AreEqual(Int(row, @"semi_enzymatic"), peptide.SemiEnzymatic ? 1 : 0, where);
            Assert.AreEqual(Float(row, @"isotope_error"), feature.IsotopeError, where);
            Assert.AreEqual(Float(row, @"precursor_ppm"), feature.DeltaMass, where);
            Assert.AreEqual(Float(row, @"fragment_ppm"), feature.AveragePpm, where);
            Assert.AreEqual(Double(row, @"hyperscore"), feature.Hyperscore, where);
            Assert.AreEqual(Double(row, @"delta_next"), feature.DeltaNext, where);
            Assert.AreEqual(Double(row, @"delta_best"), feature.DeltaBest, where);
            Assert.AreEqual(Float(row, @"rt"), feature.Rt, where);
            Assert.AreEqual(Int(row, @"matched_peaks"), feature.MatchedPeaks, where);
            Assert.AreEqual(Int(row, @"longest_b"), feature.LongestB, where);
            Assert.AreEqual(Int(row, @"longest_y"), feature.LongestY, where);
            Assert.AreEqual(Float(row, @"longest_y_pct"), feature.LongestYPct, where);
            Assert.AreEqual(Float(row, @"matched_intensity_pct"), feature.MatchedIntensityPct, where);
            Assert.AreEqual(Int(row, @"scored_candidates"), feature.ScoredCandidates, where);
            Assert.AreEqual(Double(row, @"poisson"), feature.Poisson, where);
            Assert.AreEqual(Float(row, @"ms2_intensity"), feature.Ms2Intensity, where);
        }

        private static void AssertFragment((Kind Kind, int Ordinal, int Charge, float MzCalculated, float MzExperimental,
            float Intensity) fragment, Dictionary<string, string> expected, Dictionary<string, string> psm, string where)
        {
            Assert.AreEqual(psm[@"scannr"], expected[@"scannr"], where);
            Assert.AreEqual(psm[@"rank"], expected[@"rank"], where);
            Assert.AreEqual(expected[@"fragment_type"], fragment.Kind.ToString(), where);
            Assert.AreEqual(Int(expected, @"fragment_ordinals"), fragment.Ordinal, where);
            Assert.AreEqual(Int(expected, @"fragment_charge"), fragment.Charge, where);
            Assert.AreEqual(Float(expected, @"fragment_mz_calculated"), fragment.MzCalculated, where);
            Assert.AreEqual(Float(expected, @"fragment_mz_experimental"), fragment.MzExperimental, where);
            Assert.AreEqual(Float(expected, @"fragment_intensity"), fragment.Intensity, where);
        }

        private static IEnumerable<(Kind, int, int, float, float, float)> Matched(Feature feature)
        {
            var f = feature.Fragments;
            for (int i = 0; i < f.Kinds.Count; i++)
                yield return (f.Kinds[i], f.FragmentOrdinals[i], f.Charges[i], f.MzCalculated[i], f.MzExperimental[i], f.Intensities[i]);
        }

        private static int Int(Dictionary<string, string> row, string column)
        {
            return int.Parse(row[column], CultureInfo.InvariantCulture);
        }

        /// <summary>Sage writes shortest round-trip text (ryu), so parsing recovers the exact value.</summary>
        private static float Float(Dictionary<string, string> row, string column)
        {
            return float.Parse(row[column], NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static double Double(Dictionary<string, string> row, string column)
        {
            return double.Parse(row[column], NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A tab-separated golden file: an optional "# peptides=N fragments=M" line (with
        /// "prefiltered=a,b,..." for a prefiltered database: the peptides kept per FASTA chunk), a
        /// header, rows.
        /// </summary>
        private sealed class GoldenTable
        {
            public static GoldenTable Read(string path, bool hasCounts = true)
            {
                var lines = File.ReadAllLines(path);
                var table = new GoldenTable();
                int start = 0;
                if (hasCounts)
                {
                    var counts = lines[0].TrimStart('#').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(kv => kv.Split('=')).ToDictionary(kv => kv[0], kv => kv[1]);
                    table.Peptides = ParseInt(counts[@"peptides"]);
                    table.Fragments = ParseInt(counts[@"fragments"]);
                    if (counts.TryGetValue(@"prefiltered", out var prefiltered))
                        table.Prefiltered.AddRange(prefiltered.Split(',').Select(ParseInt));
                    start = 1;
                }

                var header = lines[start].Split('\t');
                foreach (var line in lines.Skip(start + 1).Where(l => l.Length > 0))
                {
                    var values = line.Split('\t');
                    table.Rows.Add(header.Select((h, i) => (h, values[i])).ToDictionary(p => p.h, p => p.Item2));
                }

                return table;
            }

            public int Peptides { get; private set; }
            public int Fragments { get; private set; }

            /// <summary>The peptides Sage's prefilter kept from each FASTA chunk; empty without a prefilter.</summary>
            public List<int> Prefiltered { get; } = new List<int>();

            public List<Dictionary<string, string>> Rows { get; } = new List<Dictionary<string, string>>();

            private static int ParseInt(string text)
            {
                return int.Parse(text, CultureInfo.InvariantCulture);
            }
        }
    }
}
