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
using System.Linq;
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
        // In ascending order of m/z. Only one when the window does not depend on m/z.
        private readonly BlibMzWindow[] _windows;

        /// <summary>
        /// Throws <see cref="MissingDataException"/> when <paramref name="parameters"/> is null or
        /// does not say how wide the windows are, or when it has something Skyline cannot do.
        /// </summary>
        public LibraryExtraction(MsDataFileUri filePath, BlibExtractionParameters parameters, int msLevel)
        {
            // CONSIDER: Support windows that move with retention time when a search tool writes them.
            if (parameters?.RetentionTimeWindows != null)
                throw new UnsupportedLibraryExtractionException(filePath);
            _windows = parameters?.MzWindows?.ToArray() ?? new[] { new BlibMzWindow { Window = parameters?.Window } };
            if (_windows[0].Window?.MzTolerance == null && _windows[0].Window?.MzTolerancePpm == null)
                throw new NoLibraryExtractionException(filePath, msLevel);

            switch (parameters.Extractor)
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
            get { return _windows[0].Window.MzTolerancePpm.HasValue; }
        }

        /// <summary>The distance from <paramref name="mz"/> to the center of its window.</summary>
        public double GetMzOffset(double mz)
        {
            return GetMzValue(window => window.MzOffset, window => window.MzOffsetPpm, mz);
        }

        /// <summary>The full width of the window for <paramref name="mz"/>.</summary>
        public double GetWindowWidth(double mz)
        {
            return 2 * GetMzValue(window => window.MzTolerance, window => window.MzTolerancePpm, mz);
        }

        private double GetMzValue(Func<BlibExtractionWindow, double?> getMzValue, Func<BlibExtractionWindow, double?> getPpmValue, double mz)
        {
            return Interpolate(getMzValue, mz) ?? Interpolate(getPpmValue, mz) * mz / 1E+6 ?? 0;
        }

        /// <summary>The value at <paramref name="mz"/>, or null when the windows do not have it.</summary>
        private double? Interpolate(Func<BlibExtractionWindow, double?> getValue, double mz)
        {
            int index = Array.FindIndex(_windows, entry => entry.Mz >= mz);
            if (index < 0)
                return getValue(_windows[_windows.Length - 1].Window);
            var next = _windows[index];
            if (index == 0 || next.Mz == mz)
                return getValue(next.Window);
            var previous = _windows[index - 1];
            double fraction = (mz - previous.Mz) / (next.Mz - previous.Mz);
            return getValue(previous.Window) + fraction * (getValue(next.Window) - getValue(previous.Window));
        }
    }
}
