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
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// Where a tool looked for the signal of an ion, so that chromatograms can be extracted from the
    /// same place.
    ///
    /// <para>The offset corrects the m/z values of a spectrum. It is the one for the m/z of the peak
    /// in the spectrum, not for that of the ion which is being looked for, and is subtracted from it.
    /// The peaks to use are those whose corrected m/z is no further from the ion's than the tolerance
    /// for the ion's m/z.</para>
    ///
    /// <para><see cref="Windows"/> has one entry for each combination of <see cref="RetentionTimes"/>
    /// and <see cref="Mzs"/>, ordered by retention time and then by m/z: all of the m/z values for
    /// the first retention time, then all of them for the second. An axis that is null or empty is
    /// one the windows do not depend on, and counts as one value, so with neither there is a single
    /// window. Between two points of an axis the values are interpolated linearly, and beyond either
    /// end they are those at the end.</para>
    ///
    /// <para>This is the JSON of a <see cref="BlibParameterSet"/>: each value has the name of its
    /// property in camel case, and one that is null is left out. Two of these
    /// are not equal unless they have the same list objects: compare the JSON instead.</para>
    /// </summary>
    public sealed record ExtractionParameters
    {
        /// <summary><see cref="Extractor"/>: the sum of the intensities in the window.</summary>
        public const string EXTRACTOR_SUMMED = @"summed";
        /// <summary><see cref="Extractor"/>: the highest intensity in the window.</summary>
        public const string EXTRACTOR_BASE_PEAK = @"base_peak";
        /// <summary><see cref="Extractor"/>: the intensity of the centroid whose corrected m/z is closest to the ion's, the lower m/z on a tie.</summary>
        public const string EXTRACTOR_CLOSEST_CENTROID = @"closest_centroid";

        private static readonly JsonSerializerOptions JSON_OPTIONS = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>Whether the tool used centroided spectra.</summary>
        public bool? Centroided { get; init; }
        /// <summary>How the intensity was taken from the window: one of the <c>EXTRACTOR_</c> names.</summary>
        public string Extractor { get; init; }
        /// <summary>
        /// Whether the m/z values the tool looked for are exactly those in the library: the peaks of the
        /// spectrum for MS/MS, and the precursor m/z for MS1. They are not when the peaks were observed.
        /// </summary>
        public bool? UsesLibraryMzs { get; init; }
        /// <summary>The m/z axis, ascending.</summary>
        public IReadOnlyList<double> Mzs { get; init; }
        /// <summary>The retention time axis in minutes, ascending.</summary>
        public IReadOnlyList<double> RetentionTimes { get; init; }
        /// <summary>The windows in order of retention time and then m/z, or null when the tool did not say.</summary>
        public IReadOnlyList<ExtractionWindow> Windows { get; init; }

        /// <summary>The window at a position on each axis, which is zero for an axis there is not.</summary>
        public ExtractionWindow GetWindow(int retentionTimeIndex, int mzIndex)
        {
            return Windows[retentionTimeIndex * AxisLength(Mzs) + mzIndex];
        }

        /// <summary>Throws <see cref="InvalidDataException"/> as <see cref="Validate"/> does.</summary>
        public string ToJson()
        {
            Validate();
            return JsonSerializer.Serialize(this, JSON_OPTIONS);
        }

        /// <summary>
        /// Throws <see cref="JsonException"/> for text which is not the JSON of extraction parameters,
        /// and <see cref="InvalidDataException"/> if the values contradict each other. Names that are
        /// not known are ignored.
        /// </summary>
        public static ExtractionParameters FromJson(string json)
        {
            var parameters = JsonSerializer.Deserialize<ExtractionParameters>(json, JSON_OPTIONS);
            if (parameters == null)
                throw new InvalidDataException(@"The extraction parameters are null");
            parameters.Validate();
            return parameters;
        }

        /// <summary>Throws <see cref="InvalidDataException"/> if the values contradict each other.</summary>
        public void Validate()
        {
            ValidateAxis(@"mzs", Mzs);
            ValidateAxis(@"retentionTimes", RetentionTimes);
            if (Windows == null)
                return;
            int expectedCount = AxisLength(RetentionTimes) * AxisLength(Mzs);
            if (Windows.Count != expectedCount)
                throw new InvalidDataException($@"There are {Windows.Count} windows where {expectedCount} were expected");
            if (Windows.Contains(null))
                throw new InvalidDataException(@"One of the windows is null");
            foreach (var window in Windows)
                window.Validate();
            if (Windows.Select(window => window.ValuesGiven).Distinct().Count() > 1)
                throw new InvalidDataException(@"Every window must give the same values, in the same units");
        }

        private static int AxisLength(IReadOnlyList<double> axis)
        {
            return Math.Max(1, axis?.Count ?? 0);
        }

        private static void ValidateAxis(string name, IReadOnlyList<double> axis)
        {
            if (axis == null)
                return;
            if (!axis.All(double.IsFinite))
                throw new InvalidDataException(name + @" has a value that is not a number");
            if (axis.Zip(axis.Skip(1), (value, next) => value >= next).Any(outOfOrder => outOfOrder))
                throw new InvalidDataException(name + @" must be in ascending order");
        }

        /// <summary>
        /// The correction to subtract from an observed m/z, and how far from the theoretical m/z of an
        /// ion the corrected m/z can be.
        /// </summary>
        public sealed record ExtractionWindow
        {
            /// <summary>Observed minus theoretical m/z. Only one of this and <see cref="MzOffsetPpm"/> can be given.</summary>
            public double? MzOffset { get; init; }
            /// <summary>Observed minus theoretical m/z, in parts per million of the observed.</summary>
            public double? MzOffsetPpm { get; init; }
            /// <summary>Half the width of the window, in m/z. Only one of this and <see cref="MzTolerancePpm"/> can be given.</summary>
            public double? MzTolerance { get; init; }
            /// <summary>Half the width of the window, in parts per million of the theoretical m/z.</summary>
            public double? MzTolerancePpm { get; init; }

            /// <summary>Which of the values are not null, to compare with another window.</summary>
            internal (bool, bool, bool, bool) ValuesGiven
            {
                get { return (MzOffset.HasValue, MzOffsetPpm.HasValue, MzTolerance.HasValue, MzTolerancePpm.HasValue); }
            }

            internal void Validate()
            {
                if (MzOffset.HasValue && MzOffsetPpm.HasValue)
                    throw new InvalidDataException(@"mzOffset and mzOffsetPpm cannot both be given");
                if (MzTolerance.HasValue && MzTolerancePpm.HasValue)
                    throw new InvalidDataException(@"mzTolerance and mzTolerancePpm cannot both be given");
                if (new[] { MzOffset, MzOffsetPpm, MzTolerance, MzTolerancePpm }.Any(value => value.HasValue && !double.IsFinite(value.Value)))
                    throw new InvalidDataException(@"A window has a value that is not a number");
                if (MzTolerance <= 0 || MzTolerancePpm <= 0)
                    throw new InvalidDataException(@"The tolerance of a window must be greater than zero");
            }
        }
    }
}
