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
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// How many transitions have each mass error, in bins of a chosen width, over the document's
    /// targets or decoys in one replicate or all of them, as the Mass Errors histogram shows them.
    /// </summary>
    public class MassErrorHistogram
    {
        private const double MAX_Q_VALUE = 0.01;

        public MassErrorHistogram(SrmDocument document)
        {
            Document = document;
            BinSize = 0.5;
            Bins = ImmutableList<MassErrorBin>.EMPTY;
            Points = ImmutableList<MassErrorPoint>.EMPTY;
        }

        public SrmDocument Document { get; }

        /// <summary>The width of a bin in ppm.</summary>
        public double BinSize { get; set; }
        /// <summary>The replicate to count, or -1 for all of them.</summary>
        public int ReplicateIndex { get; set; } = -1;
        /// <summary>Count each peptide in its best replicate, wherever it has one.</summary>
        public bool BestReplicate { get; set; }
        /// <summary>Count the MS1 precursor transitions, rather than the fragments.</summary>
        public bool Precursors { get; set; }
        /// <summary>Count only the transition ranked first in its precursor.</summary>
        public bool BestTransitionOnly { get; set; } = true;
        public bool Decoys { get; set; }
        /// <summary>Count only the targets whose peak passes a 1% q value.</summary>
        public bool PassingFdrOnly { get; set; }

        /// <summary>The bins holding at least one mass error, in ascending order.</summary>
        public ImmutableList<MassErrorBin> Bins { get; private set; }
        /// <summary>Every mass error counted, with where it was measured.</summary>
        public ImmutableList<MassErrorPoint> Points { get; private set; }
        public int Count { get; private set; }
        public double Mean { get; private set; }
        public double StdDev { get; private set; }

        public void Calculate()
        {
            var points = new List<MassErrorPoint>();
            var counts = new Dictionary<int, int>();
            var results = Document.Settings.MeasuredResults;
            if (results != null && ReplicateIndex < results.Chromatograms.Count)
            {
                foreach (var peptide in Document.Molecules)
                {
                    if (Decoys != peptide.IsDecoy)
                        continue;
                    int replicateIndex = BestReplicate && peptide.BestResult != -1 ? peptide.BestResult : ReplicateIndex;
                    foreach (var group in peptide.TransitionGroups)
                    {
                        foreach (var transition in group.Transitions)
                        {
                            if (Precursors != transition.IsMs1)
                                continue;
                            if (replicateIndex >= 0)
                                Add(group, transition, replicateIndex, points, counts);
                            else
                            {
                                for (int i = 0; i < transition.Results.Count; i++)
                                    Add(group, transition, i, points, counts);
                            }
                        }
                    }
                }
            }

            Bins = ImmutableList.ValueOf(counts.OrderBy(pair => pair.Key)
                .Select(pair => new MassErrorBin(pair.Key * BinSize, pair.Value)));
            Points = ImmutableList.ValueOf(points);
            Count = points.Count;
            var statistics = new Statistics(points.Select(point => point.MassError).ToArray());
            Mean = statistics.Mean();
            StdDev = statistics.StdDev();
        }

        private void Add(TransitionGroupDocNode group, TransitionDocNode transition, int replicateIndex,
            List<MassErrorPoint> points, Dictionary<int, int> counts)
        {
            var groupChromInfos = group.Results[replicateIndex];
            var chromInfos = transition.Results[replicateIndex];
            if (chromInfos.IsEmpty || groupChromInfos.IsEmpty)
                return;
            foreach (var chromInfo in chromInfos)
            {
                if (BestTransitionOnly && chromInfo.RankByLevel != 1)
                    continue;
                if (PassingFdrOnly && chromInfo.GetMatchingQValue(groupChromInfos) > MAX_Q_VALUE)
                    continue;
                var massError = chromInfo.MassError;
                if (!massError.HasValue)
                    continue;
                points.Add(new MassErrorPoint(massError.Value, chromInfo.RetentionTime, transition.Mz.Value));
                int bin = (int)Math.Floor(massError.Value / BinSize);
                counts.TryGetValue(bin, out int count);
                counts[bin] = count + 1;
            }
        }
    }

    /// <summary>A mass error, and the retention time and m/z it was measured at.</summary>
    public class MassErrorPoint
    {
        public MassErrorPoint(double massError, double retentionTime, double mz)
        {
            MassError = massError;
            RetentionTime = retentionTime;
            Mz = mz;
        }

        /// <summary>The mass error in ppm.</summary>
        public double MassError { get; }
        public double RetentionTime { get; }
        public double Mz { get; }
    }

    /// <summary>
    /// Mass errors counted in bins of retention time or m/z and of mass error, as the Mass Errors
    /// 2D histogram shows them: a fixed number of bins across the range of the X values, and bins
    /// of mass error as wide as the 1D histogram's, from the lowest error.
    /// </summary>
    public class MassErrorHistogram2D
    {
        public MassErrorHistogram2D(IEnumerable<MassErrorPoint> points, Func<MassErrorPoint, double> getX, int xBinCount, double binSize)
        {
            var pointList = points.ToList();
            Cells = ImmutableList<MassErrorCell>.EMPTY;
            if (pointList.Count == 0)
                return;
            double minX = pointList.Min(getX), maxX = pointList.Max(getX);
            double minError = pointList.Min(point => point.MassError);
            double xBinSize = maxX > minX ? (maxX - minX) / xBinCount : 1;
            var counts = new Dictionary<(int X, int Y), int>();
            foreach (var point in pointList)
            {
                int x = Math.Min(xBinCount - 1, (int)Math.Floor((getX(point) - minX) / xBinSize));
                int y = (int)Math.Floor((point.MassError - minError) / binSize);
                counts.TryGetValue((x, y), out int count);
                counts[(x, y)] = count + 1;
            }
            XBinSize = xBinSize;
            Cells = ImmutableList.ValueOf(counts.OrderBy(pair => pair.Key.X).ThenBy(pair => pair.Key.Y)
                .Select(pair => new MassErrorCell(minX + pair.Key.X * xBinSize, minError + pair.Key.Y * binSize, pair.Value)));
        }

        /// <summary>The width of a bin of X values.</summary>
        public double XBinSize { get; }
        /// <summary>The cells holding at least one mass error.</summary>
        public ImmutableList<MassErrorCell> Cells { get; }
    }

    /// <summary>A cell of the 2D histogram: the lowest X and mass error it holds, and its count.</summary>
    public class MassErrorCell
    {
        public MassErrorCell(double x, double massError, int count)
        {
            X = x;
            MassError = massError;
            Count = count;
        }

        public double X { get; }
        public double MassError { get; }
        public int Count { get; }
    }

    /// <summary>A bin of mass errors, from its start up to the start of the next.</summary>
    public class MassErrorBin
    {
        public MassErrorBin(double start, int count)
        {
            Start = start;
            Count = count;
        }

        /// <summary>The lowest mass error in ppm the bin holds.</summary>
        public double Start { get; }
        public int Count { get; }
    }
}
