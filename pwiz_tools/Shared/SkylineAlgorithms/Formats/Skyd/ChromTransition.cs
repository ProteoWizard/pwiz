/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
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
using static System.Buffers.Binary.BinaryPrimitives;

namespace pwiz.SkylineAlgorithms.Formats.Skyd
{
    /// <summary>
    /// Where each chromatogram of a group came from (Skyline's ChromSource); the numbers are
    /// Skyline's.
    /// </summary>
    public enum ChromSource : byte { fragment, sim, ms1, unknown }

    /// <summary>
    /// One chromatogram of a group (Skyline's ChromTransition), in the layout of version 17 and
    /// later whatever the file's version.
    /// </summary>
    public struct ChromTransition
    {
        [Flags]
        public enum FlagValues : ushort
        {
            unknown = 0x00,
            ms1 = 0x01,
            fragment = 0x02,
            sim = 0x03,
            missing_mass_errors = 0x04,
        }

        private const FlagValues MASK_SOURCE = (FlagValues) 0x03;
        public const int SIZE = 24;

        public double Product { get; init; }
        /// <summary>In m/z</summary>
        public float ExtractionWidth { get; init; }
        /// <summary>In the group's ion mobility units</summary>
        public float IonMobilityValue { get; init; }
        public float IonMobilityExtractionWidth { get; init; }
        public FlagValues Flags { get; init; }
        /// <summary>Stored from version 17; before it, Skyline shifted the product m/z instead</summary>
        public short OptimizationStep { get; init; }

        public ChromSource Source
        {
            get
            {
                switch (Flags & MASK_SOURCE)
                {
                    case FlagValues.unknown:
                        return ChromSource.unknown;
                    case FlagValues.fragment:
                        return ChromSource.fragment;
                    case FlagValues.ms1:
                        return ChromSource.ms1;
                    default:
                        return ChromSource.sim;
                }
            }
        }

        public bool MissingMassErrors => (Flags & FlagValues.missing_mass_errors) != 0;

        public static int GetSizeOnDisk(CacheFormatVersion formatVersion)
        {
            if (formatVersion < CacheFormatVersion.Five)
            {
                return 4;
            }
            if (formatVersion < CacheFormatVersion.Seven)
            {
                return 16;
            }
            return SIZE;
        }

        /// <summary>
        /// A transition as stored by a file of the given version. Before version 7 the source is
        /// treated as unknown: a bug could leave it wrong in files of that age.
        /// </summary>
        public static ChromTransition Read(ReadOnlySpan<byte> b, CacheFormatVersion formatVersion)
        {
            if (formatVersion < CacheFormatVersion.Five)
            {
                return new ChromTransition { Product = ReadSingleLittleEndian(b.Slice(0)) };
            }
            if (formatVersion < CacheFormatVersion.Seven)
            {
                return new ChromTransition
                {
                    Product = ReadDoubleLittleEndian(b.Slice(0)),
                    ExtractionWidth = ReadSingleLittleEndian(b.Slice(8)),
                };
            }
            return new ChromTransition
            {
                Product = ReadDoubleLittleEndian(b.Slice(0)),
                ExtractionWidth = ReadSingleLittleEndian(b.Slice(8)),
                IonMobilityValue = ReadSingleLittleEndian(b.Slice(12)),
                IonMobilityExtractionWidth = ReadSingleLittleEndian(b.Slice(16)),
                Flags = (FlagValues) ReadUInt16LittleEndian(b.Slice(20)),
                OptimizationStep = ReadInt16LittleEndian(b.Slice(22)),
            };
        }
    }

    /// <summary>
    /// A peak in one chromatogram (Skyline's ChromPeak), in the layout of version 16 and later.
    /// Fields a file's version did not have are zero.
    /// </summary>
    public struct ChromPeak
    {
        [Flags]
        public enum FlagValues : ushort
        {
            degenerate_fwhm = 0x0001,
            forced_integration = 0x0002,
            time_normalized = 0x0004,
            peak_truncation_known = 0x0008,
            peak_truncated = 0x0010,
            contains_id = 0x0020,
            used_id_alignment = 0x0040,
            has_peak_shape = 0x0080,
            mass_error_known = 0x8000,
        }

        public const int SIZE = 52;

        public float RetentionTime { get; init; }
        public float StartTime { get; init; }
        public float EndTime { get; init; }
        public float Area { get; init; }
        public float BackgroundArea { get; init; }
        public float Height { get; init; }
        public float Fwhm { get; init; }
        public FlagValues Flags { get; init; }
        /// <summary>Mass error in ppm times 10, when <see cref="FlagValues.mass_error_known"/></summary>
        public short MassError10X { get; init; }
        public short PointsAcross { get; init; }
        public float StdDev { get; init; }
        public float Skewness { get; init; }
        public float Kurtosis { get; init; }
        public float ShapeCorrelation { get; init; }

        public static int GetSizeOnDisk(CacheFormatVersion formatVersion)
        {
            if (formatVersion < CacheFormatVersion.Twelve)
            {
                return 32;
            }
            if (formatVersion < CacheFormatVersion.Sixteen)
            {
                return 36;
            }
            return SIZE;
        }

        public static ChromPeak Read(ReadOnlySpan<byte> b)
        {
            return new ChromPeak
            {
                RetentionTime = ReadSingleLittleEndian(b.Slice(0)),
                StartTime = ReadSingleLittleEndian(b.Slice(4)),
                EndTime = ReadSingleLittleEndian(b.Slice(8)),
                Area = ReadSingleLittleEndian(b.Slice(12)),
                BackgroundArea = ReadSingleLittleEndian(b.Slice(16)),
                Height = ReadSingleLittleEndian(b.Slice(20)),
                Fwhm = ReadSingleLittleEndian(b.Slice(24)),
                Flags = (FlagValues) ReadUInt16LittleEndian(b.Slice(28)),
                MassError10X = ReadInt16LittleEndian(b.Slice(30)),
                PointsAcross = ReadInt16LittleEndian(b.Slice(32)),
                // 34: alignment
                StdDev = ReadSingleLittleEndian(b.Slice(36)),
                Skewness = ReadSingleLittleEndian(b.Slice(40)),
                Kurtosis = ReadSingleLittleEndian(b.Slice(44)),
                ShapeCorrelation = ReadSingleLittleEndian(b.Slice(48)),
            };
        }
    }
}
