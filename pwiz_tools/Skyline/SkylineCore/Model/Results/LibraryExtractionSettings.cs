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
            var firstTime = parameters?.RetentionTimeWindows?[0];
            var firstWindow = parameters?.Window ?? firstTime?.Window ??
                (parameters?.MzWindows ?? firstTime?.MzWindows)?[0].Window;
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
            get { return _parameters.RetentionTimeWindows != null; }
        }

        public override ExtractionWindow GetWindow(double mz, double retentionTime)
        {
            if (_parameters.RetentionTimeWindows == null)
                return GetWindow(_parameters.Window, _parameters.MzWindows, mz);
            return Interpolate(_parameters.RetentionTimeWindows, entry => entry.RetentionTime,
                entry => GetWindow(entry.Window, entry.MzWindows, mz), retentionTime);
        }

        private static ExtractionWindow GetWindow(ExtractionParameters.ExtractionWindow window, IReadOnlyList<ExtractionParameters.MzWindow> mzWindows, double mz)
        {
            return window != null
                ? ToExtractionWindow(window, mz)
                : Interpolate(mzWindows, entry => entry.Mz, entry => ToExtractionWindow(entry.Window, mz), mz);
        }

        private static ExtractionWindow ToExtractionWindow(ExtractionParameters.ExtractionWindow window, double mz)
        {
            return new ExtractionWindow(
                window.MzOffset ?? window.MzOffsetPpm * mz / 1E+6 ?? 0,
                2 * (window.MzTolerance ?? window.MzTolerancePpm * mz / 1E+6 ?? 0));
        }

        /// <summary>The window at <paramref name="position"/> along a list in ascending order.</summary>
        private static ExtractionWindow Interpolate<T>(IReadOnlyList<T> entries, Func<T, double> getPosition,
            Func<T, ExtractionWindow> getWindow, double position)
        {
            int index = 0;
            while (index < entries.Count && getPosition(entries[index]) < position)
                index++;
            if (index == entries.Count)
                return getWindow(entries[entries.Count - 1]);
            double nextPosition = getPosition(entries[index]);
            var next = getWindow(entries[index]);
            if (index == 0 || nextPosition == position)
                return next;
            double previousPosition = getPosition(entries[index - 1]);
            var previous = getWindow(entries[index - 1]);
            double fraction = (position - previousPosition) / (nextPosition - previousPosition);
            return new ExtractionWindow(
                previous.MzOffset + fraction * (next.MzOffset - previous.MzOffset),
                previous.Width + fraction * (next.Width - previous.Width));
        }
    }
}
