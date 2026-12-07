/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using pwiz.Common.Collections;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// How many precursors, or peptides, each replicate detects below a q value cutoff, as the
    /// Detections graphs show them. A peptide's q value in a replicate is the least of its
    /// precursors'. Decoys are not counted.
    /// </summary>
    public class Detections
    {
        public Detections(SrmDocument document)
        {
            Document = document;
            QValueCutoff = 0.01f;
            ReplicateNames = ImmutableList<string>.EMPTY;
            Counts = Cumulative = AllRuns = Histogram = ImmutableList<int>.EMPTY;
        }

        public SrmDocument Document { get; }
        public float QValueCutoff { get; set; }
        /// <summary>Whether to count peptides rather than precursors.</summary>
        public bool Peptides { get; set; }

        /// <summary>Whether any precursor had a q value; nothing else is set when none did.</summary>
        public bool HasQValues { get; private set; }

        public ImmutableList<string> ReplicateNames { get; private set; }
        /// <summary>The targets each replicate detects.</summary>
        public ImmutableList<int> Counts { get; private set; }
        /// <summary>The targets detected in this replicate or any before it.</summary>
        public ImmutableList<int> Cumulative { get; private set; }
        /// <summary>The targets detected in this replicate and every one before it that has a q value for them.</summary>
        public ImmutableList<int> AllRuns { get; private set; }
        /// <summary>At index n - 1, the targets detected in exactly n replicates.</summary>
        public ImmutableList<int> Histogram { get; private set; }

        /// <summary>The targets detected in at least this many replicates.</summary>
        public int CountForMinReplicates(int minReplicates) =>
            Histogram.Skip(Math.Max(minReplicates - 1, 0)).Sum();

        public void Calculate()
        {
            HasQValues = false;
            var chromatograms = Document.Settings.MeasuredResults?.Chromatograms;
            if (chromatograms == null || chromatograms.Count == 0)
                return;
            int replicateCount = chromatograms.Count;
            var targets = new List<float[]>();
            foreach (var peptide in Document.Molecules)
            {
                float[] peptideQValues = null;
                foreach (var group in peptide.TransitionGroups)
                {
                    if (group.IsDecoy)
                        continue;
                    var qValues = new float[replicateCount];
                    for (int i = 0; i < replicateCount; i++)
                    {
                        var chromInfo = group.GetSafeChromInfo(i).FirstOrDefault(info => info.OptimizationStep == 0);
                        qValues[i] = chromInfo?.QValue ?? float.NaN;
                        if (!float.IsNaN(qValues[i]))
                            HasQValues = true;
                    }
                    if (!Peptides)
                        targets.Add(qValues);
                    else if (peptideQValues == null)
                        peptideQValues = qValues;
                    else
                    {
                        for (int i = 0; i < replicateCount; i++)
                            peptideQValues[i] = Least(peptideQValues[i], qValues[i]);
                    }
                }
                if (peptideQValues != null)
                    targets.Add(peptideQValues);
            }
            if (!HasQValues)
                return;

            ReplicateNames = ImmutableList.ValueOf(chromatograms.Select(chromatogram => chromatogram.Name));
            var counts = new int[replicateCount];
            var cumulative = new int[replicateCount];
            var allRuns = new int[replicateCount];
            var histogram = new int[replicateCount];
            foreach (var qValues in targets)
            {
                // A replicate with no q value for the target leaves both running tallies as they were
                bool any = false, every = true, seen = false;
                int detected = 0;
                for (int i = 0; i < replicateCount; i++)
                {
                    float q = qValues[i];
                    if (!float.IsNaN(q))
                    {
                        seen = true;
                        bool passes = q < QValueCutoff;
                        any |= passes;
                        every &= passes;
                        if (passes)
                        {
                            counts[i]++;
                            detected++;
                        }
                    }
                    if (any)
                        cumulative[i]++;
                    if (seen && every)
                        allRuns[i]++;
                }
                if (detected > 0)
                    histogram[detected - 1]++;
            }
            Counts = ImmutableList.ValueOf(counts);
            Cumulative = ImmutableList.ValueOf(cumulative);
            AllRuns = ImmutableList.ValueOf(allRuns);
            Histogram = ImmutableList.ValueOf(histogram);
        }

        // The lesser q value, where a missing one is no value at all
        private static float Least(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : Math.Min(a, b);
    }
}
