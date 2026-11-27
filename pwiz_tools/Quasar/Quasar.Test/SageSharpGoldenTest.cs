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
using pwiz.Quasar.SageSharp;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// SageSharp held to the values Rust Sage (maccoss/sage f55630c, the CLI with
    /// --annotate-matches) wrote for small fixed inputs: Sage's own test spectrum, and 14 Quasar
    /// pseudo-spectra (Astral window 81) searched tryptic, semi-tryptic and non-specific, in
    /// wide-window and chimeric mode and with isotope errors. Every case checks the database size
    /// (peptides and fragments, as Sage logs them), every PSM (peptide with its modifications,
    /// proteins, rank, masses, charge, digest fields, hyperscore and the other features) and every
    /// matched fragment (type, ordinal, charge, calculated and observed m/z, intensity).
    /// TestData/SageSharp/README.md says how the expected files were made.
    /// </summary>
    [TestClass]
    public class SageSharpGoldenTest
    {
        [TestMethod]
        public void TestSageGoldenSearches()
        {
            RunGoldenCase(@"sage-test", @"Q99536.fasta", @"LQSRPAAPPAPGPGQLTLR.mzML");
            RunGoldenCase(@"tryptic-wide", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"semi-wide", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"tryptic-narrow-iso", @"quasar-slice.fasta", @"quasar-slice.mzML");
            RunGoldenCase(@"nonspecific-wide", @"nonspecific.fasta", @"quasar-slice.mzML");
        }

        private static string DataPath(string name)
        {
            return SmallRaw.TestDataPath(@"SageSharp", name);
        }

        private static void RunGoldenCase(string name, string fastaName, string mzmlName)
        {
            var settings = SearchSettings.Read(DataPath(name + @".json"));
            settings.Database.Fasta = DataPath(fastaName);
            settings.AnnotateMatches = true;
            var parameters = settings.Database.MakeParameters();
            var db = parameters.Build(Fasta.Read(parameters.Fasta, parameters.DecoyTag, parameters.GenerateDecoys));

            var golden = GoldenTable.Read(DataPath(name + @".golden.tsv"));
            Assert.AreEqual(golden.Peptides, db.Peptides.Length, name);
            Assert.AreEqual(golden.Fragments, db.Fragments.Length, name);

            var processor = settings.CreateSpectrumProcessor();
            var scorer = settings.CreateScorer(db);
            var features = new List<Feature>();
            foreach (var raw in SageMzml.Read(DataPath(mzmlName)).Where(s => s.MsLevel != 1))
            {
                var spectrum = processor.Process(raw);
                if (settings.IsSearchable(spectrum))
                    features.AddRange(scorer.Score(spectrum));
            }

            features = features.OrderBy(f => f.SpecId, StringComparer.Ordinal).ThenBy(f => f.Rank).ToList();
            Assert.AreEqual(golden.Rows.Count, features.Count, name);
            var fragmentRows = GoldenTable.Read(DataPath(name + @".fragments.tsv"), false).Rows;
            int fragmentRow = 0;
            for (int i = 0; i < features.Count; i++)
            {
                var feature = features[i];
                var row = golden.Rows[i];
                string where = string.Format(CultureInfo.InvariantCulture, @"{0} {1} rank {2}", name, row[@"scannr"], row[@"rank"]);
                AssertFeature(db, feature, row, where);
                foreach (var fragment in Matched(feature))
                {
                    Assert.IsTrue(fragmentRow < fragmentRows.Count, where);
                    AssertFragment(fragment, fragmentRows[fragmentRow++], row, where);
                }
            }

            Assert.AreEqual(fragmentRows.Count, fragmentRow, name);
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

        /// <summary>A tab-separated golden file: an optional "# peptides=N fragments=M" line, a header, rows.</summary>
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
                        .Select(kv => kv.Split('=')).ToDictionary(kv => kv[0], kv => int.Parse(kv[1], CultureInfo.InvariantCulture));
                    table.Peptides = counts[@"peptides"];
                    table.Fragments = counts[@"fragments"];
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
            public List<Dictionary<string, string>> Rows { get; } = new List<Dictionary<string, string>>();
        }
    }
}
