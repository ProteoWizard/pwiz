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
using System.Linq;
using pwiz.BiblioSpec.IO;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results.ProtoBuf;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// Extracts chromatograms the way the search tool that made a spectral library did
    /// (<see cref="TransitionFullScan.UseLibraryExtractionParameters"/>).
    /// </summary>
    public sealed class LibraryExtractionSettings : ExtractionSettings
    {
        private readonly LibraryMzs _libraryMzs;
        private readonly ExtractionParameters _parameters;
        private readonly double[] _mzs;
        private readonly double[] _retentionTimes;
        // In order of retention time and then m/z. The offsets are null when there are none.
        private readonly double[] _offsets;
        private readonly bool _isOffsetPpm;
        private readonly double[] _tolerances;

        /// <summary>
        /// Throws <see cref="MissingDataException"/> when <paramref name="parameters"/> is null or
        /// does not say how wide the windows are, or has an extractor Skyline does not know.
        /// </summary>
        public LibraryExtractionSettings(MsDataFileUri filePath, ExtractionParameters parameters, int msLevel)
            : this(CheckHasTolerance(filePath, parameters, msLevel), GetExtractor(filePath, parameters), null)
        {
        }

        private static ExtractionParameters CheckHasTolerance(MsDataFileUri filePath, ExtractionParameters parameters, int msLevel)
        {
            // Every window has the same values as the first (ExtractionParameters.Validate)
            var firstWindow = parameters?.Windows?[0];
            if (firstWindow?.MzTolerance == null && firstWindow?.MzTolerancePpm == null)
                throw new NoLibraryExtractionException(filePath, msLevel);
            return parameters;
        }

        private static ChromExtractor GetExtractor(MsDataFileUri filePath, ExtractionParameters parameters)
        {
            switch (parameters.Extractor)
            {
                case null:
                case ExtractionParameters.EXTRACTOR_SUMMED:
                    return ChromExtractor.summed;
                case ExtractionParameters.EXTRACTOR_BASE_PEAK:
                    return ChromExtractor.base_peak;
                case ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID:
                    return ChromExtractor.closest_centroid;
                default:
                    throw new UnsupportedLibraryExtractionException(filePath);
            }
        }

        private LibraryExtractionSettings(ExtractionParameters parameters, ChromExtractor extractor, LibraryMzs libraryMzs)
        {
            _parameters = parameters;
            _libraryMzs = libraryMzs;
            _mzs = parameters.Mzs?.ToArray() ?? Array.Empty<double>();
            _retentionTimes = parameters.RetentionTimes?.ToArray() ?? Array.Empty<double>();
            var firstWindow = parameters.Windows[0];
            _isOffsetPpm = firstWindow.MzOffsetPpm.HasValue;
            if (_isOffsetPpm || firstWindow.MzOffset.HasValue)
                _offsets = parameters.Windows.Select(window => window.MzOffsetPpm ?? window.MzOffset ?? 0).ToArray();
            _tolerances = parameters.Windows.Select(window => window.MzTolerancePpm ?? window.MzTolerance ?? 0).ToArray();
            Extractor = extractor;
            // As with the mass analyzers of TransitionFullScan, a window of a fixed width is for low resolution data
            IsHighAccuracy = firstWindow.MzTolerancePpm.HasValue;
        }

        public override ChromExtractor Extractor { get; }
        public override bool IsHighAccuracy { get; }

        /// <summary>Whether the search tool looked for exactly the m/z values that are in the library.</summary>
        public bool UsesLibraryMzs
        {
            get { return _parameters.UsesLibraryMzs ?? false; }
        }

        /// <summary>The m/z values the library has for the ions of a precursor, or null to use the calculated ones.</summary>
        public LibraryMzs LibraryMzs
        {
            get { return _libraryMzs; }
        }

        public LibraryExtractionSettings ChangeLibraryMzs(LibraryMzs libraryMzs)
        {
            return new LibraryExtractionSettings(_parameters, Extractor, libraryMzs);
        }

        /// <summary>Whether nothing but the <see cref="LibraryMzs"/> can be different.</summary>
        public bool HasSameParameters(LibraryExtractionSettings other)
        {
            return ReferenceEquals(_parameters, other?._parameters);
        }

        public override bool DependsOnRetentionTime
        {
            get { return _retentionTimes.Length > 1; }
        }

        public override bool HasMzCorrection
        {
            get { return _offsets != null; }
        }

        public override bool IncludesMaxMz
        {
            get { return true; }
        }

        public override double GetTargetMz(double mz)
        {
            return _libraryMzs?.FindMz(mz) ?? mz;
        }

        public override double GetWidth(double mz, double retentionTime)
        {
            double targetMz = GetTargetMz(mz);
            double tolerance = Interpolate(_tolerances, targetMz, retentionTime);
            return 2 * (IsHighAccuracy ? targetMz * tolerance / 1e6 : tolerance);
        }

        /// <summary>
        /// Osprey's MzCalibration.ApplyCalibration does the same arithmetic, and has to, for the
        /// chromatograms to be the same.
        /// </summary>
        public override double CorrectMz(double observedMz, double retentionTime)
        {
            if (_offsets == null)
                return observedMz;
            double offset = Interpolate(_offsets, observedMz, retentionTime);
            return observedMz - (_isOffsetPpm ? observedMz * offset / 1e6 : offset);
        }

        public override ExtractionRange GetObservedRange(double mz, double retentionTime)
        {
            double halfWidth = GetWidth(mz, retentionTime) / 2;
            double targetMz = GetTargetMz(mz);
            double min = FindObservedMz(targetMz - halfWidth, retentionTime);
            double max = FindObservedMz(targetMz + halfWidth, retentionTime);
            return new ExtractionRange((min + max) / 2, max - min);
        }

        /// <summary>The inverse of <see cref="CorrectMz"/>.</summary>
        private double FindObservedMz(double correctedMz, double retentionTime)
        {
            const int maxIterations = 20; // The error gets smaller by the slope of the offsets each time
            const double tolerance = 1e-9;
            double observedMz = correctedMz;
            for (int i = 0; i < maxIterations; i++)
            {
                double error = CorrectMz(observedMz, retentionTime) - correctedMz;
                observedMz -= error;
                if (Math.Abs(error) < tolerance)
                    break;
            }
            return observedMz;
        }

        /// <summary>Everything but the <see cref="LibraryMzs"/>, which <see cref="ExtractionInfo"/> stores separately.</summary>
        public ExtractionInfoProto.Types.Settings ToProto()
        {
            var proto = new ExtractionInfoProto.Types.Settings { Extractor = ToProto(Extractor) };
            proto.Mzs.AddRange(_parameters.Mzs ?? Array.Empty<double>());
            proto.RetentionTimes.AddRange(_parameters.RetentionTimes ?? Array.Empty<double>());
            proto.Windows.AddRange(_parameters.Windows.Select(window => new ExtractionInfoProto.Types.Window
            {
                MzOffset = window.MzOffset,
                MzOffsetPpm = window.MzOffsetPpm,
                MzTolerance = window.MzTolerance,
                MzTolerancePpm = window.MzTolerancePpm
            }));
            return proto;
        }

        /// <summary>Returns null when <paramref name="proto"/> is null.</summary>
        public static LibraryExtractionSettings FromProto(ExtractionInfoProto.Types.Settings proto)
        {
            if (proto == null)
                return null;
            var parameters = new ExtractionParameters
            {
                Mzs = proto.Mzs,
                RetentionTimes = proto.RetentionTimes,
                Windows = proto.Windows.Select(window => new ExtractionParameters.ExtractionWindow
                {
                    MzOffset = window.MzOffset,
                    MzOffsetPpm = window.MzOffsetPpm,
                    MzTolerance = window.MzTolerance,
                    MzTolerancePpm = window.MzTolerancePpm
                }).ToArray()
            };
            return new LibraryExtractionSettings(parameters, FromProto(proto.Extractor), null);
        }

        private static ExtractionInfoProto.Types.Extractor ToProto(ChromExtractor extractor)
        {
            switch (extractor)
            {
                case ChromExtractor.base_peak:
                    return ExtractionInfoProto.Types.Extractor.BasePeak;
                case ChromExtractor.closest_centroid:
                    return ExtractionInfoProto.Types.Extractor.ClosestCentroid;
                default:
                    return ExtractionInfoProto.Types.Extractor.Summed;
            }
        }

        private static ChromExtractor FromProto(ExtractionInfoProto.Types.Extractor extractor)
        {
            switch (extractor)
            {
                case ExtractionInfoProto.Types.Extractor.BasePeak:
                    return ChromExtractor.base_peak;
                case ExtractionInfoProto.Types.Extractor.ClosestCentroid:
                    return ChromExtractor.closest_centroid;
                default:
                    return ChromExtractor.summed;
            }
        }

        private double Interpolate(double[] values, double mz, double retentionTime)
        {
            FindSegment(_retentionTimes, retentionTime, out int timeIndex, out double timeFraction);
            double value = InterpolateMz(timeIndex);
            if (timeFraction == 0)
                return value;
            return value + timeFraction * (InterpolateMz(timeIndex + 1) - value);

            double InterpolateMz(int index)
            {
                FindSegment(_mzs, mz, out int mzIndex, out double mzFraction);
                mzIndex += index * Math.Max(1, _mzs.Length);
                double first = values[mzIndex];
                return mzFraction == 0 ? first : first + mzFraction * (values[mzIndex + 1] - first);
            }
        }

        /// <summary>
        /// Finds the point of an axis at or before a position, and how far the position is from there
        /// to the next one. A position beyond either end is at the end.
        /// </summary>
        private static void FindSegment(double[] axis, double position, out int index, out double fraction)
        {
            index = 0;
            fraction = 0;
            if (axis.Length == 0 || position <= axis[0])
                return;
            if (position >= axis[axis.Length - 1])
            {
                index = axis.Length - 1;
                return;
            }
            index = Array.BinarySearch(axis, position);
            if (index >= 0)
                return;
            index = ~index - 1;
            fraction = (position - axis[index]) / (axis[index + 1] - axis[index]);
        }
    }
}
