/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using pwiz.BiblioSpec.IO;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// How to extract the chromatograms of one MS level of a data file the way the search tool
    /// that made a spectral library did (<see cref="TransitionFullScan.UseLibraryExtractionParameters"/>).
    /// </summary>
    public sealed class LibraryExtraction
    {
        private readonly BlibExtractionParameters _parameters;

        /// <summary>
        /// Throws <see cref="MissingDataException"/> when <paramref name="parameterSet"/> is null or
        /// does not say how wide the windows are, or when it has something Skyline cannot do.
        /// </summary>
        public LibraryExtraction(MsDataFileUri filePath, BlibParameterSet parameterSet, int msLevel)
        {
            _parameters = parameterSet?.FindExtractionParameters(msLevel);
            if (_parameters == null || _parameters.MzTolerance == null && _parameters.MzTolerancePpm == null)
                throw new NoLibraryExtractionException(filePath, msLevel);
            // CONSIDER: Support windows that move with retention time when a search tool writes them.
            if (_parameters.RetentionTime?.Length > 1)
                throw new UnsupportedLibraryExtractionException(filePath);

            switch (_parameters.Extractor)
            {
                case null:
                case BlibExtractionParameters.EXTRACTOR_SUMMED:
                    Extractor = ChromExtractor.summed;
                    break;
                case BlibExtractionParameters.EXTRACTOR_BASE_PEAK:
                    Extractor = ChromExtractor.base_peak;
                    break;
                case BlibExtractionParameters.EXTRACTOR_CLOSEST_CENTROID:
                    Extractor = ChromExtractor.closest_centroid;
                    break;
                default:
                    throw new UnsupportedLibraryExtractionException(filePath);
            }
        }

        public ChromExtractor Extractor { get; }

        /// <summary>
        /// Whether mass errors are worth recording. As with the mass analyzers of
        /// <see cref="TransitionFullScan"/>, they are not in low resolution data, which is what a
        /// window of a fixed width in m/z is for.
        /// </summary>
        public bool IsHighAccuracy
        {
            get { return _parameters.MzTolerancePpm != null; }
        }

        /// <summary>The distance from <paramref name="mz"/> to the center of its window.</summary>
        public double GetMzOffset(double mz)
        {
            return GetMzValue(_parameters.MzOffset, _parameters.MzOffsetPpm, mz);
        }

        /// <summary>The full width of the window for <paramref name="mz"/>.</summary>
        public double GetWindowWidth(double mz)
        {
            return 2 * GetMzValue(_parameters.MzTolerance, _parameters.MzTolerancePpm, mz);
        }

        private double GetMzValue(double[] mzValues, double[] ppmValues, double mz)
        {
            if (mzValues != null)
                return Interpolate(mzValues, mz);
            if (ppmValues != null)
                return Interpolate(ppmValues, mz) * mz / 1E+6;
            return 0;
        }

        private double Interpolate(double[] values, double mz)
        {
            if (values.Length == 1)
                return values[0];
            var axis = _parameters.Mz;
            int index = Array.BinarySearch(axis, mz);
            if (index >= 0)
                return values[index];
            index = ~index;
            if (index == 0)
                return values[0];
            if (index == axis.Length)
                return values[index - 1];
            double fraction = (mz - axis[index - 1]) / (axis[index] - axis[index - 1]);
            return values[index - 1] + fraction * (values[index] - values[index - 1]);
        }
    }
}
