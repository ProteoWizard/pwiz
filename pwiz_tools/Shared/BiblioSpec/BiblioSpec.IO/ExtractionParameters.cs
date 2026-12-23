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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// Where a tool looked for the signal of an ion, so that chromatograms can be extracted from the
    /// same place. At most one of <see cref="Window"/>, <see cref="MzWindows"/> and
    /// <see cref="RetentionTimeWindows"/> is given.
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
        /// <summary><see cref="Extractor"/>: the intensity of the centroid closest to the center of the window, the lower m/z on a tie.</summary>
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
        /// <summary>The window, when it is the same everywhere.</summary>
        public ExtractionWindow Window { get; init; }
        /// <summary>The windows by m/z, when they do not depend on retention time.</summary>
        public IReadOnlyList<MzWindow> MzWindows { get; init; }
        /// <summary>The windows by retention time.</summary>
        public IReadOnlyList<RetentionTimeWindow> RetentionTimeWindows { get; init; }

        /// <summary>Throws <see cref="InvalidDataException"/> as <see cref="Validate"/> does.</summary>
        public string ToJson()
        {
            Validate();
            return JsonSerializer.Serialize(this, JSON_OPTIONS);
        }

        /// <summary>
        /// Throws <see cref="InvalidDataException"/> for text which is not the JSON of extraction
        /// parameters, or whose values contradict each other. Names that are not known are ignored.
        /// </summary>
        public static ExtractionParameters FromJson(string json)
        {
            ExtractionParameters parameters;
            try
            {
                parameters = JsonSerializer.Deserialize<ExtractionParameters>(json ?? string.Empty, JSON_OPTIONS);
            }
            catch (JsonException e)
            {
                throw new InvalidDataException(@"The extraction parameters could not be read: " + e.Message, e);
            }
            if (parameters == null)
                throw new InvalidDataException(@"The extraction parameters are null");
            parameters.Validate();
            return parameters;
        }

        /// <summary>Throws <see cref="InvalidDataException"/> if the values contradict each other.</summary>
        public void Validate()
        {
            if (new object[] { Window, MzWindows, RetentionTimeWindows }.Count(value => value != null) > 1)
                throw new InvalidDataException(@"Only one of window, mzWindows and retentionTimeWindows can be given");
            Window?.Validate();
            ValidateMzWindows(MzWindows);
            if (RetentionTimeWindows != null)
            {
                ValidateAxis(@"retentionTimeWindows", RetentionTimeWindows.Select(entry => entry?.RetentionTime));
                foreach (var entry in RetentionTimeWindows)
                {
                    if (entry.Window == null == (entry.MzWindows == null))
                        throw new InvalidDataException(@"Each of the retentionTimeWindows must have either a window or mzWindows");
                    entry.Window?.Validate();
                    ValidateMzWindows(entry.MzWindows);
                }
            }
            if (AllWindows().Select(window => window.ValuesGiven).Distinct().Count() > 1)
                throw new InvalidDataException(@"Every window must give the same values, in the same units");
        }

        private IEnumerable<ExtractionWindow> AllWindows()
        {
            var windows = GetWindows(Window, MzWindows);
            return RetentionTimeWindows == null
                ? windows
                : windows.Concat(RetentionTimeWindows.SelectMany(entry => GetWindows(entry.Window, entry.MzWindows)));
        }

        private static IEnumerable<ExtractionWindow> GetWindows(ExtractionWindow window, IEnumerable<MzWindow> mzWindows)
        {
            return window != null ? new[] { window } : mzWindows?.Select(entry => entry.Window) ?? Enumerable.Empty<ExtractionWindow>();
        }

        private static void ValidateMzWindows(IReadOnlyList<MzWindow> mzWindows)
        {
            if (mzWindows == null)
                return;
            ValidateAxis(@"mzWindows", mzWindows.Select(entry => entry?.Mz));
            foreach (var entry in mzWindows)
            {
                if (entry.Window == null)
                    throw new InvalidDataException(@"Each of the mzWindows must have a window");
                entry.Window.Validate();
            }
        }

        private static void ValidateAxis(string name, IEnumerable<double?> axis)
        {
            var values = axis.ToArray();
            if (values.Length == 0)
                throw new InvalidDataException(name + @" is empty");
            if (values.Any(value => !value.HasValue || !double.IsFinite(value.Value)))
                throw new InvalidDataException(name + @" has an entry without a number");
            if (values.Zip(values.Skip(1), (value, next) => value >= next).Any(outOfOrder => outOfOrder))
                throw new InvalidDataException(name + @" must be in ascending order");
        }

        /// <summary>
        /// The window around an ion's theoretical m/z: its center is the m/z plus the offset, and it
        /// extends the tolerance to each side.
        /// </summary>
        public sealed record ExtractionWindow
        {
            /// <summary>Observed minus theoretical m/z. Only one of this and <see cref="MzOffsetPpm"/> can be given.</summary>
            public double? MzOffset { get; init; }
            /// <summary>Observed minus theoretical m/z, in parts per million of the theoretical.</summary>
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

        /// <summary>
        /// The window at one m/z of a list in ascending order. Between two entries the values are
        /// interpolated linearly, and beyond either end they are those of the last entry.
        /// </summary>
        public sealed record MzWindow
        {
            [JsonRequired]
            public double Mz { get; init; }
            public ExtractionWindow Window { get; init; }
        }

        /// <summary>
        /// The window at one retention time of a list in ascending order: either the same for every m/z
        /// (<see cref="Window"/>) or by m/z (<see cref="MzWindows"/>). Between two entries the values
        /// for an m/z are interpolated linearly, and beyond either end they are those of the last entry.
        /// </summary>
        public sealed record RetentionTimeWindow
        {
            /// <summary>In minutes.</summary>
            [JsonRequired]
            public double RetentionTime { get; init; }
            public ExtractionWindow Window { get; init; }
            public IReadOnlyList<MzWindow> MzWindows { get; init; }
        }
    }
}
