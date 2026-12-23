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
using System.Collections.Generic;
using pwiz.BiblioSpec.IO;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Extracts chromatograms the way the search tool that made a spectral library did
    /// (<see cref="TransitionFullScan.UseLibraryExtractionParameters"/>).
    /// </summary>
    public sealed class LibraryExtractionSettings : ExtractionSettings
    {
        private readonly ExtractionParameters _parameters;

        /// <summary>
        /// Throws <see cref="MissingDataException"/> when <paramref name="parameters"/> is null or
        /// does not say how wide the windows are, or has an extractor Skyline does not know.
        /// </summary>
        public LibraryExtractionSettings(MsDataFileUri filePath, ExtractionParameters parameters, int msLevel)
        {
            _parameters = parameters;
            // Every window has the same values as the first (ExtractionParameters.Validate)
            var firstWindow = parameters?.Windows?[0];
            if (firstWindow?.MzTolerance == null && firstWindow?.MzTolerancePpm == null)
                throw new NoLibraryExtractionException(filePath, msLevel);
            // As with the mass analyzers of TransitionFullScan, a window of a fixed width is for low resolution data
            IsHighAccuracy = firstWindow.MzTolerancePpm.HasValue;

            switch (parameters.Extractor)
            {
                case null:
                case ExtractionParameters.EXTRACTOR_SUMMED:
                    Extractor = ChromExtractor.summed;
                    break;
                case ExtractionParameters.EXTRACTOR_BASE_PEAK:
                    Extractor = ChromExtractor.base_peak;
                    break;
                case ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID:
                    Extractor = ChromExtractor.closest_centroid;
                    break;
                default:
                    throw new UnsupportedLibraryExtractionException(filePath);
            }
        }

        public override ChromExtractor Extractor { get; }
        public override bool IsHighAccuracy { get; }

        public override bool DependsOnRetentionTime
        {
            get { return _parameters.RetentionTimes?.Count > 1; }
        }

        public override ExtractionWindow GetWindow(double mz, double retentionTime)
        {
            return Interpolate(_parameters.RetentionTimes, retentionTime,
                timeIndex => Interpolate(_parameters.Mzs, mz,
                    mzIndex => ToExtractionWindow(_parameters.GetWindow(timeIndex, mzIndex), mz)));
        }

        private static ExtractionWindow ToExtractionWindow(ExtractionParameters.ExtractionWindow window, double mz)
        {
            return new ExtractionWindow(
                window.MzOffset ?? window.MzOffsetPpm * mz / 1E+6 ?? 0,
                2 * (window.MzTolerance ?? window.MzTolerancePpm * mz / 1E+6 ?? 0));
        }

        /// <summary>The window at <paramref name="position"/> along an axis, from the windows at the points of the axis.</summary>
        private static ExtractionWindow Interpolate(IReadOnlyList<double> axis, double position, Func<int, ExtractionWindow> getWindow)
        {
            int count = axis?.Count ?? 0;
            int index = 0;
            while (index < count && axis[index] < position)
                index++;
            if (index == count)
                return getWindow(Math.Max(0, count - 1));
            var next = getWindow(index);
            if (index == 0 || axis[index] == position)
                return next;
            var previous = getWindow(index - 1);
            double fraction = (position - axis[index - 1]) / (axis[index] - axis[index - 1]);
            return new ExtractionWindow(
                previous.MzOffset + fraction * (next.MzOffset - previous.MzOffset),
                previous.Width + fraction * (next.Width - previous.Width));
        }
    }
}
