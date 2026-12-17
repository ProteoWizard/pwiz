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

namespace pwiz.Algorithms
{
    /// <summary>
    /// What the host knows, before any peak is found, about where a peptide's peak should be in
    /// one run. Everything here is a hint; an algorithm is free to ignore any of it.
    /// </summary>
    /// <param name="Acquisition">How the run was acquired.</param>
    /// <param name="PredictedTime">The retention time in minutes at which the host expects the
    /// peptide (from a retention time predictor or a time the user entered), or null.</param>
    /// <param name="PredictedWindow">The full width in minutes of the window around
    /// <paramref name="PredictedTime"/> in which the host expects the peak, or null.</param>
    /// <param name="IdentificationTimes">Retention times in minutes of MS/MS spectra identified as
    /// this peptide. Null or empty when there are none.</param>
    /// <param name="AreIdentificationTimesAligned">True when <paramref name="IdentificationTimes"/>
    /// were identified in other runs and mapped onto this run by retention time alignment, false
    /// when they were identified in this run.</param>
    /// <param name="AcquiredIntervals">The time intervals during which the instrument acquired
    /// data for this peptide, when acquisition was triggered and not continuous. Null or empty when
    /// the chromatograms are continuous.</param>
    public sealed record PeakContext(
        AcquisitionType Acquisition = AcquisitionType.unknown,
        double? PredictedTime = null,
        double? PredictedWindow = null,
        IReadOnlyList<double> IdentificationTimes = null,
        bool AreIdentificationTimesAligned = false,
        IReadOnlyList<TimeRange> AcquiredIntervals = null)
    {
        public static readonly PeakContext EMPTY = new PeakContext();
    }
}
