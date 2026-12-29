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
using pwiz.Common.Chemistry;
using pwiz.Skyline.Model.Results.ProtoBuf;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// The m/z values that a spectral library has for a precursor and its fragments, which are not
    /// exactly those Skyline calculates because of different masses and rounding.
    /// </summary>
    public sealed class LibraryMzs
    {
        private readonly double[] _peakMzs;
        private readonly MzTolerance _tolerance;
        private readonly double _precursorMzShift;

        private LibraryMzs(IEnumerable<double> peakMzs, MzTolerance tolerance, double precursorMzShift)
        {
            _peakMzs = peakMzs.OrderBy(mz => mz).ToArray();
            _tolerance = tolerance;
            _precursorMzShift = precursorMzShift;
        }

        /// <summary>For fragments, whose m/z values are those of the peaks of the library spectrum.</summary>
        public static LibraryMzs FromPeaks(IEnumerable<double> peakMzs, MzTolerance tolerance)
        {
            return new LibraryMzs(peakMzs, tolerance, 0);
        }

        /// <summary>
        /// For the isotopes of a precursor. A library only has the m/z of one of them, and the others
        /// are as far from what Skyline calculates.
        /// </summary>
        public static LibraryMzs FromPrecursor(double calculatedMz, double libraryMz, MzTolerance tolerance)
        {
            return new LibraryMzs(Array.Empty<double>(), tolerance,
                tolerance.IsWithinTolerance(calculatedMz, libraryMz) ? libraryMz - calculatedMz : 0);
        }

        /// <summary>
        /// The library's m/z for the ion that Skyline calculates <paramref name="mz"/> for, or
        /// <paramref name="mz"/> if the library does not have one within the tolerance.
        /// </summary>
        public double FindMz(double mz)
        {
            if (_peakMzs.Length == 0)
                return mz + _precursorMzShift;
            int index = Array.BinarySearch(_peakMzs, mz);
            if (index >= 0)
                return mz;
            index = ~index;
            if (index == _peakMzs.Length || index > 0 && mz - _peakMzs[index - 1] <= _peakMzs[index] - mz)
                index--;
            return _tolerance.IsWithinTolerance(mz, _peakMzs[index]) ? _peakMzs[index] : mz;
        }

        public ExtractionInfoProto.Types.LibraryMzs ToProto()
        {
            var proto = new ExtractionInfoProto.Types.LibraryMzs
            {
                Tolerance = _tolerance.Value,
                IsTolerancePpm = _tolerance.Unit == MzTolerance.Units.ppm,
                PrecursorMzShift = _precursorMzShift
            };
            proto.PeakMzs.AddRange(_peakMzs);
            return proto;
        }

        /// <summary>Returns null when <paramref name="proto"/> is null.</summary>
        public static LibraryMzs FromProto(ExtractionInfoProto.Types.LibraryMzs proto)
        {
            if (proto == null)
                return null;
            return new LibraryMzs(proto.PeakMzs, new MzTolerance(proto.Tolerance, proto.IsTolerancePpm ? MzTolerance.Units.ppm : MzTolerance.Units.mz),
                proto.PrecursorMzShift);
        }
    }
}
