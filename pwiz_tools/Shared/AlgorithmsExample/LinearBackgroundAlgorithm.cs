/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Mythos 5.2) <noreply .at. anthropic.com>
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

namespace pwiz.Algorithms.Example
{
    /// <summary>
    /// A background which is the straight line between the signal at the start of the peak and
    /// the signal at the end of it.
    /// </summary>
    public sealed class LinearBackgroundAlgorithm : IBackgroundAlgorithm, IBackgroundEstimator
    {
        public const string NAME = "linear";

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return "Line between boundaries"; }
        }

        public string Description
        {
            get { return "The background is the straight line from the signal at the start of the peak to the signal at the end of the peak."; }
        }

        public IReadOnlyList<AlgorithmParameter> Parameters
        {
            get { return Array.Empty<AlgorithmParameter>(); }
        }

        public ChromatogramSampling Sampling
        {
            get { return ChromatogramSampling.as_acquired; }
        }

        public IBackgroundEstimator CreateEstimator(IReadOnlyDictionary<string, string> parameters)
        {
            // There are no parameters and nothing to remember between calls, so one object does both jobs
            return this;
        }

        public float[] EstimateBaseline(Chromatogram chromatogram, TimeRange bounds)
        {
            int pointCount = chromatogram.PointCount;
            if (pointCount == 0 || !(bounds.StartTime < bounds.EndTime))
                return null;
            double startIntensity = GetIntensity(chromatogram, bounds.StartTime);
            double endIntensity = GetIntensity(chromatogram, bounds.EndTime);
            var baseline = new float[pointCount];
            for (int i = 0; i < pointCount; i++)
            {
                double fraction = (chromatogram.Times[i] - bounds.StartTime) / bounds.Width;
                baseline[i] = (float)(startIntensity + (endIntensity - startIntensity) * fraction);
            }
            return baseline;
        }

        /// <summary>
        /// Returns the intensity at a time which need not be the time of a point.
        /// </summary>
        private static double GetIntensity(Chromatogram chromatogram, double time)
        {
            var times = chromatogram.Times;
            var intensities = chromatogram.Intensities;
            if (time <= times[0])
                return intensities[0];
            int last = times.Count - 1;
            if (time >= times[last])
                return intensities[last];
            int index = 1;
            while (times[index] < time)
                index++;
            double fraction = (time - times[index - 1]) / (times[index] - times[index - 1]);
            return intensities[index - 1] + (intensities[index] - intensities[index - 1]) * fraction;
        }
    }
}
