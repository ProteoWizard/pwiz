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
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace pwiz.Algorithms.Example
{
    /// <summary>
    /// Peak detection which is as simple as it can be: one candidate peak, of a width given by a
    /// parameter, around the time where the total signal of the peptide is highest. It shows the
    /// shape of a peak detection algorithm and is not meant for real data.
    /// </summary>
    public sealed class HighestPointPeakDetectionAlgorithm : IPeakDetectionAlgorithm
    {
        public const string NAME = "highest_point";
        public const string PARAM_WIDTH = "width";

        public string Name
        {
            get { return NAME; }
        }

        public string DisplayName
        {
            get { return "Highest point"; }
        }

        public string Description
        {
            get { return "Finds one peak of a fixed width around the time where the total signal is highest."; }
        }

        public IReadOnlyList<AlgorithmParameter> Parameters
        {
            get
            {
                return new[]
                {
                    new AlgorithmParameter(PARAM_WIDTH, "Peak width (minutes)", AlgorithmParameterType.number,
                        "The time from the start of the peak to the end of the peak.", "0.5")
                };
            }
        }

        public ChromatogramSampling Sampling
        {
            get { return ChromatogramSampling.shared_uniform_grid; }
        }

        public IPeakDetector CreateDetector(IReadOnlyDictionary<string, string> parameters)
        {
            // Parameter values are text which does not depend on the language of the user
            return new Detector(double.Parse(parameters[PARAM_WIDTH], CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The detector for one value of the parameter. It has no fields which change, so the
        /// host can call it from several threads at once.
        /// </summary>
        private sealed class Detector : IPeakDetector
        {
            private readonly double _width;

            public Detector(double width)
            {
                _width = width;
            }

            public IReadOnlyList<PeakCandidate> DetectPeaks(PeptideChromatograms peptide, int maxCandidates)
            {
                var chromatograms = peptide.Precursors.SelectMany(precursor => precursor.Chromatograms)
                    .Where(chromatogram => chromatogram.PointCount > 0).ToList();
                if (chromatograms.Count == 0 || maxCandidates < 1)
                    return new PeakCandidate[0];
                // On the shared grid every chromatogram of the peptide has the same times
                var times = chromatograms[0].Times;
                double apexTime = times[0];
                double apexIntensity = double.MinValue;
                for (int i = 0; i < times.Count; i++)
                {
                    double total = 0;
                    foreach (var chromatogram in chromatograms)
                    {
                        if (chromatogram.PointCount == times.Count)
                            total += chromatogram.Intensities[i];
                    }
                    if (total > apexIntensity)
                    {
                        apexIntensity = total;
                        apexTime = times[i];
                    }
                }
                var precursorPeak = new PrecursorPeak(new TimeRange(apexTime - _width / 2, apexTime + _width / 2), apexTime);
                // The same peak for every precursor: they are forms of the same peptide, so they elute together
                return new[] { new PeakCandidate(peptide.Precursors.Select(precursor => precursorPeak).ToList()) };
            }
        }
    }
}
