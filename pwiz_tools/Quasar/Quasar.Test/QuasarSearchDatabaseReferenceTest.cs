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
    /// Quasar Search's protein database against Rust Sage (sage-core, maccoss/sage f55630c) on the same
    /// inputs: FASTA parsing (headers, multi-line and CRLF sequences, blank lines, decoy tags,
    /// generated decoys, contaminant-style accessions), FASTA chunks and the prefilter chunk size,
    /// digestion edge cases, every peptide of a database with terminal modifications of each kind
    /// (TestData/QuasarSearch/terminal-mods.peptides.tsv), and the fragment index's page search across
    /// buckets (pagesearch.tsv). TestData/QuasarSearch/README.md says how the reference was made.
    /// </summary>
    [TestClass]
    public class QuasarSearchDatabaseReferenceTest
    {
        /// <summary>Headers with descriptions, a tab, leading spaces; CRLF and LF; blank and padded lines.</summary>
        private const string FASTA_TEXT =
            ">sp|P1|ONE_HUMAN Protein one OS=Homo sapiens\r\nMKWVTFISLLFLFSSAYSR\r\n  GVFRRDAHK  \r\n\r\nSEVAHRFK\n" +
            ">rev_sp|P1|ONE_HUMAN\nKFRHAVESKHADRRFVGRSYAS\n\n>sp|rev_P2\tdecoy inside\nLLKAAEKPEPTIDEK\n" +
            ">Cont_P3 keratin\nMSKGPAVGIDLGTTYSCVGVFQHGK\n>  CON__P4   leading spaces\nAAAKLLLR\n>decoy_P5\nPEPTIDERK\n" +
            ">REV_P6 upper case tag\nMKLLLKPPPR\n>sp|P7\nMEEPQSDPSVEPPLSQETFSDLWKLLPENNVLSPLPSQAMDDLMLSPDDIEQWFTEDPGPDEAPR\n";

        /// <summary>
        /// X and B residues (their peptides are dropped), selenocysteine and pyrrolysine, a lower-case
        /// protein, protein termini starting with M and Q and ending with K and R.
        /// </summary>
        private const string DATABASE_FASTA =
            ">sp|N1\nMQKCPEPTIDEKQAAXAKBELVISKUOMSTERK\n>sp|N2\nmixedCASEKAPEPTIDEQK\n>sp|N3\nQCMMKGGGGGGK\n>sp|N4\nQPEPTIDEKMR\n";

        private static readonly string[] TERMINAL_MOD_CONFIGS =
        {
            @"{""enzyme"": {""missed_cleavages"": 1, ""min_len"": 3, ""max_len"": 30, ""cleave_at"": ""KR"", ""restrict"": ""P""},
                ""static_mods"": {""C"": 57.021464, ""]K"": 8.014199},
                ""variable_mods"": {""^Q"": [-17.026549], ""[M"": [42.010565], ""$K"": [{""mass"": 14.01565, ""name"": ""Methyl""}],
                    ""M"": [{""mass"": 15.9949, ""max_count"": 1}]},
                ""max_variable_mods"": 2, ""fasta"": ""x"", ""peptide_min_mass"": 100.0, ""generate_decoys"": true}",
            @"{""enzyme"": {""missed_cleavages"": 0, ""min_len"": 3, ""max_len"": 30, ""cleave_at"": ""KR"", ""restrict"": ""P""},
                ""static_mods"": {""["": 42.010565, ""$"": 0.5},
                ""variable_mods"": {""]"": [0.984016], ""^"": [28.0313], ""$R"": [-0.984016]},
                ""max_variable_mods"": 2, ""fasta"": ""x"", ""peptide_min_mass"": 100.0, ""generate_decoys"": false}"
        };

        private const string PAGE_SEARCH_CONFIG = @"{""bucket_size"": 16,
            ""enzyme"": {""missed_cleavages"": 1, ""min_len"": 5, ""max_len"": 30, ""cleave_at"": ""KR"", ""restrict"": ""P""},
            ""static_mods"": {""C"": 57.021464}, ""variable_mods"": {""M"": [15.9949]}, ""fasta"": ""x"", ""peptide_min_mass"": 400.0}";

        private static readonly (Tolerance Precursor, Tolerance Fragment)[] PAGE_SEARCH_TOLERANCES =
        {
            (Tolerance.Da(-25.0f, 25.0f), Tolerance.Ppm(-10.0f, 10.0f)),
            (Tolerance.Da(-25.0f, 25.0f), Tolerance.Da(-0.5f, 0.5f)),
            (Tolerance.Ppm(-10.0f, 10.0f), Tolerance.Da(-0.02f, 0.02f)),
            (Tolerance.Da(-500.0f, 500.0f), Tolerance.Da(-30.0f, 30.0f)),
            (Tolerance.Ppm(-50000.0f, 20000.0f), Tolerance.Ppm(-20000.0f, 50000.0f))
        };

        private static readonly Dictionary<string, string> SEQUENCES = new Dictionary<string, string>
        {
            { @"sp|P1|ONE_HUMAN", @"MKWVTFISLLFLFSSAYSRGVFRRDAHKSEVAHRFK" },
            { @"rev_sp|P1|ONE_HUMAN", @"KFRHAVESKHADRRFVGRSYAS" },
            { @"sp|rev_P2", @"LLKAAEKPEPTIDEK" },
            { @"Cont_P3", @"MSKGPAVGIDLGTTYSCVGVFQHGK" },
            { @"CON__P4", @"AAAKLLLR" },
            { @"decoy_P5", @"PEPTIDERK" },
            { @"REV_P6", @"MKLLLKPPPR" },
            { @"sp|P7", @"MEEPQSDPSVEPPLSQETFSDLWKLLPENNVLSPLPSQAMDDLMLSPDDIEQWFTEDPGPDEAPR" }
        };

        [TestMethod]
        public void TestFastaParsingAndDigest()
        {
            // With generated decoys, accessions containing the tag anywhere are dropped; without,
            // they are kept and their peptides are decoys. Contaminant tags are ordinary accessions.
            AssertFasta(@"rev_", true,
                new[] { @"sp|P1|ONE_HUMAN", @"Cont_P3", @"CON__P4", @"decoy_P5", @"REV_P6", @"sp|P7" },
                new[]
                {
                    @"WVTFISLLFLFSSAYSR sp|P1|ONE_HUMAN", @"GVFR sp|P1|ONE_HUMAN", @"DAHK sp|P1|ONE_HUMAN", @"SEVAHR sp|P1|ONE_HUMAN",
                    @"GPAVGIDLGTTYSCVGVFQHGK Cont_P3", @"AAAK CON__P4", @"LLLR CON__P4", @"PEPTIDER decoy_P5", @"LLLKPPPR REV_P6",
                    @"MEEPQSDPSVEPPLSQETFSDLWK sp|P7"
                });
            AssertFasta(@"rev_", false, SEQUENCES.Keys.ToArray(),
                new[]
                {
                    @"WVTFISLLFLFSSAYSR sp|P1|ONE_HUMAN", @"GVFR sp|P1|ONE_HUMAN", @"DAHK sp|P1|ONE_HUMAN", @"SEVAHR sp|P1|ONE_HUMAN",
                    @"HAVESK rev_sp|P1|ONE_HUMAN decoy", @"HADR rev_sp|P1|ONE_HUMAN decoy", @"FVGR rev_sp|P1|ONE_HUMAN decoy",
                    @"SYAS rev_sp|P1|ONE_HUMAN decoy", @"AAEKPEPTIDEK sp|rev_P2 decoy", @"GPAVGIDLGTTYSCVGVFQHGK Cont_P3",
                    @"AAAK CON__P4", @"LLLR CON__P4", @"PEPTIDER decoy_P5", @"LLLKPPPR REV_P6", @"MEEPQSDPSVEPPLSQETFSDLWK sp|P7"
                });
            AssertFasta(@"decoy_", true, SEQUENCES.Keys.Where(a => a != @"decoy_P5").ToArray(),
                new[]
                {
                    @"WVTFISLLFLFSSAYSR sp|P1|ONE_HUMAN", @"GVFR sp|P1|ONE_HUMAN", @"DAHK sp|P1|ONE_HUMAN", @"SEVAHR sp|P1|ONE_HUMAN",
                    @"HAVESK rev_sp|P1|ONE_HUMAN", @"HADR rev_sp|P1|ONE_HUMAN", @"FVGR rev_sp|P1|ONE_HUMAN", @"SYAS rev_sp|P1|ONE_HUMAN",
                    @"AAEKPEPTIDEK sp|rev_P2", @"GPAVGIDLGTTYSCVGVFQHGK Cont_P3", @"AAAK CON__P4", @"LLLR CON__P4",
                    @"LLLKPPPR REV_P6", @"MEEPQSDPSVEPPLSQETFSDLWK sp|P7"
                });
            AssertFasta(@"decoy_", false, SEQUENCES.Keys.ToArray(),
                new[]
                {
                    @"WVTFISLLFLFSSAYSR sp|P1|ONE_HUMAN", @"GVFR sp|P1|ONE_HUMAN", @"DAHK sp|P1|ONE_HUMAN", @"SEVAHR sp|P1|ONE_HUMAN",
                    @"HAVESK rev_sp|P1|ONE_HUMAN", @"HADR rev_sp|P1|ONE_HUMAN", @"FVGR rev_sp|P1|ONE_HUMAN", @"SYAS rev_sp|P1|ONE_HUMAN",
                    @"AAEKPEPTIDEK sp|rev_P2", @"GPAVGIDLGTTYSCVGVFQHGK Cont_P3", @"AAAK CON__P4", @"LLLR CON__P4",
                    @"PEPTIDER decoy_P5 decoy", @"LLLKPPPR REV_P6", @"MEEPQSDPSVEPPLSQETFSDLWK sp|P7"
                });

            // A decoy-tagged protein given directly (parsing drops it when decoys are generated)
            // gives no peptides then.
            var direct = new Fasta(new[] { new FastaEntry(@"rev_P1", @"AAAKPEPTIDEK"), new FastaEntry(@"P2", @"PEPTIDEK") }, @"rev_", true);
            var trypsin = new EnzymeParameters(Enzyme.Create(@"KR", @"P", true, false), 0, 4, 30);
            CollectionAssert.AreEqual(new[] { @"PEPTIDEK P2" }, direct.Digest(trypsin).Select(d => d.Sequence + @" " + d.Protein).ToArray());

            // Equal digests are grouped by position, decoy status and sequence, in that order, each
            // group's proteins sorted.
            var groups = DigestGroup.GroupDigests(new List<Digest>
            {
                new Digest(@"PEPTIDEK", @"P3"), new Digest(@"PEPTIDEK", @"P1", Position.@internal, 0, false, true),
                new Digest(@"PEPTIDEK", @"P2"), new Digest(@"PEPTIDEK", @"P4", Position.n_term), new Digest(@"AEPTIDEK", @"P5")
            });
            CollectionAssert.AreEqual(new[] { @"n_term False PEPTIDEK P4", @"internal False AEPTIDEK P5", @"internal False PEPTIDEK P2,P3",
                    @"internal True PEPTIDEK P1" },
                groups.Select(g => string.Join(@" ", g.Reference.Position, g.Reference.Decoy, g.Reference.Sequence, string.Join(@",", g.Proteins)))
                    .ToArray());

            // The same text read from a file.
            var path = QuasarSearchTestData.DataPath(@"Q99536.fasta");
            var read = Fasta.Read(path, @"rev_", true);
            Assert.AreEqual(1, read.Targets.Count);
            Assert.AreEqual(@"sp|Q99536|VAT1_HUMAN", read.Targets[0].Accession);
            Assert.AreEqual(@"rev_", read.DecoyTag);
            Assert.IsTrue(read.GenerateDecoys);
        }

        [TestMethod]
        public void TestFastaChunksAndPrefilterChunkSize()
        {
            // Rust's iter_chunks: chunks of the given size in order, the last one shorter.
            var fasta = Fasta.Parse(FASTA_TEXT, @"rev_", false);
            Assert.AreEqual(@"sp|P1|ONE_HUMAN | rev_sp|P1|ONE_HUMAN | sp|rev_P2 | Cont_P3 | CON__P4 | decoy_P5 | REV_P6 | sp|P7", Chunks(fasta, 1));
            Assert.AreEqual(@"sp|P1|ONE_HUMAN,rev_sp|P1|ONE_HUMAN | sp|rev_P2,Cont_P3 | CON__P4,decoy_P5 | REV_P6,sp|P7", Chunks(fasta, 2));
            Assert.AreEqual(@"sp|P1|ONE_HUMAN,rev_sp|P1|ONE_HUMAN,sp|rev_P2 | Cont_P3,CON__P4,decoy_P5 | REV_P6,sp|P7", Chunks(fasta, 3));
            string all = @"sp|P1|ONE_HUMAN,rev_sp|P1|ONE_HUMAN,sp|rev_P2,Cont_P3,CON__P4,decoy_P5,REV_P6,sp|P7";
            Assert.AreEqual(all, Chunks(fasta, 8));
            Assert.AreEqual(all, Chunks(fasta, 9));
            var chunk = fasta.IterChunks(3).Last();
            Assert.AreEqual(fasta.DecoyTag, chunk.DecoyTag);
            Assert.AreEqual(fasta.GenerateDecoys, chunk.GenerateDecoys);
            // Rust panics on a chunk size of 0 (chunks of nothing never advance).
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => fasta.IterChunks(0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => fasta.IterChunks(-1));
            Assert.AreEqual(0, new Fasta(new List<FastaEntry>(), @"rev_", true).IterChunks(5).Count());

            // Rust's auto_calculate_prefilter_chunk_size on the 100 proteins of quasar-slice.fasta:
            // (unmodified digests, chunk size) for each configuration. Values of 0 come from estimates
            // of more chunks than proteins; Sage then fails in iter_chunks, as Quasar Search does.
            var slice = Fasta.Read(QuasarSearchTestData.DataPath(@"quasar-slice.fasta"), @"rev_", true);
            Assert.AreEqual(100, slice.Targets.Count);
            AssertChunkSize(slice, @"{""fasta"": ""x""}", 4699, 100);
            AssertChunkSize(slice, @"{""fasta"": ""x"", ""prefilter_chunk_size"": 7}", 4699, 7);
            AssertChunkSize(slice, @"{""fasta"": ""x"", ""variable_mods"": {""M"": [15.9949]}, ""max_variable_mods"": 16}", 4699, 1);
            const string twoSites = @"{""fasta"": ""x"", ""variable_mods"": {""M"": [15.9949], ""^Q"": [-17.026549]}, ""max_variable_mods"": 12, ";
            AssertChunkSize(slice, twoSites + @"""enzyme"": {""missed_cleavages"": 2}}", 19865, 3);
            AssertChunkSize(slice, twoSites + @"""max_combinations"": 3000, ""enzyme"": {""missed_cleavages"": 2}}", 19865, 14);
            AssertChunkSize(slice, @"{""fasta"": ""x"", ""variable_mods"": {""M"": [15.9949]}, ""max_variable_mods"": 20}", 4699, 0);
            AssertChunkSize(slice, @"{""fasta"": ""x"", ""variable_mods"": {""M"": [15.9949]}, ""max_variable_mods"": 64}", 4699, 0);
            AssertChunkSize(slice, @"{""fasta"": ""x"", ""variable_mods"": {""M"": [15.9949]}, ""max_variable_mods"": 64, ""max_combinations"": 500000}",
                4699, 0);
        }

        [TestMethod]
        public void TestDigestEdgeCases()
        {
            // Rust's digests: non-specific (missed cleavages ignored; sequences shorter than the
            // minimum give nothing), trypsin with 1 missed cleavage, and "$" (no cleavage, never
            // semi-enzymatic even when asked).
            var nonSpecific = new EnzymeParameters(null, 2, 5, 10);
            Assert.AreEqual(@"", Digested(nonSpecific, @"PEP"));
            Assert.AreEqual(@"PEPTI:Full", Digested(nonSpecific, @"PEPTI"));
            Assert.AreEqual(@"PEPTI:Nterm EPTID:Internal PTIDE:Cterm PEPTID:Nterm EPTIDE:Cterm PEPTIDE:Full",
                Digested(nonSpecific, @"PEPTIDE"));
            Assert.AreEqual(@"PEPTI:Nterm EPTID:Internal PTIDE:Internal TIDEK:Internal IDEKR:Cterm PEPTID:Nterm EPTIDE:Internal " +
                            @"PTIDEK:Internal TIDEKR:Cterm PEPTIDE:Nterm EPTIDEK:Internal PTIDEKR:Cterm PEPTIDEK:Nterm EPTIDEKR:Cterm PEPTIDEKR:Full",
                Digested(nonSpecific, @"PEPTIDEKR"));

            var trypsin = new EnzymeParameters(Enzyme.Create(@"KR", @"P", true, false), 1, 1, 50);
            Assert.AreEqual(@"", Digested(trypsin, @"", true));
            Assert.AreEqual(@"K:Full:0", Digested(trypsin, @"K", true));
            Assert.AreEqual(@"K:Nterm:0 R:Cterm:0 KR:Full:1", Digested(trypsin, @"KR", true));
            Assert.AreEqual(@"PEPKPEPK:Full:0", Digested(trypsin, @"PEPKPEPK", true));
            Assert.AreEqual(@"MK:Nterm:0 RPK:Cterm:0 MKRPK:Full:1", Digested(trypsin, @"MKRPK", true));

            var endOnly = new EnzymeParameters(Enzyme.Create(@"$", @"", false, true), 0, 1, 50);
            Assert.IsNotNull(endOnly.Enzyme);
            Assert.IsTrue(endOnly.Enzyme.CTerminal);
            Assert.IsFalse(endOnly.Enzyme.SemiEnzymatic);
            Assert.AreEqual(@"PEPTIDEK:Full", Digested(endOnly, @"PEPTIDEK"));
            Assert.IsFalse(endOnly.Digest(@"PEPTIDEK", @"P").Single().SemiEnzymatic);
            Assert.IsNull(Enzyme.Create(@"", @"P", true, false));

            // Rust asserts on residues outside VALID_AA; Quasar Search throws with the same message.
            var error = Assert.ThrowsException<ArgumentException>(() => Enzyme.Create(@"K1", @"P", true, false));
            StringAssert.StartsWith(error.Message, string.Format(QuasarSearchResources.Enzyme_InvalidCleave, @"K1"));
            Assert.AreEqual(@"cleave", error.ParamName);
            error = Assert.ThrowsException<ArgumentException>(() => Enzyme.Create(@"KR", @"p", true, false));
            StringAssert.StartsWith(error.Message, string.Format(QuasarSearchResources.Enzyme_InvalidRestrict, @"p"));
            Assert.AreEqual(@"skipSuffix", error.ParamName);

            // Digests are equal by sequence and position whatever their decoy status; a decoy
            // reverses to itself; grouping nothing gives nothing.
            var digest = new Digest(@"PEPTIDEK", @"P1", Position.n_term, 1);
            Assert.IsTrue(digest.Equals((object)new Digest(@"PEPTIDEK", @"P2", Position.n_term, 0, false, true)));
            Assert.IsFalse(digest.Equals((object)new Digest(@"PEPTIDEK", @"P1", Position.c_term)));
            Assert.AreEqual(new Digest(@"PEPTIDEK", @"P2", Position.n_term).GetHashCode(), digest.GetHashCode());
            Assert.AreEqual(@"PEPTIDEK (P1, n_term)", digest.ToString());
            // Reversed with the termini kept: KEDITPEP with its first and last residues swapped back.
            var decoy = digest.Reverse();
            Assert.AreEqual(@"PEDITPEK", decoy.Sequence);
            Assert.IsTrue(decoy.Decoy);
            Assert.AreSame(decoy, decoy.Reverse());
            Assert.AreEqual(0, DigestGroup.GroupDigests(new List<Digest>()).Count);
            Assert.AreEqual(@"PEPTIDEK", Peptide.FromDigest(digest).ToString());
            Assert.IsNull(Peptide.FromDigest(new Digest(@"PEPXIDEK")));
            Assert.IsNull(Peptide.FromDigest(new Digest(@"PEPTIDEk")));
            Assert.IsNull(Peptide.FromDigest(new Digest("PEP\u0141IDEK")));
        }

        /// <summary>
        /// A terminus is specific when trypsin cuts there (not before P), at the protein's own
        /// terminus, or right after its initial Met; a group of digests, and the peptide made of it,
        /// takes the most specific; a decoy keeps its target's; no enzyme makes nothing specific.
        /// </summary>
        [TestMethod]
        public void TestDigestSpecificity()
        {
            var trypsin = new EnzymeParameters(Enzyme.Create(@"KR", @"P", true, true), 0, 1, 50);
            // M0 A1 G2 K3 P4 E5 P6 T7 I8 D9 E10 R11 L12 L13 K14 A15 A16
            const string protein = @"MAGKPEPTIDERLLKAA";
            var cases = new (int Start, int End, Specificity Expected)[]
            {
                (12, 15, Specificity.full),        // LLK: after R, ends in K before A
                (1, 4, Specificity.n_term_only),   // AGK: after the initial Met, but K before P is no cut
                (0, 3, Specificity.n_term_only),   // MAG: the protein N-terminus
                (4, 12, Specificity.c_term_only),  // PEPTIDER: after K but before P, ends in R before L
                (13, 17, Specificity.c_term_only), // LKAA: the protein C-terminus
                (5, 9, Specificity.nonspecific)    // EPTI
            };
            foreach (var c in cases)
                Assert.AreEqual(c.Expected, trypsin.SpecificityOf(protein, new DigestSite(c.Start, c.End, 0, true)), protein.Substring(c.Start, c.End - c.Start));
            // Only a Met before it makes position 1 specific.
            Assert.AreEqual(Specificity.c_term_only, trypsin.SpecificityOf(@"GAKLR", new DigestSite(1, 3, 0, true)));
            Assert.IsTrue(trypsin.Enzyme.CutsAt(protein, 12));
            Assert.IsFalse(trypsin.Enzyme.CutsAt(protein, 4));
            Assert.IsFalse(trypsin.Enzyme.CutsAt(protein, 0));
            Assert.IsFalse(trypsin.Enzyme.CutsAt(protein, protein.Length));
            var nonSpecific = new EnzymeParameters(null, 0, 1, 50);
            Assert.AreEqual(Specificity.nonspecific, nonSpecific.SpecificityOf(protein, new DigestSite(12, 15, 0, false)));

            // The semi-specific digest carries each piece's specificity.
            var digests = trypsin.Digest(protein, @"P1");
            Assert.AreEqual(Specificity.full, digests.Single(d => d.Sequence == @"LLK").Specificity);
            Assert.AreEqual(Specificity.c_term_only, digests.Single(d => d.Sequence == @"PEPTIDER").Specificity);
            // Each semi-specific piece keeps one end of a fully cleaved site.
            Assert.IsFalse(digests.Any(d => d.Specificity == Specificity.nonspecific));

            // Semi in P1, fully specific in P2: the group (and its peptide) is fully specific, its decoy too.
            var group = DigestGroup.GroupDigests(new List<Digest>
            {
                new Digest(@"PEPTIDEK", @"P1", Position.@internal, 0, true, false, Specificity.n_term_only),
                new Digest(@"PEPTIDEK", @"P2")
            }).Single();
            Assert.AreEqual(@"P1", group.Reference.Protein);
            Assert.AreEqual(Specificity.full, group.Specificity);
            var peptide = Peptide.FromDigestGroup(group);
            Assert.AreEqual(Specificity.full, peptide.Specificity);
            Assert.AreEqual(Specificity.full, peptide.Reverse().Specificity);
            Assert.AreEqual(Specificity.n_term_only, group.Reference.Reverse().Specificity);
        }

        [TestMethod]
        public void TestTerminalModificationPeptides()
        {
            // Every peptide Rust's Parameters::digest made, in its order: mass, ProForma text,
            // decoy, proteins and missed cleavages.
            var expected = QuasarSearchTestData.ReadTsv(@"terminal-mods.peptides.tsv");
            var actual = new List<string>();
            for (int config = 0; config < TERMINAL_MOD_CONFIGS.Length; config++)
            {
                var parameters = SageJson.ReadDatabaseBuilder(QuasarSearchTestData.Json(TERMINAL_MOD_CONFIGS[config])).MakeParameters();
                var registry = parameters.Modifications.Registry;
                actual.AddRange(parameters.Digest(Fasta.Parse(DATABASE_FASTA, @"rev_", true)).Select(p => string.Join(@" | ",
                    (config + 1).ToString(CultureInfo.InvariantCulture), p.ToString(registry), p.Decoy ? @"true" : @"false",
                    string.Join(@";", p.Proteins), RustFormat.Float(p.Monoisotopic), p.MissedCleavages.ToString(CultureInfo.InvariantCulture))));
            }

            var expectedRows = expected.Select(row => string.Join(@" | ", row[@"config"], row[@"peptide"], row[@"decoy"], row[@"proteins"],
                RustFormat.Float(QuasarSearchTestData.Float(row[@"monoisotopic"])), row[@"missed_cleavages"])).ToList();
            Assert.AreEqual(116, expectedRows.Count);
            for (int i = 0; i < expectedRows.Count; i++)
                Assert.AreEqual(expectedRows[i], i < actual.Count ? actual[i] : null);
            Assert.AreEqual(expectedRows.Count, actual.Count);
        }

        [TestMethod]
        public void TestFragmentIndexPageSearch()
        {
            var rows = QuasarSearchTestData.ReadTsv(@"pagesearch.tsv", out var comments);
            var parameters = SageJson.ReadDatabaseBuilder(QuasarSearchTestData.Json(PAGE_SEARCH_CONFIG)).MakeParameters();
            var db = parameters.Build(Fasta.Read(QuasarSearchTestData.DataPath(@"Q99536.fasta"), @"rev_", true));
            const int precursorIndex = 77;
            float precursorMass = db.Peptides[precursorIndex].Monoisotopic;
            // Rust's database: its size, buckets of 16 fragments and the queried peptide.
            Assert.AreEqual(@"# peptides=154 fragments=3868 buckets=242 precursor_index=77 precursor_mass=1589.7606 " +
                            @"precursor=GVDIVM[+15.9949]DPLGGSDTAK", comments.Single());
            Assert.AreEqual(comments.Single(), string.Format(CultureInfo.InvariantCulture,
                @"# peptides={0} fragments={1} buckets={2} precursor_index={3} precursor_mass={4} precursor={5}",
                db.Peptides.Length, db.Fragments.Length, db.MinValues.Length, precursorIndex, RustFormat.Float(precursorMass),
                db.Peptides[precursorIndex].ToString(db.Modifications)));
            Assert.AreEqual(db.Fragments.Length, db.Size);
            Assert.AreEqual(35, rows.Count);

            foreach (var row in rows)
            {
                var (precursorTol, fragmentTol) = PAGE_SEARCH_TOLERANCES[QuasarSearchTestData.Int(row[@"case"])];
                float mass = QuasarSearchTestData.Float(row[@"mass"]);
                string where = row[@"case"] + @" " + row[@"mass"];
                var query = db.Query(precursorMass, precursorTol, fragmentTol);
                Assert.AreEqual(QuasarSearchTestData.Int(row[@"pre_idx_lo"]), query.PreIdxLo, where);
                Assert.AreEqual(QuasarSearchTestData.Int(row[@"pre_idx_hi"]), query.PreIdxHi, where);
                var hits = query.PageSearch(mass).Select(f =>
                {
                    var peptide = db[f.PeptideIndex];
                    return peptide.ToString(db.Modifications) + @":" + (peptide.Decoy ? @"true" : @"false") + @":" +
                           RustFormat.Float(f.FragmentMz);
                }).OrderBy(h => h, StringComparer.Ordinal).ToArray();
                Assert.AreEqual(QuasarSearchTestData.Int(row[@"count"]), hits.Length, where);
                Assert.AreEqual(row[@"hits"], string.Join(@" ", hits), where);
            }
        }

        private static void AssertFasta(string decoyTag, bool generateDecoys, string[] accessions, string[] digests)
        {
            var fasta = Fasta.Parse(FASTA_TEXT, decoyTag, generateDecoys);
            string where = decoyTag + @" " + generateDecoys;
            CollectionAssert.AreEqual(accessions, fasta.Targets.Select(t => t.Accession).ToArray(), where);
            foreach (var target in fasta.Targets)
                Assert.AreEqual(SEQUENCES[target.Accession], target.Sequence, where);
            Assert.AreEqual(decoyTag, fasta.DecoyTag);
            Assert.AreEqual(generateDecoys, fasta.GenerateDecoys);
            var trypsin = new EnzymeParameters(Enzyme.Create(@"KR", @"P", true, false), 0, 4, 30);
            CollectionAssert.AreEqual(digests,
                fasta.Digest(trypsin).Select(d => d.Sequence + @" " + d.Protein + (d.Decoy ? @" decoy" : string.Empty)).ToArray(), where);
        }

        private static string Chunks(Fasta fasta, int size)
        {
            return string.Join(@" | ", fasta.IterChunks(size).Select(c => string.Join(@",", c.Targets.Select(t => t.Accession))));
        }

        private static void AssertChunkSize(Fasta fasta, string config, int digests, int chunkSize)
        {
            var parameters = SageJson.ReadDatabaseBuilder(QuasarSearchTestData.Json(config)).MakeParameters();
            Assert.AreEqual(digests, fasta.Digest(parameters.Enzyme.ToParameters()).Count, config);
            parameters.AutoCalculatePrefilterChunkSize(fasta);
            Assert.AreEqual(chunkSize, parameters.PrefilterChunkSize, config);
        }

        /// <summary>The digests as Rust printed them: sequence and position (Rust's names), and the missed cleavages.</summary>
        private static string Digested(EnzymeParameters enzyme, string sequence, bool missedCleavages = false)
        {
            return string.Join(@" ", enzyme.Digest(sequence, @"P").Select(d =>
                d.Sequence + @":" + RustPosition(d.Position) +
                (missedCleavages ? @":" + d.MissedCleavages.ToString(CultureInfo.InvariantCulture) : string.Empty)));
        }

        private static string RustPosition(Position position)
        {
            switch (position)
            {
                case Position.n_term: return @"Nterm";
                case Position.c_term: return @"Cterm";
                case Position.full: return @"Full";
                default: return @"Internal";
            }
        }
    }
}
