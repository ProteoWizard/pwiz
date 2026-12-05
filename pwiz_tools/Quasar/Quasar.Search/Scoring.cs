/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Ported from Sage (https://github.com/lazear/sage), crates/sage/src/scoring.rs,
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
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace pwiz.Quasar.Search
{
    /// <summary>The hyperscore flavor.</summary>
    public enum ScoreType
    {
        /// <summary>X!Tandem's hyperscore: ln((sum b + 1)(sum y + 1)) + ln(nb!) + ln(ny!).</summary>
        SageHyperScore,

        /// <summary>OpenMS's: ln(1 + sum b + sum y) + ln(nb!) + ln(ny!).</summary>
        OpenMSHyperScore
    }

    /// <summary>The fragments a PSM matched, when matches are annotated.</summary>
    public sealed class Fragments
    {
        public List<int> Charges { get; } = new List<int>();
        public List<Kind> Kinds { get; } = new List<Kind>();
        public List<int> FragmentOrdinals { get; } = new List<int>();
        public List<float> Intensities { get; } = new List<float>();
        public List<float> MzCalculated { get; } = new List<float>();
        public List<float> MzExperimental { get; } = new List<float>();
    }

    /// <summary>
    /// A peptide-spectrum match and its features: Sage's <c>Feature</c> without the FDR,
    /// retention-time and protein-group fields, which this port leaves to Osprey.
    /// </summary>
    public sealed class Feature
    {
        public uint PeptideIdx { get; set; }

        /// <summary>A number unique within the scorer, in the order PSMs were made (not deterministic across threads).</summary>
        public long PsmId { get; set; }

        public int PeptideLen { get; set; }

        /// <summary>The spectrum id.</summary>
        public string SpecId { get; set; }

        /// <summary>
        /// The index in the spectrum's precursors of the one whose search reported this PSM (not in Sage):
        /// always 0 unless <see cref="Scorer.AllPrecursors"/> searches every precursor.
        /// </summary>
        public int PrecursorIndex { get; set; }

        public int FileId { get; set; }

        /// <summary>1 for the best PSM of the spectrum.</summary>
        public int Rank { get; set; }

        /// <summary>1 for a target, -1 for a decoy.</summary>
        public int Label { get; set; }

        /// <summary>The precursor's neutral mass at the PSM's charge.</summary>
        public float ExpMass { get; set; }

        /// <summary>The peptide's neutral mass.</summary>
        public float CalcMass { get; set; }

        public int Charge { get; set; }

        /// <summary>Retention time in minutes.</summary>
        public float Rt { get; set; }

        public float Ims { get; set; }

        /// <summary>The precursor mass error in ppm, isotope error removed.</summary>
        public float DeltaMass { get; set; }

        /// <summary>The C13 isotope error, in Da.</summary>
        public float IsotopeError { get; set; }

        /// <summary>The intensity-weighted mean ppm error of the matched fragments.</summary>
        public float AveragePpm { get; set; }

        /// <summary>
        /// With an m/z fragment tolerance (not in Sage): the intensity-weighted mean absolute m/z
        /// error of the matched fragments in Th, at each fragment's charge, averaged as
        /// <see cref="AveragePpm"/>. Null for ppm and Da tolerances.
        /// </summary>
        public float? FragmentMzError { get; set; }

        /// <summary>
        /// With an m/z fragment tolerance (not in Sage): the precursor's experimental minus
        /// calculated m/z in Th, isotope error removed, signed as <see cref="DeltaMass"/>. Null for
        /// ppm and Da tolerances.
        /// </summary>
        public float? PrecursorMzError { get; set; }

        public double Hyperscore { get; set; }

        /// <summary>This PSM's hyperscore minus the next one's.</summary>
        public double DeltaNext { get; set; }

        /// <summary>The best PSM's hyperscore minus this one's.</summary>
        public double DeltaBest { get; set; }

        public int MatchedPeaks { get; set; }

        /// <summary>
        /// The fragments the fragment index matched in the preliminary search: the rank that picks
        /// the preliminary hits given a full score.
        /// </summary>
        public int PreliminaryMatched { get; set; }

        public int LongestB { get; set; }
        public int LongestY { get; set; }
        public float LongestYPct { get; set; }
        public int MissedCleavages { get; set; }

        /// <summary>The matched fraction of the spectrum's intensity, in percent.</summary>
        public float MatchedIntensityPct { get; set; }

        /// <summary>The number of candidates with at least one matched fragment in the preliminary search.</summary>
        public int ScoredCandidates { get; set; }

        /// <summary>log10 of the Poisson probability of matching this many peaks by chance.</summary>
        public double Poisson { get; set; }

        public float Ms2Intensity { get; set; }

        /// <summary>The matched fragments, when annotated.</summary>
        public Fragments Fragments { get; set; }
    }

    /// <summary>
    /// Scores spectra against an <see cref="IndexedDatabase"/>: a preliminary count of matched
    /// fragments through the index, then a full hyperscore for the best candidates. Thread-safe:
    /// spectra can be scored in parallel.
    /// </summary>
    public sealed class Scorer
    {
        /// <summary>Rust's std::f64::consts::LN_10.</summary>
        private const double LN_10 = 2.30258509299404568401799145468436421;

        private long _psmCounter;

        public Scorer(IndexedDatabase db)
        {
            Db = db;
            MinMatchedPeaks = 4;
            MinPrecursorCharge = 2;
            MaxPrecursorCharge = 4;
            ReportPsms = 1;
            ScoreType = ScoreType.SageHyperScore;
        }

        public IndexedDatabase Db { get; }
        public Tolerance PrecursorTol { get; set; }
        public Tolerance FragmentTol { get; set; }

        /// <summary>The fewest matched b and y peaks a reported PSM must have.</summary>
        public int MinMatchedPeaks { get; set; }

        /// <summary>The index matches a preliminary hit needs to be kept for full scoring; 0 keeps every hit.</summary>
        public int MinPreliminaryMatched { get; set; }

        /// <summary>The lowest precursor isotope error (e.g. -1).</summary>
        public int MinIsotopeErr { get; set; }

        /// <summary>The highest precursor isotope error (e.g. 3).</summary>
        public int MaxIsotopeErr { get; set; }

        public int MinPrecursorCharge { get; set; }
        public int MaxPrecursorCharge { get; set; }

        /// <summary>Try every charge in the range even when the precursor has one.</summary>
        public bool OverridePrecursorCharge { get; set; }

        public int? MaxFragmentCharge { get; set; }

        /// <summary>Report further PSMs after removing the peaks the better ones matched.</summary>
        public bool Chimera { get; set; }

        public int ReportPsms { get; set; }

        /// <summary>
        /// The most preliminary hits given a full hyperscore per spectrum (and per charge and isotope
        /// error before those are pooled): null for Sage's max(50, 2 x <see cref="ReportPsms"/>),
        /// <see cref="int.MaxValue"/> to score every preliminary hit.
        /// </summary>
        public int? MaxPreliminaryHits { get; set; }

        /// <summary>
        /// Apply <see cref="MaxPreliminaryHits"/> to each <see cref="Specificity"/> of peptide on its
        /// own (not in Sage): fully specific peptides keep their own top hits however many
        /// semi-specific ones a large semi-specific database brings. Only with <see cref="MaxPreliminaryHits"/> set.
        /// </summary>
        public bool PreliminaryHitsPerSpecificity { get; set; }

        /// <summary>
        /// Take the precursor tolerance from the isolation window (times the charge) instead of
        /// <see cref="PrecursorTol"/>: Sage's wide-window (DIA) mode.
        /// </summary>
        public bool WideWindow { get; set; }

        /// <summary>
        /// Search every precursor of a spectrum, not only the first (not in Sage). Each precursor is
        /// searched as a copy of the spectrum with that precursor alone would be: one with a known
        /// charge (and <see cref="OverridePrecursorCharge"/> off) at that charge only, within
        /// <see cref="CandidatePrecursorTol"/> and never as a wide window; any other as Sage searches
        /// a spectrum's first precursor (the isolation window with <see cref="WideWindow"/>). The
        /// peaks are processed once and a candidate (peptide, charge, isotope error) matched under
        /// several precursors is fully scored once; each precursor's hits are trimmed, ranked and
        /// given their Poisson, delta and scored-candidate features on their own, so the PSMs are
        /// exactly the union of the copies' searches, each with its <see cref="Feature.PrecursorIndex"/>.
        /// </summary>
        public bool AllPrecursors { get; set; }

        /// <summary>
        /// With <see cref="AllPrecursors"/>, the tolerance for a precursor of known charge; null for
        /// <see cref="PrecursorTol"/>.
        /// </summary>
        public Tolerance? CandidatePrecursorTol { get; set; }

        public bool AnnotateMatches { get; set; }
        public ScoreType ScoreType { get; set; }

        /// <summary>
        /// The first-pass filter: marks in <paramref name="keep"/> the peptides that are among the
        /// top <see cref="ReportPsms"/> hits (low-memory mode) or that matched enough fragments, of
        /// each precursor searched.
        /// </summary>
        public void QuickScore(ProcessedSpectrum query, bool prefilterLowMemory, bool[] keep)
        {
            CheckMs2(query);
            foreach (int index in SearchedPrecursors(query))
                QuickScore(query, query.Precursors[index], prefilterLowMemory, keep);
        }

        /// <summary>The PSMs of one MS2 spectrum, best first (per precursor, in precursor order, with <see cref="AllPrecursors"/>).</summary>
        public List<Feature> Score(ProcessedSpectrum query)
        {
            CheckMs2(query);
            return Chimera ? ScoreChimeraFast(query) : ScoreStandard(query);
        }

        /// <summary>The top <see cref="ReportPsms"/> PSMs of a spectrum (of each precursor searched).</summary>
        public List<Feature> ScoreStandard(ProcessedSpectrum query)
        {
            return ScoreTop(query, ReportPsms);
        }

        /// <summary>
        /// Every candidate the fragment index passes for a spectrum, targets and decoys, best
        /// first: the preliminary hits worth a full hyperscore (the top max(50, 2 x
        /// <see cref="ReportPsms"/>) by matched fragments, or <see cref="MaxPreliminaryHits"/>) that match at least
        /// <see cref="MinMatchedPeaks"/> b and y peaks, ranked by hyperscore as
        /// <see cref="ScoreStandard"/> ranks them but without its cut at <see cref="ReportPsms"/>,
        /// so its PSMs are the first entries. In chimeric mode every PSM is also one of these
        /// candidates, scored here on the whole spectrum. With <see cref="AllPrecursors"/>, each
        /// precursor's candidates in turn.
        /// </summary>
        public List<Feature> ScoreAllCandidates(ProcessedSpectrum query)
        {
            CheckMs2(query);
            return ScoreTop(query, int.MaxValue);
        }

        /// <summary>
        /// The preliminary hits of a spectrum without full scoring: each candidate's peptide,
        /// precursor charge and fragments matched in the index, the top <see cref="MaxPreliminaryHits"/>
        /// (or the default trim) as <see cref="ScoreAllCandidates"/> would score them. With
        /// <see cref="AllPrecursors"/>, each precursor's in turn.
        /// </summary>
        public List<PreliminaryHit> PreliminaryCandidates(ProcessedSpectrum query)
        {
            CheckMs2(query);
            var result = new List<PreliminaryHit>();
            foreach (int index in SearchedPrecursors(query))
            {
                using var hits = ComputeInitialHits(query, query.Precursors[index]);
                foreach (var pre in hits.Preliminary)
                {
                    if (pre.Peptide != PreScore.NO_PEPTIDE)
                        result.Add(new PreliminaryHit(pre.Peptide, pre.PrecursorCharge, pre.Matched));
                }
            }
            return result;
        }

        /// <summary>
        /// Several PSMs per spectrum: the best match, then the best match once the peaks the
        /// first one matched are removed, and so on. With <see cref="AllPrecursors"/>, each precursor
        /// in turn, starting from the whole spectrum.
        /// </summary>
        public List<Feature> ScoreChimeraFast(ProcessedSpectrum query)
        {
            var candidates = new List<Feature>();
            var cache = CreateScoreCache();
            foreach (int index in SearchedPrecursors(query))
                ScoreChimeraFast(query.Clone(), index, candidates, cache);
            return candidates;
        }

        /// <summary>Sage's Stirling approximation of ln(n!), with ln(0!) taken as 1.</summary>
        public static double LnFact(int n)
        {
            if (n == 0)
                return 1.0;
            double x = n;
            return x * Math.Log(x) - x + 0.5 * Math.Log(x) + 0.5 * Math.Log(Math.PI * 2.0 * x);
        }

        /// <summary>The hyperscore of <paramref name="matchedB"/> b and <paramref name="matchedY"/> y matches, 255 if not finite.</summary>
        public static double HyperScore(ScoreType scoreType, int matchedB, int matchedY, float summedB, float summedY)
        {
            double score;
            if (scoreType == ScoreType.SageHyperScore)
            {
                // Each sum + 1 in f32, then the product in f64, as Sage.
                double b = summedB + 1.0f;
                double y = summedY + 1.0f;
                score = Math.Log(b * y) + LnFact(matchedB) + LnFact(matchedY);
            }
            else
            {
                float summedIntensity = summedB + summedY;
                // Rust's f32 ln_1p, as an accurate f64 ln(1 + x) rounded to f32.
                float logged = (float)LogOnePlus(summedIntensity);
                score = logged + LnFact(matchedB) + LnFact(matchedY);
            }

            return double.IsFinite(score) ? score : 255.0;
        }

        /// <summary>
        /// The exclusive upper bound of the fragment charges to try: the precursor charge, capped
        /// at the configured maximum + 1, and at least 2 (so charge 1 is always tried).
        /// </summary>
        public static int MaxFragmentChargeBound(int? maxFragmentCharge, int precursorCharge)
        {
            int bound = Math.Min(precursorCharge, maxFragmentCharge.HasValue ? maxFragmentCharge.Value + 1 : precursorCharge);
            return Math.Max(bound, 2);
        }

        /// <summary>
        /// ln(1 + x) accurate to a few ulps also for tiny x, where Math.Log(1.0 + x) loses the
        /// digits of x that 1.0 + x cannot hold (Kahan's log1p).
        /// </summary>
        private static double LogOnePlus(double x)
        {
            double u = 1.0 + x;
            return u == 1.0 ? x : Math.Log(u) * x / (u - 1.0);
        }

        private static void CheckMs2(ProcessedSpectrum query)
        {
            if (query.Level != 2)
                throw new InvalidOperationException(@"Internal error: scoring a non-MS2 spectrum");
        }

        /// <summary>The indices of the precursors to search: the first only, as Sage, or all with <see cref="AllPrecursors"/>.</summary>
        private IEnumerable<int> SearchedPrecursors(ProcessedSpectrum query)
        {
            int count = AllPrecursors ? query.Precursors.Count : Math.Min(1, query.Precursors.Count);
            return Enumerable.Range(0, count);
        }

        /// <summary>
        /// The full scores of a spectrum's candidates shared by its precursors, keyed by peptide,
        /// charge and isotope error, with <see cref="AllPrecursors"/>; null otherwise.
        /// </summary>
        private Dictionary<(uint, int, int), (CandidateScore, Fragments)> CreateScoreCache()
        {
            return AllPrecursors ? new Dictionary<(uint, int, int), (CandidateScore, Fragments)>() : null;
        }

        /// <summary>The chimeric search of one precursor of <paramref name="query"/>, a copy whose peaks it removes.</summary>
        private void ScoreChimeraFast(ProcessedSpectrum query, int precursorIndex, List<Feature> candidates,
            Dictionary<(uint, int, int), (CandidateScore, Fragments)> cache)
        {
            using var hits = ComputeInitialHits(query, query.Precursors[precursorIndex]);
            int first = candidates.Count;
            int prev = first;
            while (candidates.Count - first < ReportPsms)
            {
                // Full scores are shared only on the whole spectrum, before any peak is removed.
                BuildFeatures(query, precursorIndex, hits, 1, candidates, prev == first ? cache : null);
                if (candidates.Count <= prev)
                    break;
                var feature = candidates[prev];
                RemoveMatchedPeaks(query, feature);
                feature.Rank = prev - first + 1;
                prev = candidates.Count;
            }
        }

        /// <summary>The first-pass filter for one precursor.</summary>
        private void QuickScore(ProcessedSpectrum query, Precursor precursor, bool prefilterLowMemory, bool[] keep)
        {
            using var hits = ComputeInitialHits(query, precursor);

            if (prefilterLowMemory)
            {
                var scores = new List<CandidateScore>();
                foreach (var pre in hits.Preliminary)
                {
                    if (pre.Peptide == PreScore.NO_PEPTIDE)
                        continue;
                    var (score, _) = ScoreCandidate(query, pre);
                    if (score.MatchedB + score.MatchedY >= MinMatchedPeaks)
                        scores.Add(score);
                }

                int k = Math.Min(ReportPsms, scores.Count);
                var array = scores.ToArray();
                Heap.BoundedMinHeapify(array.AsSpan(), k, ScoreComparer.INSTANCE);
                for (int i = 0; i < k; i++)
                    keep[array[i].Peptide] = true;
            }
            else
            {
                foreach (var pre in hits.Preliminary)
                {
                    if (pre.Peptide != PreScore.NO_PEPTIDE)
                        keep[pre.Peptide] = true;
                }
            }
        }

        /// <summary>The best <paramref name="reportPsms"/> fully scored candidates of a spectrum (of each precursor searched).</summary>
        private List<Feature> ScoreTop(ProcessedSpectrum query, int reportPsms)
        {
            var features = new List<Feature>();
            var cache = CreateScoreCache();
            foreach (int index in SearchedPrecursors(query))
            {
                using var hits = ComputeInitialHits(query, query.Precursors[index]);
                BuildFeatures(query, index, hits, reportPsms, features, cache);
            }

            return features;
        }

        /// <summary>
        /// Keeps the candidates worth a full hyperscore: the top max(50, 2 x report_psms) by
        /// matched peaks, since the best hyperscore all but always belongs to one of them, or the
        /// top <see cref="MaxPreliminaryHits"/> when that is set.
        /// </summary>
        private void TrimHits(InitialHits hits)
        {
            int count = hits.Count;
            if (PreliminaryHitsPerSpecificity && MaxPreliminaryHits.HasValue)
            {
                TrimHitsPerSpecificity(hits, MaxPreliminaryHits.Value);
            }
            else
            {
                int k = MaxPreliminaryHits.HasValue
                    ? Math.Min(MaxPreliminaryHits.Value, count)
                    : Math.Clamp(50, Math.Min(ReportPsms * 2, count), count);
                Heap.BoundedMinHeapify(hits.Preliminary, k, PreScoreComparer.INSTANCE);
                hits.Truncate(k);
            }
            if (MinPreliminaryMatched > 0)
            {
                // Too few index matches: not a candidate (skipped as an empty slot is).
                var preliminary = hits.Preliminary;
                for (int i = 0; i < preliminary.Length; i++)
                {
                    if (preliminary[i].Matched < MinPreliminaryMatched)
                        preliminary[i] = PreScore.EMPTY;
                }
            }
        }

        /// <summary>
        /// Keeps the top <paramref name="cap"/> hits of each <see cref="Specificity"/>, as
        /// <see cref="TrimHits"/> keeps the top hits of all, grouped by specificity (most specific
        /// first); empty slots are dropped.
        /// </summary>
        private void TrimHitsPerSpecificity(InitialHits hits, int cap)
        {
            int classes = (int)Specificity.nonspecific + 1;
            var preliminary = hits.Preliminary;
            Span<int> counts = stackalloc int[classes];
            foreach (var pre in preliminary)
            {
                if (pre.Peptide != PreScore.NO_PEPTIDE)
                    counts[(int)Db[pre.Peptide].Specificity]++;
            }
            Span<int> next = stackalloc int[classes];
            int total = 0;
            for (int c = 0; c < classes; c++)
            {
                next[c] = total;
                total += counts[c];
            }
            var grouped = ArrayPool<PreScore>.Shared.Rent(Math.Max(total, 1));
            try
            {
                foreach (var pre in preliminary)
                {
                    if (pre.Peptide != PreScore.NO_PEPTIDE)
                        grouped[next[(int)Db[pre.Peptide].Specificity]++] = pre;
                }
                int kept = 0, start = 0;
                for (int c = 0; c < classes; c++)
                {
                    var group = grouped.AsSpan(start, counts[c]);
                    int k = Math.Min(cap, group.Length);
                    Heap.BoundedMinHeapify(group, k, PreScoreComparer.INSTANCE);
                    group.Slice(0, k).CopyTo(preliminary.Slice(kept));
                    kept += k;
                    start += counts[c];
                }
                hits.Truncate(kept);
            }
            finally
            {
                ArrayPool<PreScore>.Shared.Return(grouped);
            }
        }

        /// <summary>The preliminary score of each candidate: its number of matched fragments.</summary>
        private InitialHits PreliminaryHitsWithIsotope(ProcessedSpectrum query, float precursorMass, int precursorCharge,
            Tolerance precursorTol, int isotopeError)
        {
            var candidates = Db.Query(precursorMass - isotopeError * Mass.NEUTRON, precursorTol, FragmentTol);
            int maxFragmentCharge = MaxFragmentChargeBound(MaxFragmentCharge, precursorCharge);
            int potential = candidates.PreIdxHi - candidates.PreIdxLo + 1;
            var hits = new InitialHits();
            hits.Append(potential).Fill(PreScore.EMPTY);
            var counter = new MatchCounter(hits.Buffer, candidates.PreIdxLo, (byte)precursorCharge, (sbyte)isotopeError);
            bool mzTolerance = FragmentTol.Unit == ToleranceUnit.mz;
            for (int peak = 0; peak < query.Masses.Length; peak++)
            {
                float peakMass = query.Masses[peak];
                for (int charge = 1; charge < maxFragmentCharge; charge++)
                {
                    if (mzTolerance)
                    {
                        // The index holds neutral masses: an m/z window at the fragment's charge
                        // (peak charge times the searched charge) is that many times wider.
                        int fragmentCharge = query.Charges[peak] * charge;
                        var neutralTol = Tolerance.Da(FragmentTol.Lo * fragmentCharge, FragmentTol.Hi * fragmentCharge);
                        candidates.WithFragmentTolerance(neutralTol).PageSearch(peakMass * charge, ref counter);
                    }
                    else
                    {
                        candidates.PageSearch(peakMass * charge, ref counter);
                    }
                }
            }

            hits.MatchedPeaks = counter.MatchedPeaks;
            hits.ScoredCandidates = counter.ScoredCandidates;
            if (hits.MatchedPeaks == 0)
                return hits;

            TrimHits(hits);
            return hits;
        }

        private InitialHits PreliminaryHits(ProcessedSpectrum query, float precursorMass, int precursorCharge,
            Tolerance precursorTol)
        {
            if (MinIsotopeErr == MaxIsotopeErr)
                return PreliminaryHitsWithIsotope(query, precursorMass, precursorCharge, precursorTol, 0);

            var hits = new InitialHits();
            for (int isotope = MinIsotopeErr; isotope <= MaxIsotopeErr; isotope++)
                hits.Add(PreliminaryHitsWithIsotope(query, precursorMass, precursorCharge, precursorTol, isotope));
            TrimHits(hits);
            return hits;
        }

        private InitialHits ComputeInitialHits(ProcessedSpectrum query, Precursor precursor)
        {
            // Sage works on neutral masses, [M] rather than [MH+].
            float mz = precursor.Mz - Mass.PROTON;
            // With every precursor searched, one of known charge is a candidate: a narrow search at its charge.
            bool candidate = AllPrecursors && precursor.Charge.HasValue && !OverridePrecursorCharge;
            InitialHits hits;
            if (WideWindow && !candidate)
            {
                hits = new InitialHits();
                for (int charge = MinPrecursorCharge; charge <= MaxPrecursorCharge; charge++)
                {
                    float precursorMass = mz * charge;
                    var precursorTol = (precursor.IsolationWindow ?? Tolerance.Da(-2.4f, 2.4f)) * charge;
                    hits.Add(PreliminaryHits(query, precursorMass, charge, precursorTol));
                }
            }
            else if (precursor.Charge.HasValue && !OverridePrecursorCharge)
            {
                // The precursor's charge is known: search it only.
                int charge = precursor.Charge.Value;
                var precursorTol = candidate ? CandidatePrecursorTol ?? PrecursorTol : PrecursorTol;
                hits = PreliminaryHits(query, mz * charge, charge, precursorTol);
            }
            else
            {
                // No charge annotated (or overridden): try each charge in the range.
                hits = new InitialHits();
                for (int charge = MinPrecursorCharge; charge <= MaxPrecursorCharge; charge++)
                    hits.Add(PreliminaryHits(query, mz * charge, charge, PrecursorTol));
            }

            TrimHits(hits);
            return hits;
        }

        /// <summary>
        /// Scores the preliminary hits of the precursor <paramref name="precursorIndex"/> fully and adds
        /// the best <paramref name="reportPsms"/> as features. A full score already in
        /// <paramref name="cache"/> (when not null) is reused; one computed is added to it.
        /// </summary>
        private void BuildFeatures(ProcessedSpectrum query, int precursorIndex, InitialHits hits, int reportPsms,
            List<Feature> features, Dictionary<(uint, int, int), (CandidateScore, Fragments)> cache)
        {
            var precursor = query.Precursors[precursorIndex];
            var scoreVector = new List<ScoredCandidate>();
            foreach (var pre in hits.Preliminary)
            {
                if (pre.Peptide == PreScore.NO_PEPTIDE)
                    continue;
                var (score, fragments) = ScoreCandidate(query, pre, cache);
                if (score.MatchedB + score.MatchedY >= MinMatchedPeaks)
                    scoreVector.Add(new ScoredCandidate(score, fragments, scoreVector.Count));
            }

            // Hyperscore is the primary score. Stable (ties keep their order), as Sage's sort_by.
            scoreVector.Sort(ScoredCandidateOrder.INSTANCE);

            // The expected number of matched peaks per candidate, for the Poisson score.
            double lambda = hits.MatchedPeaks / (double)hits.ScoredCandidates;
            float mz = precursor.Mz - Mass.PROTON;
            bool mzTolerance = FragmentTol.Unit == ToleranceUnit.mz;

            for (int idx = 0; idx < Math.Min(reportPsms, scoreVector.Count); idx++)
            {
                var score = scoreVector[idx].Score;
                var peptide = Db[score.Peptide];
                float precursorMass = mz * score.PrecursorCharge;
                double next = idx + 1 < scoreVector.Count ? scoreVector[idx + 1].Score.Hyperscore : 0.0;
                double best = scoreVector[0].Score.Hyperscore;

                // log10 of the Poisson probability, in log space to avoid overflow.
                int k = score.MatchedB + score.MatchedY;
                double log10Poisson = (k * Math.Log(lambda) - lambda - LnFact(k)) / LN_10;

                float isotopeError = score.IsotopeError * Mass.NEUTRON;
                float deltaMass = (precursorMass - peptide.Monoisotopic - isotopeError) * 2E6f /
                                  (precursorMass - isotopeError + peptide.Monoisotopic);

                features.Add(new Feature
                {
                    PsmId = Interlocked.Increment(ref _psmCounter),
                    PeptideIdx = score.Peptide,
                    SpecId = query.Id,
                    PrecursorIndex = precursorIndex,
                    FileId = query.FileId,
                    Rank = idx + 1,
                    Label = peptide.Label,
                    ExpMass = precursorMass,
                    CalcMass = peptide.Monoisotopic,
                    Charge = score.PrecursorCharge,
                    Rt = query.ScanStartTime,
                    Ims = precursor.InverseIonMobility ?? 0.0f,
                    DeltaMass = deltaMass,
                    IsotopeError = isotopeError,
                    AveragePpm = score.PpmDifference,
                    FragmentMzError = mzTolerance ? score.MzDifference : null,
                    PrecursorMzError = mzTolerance
                        ? (precursorMass - peptide.Monoisotopic - isotopeError) / score.PrecursorCharge
                        : null,
                    Hyperscore = score.Hyperscore,
                    DeltaNext = score.Hyperscore - next,
                    DeltaBest = best - score.Hyperscore,
                    MatchedPeaks = k,
                    PreliminaryMatched = score.PreliminaryMatched,
                    MatchedIntensityPct = 100.0f * (score.SummedB + score.SummedY) / query.TotalIonCurrent,
                    Poisson = double.IsFinite(log10Poisson) ? log10Poisson : double.NegativeInfinity,
                    LongestB = score.LongestB,
                    LongestY = score.LongestY,
                    LongestYPct = score.LongestY / (float)peptide.Length,
                    PeptideLen = peptide.Length,
                    ScoredCandidates = hits.ScoredCandidates,
                    MissedCleavages = peptide.MissedCleavages,
                    Ms2Intensity = score.SummedB + score.SummedY,
                    Fragments = scoreVector[idx].Fragments
                });
            }
        }

        /// <summary>Removes the peaks a PSM's fragments match from the spectrum.</summary>
        private void RemoveMatchedPeaks(ProcessedSpectrum query, Feature psm)
        {
            var peptide = Db[psm.PeptideIdx];
            int maxFragmentCharge = MaxFragmentChargeBound(MaxFragmentCharge, psm.Charge);
            var toRemove = new List<(float Mass, float Intensity, byte Charge)>();
            int maxPeakCharge = MaxPeakCharge(query);
            foreach (var kind in Db.IonKinds)
            {
                var series = new IonSeries(peptide, kind, Db.Modifications);
                while (series.MoveNext(out var frag))
                {
                    for (int charge = 1; charge < maxFragmentCharge; charge++)
                    {
                        // Experimental peaks are multiplied by charge, so theoretical ones are divided.
                        int peakIdx = SelectPeak(query, frag.MonoisotopicMass / charge, maxPeakCharge);
                        if (peakIdx >= 0)
                            toRemove.Add((query.Masses[peakIdx], query.Intensities[peakIdx], query.Charges[peakIdx]));
                    }
                }
            }

            var masses = new List<float>(query.Masses.Length);
            var intensities = new List<float>(query.Masses.Length);
            var charges = new List<byte>(query.Masses.Length);
            var mobilities = new List<float>(query.Mobilities.Length);
            for (int idx = 0; idx < query.Masses.Length; idx++)
            {
                var peak = (query.Masses[idx], query.Intensities[idx], query.Charges[idx]);
                if (toRemove.Contains(peak))
                    continue;
                masses.Add(query.Masses[idx]);
                intensities.Add(query.Intensities[idx]);
                charges.Add(query.Charges[idx]);
                if (query.Mobilities.Length != 0)
                    mobilities.Add(query.Mobilities[idx]);
            }

            query.Masses = masses.ToArray();
            query.Intensities = intensities.ToArray();
            query.Charges = charges.ToArray();
            query.Mobilities = mobilities.ToArray();
            float totalIonCurrent = 0.0f;
            foreach (float intensity in query.Intensities)
                totalIonCurrent += intensity;
            query.TotalIonCurrent = totalIonCurrent;
        }

        /// <summary>The full score of one candidate from <paramref name="cache"/> when it is there, else computed (and added to the cache, when not null).</summary>
        private (CandidateScore Score, Fragments Fragments) ScoreCandidate(ProcessedSpectrum query, PreScore preScore,
            Dictionary<(uint, int, int), (CandidateScore, Fragments)> cache)
        {
            if (cache == null)
                return ScoreCandidate(query, preScore);
            var key = (preScore.Peptide, (int)preScore.PrecursorCharge, (int)preScore.IsotopeError);
            if (!cache.TryGetValue(key, out var scored))
            {
                scored = ScoreCandidate(query, preScore);
                cache.Add(key, scored);
            }

            return scored;
        }

        /// <summary>The full score of one candidate: every ion regenerated (the index leaves some out) and matched.</summary>
        private (CandidateScore Score, Fragments Fragments) ScoreCandidate(ProcessedSpectrum query, PreScore preScore)
        {
            var score = new CandidateScore
            {
                Peptide = preScore.Peptide,
                PrecursorCharge = preScore.PrecursorCharge,
                IsotopeError = preScore.IsotopeError,
                PreliminaryMatched = preScore.Matched
            };
            var peptide = Db[score.Peptide];
            int maxFragmentCharge = MaxFragmentChargeBound(MaxFragmentCharge, score.PrecursorCharge);
            var bRun = new Run();
            var yRun = new Run();
            var details = AnnotateMatches ? new Fragments() : null;
            int maxPeakCharge = MaxPeakCharge(query);

            foreach (var kind in Db.IonKinds)
            {
                var series = new IonSeries(peptide, kind, Db.Modifications);
                bool nTerminal = Ion.IsNTerminal(kind);
                int idx = 0;
                while (series.MoveNext(out var frag))
                {
                    for (int charge = 1; charge < maxFragmentCharge; charge++)
                    {
                        // Experimental peaks are multiplied by charge, so theoretical ones are divided.
                        float mz = frag.MonoisotopicMass / charge;
                        int peakIdx = SelectPeak(query, mz, maxPeakCharge);
                        if (peakIdx < 0)
                            continue;

                        float peakMass = query.Masses[peakIdx];
                        float peakIntensity = query.Intensities[peakIdx];
                        int fragmentCharge = Math.Max(query.Charges[peakIdx], charge);
                        score.PpmDifference += peakIntensity * Math.Abs(mz - peakMass) * 2E6f / (mz + peakMass);
                        // The same difference in m/z at the fragment's charge (peak charge times this one).
                        score.MzDifference += peakIntensity * Math.Abs(mz - peakMass) / query.Charges[peakIdx];

                        if (nTerminal)
                        {
                            score.MatchedB++;
                            score.SummedB += peakIntensity;
                            bRun.Matched(idx);
                        }
                        else
                        {
                            score.MatchedY++;
                            score.SummedY += peakIntensity;
                            yRun.Matched(idx);
                        }

                        if (details != null)
                        {
                            details.Kinds.Add(frag.Kind);
                            details.Charges.Add(fragmentCharge);
                            details.MzExperimental.Add(query.PeakMz(peakIdx));
                            details.MzCalculated.Add(frag.MonoisotopicMass / fragmentCharge + Mass.PROTON);
                            details.FragmentOrdinals.Add(nTerminal ? idx + 1 : Math.Max(peptide.Length - 1, 0) - idx);
                            details.Intensities.Add(peakIntensity);
                        }
                    }

                    idx++;
                }
            }

            score.Hyperscore = HyperScore(ScoreType, score.MatchedB, score.MatchedY, score.SummedB, score.SummedY);
            score.LongestB = bRun.Longest;
            score.LongestY = yRun.Longest;
            score.PpmDifference /= score.SummedB + score.SummedY;
            score.MzDifference /= score.SummedB + score.SummedY;
            return (score, details);
        }

        /// <summary>The peak matching a theoretical value (fragment mass / charge) for the fragment tolerance.</summary>
        private int SelectPeak(ProcessedSpectrum query, float center, int maxPeakCharge)
        {
            if (FragmentTol.Unit == ToleranceUnit.mz)
            {
                return SpectrumProcessor.SelectMostIntensePeakMz(query.Masses, query.Intensities, query.Charges, center,
                    FragmentTol, maxPeakCharge);
            }

            return SpectrumProcessor.SelectMostIntensePeak(query.Masses, query.Intensities, center, FragmentTol);
        }

        /// <summary>The highest peak charge, for the m/z tolerance; 1 otherwise.</summary>
        private int MaxPeakCharge(ProcessedSpectrum query)
        {
            int max = 1;
            if (FragmentTol.Unit == ToleranceUnit.mz)
            {
                foreach (byte charge in query.Charges)
                    max = Math.Max(max, charge);
            }

            return max;
        }

        /// <summary>Temporary full score of a candidate (Sage's Score).</summary>
        internal struct CandidateScore
        {
            public uint Peptide;
            public int MatchedB;
            public int MatchedY;
            public float SummedB;
            public float SummedY;
            public int LongestB;
            public int LongestY;
            public double Hyperscore;
            public float PpmDifference;
            public float MzDifference;
            public int PrecursorCharge;
            public int IsotopeError;
            public int PreliminaryMatched;
        }

        /// <summary>A fully scored candidate, with its position before sorting.</summary>
        private readonly struct ScoredCandidate
        {
            public ScoredCandidate(CandidateScore score, Fragments fragments, int order)
            {
                Score = score;
                Fragments = fragments;
                Order = order;
            }

            public CandidateScore Score { get; }
            public Fragments Fragments { get; }
            public int Order { get; }
        }

        /// <summary>Hyperscore descending (Rust's total_cmp), ties in their original order.</summary>
        private sealed class ScoredCandidateOrder : IComparer<ScoredCandidate>
        {
            public static readonly ScoredCandidateOrder INSTANCE = new ScoredCandidateOrder();

            public int Compare(ScoredCandidate a, ScoredCandidate b)
            {
                int cmp = TotalOrder.INSTANCE.Compare(b.Score.Hyperscore, a.Score.Hyperscore);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            }
        }

        /// <summary>Orders scores by hyperscore (Rust's total_cmp).</summary>
        internal sealed class ScoreComparer : IComparer<CandidateScore>
        {
            public static readonly ScoreComparer INSTANCE = new ScoreComparer();

            public int Compare(CandidateScore a, CandidateScore b)
            {
                return TotalOrder.INSTANCE.Compare(a.Hyperscore, b.Hyperscore);
            }
        }

        private sealed class PreScoreComparer : IComparer<PreScore>
        {
            public static readonly PreScoreComparer INSTANCE = new PreScoreComparer();

            public int Compare(PreScore a, PreScore b)
            {
                return a.CompareTo(b);
            }
        }

        /// <summary>Rust's f64::total_cmp: -0 before +0, NaN ordered by sign.</summary>
        private sealed class TotalOrder : IComparer<double>
        {
            public static readonly TotalOrder INSTANCE = new TotalOrder();

            public int Compare(double a, double b)
            {
                long x = BitConverter.DoubleToInt64Bits(a);
                long y = BitConverter.DoubleToInt64Bits(b);
                x ^= (long)((ulong)(x >> 63) >> 1);
                y ^= (long)((ulong)(y >> 63) >> 1);
                return x.CompareTo(y);
            }
        }

        /// <summary>Counts matched fragments per candidate during the page search.</summary>
        private struct MatchCounter : IFragmentVisitor
        {
            private readonly PreScore[] _preliminary;
            private readonly int _preIdxLo;
            private readonly byte _precursorCharge;
            private readonly sbyte _isotopeError;

            public MatchCounter(PreScore[] preliminary, int preIdxLo, byte precursorCharge, sbyte isotopeError)
            {
                _preliminary = preliminary;
                _preIdxLo = preIdxLo;
                _precursorCharge = precursorCharge;
                _isotopeError = isotopeError;
                MatchedPeaks = 0;
                ScoredCandidates = 0;
            }

            public int MatchedPeaks { get; private set; }
            public int ScoredCandidates { get; private set; }

            public void Visit(in Theoretical fragment)
            {
                ref var sc = ref _preliminary[(int)fragment.PeptideIndex - _preIdxLo];
                if (sc.Matched == 0)
                {
                    ScoredCandidates++;
                    sc.PrecursorCharge = _precursorCharge;
                    sc.Peptide = fragment.PeptideIndex;
                    sc.IsotopeError = _isotopeError;
                }

                sc.Matched++;
                MatchedPeaks++;
            }
        }
    }

    /// <summary>The preliminary score of a candidate: its number of matched peaks. Ordered as Sage's (derived Ord).</summary>
    /// <summary>A preliminary hit: a peptide at a precursor charge and the fragments it matched in the index.</summary>
    public readonly struct PreliminaryHit
    {
        public PreliminaryHit(uint peptide, int charge, int matched)
        {
            Peptide = peptide;
            Charge = charge;
            Matched = matched;
        }

        public uint Peptide { get; }
        public int Charge { get; }
        public int Matched { get; }
    }

    internal struct PreScore : IComparable<PreScore>
    {
        /// <summary>Sage's PeptideIx default: no peptide.</summary>
        public const uint NO_PEPTIDE = uint.MaxValue;

        public static readonly PreScore EMPTY = new PreScore { Peptide = NO_PEPTIDE };

        public ushort Matched;
        public uint Peptide;
        public byte PrecursorCharge;
        public sbyte IsotopeError;

        public int CompareTo(PreScore other)
        {
            int cmp = Matched.CompareTo(other.Matched);
            if (cmp != 0)
                return cmp;
            cmp = Peptide.CompareTo(other.Peptide);
            if (cmp != 0)
                return cmp;
            cmp = PrecursorCharge.CompareTo(other.PrecursorCharge);
            return cmp != 0 ? cmp : IsotopeError.CompareTo(other.IsotopeError);
        }
    }

    /// <summary>The preliminary hits of a spectrum.</summary>
    internal sealed class InitialHits : IDisposable
    {
        // Rented from the shared pool: a wide window has tens of thousands of candidates per
        // charge, and fresh arrays that large would churn the large object heap.
        private PreScore[] _buffer = Array.Empty<PreScore>();

        public int MatchedPeaks { get; set; }

        /// <summary>The number of candidates with at least one matched peak.</summary>
        public int ScoredCandidates { get; set; }

        public int Count { get; private set; }

        /// <summary>The hits, in Sage's order.</summary>
        public Span<PreScore> Preliminary => _buffer.AsSpan(0, Count);

        /// <summary>The underlying buffer; only its first <see cref="Count"/> items are hits.</summary>
        public PreScore[] Buffer => _buffer;

        /// <summary>Adds <paramref name="count"/> hits at the end and returns them, uninitialized.</summary>
        public Span<PreScore> Append(int count)
        {
            if (Count + count > _buffer.Length)
            {
                var larger = ArrayPool<PreScore>.Shared.Rent(Math.Max(Count + count, 2 * _buffer.Length));
                Preliminary.CopyTo(larger);
                ReturnBuffer();
                _buffer = larger;
            }

            int start = Count;
            Count += count;
            return _buffer.AsSpan(start, count);
        }

        public void Truncate(int count)
        {
            Count = count;
        }

        /// <summary>Appends the hits of <paramref name="other"/>, which is disposed.</summary>
        public void Add(InitialHits other)
        {
            MatchedPeaks += other.MatchedPeaks;
            ScoredCandidates += other.ScoredCandidates;
            other.Preliminary.CopyTo(Append(other.Count));
            other.Dispose();
        }

        public void Dispose()
        {
            ReturnBuffer();
            _buffer = Array.Empty<PreScore>();
            Count = 0;
        }

        private void ReturnBuffer()
        {
            if (_buffer.Length > 0)
                ArrayPool<PreScore>.Shared.Return(_buffer);
        }
    }

    /// <summary>The longest run of consecutive matched ions in a series.</summary>
    internal struct Run
    {
        private int _start;
        private int _length;
        private int _last;

        public int Longest { get; private set; }

        public int Length => _length;

        public void Matched(int index)
        {
            // As in Sage, the run starts out with last = 0, so a first match at index 0 is ignored.
            if (_last == index)
                return;
            if (_start + _length == index)
            {
                _length++;
                Longest = Math.Max(Longest, _length);
            }
            else
            {
                _start = index;
                _length = 1;
                Longest = Math.Max(Longest, _length);
            }

            _last = index;
        }
    }
}
