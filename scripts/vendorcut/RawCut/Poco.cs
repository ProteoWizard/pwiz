using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using ThermoFisher.CommonCore.Data;
using ThermoFisher.CommonCore.Data.Business;
using ThermoFisher.CommonCore.Data.Interfaces;

namespace RawCut
{
    /// <summary>
    /// A plain scan-statistics object. The reader's <c>ScanStatistics</c> is a wrapper over the
    /// source file's structures - assigning ScanEventNumber on a deep copy of one does not stick -
    /// so the writer gets values it owns instead.
    /// </summary>
    internal sealed class PlainScanStatistics : IScanStatisticsAccess
    {
        public double AbsorbanceUnitScale { get; set; }
        public double BasePeakIntensity { get; set; }
        public double BasePeakMass { get; set; }
        public int CycleNumber { get; set; }
        public double Frequency { get; set; }
        public double HighMass { get; set; }
        public bool IsCentroidScan { get; set; }
        public bool IsUniformTime { get; set; }
        public double LongWavelength { get; set; }
        public double LowMass { get; set; }
        public int NumberOfChannels { get; set; }
        public int PacketCount { get; set; }
        public int PacketType { get; set; }
        public int ScanEventNumber { get; set; }
        public int ScanNumber { get; set; }
        public string ScanType { get; set; }
        public int SegmentNumber { get; set; }
        public double ShortWavelength { get; set; }
        public double StartTime { get; set; }
        public double TIC { get; set; }
        public double WavelengthStep { get; set; }

        public static PlainScanStatistics CopyOf(ScanStatistics source)
        {
            return new PlainScanStatistics
            {
                AbsorbanceUnitScale = source.AbsorbanceUnitScale,
                BasePeakIntensity = source.BasePeakIntensity,
                BasePeakMass = source.BasePeakMass,
                CycleNumber = source.CycleNumber,
                Frequency = source.Frequency,
                HighMass = source.HighMass,
                IsCentroidScan = source.IsCentroidScan,
                IsUniformTime = source.IsUniformTime,
                LongWavelength = source.LongWavelength,
                LowMass = source.LowMass,
                NumberOfChannels = source.NumberOfChannels,
                PacketCount = source.PacketCount,
                PacketType = source.PacketType,
                ScanEventNumber = source.ScanEventNumber,
                ScanNumber = source.ScanNumber,
                ScanType = source.ScanType,
                SegmentNumber = source.SegmentNumber,
                ShortWavelength = source.ShortWavelength,
                StartTime = source.StartTime,
                TIC = source.TIC,
                WavelengthStep = source.WavelengthStep,
            };
        }
    }

    /// <summary>
    /// A detached copy of a centroid stream. The reader's own is a view onto the source file,
    /// and the packer needs arrays it can measure - the same reason the statistics and segmented
    /// scan are copied below.
    /// </summary>
    internal static class PlainCentroid
    {
        public static CentroidStream CopyOf(CentroidStream source)
        {
            var copy = new CentroidStream
            {
                Masses = (double[])source.Masses?.Clone(),
                Intensities = (double[])source.Intensities?.Clone(),
                Noises = (double[])source.Noises?.Clone(),
                Baselines = (double[])source.Baselines?.Clone(),
                Resolutions = (double[])source.Resolutions?.Clone(),
                Charges = (double[])source.Charges?.Clone(),
                Flags = (PeakOptions[])source.Flags?.Clone(),
                ScanNumber = source.ScanNumber,
            };
            copy.Length = source.Length;
            // The base-peak summary fields are derived and read-only; recompute them here.
            copy.RefreshBaseDetails();
            return copy;
        }
    }

    /// <summary>
    /// A plain segmented scan, so the arrays handed to the packer are ours rather than views
    /// onto the source file.
    /// </summary>
    internal sealed class PlainSegmentedScan : ISegmentedScanAccess
    {
        public int SegmentCount { get; set; }
        public ReadOnlyCollection<int> SegmentLengths { get; set; }
        public double[] Intensities { get; set; }
        public double[] Positions { get; set; }
        public PeakOptions[] Flags { get; set; }
        public ReadOnlyCollection<IRangeAccess> MassRanges { get; set; }

        public static PlainSegmentedScan CopyOf(SegmentedScan source)
        {
            return new PlainSegmentedScan
            {
                SegmentCount = source.SegmentCount,
                // Materialise this: the packer writes the per-segment counts from it into the
                // packet header, and the reader sizes its blob read from them. Passing the
                // reader's own collection through leaves those counts pointing at the SOURCE
                // file, and the written packet then disagrees with its own header.
                SegmentLengths = new ReadOnlyCollection<int>(source.SegmentLengths?.ToList() ?? new List<int>()),
                Intensities = (double[])source.Intensities?.Clone(),
                Positions = (double[])source.Positions?.Clone(),
                Flags = (PeakOptions[])source.Flags?.Clone(),
                MassRanges = RangesOf(source),
            };
        }

        /// <summary>Builds a one-segment scan from explicit arrays, reusing a source's ranges.</summary>
        public static PlainSegmentedScan FromArrays(double[] positions, double[] intensities,
            PeakOptions[] flags, SegmentedScan rangeSource)
        {
            return new PlainSegmentedScan
            {
                SegmentCount = 1,
                SegmentLengths = new ReadOnlyCollection<int>(new List<int> { positions.Length }),
                Positions = positions,
                Intensities = intensities,
                Flags = flags,
                MassRanges = RangesOf(rangeSource),
            };
        }

        private static ReadOnlyCollection<IRangeAccess> RangesOf(SegmentedScan source)
        {
            var ranges = new List<IRangeAccess>();
            if (source?.MassRanges != null)
            {
                // Detached copies, for the same reason as the segment lengths above.
                foreach (var range in source.MassRanges)
                    ranges.Add(new PlainRange { Low = range.Low, High = range.High });
            }
            return new ReadOnlyCollection<IRangeAccess>(ranges);
        }
    }

    /// <summary>A mass range that owns its values.</summary>
    internal sealed class PlainRange : IRangeAccess
    {
        public double Low { get; set; }
        public double High { get; set; }
    }
}
