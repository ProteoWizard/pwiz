/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com>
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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Irt;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// The FASTA Run Peptide Search searches gets the peptides of the iRT standard it lacks, or of
    /// every known standard for Automatic.
    /// </summary>
    [TestClass]
    public class RunPeptideSearchFastaTest : AbstractUnitTest
    {
        private const string PROTEIN = ">sp|P1|PROT1 A protein\r\nMKWVTFISLLLLFSSAYSR\r\n";

        [TestMethod]
        public void TestRunPeptideSearchFasta()
        {
            TestContext.EnsureTestResultsDir();
            string searchFastaPath = TestContext.GetTestResultsPath("search.fasta");
            var standard = IrtStandard.BIOGNOSYS_11;
            var standardPeptides = standard.Peptides
                .Select(peptide => FastaSequence.StripModifications(peptide.ModifiedTarget.Sequence)).ToArray();

            // No standard adds nothing
            string fastaPath = WriteFasta("proteins.fasta", PROTEIN);
            foreach (var noPeptides in new[] { null, IrtStandard.EMPTY })
                Assert.AreEqual(fastaPath, RunPeptideSearchPipeline.GetSearchFasta(fastaPath, noPeptides, searchFastaPath));
            Assert.IsFalse(File.Exists(searchFastaPath));

            // Automatic adds the peptides of every known standard, each once
            Assert.AreEqual(searchFastaPath, RunPeptideSearchPipeline.GetSearchFasta(fastaPath, IrtStandard.AUTO, searchFastaPath));
            var knownPeptides = IrtStandard.ALL.SelectMany(knownStandard => knownStandard.Peptides)
                .Where(peptide => peptide.ModifiedTarget.IsProteomic)
                .Select(peptide => FastaSequence.StripModifications(peptide.ModifiedTarget.Sequence)).Distinct().ToArray();
            var autoEntries = ReadEntries(searchFastaPath);
            Assert.AreEqual(knownPeptides.Length + 1, autoEntries.Length);
            CollectionAssert.AreEquivalent(knownPeptides, autoEntries.Skip(1).Select(entry => entry.Sequence).ToArray());
            Assert.IsTrue(standardPeptides.All(knownPeptides.Contains));

            // Every peptide the FASTA lacks becomes an entry of its own, after the FASTA as it was
            Assert.AreEqual(searchFastaPath, RunPeptideSearchPipeline.GetSearchFasta(fastaPath, standard, searchFastaPath));
            string searchFasta = File.ReadAllText(searchFastaPath);
            StringAssert.StartsWith(searchFasta, PROTEIN);
            var entries = ReadEntries(searchFastaPath);
            Assert.AreEqual(standardPeptides.Length + 1, entries.Length);
            for (int i = 0; i < standardPeptides.Length; i++)
            {
                var (name, sequence) = entries[i + 1];
                Assert.AreEqual(RunPeptideSearchPipeline.IRT_PROTEIN_PREFIX + standardPeptides[i], name);
                Assert.AreEqual(standardPeptides[i], sequence);
            }

            // The same inputs leave the file as it is, so an engine that caches by its time sees no change
            var writeTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(searchFastaPath, writeTime);
            RunPeptideSearchPipeline.GetSearchFasta(fastaPath, standard, searchFastaPath);
            Assert.AreEqual(writeTime, File.GetLastWriteTimeUtc(searchFastaPath));

            // Peptides the FASTA holds, in any case and across its lines, are not added again
            string held1 = standardPeptides[0], held2 = standardPeptides[1];
            string fastaHolding = PROTEIN.TrimEnd() + "\r\n>sp|P2|PROT2\r\nMK" + held1.ToLowerInvariant() +
                held2.Substring(0, 4) + "\r\n" + held2.Substring(4) + "GG"; // No newline at the end
            fastaPath = WriteFasta("holding.fasta", fastaHolding);
            Assert.AreEqual(searchFastaPath, RunPeptideSearchPipeline.GetSearchFasta(fastaPath, standard, searchFastaPath));
            entries = ReadEntries(searchFastaPath);
            Assert.AreEqual(2 + (standardPeptides.Length - 2), entries.Length);
            Assert.IsFalse(entries.Any(entry => entry.Sequence == held1 || entry.Sequence == held2));
            StringAssert.StartsWith(File.ReadAllText(searchFastaPath), fastaHolding + Environment.NewLine);

            // A FASTA that holds them all is searched as it is
            fastaPath = WriteFasta("all.fasta", PROTEIN + ">sp|P3|PROT3\r\n" + string.Concat(standardPeptides) + "\r\n");
            Assert.AreEqual(fastaPath, RunPeptideSearchPipeline.GetSearchFasta(fastaPath, standard, searchFastaPath));

            // What is already where the FASTA to search goes: nothing, the same FASTA, one Skyline wrote for
            // another search, or a file Skyline did not write, which the wizard asks before replacing
            var monitor = new SilentProgressMonitor();
            fastaPath = WriteFasta("proteins.fasta", PROTEIN);
            var searchEntries = RunPeptideSearchPipeline.GetSearchFastaEntries(fastaPath, standard, monitor);
            File.Delete(searchFastaPath);
            Assert.AreEqual(RunPeptideSearchPipeline.SearchFastaFile.none,
                RunPeptideSearchPipeline.GetSearchFastaFile(searchFastaPath, fastaPath, searchEntries, monitor));
            RunPeptideSearchPipeline.WriteSearchFasta(fastaPath, searchEntries, searchFastaPath, monitor);
            Assert.AreEqual(RunPeptideSearchPipeline.SearchFastaFile.current,
                RunPeptideSearchPipeline.GetSearchFastaFile(searchFastaPath, fastaPath, searchEntries, monitor));
            var otherEntries = RunPeptideSearchPipeline.GetSearchFastaEntries(fastaPath, IrtStandard.PIERCE, monitor);
            Assert.AreEqual(RunPeptideSearchPipeline.SearchFastaFile.earlier,
                RunPeptideSearchPipeline.GetSearchFastaFile(searchFastaPath, fastaPath, otherEntries, monitor));
            File.WriteAllText(searchFastaPath, PROTEIN + ">sp|P4|MINE\r\n" + standardPeptides[0] + "\r\n");
            Assert.AreEqual(RunPeptideSearchPipeline.SearchFastaFile.other,
                RunPeptideSearchPipeline.GetSearchFastaFile(searchFastaPath, fastaPath, searchEntries, monitor));
        }

        private string WriteFasta(string fileName, string text)
        {
            string path = TestContext.GetTestResultsPath(fileName);
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>
        /// Each entry's name and sequence, as written: a FASTA a user wrote may have lowercase sequences,
        /// which Skyline's own reader refuses.
        /// </summary>
        private static (string Name, string Sequence)[] ReadEntries(string fastaPath)
        {
            var entries = new List<(string Name, string Sequence)>();
            foreach (var line in File.ReadAllLines(fastaPath))
            {
                if (line.StartsWith(">"))
                    entries.Add((line.Substring(1).Split(' ')[0], string.Empty));
                else
                    entries[entries.Count - 1] = (entries[entries.Count - 1].Name, entries[entries.Count - 1].Sequence + line);
            }
            return entries.ToArray();
        }
    }
}
