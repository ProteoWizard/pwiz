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
using System.Threading.Tasks;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Candidates
{
    /// <summary>
    /// One pass over the FASTA's digest, a protein at a time, for the selected pairs alone: the
    /// proteins of each wanted target sequence (in FASTA order) and the decoy sequences (I/L
    /// folded) that are themselves target peptides of the digest. Nothing of the whole database
    /// is held, so the raw-scan mode needs no database beyond the one it searched, which the
    /// prefilter may have cut to the candidates.
    /// </summary>
    public static class FastaDigest
    {
        /// <summary>
        /// The proteins of each of <paramref name="targetSequences"/> found in the digest of
        /// <paramref name="fasta"/> with <paramref name="parameters"/>' enzyme; in
        /// <paramref name="collisions"/>, those of <paramref name="decoyFoldedSequences"/> that a
        /// target peptide of the digest equals, I/L folded.
        /// </summary>
        public static Dictionary<string, List<string>> Proteins(Fasta fasta, DatabaseParameters parameters,
            ISet<string> targetSequences, ISet<string> decoyFoldedSequences, int threads, out HashSet<string> collisions)
        {
            var enzyme = parameters.Enzyme.ToParameters();
            var perProtein = new List<string>[fasta.Targets.Count];
            var collided = new HashSet<string>[fasta.Targets.Count];
            Parallel.For(0, fasta.Targets.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, i =>
            {
                var protein = fasta.Targets[i];
                // A FASTA decoy (its peptides decoys) names no target peptide.
                if (protein.Accession.Contains(fasta.DecoyTag))
                    return;
                foreach (var digest in enzyme.Digest(protein.Sequence, protein.Accession))
                {
                    if (targetSequences.Contains(digest.Sequence))
                        (perProtein[i] ??= new List<string>()).Add(digest.Sequence);
                    string folded = digest.Sequence.Replace('I', 'L');
                    if (decoyFoldedSequences.Contains(folded))
                        (collided[i] ??= new HashSet<string>(StringComparer.Ordinal)).Add(folded);
                }
            });
            var proteins = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            collisions = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < fasta.Targets.Count; i++)
            {
                if (perProtein[i] != null)
                {
                    foreach (string sequence in perProtein[i])
                    {
                        if (!proteins.TryGetValue(sequence, out var list))
                        {
                            list = new List<string>(1);
                            proteins.Add(sequence, list);
                        }
                        if (list.Count == 0 || list[list.Count - 1] != fasta.Targets[i].Accession)
                            list.Add(fasta.Targets[i].Accession);
                    }
                }
                if (collided[i] != null)
                    collisions.UnionWith(collided[i]);
            }
            return proteins;
        }
    }
}
