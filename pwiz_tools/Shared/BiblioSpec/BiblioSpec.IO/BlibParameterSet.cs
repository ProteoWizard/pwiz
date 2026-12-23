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
using System.Runtime.InteropServices;

namespace pwiz.BiblioSpec.IO
{
    /// <summary>
    /// One <c>ParameterSets</c> row with its <c>ExtractionParameters</c>: how a search tool
    /// processed the source files that refer to it (<see cref="BlibSourceFile.ParameterSetId"/>).
    /// Files processed the same way can share one.
    /// </summary>
    public sealed class BlibParameterSet
    {
        public BlibParameterSet(string source, IEnumerable<BlibExtractionParameters> extractionParameters, long id = 0)
        {
            Source = source;
            ExtractionParameters = extractionParameters.ToArray();
            Id = id;
        }

        /// <summary>The library's id for the set, or 0 for one not read from a library.</summary>
        public long Id { get; }
        /// <summary>The tool the parameters came from, or null.</summary>
        public string Source { get; }
        /// <summary>At most one for each <see cref="BlibExtractionParameters.MsLevel"/>.</summary>
        public IReadOnlyList<BlibExtractionParameters> ExtractionParameters { get; }

        /// <summary>
        /// The extraction parameters for spectra of <paramref name="msLevel"/>: the ones given for
        /// that level, or else the ones given for every level, or null when there are neither.
        /// </summary>
        public BlibExtractionParameters FindExtractionParameters(int msLevel)
        {
            return ExtractionParameters.FirstOrDefault(p => p.MsLevel == msLevel) ??
                   ExtractionParameters.FirstOrDefault(p => !p.MsLevel.HasValue);
        }

        /// <summary>Throws <see cref="InvalidDataException"/> if the parameters contradict each other.</summary>
        public void Validate()
        {
            foreach (var parameters in ExtractionParameters)
                parameters.Validate();
            if (ExtractionParameters.GroupBy(p => p.MsLevel).Any(group => group.Count() > 1))
                throw new InvalidDataException(@"A parameter set has more than one row of extraction parameters for the same MS level");
        }
    }

    /// <summary>
    /// One <c>ExtractionParameters</c> row: where a tool looked for the signal of an ion, so that
    /// chromatograms can be extracted from the same place. The extraction window is the
    /// theoretical m/z plus the offset, give or take the tolerance. Every value is optional, and
    /// null says nothing about it.
    ///
    /// <para>The numeric values are arrays. An array of one is stored as a number, and a longer
    /// one as a blob of little-endian doubles, never compressed. An offset or tolerance either has
    /// one value, which applies everywhere, or one value for each combination of
    /// <see cref="Mz"/> and <see cref="RetentionTime"/>: all of the retention times for the first
    /// m/z, then all of them for the second. Values between two points are interpolated linearly,
    /// and values beyond the ends of an axis are those at its end.</para>
    /// </summary>
    public sealed class BlibExtractionParameters
    {
        /// <summary><see cref="Extractor"/>: the sum of the intensities in the window.</summary>
        public const string EXTRACTOR_SUMMED = @"summed";
        /// <summary><see cref="Extractor"/>: the highest intensity in the window.</summary>
        public const string EXTRACTOR_BASE_PEAK = @"base_peak";
        /// <summary><see cref="Extractor"/>: the intensity of the centroid closest to the center of the window, the lower m/z on a tie.</summary>
        public const string EXTRACTOR_CLOSEST_CENTROID = @"closest_centroid";

        /// <summary>The MS level these apply to, or null for every level the set has no other row for.</summary>
        public int? MsLevel { get; set; }
        /// <summary>The m/z axis, ascending, or null when nothing depends on m/z.</summary>
        public double[] Mz { get; set; }
        /// <summary>The retention time axis in minutes, ascending, or null when nothing depends on it.</summary>
        public double[] RetentionTime { get; set; }
        /// <summary>Observed minus theoretical m/z. Only one of this and <see cref="MzOffsetPpm"/> can be given.</summary>
        public double[] MzOffset { get; set; }
        /// <summary>Observed minus theoretical m/z, in parts per million of the theoretical.</summary>
        public double[] MzOffsetPpm { get; set; }
        /// <summary>Half the width of the window, in m/z. Only one of this and <see cref="MzTolerancePpm"/> can be given.</summary>
        public double[] MzTolerance { get; set; }
        /// <summary>Half the width of the window, in parts per million of the theoretical m/z.</summary>
        public double[] MzTolerancePpm { get; set; }
        /// <summary>Whether the tool used centroided spectra.</summary>
        public bool? Centroided { get; set; }
        /// <summary>How the intensity was taken from the window: one of the <c>EXTRACTOR_</c> names.</summary>
        public string Extractor { get; set; }

        /// <summary>Throws <see cref="InvalidDataException"/> if the values contradict each other or do not fit the axes.</summary>
        public void Validate()
        {
            ValidateAxis(BlibSchema.ExtractionMz, Mz);
            ValidateAxis(BlibSchema.ExtractionRetentionTime, RetentionTime);
            ValidateOnlyOne(BlibSchema.ExtractionMzOffset, MzOffset, BlibSchema.ExtractionMzOffsetPpm, MzOffsetPpm);
            ValidateOnlyOne(BlibSchema.ExtractionMzTolerance, MzTolerance, BlibSchema.ExtractionMzTolerancePpm, MzTolerancePpm);
            ValidateValues(BlibSchema.ExtractionMzOffset, MzOffset);
            ValidateValues(BlibSchema.ExtractionMzOffsetPpm, MzOffsetPpm);
            ValidateTolerance(BlibSchema.ExtractionMzTolerance, MzTolerance);
            ValidateTolerance(BlibSchema.ExtractionMzTolerancePpm, MzTolerancePpm);
        }

        private void ValidateTolerance(BlibOptionalColumn column, double[] values)
        {
            ValidateValues(column, values);
            if (values != null && values.Any(value => value <= 0))
                throw new InvalidDataException(column + @" must be greater than zero");
        }

        private void ValidateValues(BlibOptionalColumn column, double[] values)
        {
            if (values == null)
                return;
            ValidateNumbers(column, values);
            int gridSize = (Mz?.Length ?? 1) * (RetentionTime?.Length ?? 1);
            if (values.Length != 1 && values.Length != gridSize)
                throw new InvalidDataException($@"{column} has {values.Length} values where 1 or {gridSize} were expected");
        }

        private static void ValidateAxis(BlibOptionalColumn column, double[] values)
        {
            if (values == null)
                return;
            ValidateNumbers(column, values);
            for (int i = 1; i < values.Length; i++)
            {
                if (values[i] <= values[i - 1])
                    throw new InvalidDataException(column + @" must be in ascending order");
            }
        }

        private static void ValidateNumbers(BlibOptionalColumn column, double[] values)
        {
            if (values.Length == 0)
                throw new InvalidDataException(column + @" has no values");
            if (values.Any(value => double.IsNaN(value) || double.IsInfinity(value)))
                throw new InvalidDataException(column + @" has a value that is not a number");
        }

        private static void ValidateOnlyOne(BlibOptionalColumn column1, double[] values1, BlibOptionalColumn column2, double[] values2)
        {
            if (values1 != null && values2 != null)
                throw new InvalidDataException($@"{column1} and {column2} cannot both have values in the same row");
        }
    }

    /// <summary>How the numeric values of <see cref="BlibExtractionParameters"/> are stored: one as a number, more as a blob.</summary>
    internal static class BlibParameterValue
    {
        public static object FromNumbers(double[] numbers)
        {
            if (numbers == null)
                return null;
            return numbers.Length == 1 ? numbers[0] : BlibWriter.EncodeMzs(numbers, false);
        }

        public static double[] ToNumbers(BlibOptionalColumn column, object value)
        {
            switch (value)
            {
                case null:
                    return null;
                case double number:
                    return new[] { number };
                case byte[] blob when blob.Length % sizeof(double) == 0:
                    return MemoryMarshal.Cast<byte, double>(blob).ToArray();
                default:
                    throw new InvalidDataException(column + @" is neither a number nor a blob of 8 byte numbers");
            }
        }
    }
}
