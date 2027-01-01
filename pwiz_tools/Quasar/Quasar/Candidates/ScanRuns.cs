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

namespace pwiz.Quasar.Candidates
{
    /// <summary>
    /// A run of consecutive candidate scans of one peptide form (peptide and charge) in one
    /// isolation window: its best-hyperscore scan's time is the apex, its first and last scans'
    /// times the boundaries.
    /// </summary>
    public sealed class ScanRun
    {
        public uint Peptide { get; set; }
        public byte Charge { get; set; }
        public bool Decoy { get; set; }
        public int Window { get; set; }

        /// <summary>The best hyperscore of the run, and its scan (index among the searched scans).</summary>
        public float Hyperscore { get; set; }
        public int BestScan { get; set; }

        /// <summary>Minutes.</summary>
        public double Apex { get; set; }
        public double Start { get; set; }
        public double End { get; set; }

        public int ScanCount { get; set; }

        public CandidateBounds Bounds => new CandidateBounds(Apex, Start, End);
    }

    /// <summary>
    /// Collapses the filtered candidate PSMs of the raw scans into runs (doc 13, raw-scan mode,
    /// <c>select_raw.py</c>): per (window, peptide form, charge), candidate scans at most
    /// <see cref="MaxGap"/> searched scans apart in the window are one run. Each form keeps its
    /// best run: the best hyperscore, then the most scans. The pair's run (best of its two
    /// members' runs) is chosen label-blind by <see cref="PairSelector"/>.
    /// </summary>
    public sealed class ScanRuns
    {
        /// <summary>The default: a run may skip up to one scan of the window.</summary>
        public const int DEFAULT_MAX_GAP = 2;

        public int MaxGap { get; set; } = DEFAULT_MAX_GAP;

        /// <summary>Runs found by the last <see cref="BestRuns"/>, and those of a single scan.</summary>
        public int Runs { get; private set; }
        public int SingleScanRuns { get; private set; }

        /// <summary>
        /// Each peptide form's best run among the runs of <paramref name="candidates"/> (which it
        /// sorts), whose scans are described by <paramref name="scans"/>; in (peptide, charge) order.
        /// </summary>
        public List<ScanRun> BestRuns(List<RawCandidate> candidates, IReadOnlyList<SearchedScan> scans)
        {
            candidates.Sort((a, b) =>
            {
                int c = scans[a.Spectrum].Window.CompareTo(scans[b.Spectrum].Window);
                if (c == 0)
                    c = a.Peptide.CompareTo(b.Peptide);
                if (c == 0)
                    c = a.Charge.CompareTo(b.Charge);
                if (c == 0)
                    c = scans[a.Spectrum].Position.CompareTo(scans[b.Spectrum].Position);
                return c;
            });
            var best = new Dictionary<(uint Peptide, byte Charge), ScanRun>();
            Runs = SingleScanRuns = 0;
            ScanRun run = null;
            int lastPosition = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                var scan = scans[candidate.Spectrum];
                bool continues = run != null && run.Window == scan.Window && run.Peptide == candidate.Peptide &&
                                 run.Charge == candidate.Charge && scan.Position - lastPosition <= MaxGap;
                if (!continues)
                {
                    Close(run, best);
                    run = new ScanRun
                    {
                        Peptide = candidate.Peptide,
                        Charge = candidate.Charge,
                        Decoy = candidate.Decoy,
                        Window = scan.Window,
                        Hyperscore = candidate.Hyperscore,
                        BestScan = candidate.Spectrum,
                        Apex = scan.RetentionTime,
                        Start = scan.RetentionTime
                    };
                }
                else if (candidate.Hyperscore > run.Hyperscore)
                {
                    run.Hyperscore = candidate.Hyperscore;
                    run.BestScan = candidate.Spectrum;
                    run.Apex = scan.RetentionTime;
                }
                run.End = scan.RetentionTime;
                run.ScanCount++;
                lastPosition = scan.Position;
            }
            Close(run, best);
            var result = new List<ScanRun>(best.Values);
            result.Sort((a, b) =>
            {
                int c = a.Peptide.CompareTo(b.Peptide);
                return c != 0 ? c : a.Charge.CompareTo(b.Charge);
            });
            return result;
        }

        /// <summary>Counts a finished run and keeps it when it is its form's best so far.</summary>
        private void Close(ScanRun run, Dictionary<(uint Peptide, byte Charge), ScanRun> best)
        {
            if (run == null)
                return;
            Runs++;
            if (run.ScanCount == 1)
                SingleScanRuns++;
            var key = (run.Peptide, run.Charge);
            if (!best.TryGetValue(key, out var held) || IsBetter(run, held))
                best[key] = run;
        }

        /// <summary>The better run: the higher hyperscore, then more scans.</summary>
        public static bool IsBetter(ScanRun run, ScanRun than)
        {
            if (run.Hyperscore != than.Hyperscore)
                return run.Hyperscore > than.Hyperscore;
            return run.ScanCount > than.ScanCount;
        }

        /// <summary>
        /// The bounds a pair is scored at: its run widened, where narrower, to the apex plus and
        /// minus <paramref name="halfWidth"/> minutes.
        /// </summary>
        public static CandidateBounds Widen(CandidateBounds run, double halfWidth)
        {
            return new CandidateBounds(run.Apex, Math.Min(run.Start, run.Apex - halfWidth), Math.Max(run.End, run.Apex + halfWidth));
        }
    }
}
