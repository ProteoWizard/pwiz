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

namespace pwiz.Quasar.Candidates
{
    /// <summary>One index-step candidate: a peptide form proposed for a pseudo-spectrum, with its hyperscore.</summary>
    public readonly struct CandidateHit
    {
        public CandidateHit(double hyperscore, int spectrum, bool decoy)
        {
            Hyperscore = hyperscore;
            Spectrum = spectrum;
            Decoy = decoy;
        }

        public double Hyperscore { get; }

        /// <summary>True when the candidate is the pair's decoy.</summary>
        public bool Decoy { get; }

        /// <summary>The index of the pseudo-spectrum in the searched list.</summary>
        public int Spectrum { get; }
    }

    /// <summary>The place a pair is scored at: a pseudo-spectrum's apex and boundaries, in minutes.</summary>
    public readonly struct CandidateBounds
    {
        public CandidateBounds(double apex, double start, double end)
        {
            Apex = apex;
            Start = start;
            End = end;
        }

        public double Apex { get; }
        public double Start { get; }
        public double End { get; }
    }

    /// <summary>A target form and its Quasar decoy, entered together, with the place both are scored at.</summary>
    public sealed class CandidatePair
    {
        public CandidatePair(PeptideForm target, PeptideForm decoy, IReadOnlyList<string> proteins, bool targetCandidate,
            bool decoyCandidate, IReadOnlyList<CandidateHit> hits, IReadOnlyList<CandidateBounds> bounds)
        {
            Target = target;
            Decoy = decoy;
            Proteins = proteins;
            TargetCandidate = targetCandidate;
            DecoyCandidate = decoyCandidate;
            Hits = hits;
            Bounds = bounds;
        }

        public PeptideForm Target { get; }
        public PeptideForm Decoy { get; }

        /// <summary>The target's proteins; the decoy's are these with the decoy prefix.</summary>
        public IReadOnlyList<string> Proteins { get; }

        public bool TargetCandidate { get; }
        public bool DecoyCandidate { get; }

        /// <summary>The candidate PSMs of both members, best hyperscore first.</summary>
        public IReadOnlyList<CandidateHit> Hits { get; }

        /// <summary>The bounds to score at, best first: up to the selector's top count, apexes apart.</summary>
        public IReadOnlyList<CandidateBounds> Bounds { get; }

        public double BestHyperscore => Hits[0].Hyperscore;
    }

    /// <summary>
    /// Pair-level, label-symmetric library selection (doc 13, Step 2; <c>select_pairs.py</c>). A
    /// target form enters with its Quasar decoy when EITHER is a candidate of some pseudo-spectrum;
    /// the rule never looks at the label. A pair whose decoy is itself a target peptide (I/L folded)
    /// is dropped, as is a pair whose target has no protein. Each pair's bounds are its candidate
    /// spectra over both members, best hyperscore first, keeping up to <see cref="Top"/> whose apexes
    /// are more than <see cref="MinApexGap"/> minutes apart; target and decoy share them.
    /// </summary>
    public sealed class PairSelector
    {
        /// <summary>Candidate spectra kept per form and label (the prototype's KEEP).</summary>
        public const int KEEP = 8;

        private readonly Dictionary<string, Accumulator> _pairs = new Dictionary<string, Accumulator>(StringComparer.Ordinal);

        /// <summary>Bounds per pair: 1 scores each pair at its best-hyperscore spectrum.</summary>
        public int Top { get; set; } = 1;

        public double MinApexGap { get; set; } = 0.1;

        public int TargetForms { get; private set; }
        public int DecoyForms { get; private set; }

        /// <summary>
        /// Adds a candidate form with its best hits (any number; the best <see cref="KEEP"/> are
        /// kept). A decoy form is filed under the target it reverses to. Each form must be added
        /// once per label.
        /// </summary>
        public void Add(PeptideForm form, bool decoy, IReadOnlyList<string> proteins, IEnumerable<CandidateHit> hits)
        {
            var target = decoy ? form.Reverse() : form;
            if (!_pairs.TryGetValue(target.Key, out var pair))
            {
                pair = new Accumulator(target);
                _pairs.Add(target.Key, pair);
            }
            if (decoy)
            {
                pair.DecoyCandidate = true;
                DecoyForms++;
            }
            else
            {
                pair.TargetCandidate = true;
                TargetForms++;
            }
            if (pair.Proteins == null && proteins != null && proteins.Count > 0)
                pair.Proteins = proteins;
            pair.Hits.AddRange(hits.OrderByDescending(h => h.Hyperscore).ThenBy(h => h.Spectrum).Take(KEEP));
        }

        /// <summary>
        /// The pairs, in target key order, with their bounds from <paramref name="boundsOf"/> (a
        /// spectrum index to its apex and boundaries). <paramref name="targetPeptides"/> holds every
        /// target peptide of the database, I/L folded.
        /// </summary>
        public List<CandidatePair> Select(Func<int, CandidateBounds> boundsOf, ISet<string> targetPeptides, out SelectionCounts counts)
        {
            counts = new SelectionCounts { TargetForms = TargetForms, DecoyForms = DecoyForms, Pairs = _pairs.Count };
            var pairs = new List<CandidatePair>(_pairs.Count);
            foreach (var key in _pairs.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var pair = _pairs[key];
                if (pair.TargetCandidate && pair.DecoyCandidate)
                    counts.Both++;
                else if (pair.TargetCandidate)
                    counts.TargetOnly++;
                else
                    counts.DecoyOnly++;
                if (pair.Proteins == null)
                {
                    counts.NoProtein++;
                    continue;
                }
                var decoy = pair.Target.Reverse();
                if (decoy.Sequence == pair.Target.Sequence || targetPeptides.Contains(decoy.FoldedSequence))
                {
                    counts.Collisions++;
                    continue;
                }
                var hits = pair.Hits.OrderByDescending(h => h.Hyperscore).ThenBy(h => h.Spectrum).ToList();
                var bounds = new List<CandidateBounds>();
                foreach (var hit in hits)
                {
                    var b = boundsOf(hit.Spectrum);
                    if (bounds.Any(a => Math.Abs(a.Apex - b.Apex) <= MinApexGap))
                        continue;
                    bounds.Add(b);
                    if (bounds.Count >= Top)
                        break;
                }
                counts.BoundsHistogram[Math.Min(bounds.Count, counts.BoundsHistogram.Length - 1)]++;
                pairs.Add(new CandidatePair(pair.Target, decoy, pair.Proteins, pair.TargetCandidate, pair.DecoyCandidate, hits, bounds));
            }
            counts.Selected = pairs.Count;
            return pairs;
        }

        private sealed class Accumulator
        {
            public Accumulator(PeptideForm target)
            {
                Target = target;
            }

            public PeptideForm Target { get; }
            public bool TargetCandidate { get; set; }
            public bool DecoyCandidate { get; set; }
            public IReadOnlyList<string> Proteins { get; set; }
            public List<CandidateHit> Hits { get; } = new List<CandidateHit>();
        }
    }

    /// <summary>What the selection kept and dropped, for the log.</summary>
    public sealed class SelectionCounts
    {
        public int TargetForms { get; set; }
        public int DecoyForms { get; set; }
        public int Pairs { get; set; }
        public int TargetOnly { get; set; }
        public int DecoyOnly { get; set; }
        public int Both { get; set; }
        public int NoProtein { get; set; }
        public int Collisions { get; set; }
        public int Selected { get; set; }

        /// <summary>Selected pairs by number of bounds (index 0 counts pairs with none).</summary>
        public int[] BoundsHistogram { get; } = new int[8];
    }
}
