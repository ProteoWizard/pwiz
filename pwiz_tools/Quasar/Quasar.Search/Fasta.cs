/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/fasta.rs,
 * Copyright (c) 2022 Michael Lazear, MIT License (see THIRD-PARTY-NOTICES.txt).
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
using System.Text;
using System.Threading.Tasks;

namespace pwiz.Quasar.Search
{
    /// <summary>A protein accession and its sequence.</summary>
    public readonly struct FastaEntry
    {
        public FastaEntry(string accession, string sequence)
        {
            Accession = accession;
            Sequence = sequence;
        }

        public string Accession { get; }
        public string Sequence { get; }
    }

    /// <summary>
    /// A protein database. When decoys are generated, proteins whose accession contains the decoy
    /// tag are dropped; otherwise they are kept and their peptides become decoys.
    /// </summary>
    public sealed class Fasta
    {
        public Fasta(IReadOnlyList<FastaEntry> targets, string decoyTag, bool generateDecoys)
        {
            Targets = targets;
            DecoyTag = decoyTag;
            GenerateDecoys = generateDecoys;
        }

        /// <summary>Reads a FASTA file. See <see cref="Parse"/>.</summary>
        public static Fasta Read(string path, string decoyTag, bool generateDecoys)
        {
            return Parse(File.ReadAllText(path), decoyTag, generateDecoys);
        }

        /// <summary>
        /// Parses FASTA text. The accession is the first whitespace-separated word of the header;
        /// sequence lines are trimmed and joined.
        /// </summary>
        public static Fasta Parse(string contents, string decoyTag, bool generateDecoys)
        {
            var targets = new List<FastaEntry>();
            string lastId = @"";
            var sequence = new StringBuilder();
            foreach (var rawLine in Lines(contents))
            {
                if (rawLine.Length == 0)
                    continue;
                var line = rawLine.Trim();
                if (line.StartsWith(@">", StringComparison.Ordinal))
                {
                    if (sequence.Length > 0)
                        AddTarget(targets, lastId, sequence.ToString(), decoyTag, generateDecoys);
                    sequence.Clear();
                    lastId = line.Substring(1);
                }
                else
                {
                    sequence.Append(line);
                }
            }

            if (sequence.Length > 0)
                AddTarget(targets, lastId, sequence.ToString(), decoyTag, generateDecoys);

            return new Fasta(targets, decoyTag, generateDecoys);
        }

        public IReadOnlyList<FastaEntry> Targets { get; }
        public string DecoyTag { get; }
        public bool GenerateDecoys { get; }

        /// <summary>
        /// Digests every protein, in FASTA order. Peptides of decoy-tagged proteins are marked as
        /// decoys when decoys are not generated (they were dropped at parsing otherwise).
        /// </summary>
        public List<Digest> Digest(EnzymeParameters enzyme)
        {
            var perProtein = new List<Digest>[Targets.Count];
            Parallel.For(0, Targets.Count, i =>
            {
                var target = Targets[i];
                var digests = enzyme.Digest(target.Sequence, target.Accession);
                if (target.Accession.Contains(DecoyTag))
                {
                    if (GenerateDecoys)
                        digests.Clear();
                    else
                        digests.ForEach(d => d.Decoy = true);
                }

                perProtein[i] = digests;
            });

            var all = new List<Digest>(perProtein.Sum(d => d.Count));
            foreach (var digests in perProtein)
                all.AddRange(digests);
            return all;
        }

        /// <summary>
        /// <see cref="Digest"/> as compact records, in the same order: each peptide a range of its
        /// protein's sequence, so no string is made per peptide.
        /// </summary>
        internal DigestRecord[] DigestRecords(EnzymeParameters enzyme)
        {
            var perProtein = new DigestRecord[Targets.Count][];
            Parallel.For(0, Targets.Count, i =>
            {
                var target = Targets[i];
                bool decoy = false;
                if (target.Accession.Contains(DecoyTag))
                {
                    if (GenerateDecoys)
                    {
                        perProtein[i] = Array.Empty<DigestRecord>();
                        return;
                    }

                    decoy = true;
                }

                var sites = enzyme.PeptideSites(target.Sequence);
                var records = new DigestRecord[sites.Count];
                for (int s = 0; s < records.Length; s++)
                {
                    records[s] = new DigestRecord(i, sites[s], EnzymeParameters.PositionOf(sites[s], target.Sequence.Length),
                        decoy, enzyme.SpecificityOf(target.Sequence, sites[s]));
                }

                perProtein[i] = records;
            });

            var all = new DigestRecord[perProtein.Sum(r => (long)r.Length)];
            int next = 0;
            foreach (var records in perProtein)
            {
                records.CopyTo(all, next);
                next += records.Length;
            }

            return all;
        }

        /// <summary>
        /// The database in chunks of <paramref name="chunkSize"/> proteins, which must be at least 1
        /// (Sage's slice chunks panic on 0; a chunk size of 0 would never advance).
        /// </summary>
        public IEnumerable<Fasta> IterChunks(int chunkSize)
        {
            if (chunkSize < 1)
                throw new ArgumentOutOfRangeException(nameof(chunkSize));
            return Chunks(chunkSize);
        }

        private IEnumerable<Fasta> Chunks(int chunkSize)
        {
            for (int start = 0; start < Targets.Count; start += chunkSize)
            {
                var chunk = Targets.Skip(start).Take(chunkSize).ToList();
                yield return new Fasta(chunk, DecoyTag, GenerateDecoys);
            }
        }

        private static void AddTarget(List<FastaEntry> targets, string id, string sequence, string decoyTag,
            bool generateDecoys)
        {
            var accession = FirstWord(id);
            if (!accession.Contains(decoyTag) || !generateDecoys)
                targets.Add(new FastaEntry(accession, sequence));
        }

        /// <summary>The first ASCII-whitespace-separated word, as Rust's split_ascii_whitespace.</summary>
        private static string FirstWord(string id)
        {
            int start = 0;
            while (start < id.Length && IsAsciiWhitespace(id[start]))
                start++;
            int end = start;
            while (end < id.Length && !IsAsciiWhitespace(id[end]))
                end++;
            return id.Substring(start, end - start);
        }

        private static bool IsAsciiWhitespace(char c)
        {
            return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f';
        }

        /// <summary>Lines split on '\n' with one trailing '\r' removed, as Rust's str::lines.</summary>
        private static IEnumerable<string> Lines(string contents)
        {
            int start = 0;
            while (start < contents.Length)
            {
                int newline = contents.IndexOf('\n', start);
                int end = newline < 0 ? contents.Length : newline;
                int lineEnd = end > start && contents[end - 1] == '\r' ? end - 1 : end;
                yield return contents.Substring(start, lineEnd - start);
                if (newline < 0)
                    break;
                start = newline + 1;
            }
        }
    }
}
