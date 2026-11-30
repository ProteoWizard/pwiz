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
using System.Linq;
using System.Threading.Tasks;
using pwiz.Osprey.Core;
using pwiz.Quasar.Core.Output;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Rescoring
{
    /// <summary>
    /// Step 1 of doc 13 in process: Quasar Search's index-step candidates of every pseudo-spectrum
    /// (<see cref="Scorer.ScoreAllCandidates"/>, the production gate of the given configuration),
    /// targets and decoys, collected per (form, charge, label) as their best
    /// <see cref="PairSelector.KEEP"/> hits and handed to a <see cref="PairSelector"/>. The
    /// pseudo-spectra are searched as the written mzML reads back (<see cref="ToRawSpectrum"/>), so
    /// the in-process candidates equal a search of the file.
    /// </summary>
    public sealed class CandidateSearch
    {
        /// <summary>Spectra scored per parallel batch, so a run's candidates are never all in memory.</summary>
        private const int BATCH = 8192;

        private readonly SearchSettings _settings;
        private readonly int _threads;

        public CandidateSearch(SearchSettings settings, int threads)
        {
            _settings = settings;
            _threads = Math.Max(1, threads);
        }

        /// <summary>
        /// A spectrum's candidates enter the selection up to this rank by hyperscore (targets and
        /// decoys ranked together, so the cap is label-blind); 0 takes every candidate.
        /// </summary>
        public int TopK { get; set; }

        /// <summary>Every index-step candidate found.</summary>
        public long Candidates { get; private set; }

        /// <summary>The candidates within the rank cap, which enter the selection.</summary>
        public long KeptCandidates { get; private set; }
        public int SearchedSpectra { get; private set; }
        public int DatabasePeptides { get; private set; }

        /// <summary>
        /// Builds the database, searches <paramref name="spectra"/> and fills <paramref name="selector"/>;
        /// returns the database's target peptides, I/L folded, for the selector's collision test.
        /// </summary>
        public HashSet<string> Run(IReadOnlyList<PseudoSpectrum> spectra, PairSelector selector)
        {
            var parameters = _settings.Database.MakeParameters();
            var fasta = Fasta.Read(parameters.Fasta, parameters.DecoyTag, parameters.GenerateDecoys);
            var db = parameters.BuildFromPeptides(parameters.Digest(fasta));
            DatabasePeptides = db.Peptides.Length;
            var targetPeptides = new HashSet<string>(StringComparer.Ordinal);
            foreach (var peptide in db.Peptides)
            {
                if (!peptide.Decoy)
                    targetPeptides.Add(peptide.SequenceString.Replace('I', 'L'));
            }
            Search(db, spectra, selector);
            return targetPeptides;
        }

        /// <summary>Searches <paramref name="spectra"/> against <paramref name="db"/> into <paramref name="selector"/>.</summary>
        public void Search(IndexedDatabase db, IReadOnlyList<PseudoSpectrum> spectra, PairSelector selector)
        {
            var processor = _settings.CreateSpectrumProcessor();
            var scorer = _settings.CreateScorer(db);
            var searchable = new List<(int Index, ProcessedSpectrum Spectrum)>();
            for (int i = 0; i < spectra.Count; i++)
            {
                var raw = ToRawSpectrum(spectra[i]);
                if (raw == null)
                    continue;
                var processed = processor.Process(raw);
                if (_settings.IsSearchable(processed))
                    searchable.Add((i, processed));
            }
            SearchedSpectra = searchable.Count;

            var best = new Dictionary<(uint Peptide, int Charge), List<CandidateHit>>();
            var batch = new List<Feature>[BATCH];
            for (int start = 0; start < searchable.Count; start += BATCH)
            {
                int count = Math.Min(BATCH, searchable.Count - start);
                int offset = start;
                Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = _threads },
                    i => batch[i] = scorer.ScoreAllCandidates(searchable[offset + i].Spectrum));
                for (int i = 0; i < count; i++)
                {
                    int spectrum = searchable[start + i].Index;
                    foreach (var feature in batch[i])
                    {
                        Candidates++;
                        if (TopK > 0 && feature.Rank > TopK)
                            continue;
                        KeptCandidates++;
                        var key = (feature.PeptideIdx, feature.Charge);
                        if (!best.TryGetValue(key, out var hits))
                        {
                            hits = new List<CandidateHit>(1);
                            best.Add(key, hits);
                        }
                        AddKept(hits, new CandidateHit(feature.Hyperscore, spectrum, feature.Label != 1));
                    }
                    batch[i] = null;
                }
            }

            foreach (var entry in best.OrderBy(e => e.Key.Peptide).ThenBy(e => e.Key.Charge))
            {
                var peptide = db[entry.Key.Peptide];
                selector.Add(ToForm(peptide, db.Modifications, entry.Key.Charge), peptide.Decoy, peptide.Proteins, entry.Value);
            }
        }

        /// <summary>
        /// The pseudo-spectrum as Quasar Search reads it from the written mzML (<c>SageMzml</c>):
        /// float m/z and intensity sorted by m/z, the window precursor first, then the listed
        /// candidates; null for a spectrum without signal, which the reader skips.
        /// </summary>
        public static RawSpectrum ToRawSpectrum(PseudoSpectrum spectrum)
        {
            var order = Enumerable.Range(0, spectrum.Mzs.Length).OrderBy(i => spectrum.Mzs[i]).ToArray();
            var mz = new float[order.Length];
            var intensity = new float[order.Length];
            double tic = 0;
            for (int k = 0; k < order.Length; k++)
            {
                mz[k] = (float)spectrum.Mzs[order[k]];
                intensity[k] = (float)spectrum.Intensities[order[k]];
                tic += intensity[k];
            }
            if ((float)tic == 0.0f)
                return null;
            var window = Tolerance.Da(-(float)spectrum.IsolationLowerOffset, (float)spectrum.IsolationUpperOffset);
            var raw = new RawSpectrum
            {
                MsLevel = 2,
                Id = spectrum.NativeId,
                Representation = Representation.centroid,
                ScanStartTime = (float)spectrum.RetentionTime,
                Mz = mz,
                Intensity = intensity
            };
            if (spectrum.WindowPrecursor || spectrum.Precursors.Count == 0)
                raw.Precursors.Add(new Precursor { Mz = (float)spectrum.IsolationTarget, IsolationWindow = window });
            foreach (var candidate in spectrum.Precursors)
            {
                raw.Precursors.Add(new Precursor
                {
                    Mz = (float)candidate.Mz,
                    Charge = candidate.Charge > 0 ? candidate.Charge : null,
                    Tier = candidate.Tier,
                    IsolationWindow = window
                });
            }
            return raw;
        }

        /// <summary>The peptide's residues and modification masses (terminal ones on the end residue) at a charge.</summary>
        public static PeptideForm ToForm(Peptide peptide, Modifications mods, int charge)
        {
            string sequence = peptide.SequenceString;
            var masses = new double[sequence.Length];
            for (int i = 0; i < masses.Length; i++)
            {
                if (!peptide.Modifications[i].IsNone)
                    masses[i] += mods.Mass(peptide.Modifications[i]);
            }
            if (!peptide.NTerm.IsNone && masses.Length > 0)
                masses[0] += mods.Mass(peptide.NTerm);
            if (!peptide.CTerm.IsNone && masses.Length > 0)
                masses[masses.Length - 1] += mods.Mass(peptide.CTerm);
            return new PeptideForm(sequence, masses, charge) { Specificity = (PeptideSpecificity)peptide.Specificity };
        }

        /// <summary>Keeps the best <see cref="PairSelector.KEEP"/> hits, best first.</summary>
        private static void AddKept(List<CandidateHit> hits, CandidateHit hit)
        {
            if (hits.Count >= PairSelector.KEEP && hit.Hyperscore <= hits[hits.Count - 1].Hyperscore)
                return;
            int at = hits.Count;
            while (at > 0 && hits[at - 1].Hyperscore < hit.Hyperscore)
                at--;
            hits.Insert(at, hit);
            if (hits.Count > PairSelector.KEEP)
                hits.RemoveAt(hits.Count - 1);
        }
    }
}
