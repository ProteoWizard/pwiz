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
    /// One <c>ParameterSets</c> row: parameters a search tool processed source files with, as a
    /// JSON object. What the object holds depends on <see cref="ParameterType"/>.
    /// </summary>
    public sealed class BlibParameterSet
    {
        /// <summary><see cref="ParameterType"/>: the parameters are <see cref="BlibExtractionParameters"/>.</summary>
        public const string TYPE_EXTRACTION_PARAMETERS = @"ExtractionParameters";

        /// <summary>
        /// Throws <see cref="InvalidDataException"/> for extraction parameters which cannot be read
        /// or contradict each other. Parameters of a type this version does not know are kept as they are.
        /// </summary>
        public BlibParameterSet(string parameterType, string json)
        {
            ParameterType = parameterType;
            Json = json;
            if (parameterType == TYPE_EXTRACTION_PARAMETERS)
                ExtractionParameters = BlibExtractionParameters.FromJson(json);
        }

        public BlibParameterSet(BlibExtractionParameters extractionParameters)
        {
            ParameterType = TYPE_EXTRACTION_PARAMETERS;
            Json = extractionParameters.ToJson();
            ExtractionParameters = extractionParameters;
        }

        public string ParameterType { get; }
        public string Json { get; }
        /// <summary>The parameters, or null when they are of another type.</summary>
        public BlibExtractionParameters ExtractionParameters { get; }
    }

    /// <summary>
    /// One <c>SpectrumSourceFileParameterSets</c> row: a parameter set of a source file, and which
    /// of the file's spectra it applies to.
    /// </summary>
    public sealed class BlibFileParameterSet
    {
        public BlibFileParameterSet(BlibParameterSet parameterSet, int? msLevel = null)
        {
            ParameterSet = parameterSet;
            MsLevel = msLevel;
        }

        public BlibParameterSet ParameterSet { get; }
        /// <summary>The MS level the set applies to, or null for every level the file has no other set of the same type for.</summary>
        public int? MsLevel { get; }
    }

    /// <summary>
    /// The parameter sets of one source file. A file can have any number, and files processed the
    /// same way can share them.
    /// </summary>
    public sealed class BlibFileParameters
    {
        /// <summary>Throws <see cref="InvalidDataException"/> if more than one set of extraction parameters is for the same MS level.</summary>
        public BlibFileParameters(IEnumerable<BlibFileParameterSet> parameterSets)
        {
            ParameterSets = parameterSets.ToArray();
            if (ExtractionParameterSets.GroupBy(set => set.MsLevel).Any(group => group.Count() > 1))
                throw new InvalidDataException(@"A source file has more than one set of extraction parameters for the same MS level");
        }

        public IReadOnlyList<BlibFileParameterSet> ParameterSets { get; }

        /// <summary>
        /// The extraction parameters for spectra of <paramref name="msLevel"/>: the ones given for
        /// that level, or else the ones given for every level, or null when there are neither.
        /// </summary>
        public BlibExtractionParameters FindExtractionParameters(int msLevel)
        {
            return (ExtractionParameterSets.FirstOrDefault(set => set.MsLevel == msLevel) ??
                    ExtractionParameterSets.FirstOrDefault(set => !set.MsLevel.HasValue))?.ParameterSet.ExtractionParameters;
        }

        private IEnumerable<BlibFileParameterSet> ExtractionParameterSets
        {
            get { return ParameterSets.Where(set => set.ParameterSet.ExtractionParameters != null); }
        }
    }

    /// <summary>
    /// Where a tool looked for the signal of an ion, so that chromatograms can be extracted from the
    /// same place. At most one of <see cref="Window"/>, <see cref="MzWindows"/> and
    /// <see cref="RetentionTimeWindows"/> is given.
    ///
    /// <para>This is the JSON of a <see cref="BlibParameterSet"/>: each value has the name of its
    /// property in camel case, and one that is null is left out. Two
    /// of these are not equal unless they have the same list objects: compare the JSON instead.</para>
    /// </summary>
    public sealed record BlibExtractionParameters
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
        public BlibExtractionWindow Window { get; init; }
        /// <summary>The windows by m/z, when they do not depend on retention time.</summary>
        public IReadOnlyList<BlibMzWindow> MzWindows { get; init; }
        /// <summary>The windows by retention time.</summary>
        public IReadOnlyList<BlibRetentionTimeWindow> RetentionTimeWindows { get; init; }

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
        public static BlibExtractionParameters FromJson(string json)
        {
            BlibExtractionParameters parameters;
            try
            {
                parameters = JsonSerializer.Deserialize<BlibExtractionParameters>(json ?? string.Empty, JSON_OPTIONS);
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

        private IEnumerable<BlibExtractionWindow> AllWindows()
        {
            var windows = GetWindows(Window, MzWindows);
            return RetentionTimeWindows == null
                ? windows
                : windows.Concat(RetentionTimeWindows.SelectMany(entry => GetWindows(entry.Window, entry.MzWindows)));
        }

        private static IEnumerable<BlibExtractionWindow> GetWindows(BlibExtractionWindow window, IEnumerable<BlibMzWindow> mzWindows)
        {
            return window != null ? new[] { window } : mzWindows?.Select(entry => entry.Window) ?? Enumerable.Empty<BlibExtractionWindow>();
        }

        private static void ValidateMzWindows(IReadOnlyList<BlibMzWindow> mzWindows)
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
    }

    /// <summary>
    /// The window around an ion's theoretical m/z: its center is the m/z plus the offset, and it
    /// extends the tolerance to each side.
    /// </summary>
    public sealed record BlibExtractionWindow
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
    public sealed record BlibMzWindow
    {
        [JsonRequired]
        public double Mz { get; init; }
        public BlibExtractionWindow Window { get; init; }
    }

    /// <summary>
    /// The window at one retention time of a list in ascending order: either the same for every m/z
    /// (<see cref="Window"/>) or by m/z (<see cref="MzWindows"/>). Between two entries the values
    /// for an m/z are interpolated linearly, and beyond either end they are those of the last entry.
    /// </summary>
    public sealed record BlibRetentionTimeWindow
    {
        /// <summary>In minutes.</summary>
        [JsonRequired]
        public double RetentionTime { get; init; }
        public BlibExtractionWindow Window { get; init; }
        public IReadOnlyList<BlibMzWindow> MzWindows { get; init; }
    }
}
