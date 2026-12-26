/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2017 University of Washington - Seattle, WA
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
using Google.Protobuf;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.SkylineAlgorithms.Formats.Skyd.ProtoBuf;
using Skyd = pwiz.SkylineAlgorithms.Formats.Skyd;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// A set of chromatograms that get written out with a ChromGroupHeaderInfo.
    /// </summary>
    public abstract class TimeIntensitiesGroup : Immutable
    {
        public static readonly TimeIntensitiesGroup EMPTY = new Empty();

        public static TimeIntensitiesGroup Singleton(TimeIntensities timeIntensities)
        {
            return new SingletonImpl(timeIntensities);
        }

        protected TimeIntensitiesGroup(IEnumerable<TimeIntensities> timeIntensities)
        {
            TransitionTimeIntensities = ImmutableList<TimeIntensities>.ValueOf(timeIntensities);
        }
        public ImmutableList<TimeIntensities> TransitionTimeIntensities { get; private set; }

        /// <summary>
        /// A group's chromatograms as SkylineAlgorithms decodes them from a .skyd file.
        /// </summary>
        public static TimeIntensitiesGroup FromSkyd(Skyd.SkydChromatogramGroup chromatograms,
            IEnumerable<ChromSource> sources)
        {
            if (chromatograms.HasRawTimes)
            {
                return RawTimeIntensities.FromSkyd(chromatograms);
            }
            return new InterpolatedTimeIntensities(chromatograms.Chromatograms.Select(chromatogram =>
                new TimeIntensities(chromatogram.Times, chromatogram.Intensities, chromatogram.MassErrors,
                    chromatogram.ScanIds)), sources);
        }

        public bool HasMassErrors
        {
            get { return TransitionTimeIntensities.Any(timeIntensities => null != timeIntensities.MassErrors); }
        }

        public bool HasAnyPoints
        {
            get { return TransitionTimeIntensities.Any(timeIntensities => 0 < timeIntensities.NumPoints); }
        }

        public float MinTime 
        { 
            get
            {
                return TransitionTimeIntensities.Min(timeIntensities => 0 == timeIntensities.NumPoints ? float.MaxValue : timeIntensities.Times[0]);
            } 
        }

        public float MaxTime
        {
            get
            {
                return TransitionTimeIntensities
                    .Max(timeIntensities => 0 == timeIntensities.NumPoints ? float.MinValue : timeIntensities.Times[timeIntensities.Times.Count - 1]);
            }
        }

        public abstract TimeIntensitiesGroup Truncate(float newStartTime, float newEndTime);
        public abstract TimeIntensitiesGroup RetainTransitionIndexes(ISet<int> transitionIndexes);
        public abstract void WriteToStream(Stream stream);
        public abstract int NumInterpolatedPoints { get; }

        private class SingletonImpl : TimeIntensitiesGroup
        {
            public SingletonImpl(TimeIntensities timeIntensities) : base(ImmutableList.Singleton(timeIntensities))
            {
            }

            public override TimeIntensitiesGroup Truncate(float newStartTime, float newEndTime)
            {
                return Singleton(TransitionTimeIntensities.First().Truncate(newStartTime, newEndTime));
            }

            public override TimeIntensitiesGroup RetainTransitionIndexes(ISet<int> transitionIndexes)
            {
                return transitionIndexes.Contains(0) ? this : EMPTY;
            }

            public override void WriteToStream(Stream stream)
            {
                throw new NotSupportedException();
            }

            public override int NumInterpolatedPoints
            {
                get { return TransitionTimeIntensities.First().NumPoints; }
            }
        }

        private class Empty : TimeIntensitiesGroup
        {
            internal Empty() : base(new TimeIntensities[0])
            {
                
            }

            public override TimeIntensitiesGroup Truncate(float newStartTime, float newEndTime)
            {
                return this;
            }

            public override TimeIntensitiesGroup RetainTransitionIndexes(ISet<int> transitionIndexes)
            {
                return this;
            }

            public override void WriteToStream(Stream stream)
            {
                throw new NotSupportedException();
            }

            public override int NumInterpolatedPoints
            {
                get { return 0; }
            }
        }
    }

    public class InterpolatedTimeIntensities : TimeIntensitiesGroup
    {
        private static readonly ImmutableList<ChromSource> PERSISTED_CHROM_SOURCES
            = ImmutableList<ChromSource>.ValueOf(new[] { ChromSource.fragment, ChromSource.sim, ChromSource.ms1 });

        public InterpolatedTimeIntensities(IEnumerable<TimeIntensities> transitionTimeIntensities,
            IEnumerable<ChromSource> transitionChromSources) : base(transitionTimeIntensities)
        {
            TransitionChromSources = ImmutableList<ChromSource>.ValueOf(transitionChromSources);
            Assume.IsTrue(TransitionTimeIntensities.Count > 0);
            Assume.IsTrue(TransitionChromSources.Count == TransitionTimeIntensities.Count);
        }

        public ImmutableList<ChromSource> TransitionChromSources { get; private set;}

        public ImmutableList<float> InterpolatedTimes
        {
            get
            {
                return TransitionTimeIntensities.First().Times;
            }
        }

        public IDictionary<ChromSource, ImmutableList<int>> ScanIdsByChromSource()
        {
            var result = new Dictionary<ChromSource, ImmutableList<int>>();
            for (int iTransition = 0; iTransition < TransitionTimeIntensities.Count; iTransition++)
            {
                if (null != TransitionTimeIntensities[iTransition].ScanIds)
                {
                    result[TransitionChromSources[iTransition]] = TransitionTimeIntensities[iTransition].ScanIds;
                }
            }
            return result;
        }

        public override void WriteToStream(Stream stream)
        {
            PrimitiveArrays.Write(stream, TransitionTimeIntensities.First().Times.ToArray());
            foreach (var timeIntensities in TransitionTimeIntensities)
            {
                PrimitiveArrays.Write(stream, timeIntensities.Intensities.ToArray());
            }

            foreach (var timeIntensities in TransitionTimeIntensities)
            {
                if (timeIntensities.MassErrors == null)
                {
                    continue;
                }
                WriteMassErrors(stream, timeIntensities.MassErrors);
            }
            var scanIdsByChromSource = ScanIdsByChromSource();
            foreach (var chromSource in PERSISTED_CHROM_SOURCES)
            {
                ImmutableList<int> scanIds;
                if (!scanIdsByChromSource.TryGetValue(chromSource, out scanIds))
                {
                    continue;
                }
                PrimitiveArrays.Write(stream, scanIds.ToArray());
            }
        }

        private static void WriteMassErrors(Stream stream, IList<float> values)
        {
            PrimitiveArrays.Write(stream, values.Select(value => ChromPeak.To10x(value)).ToArray());
        }

        public override TimeIntensitiesGroup Truncate(float newStartTime, float newEndTime)
        {
            return new InterpolatedTimeIntensities(TransitionTimeIntensities
                .Select(timeIntensities=>timeIntensities.Truncate(newStartTime, newEndTime)), 
                TransitionChromSources);
        }

        public override TimeIntensitiesGroup RetainTransitionIndexes(ISet<int> transitionIndexes)
        {
            var newIndexes = Enumerable.Range(0, TransitionTimeIntensities.Count).Where(transitionIndexes.Contains).ToArray();
            if (newIndexes.Length == 0)
            {
                return EMPTY;
            }
            return new InterpolatedTimeIntensities(newIndexes.Select(i=>TransitionTimeIntensities[i]), newIndexes.Select(i=>TransitionChromSources[i]));
        }

        public override int NumInterpolatedPoints { get { return TransitionTimeIntensities.First().NumPoints; } }
    }

    public class RawTimeIntensities : TimeIntensitiesGroup
    {
        public RawTimeIntensities(IEnumerable<TimeIntensities> transitionTimeIntensities, InterpolationParams interpolationParams)
            : base(transitionTimeIntensities)
        {
            InterpolationParams = interpolationParams;
        }

        public TimeIntervals TimeIntervals { get; private set; }

        public RawTimeIntensities ChangeTimeIntervals(TimeIntervals timeIntervals)
        {
            return ChangeProp(ImClone(this), im => im.TimeIntervals = timeIntervals);
        }
        public InterpolationParams InterpolationParams { get; private set; }
        public bool InferZeroes { get { return InterpolationParams != null && InterpolationParams.InferZeroes; } }
        public InterpolatedTimeIntensities Interpolate(IEnumerable<ChromSource> chromSources)
        {
            var interpolatedTimes = GetInterpolatedTimes();
            return new InterpolatedTimeIntensities(TransitionTimeIntensities.Select(timeIntensities=>timeIntensities.Interpolate(interpolatedTimes, InferZeroes)), 
                chromSources);
        }

        public ArrayImmutableList<float> GetInterpolatedTimes()
        {
            if (InterpolationParams == null)
            {
                return TransitionTimeIntensities.First().Times;
            }
            return ArrayImmutableList<float>.ValueOf(InterpolationParams.GetEvenlySpacedTimesFloat());
        }
        
        public override void WriteToStream(Stream stream)
        {
            var chromatogramGroupData = ToChromatogramGroupData();
            var codedOutputStream = new CodedOutputStream(stream);
            chromatogramGroupData.WriteTo(codedOutputStream);
            codedOutputStream.Flush();
        }

        public ChromatogramGroupData ToChromatogramGroupData()
        {
            var timeLists = new DistinctList<ImmutableList<float>>{null};
            var scanIdLists = new DistinctList<ImmutableList<int>>{null};
            var chromatogramGroupData = new ChromatogramGroupData();
            for (int i = 0; i < TransitionTimeIntensities.Count; i++)
            {
                var timeIntensities = TransitionTimeIntensities[i];
                var chromatogram = new ChromatogramGroupData.Types.Chromatogram();
                chromatogram.TimeListIndex = timeLists.Add(timeIntensities.Times);
                chromatogram.Intensities.AddRange(timeIntensities.Intensities);
                if (null != timeIntensities.MassErrors)
                {
                    chromatogram.MassErrors100X.AddRange(timeIntensities.MassErrors.Select(error=>(int) Math.Round(error * 100)));
                }
                chromatogram.ScanIdListIndex = scanIdLists.Add(timeIntensities.ScanIds);
                chromatogramGroupData.Chromatograms.Add(chromatogram);
            }
            if (InterpolationParams != null)
            {
                chromatogramGroupData.InterpolatedStartTime = InterpolationParams.StartTime;
                chromatogramGroupData.InterpolatedEndTime = InterpolationParams.EndTime;
                chromatogramGroupData.InterpolatedNumPoints = InterpolationParams.NumPoints;
                chromatogramGroupData.InterpolatedDelta = InterpolationParams.IntervalDelta;
                chromatogramGroupData.InferZeroes = InterpolationParams.InferZeroes;
            }

            if (TimeIntervals != null)
            {
                chromatogramGroupData.TimeIntervals = new ChromatogramGroupData.Types.TimeIntervals();
                chromatogramGroupData.TimeIntervals.StartTimes.AddRange(TimeIntervals.Starts);
                chromatogramGroupData.TimeIntervals.EndTimes.AddRange(TimeIntervals.Ends);
            }

            foreach (var times in timeLists.Skip(1))
            {
                var timeList = new ChromatogramGroupData.Types.TimeList();
                timeList.Times.AddRange(times);
                chromatogramGroupData.TimeLists.Add(timeList);
            }

            foreach (var scanIds in scanIdLists.Skip(1))
            {
                var scanIdList = new ChromatogramGroupData.Types.ScanIdList();
                scanIdList.ScanIds.AddRange(scanIds);
                chromatogramGroupData.ScanIdLists.Add(scanIdList);
            }
            return chromatogramGroupData;
        }

        /// <summary>
        /// Chromatograms with their own times, as SkylineAlgorithms decodes them.
        /// </summary>
        public static RawTimeIntensities FromSkyd(Skyd.SkydChromatogramGroup chromatograms)
        {
            // Chromatograms that share a time list or scan id list share one array; wrap each array once,
            // because TimeIntensities copies an array it is given
            var sharedTimes = new Dictionary<float[], ArrayImmutableList<float>>(ReferenceEqualityComparer.Instance);
            var sharedScanIds = new Dictionary<int[], ImmutableList<int>>(ReferenceEqualityComparer.Instance);
            var timeIntensitiesList = new List<TimeIntensities>();
            foreach (var chromatogram in chromatograms.Chromatograms)
            {
                if (!sharedTimes.TryGetValue(chromatogram.Times, out var times))
                {
                    times = ArrayImmutableList<float>.ValueOf(chromatogram.Times);
                    sharedTimes.Add(chromatogram.Times, times);
                }
                ImmutableList<int> scanIds = null;
                if (chromatogram.ScanIds != null && !sharedScanIds.TryGetValue(chromatogram.ScanIds, out scanIds))
                {
                    scanIds = ImmutableList.ValueOf(chromatogram.ScanIds);
                    sharedScanIds.Add(chromatogram.ScanIds, scanIds);
                }
                timeIntensitiesList.Add(new TimeIntensities(times, chromatogram.Intensities,
                    chromatogram.MassErrors, scanIds));
            }
            InterpolationParams interpolationParams = null;
            if (chromatograms.InterpolatedNumPoints != 0)
            {
                interpolationParams = new InterpolationParams(chromatograms.InterpolatedStartTime,
                        chromatograms.InterpolatedEndTime, chromatograms.InterpolatedNumPoints,
                        chromatograms.InterpolatedDelta)
                    .ChangeInferZeroes(chromatograms.InferZeroes);
            }
            var rawTimeIntensities = new RawTimeIntensities(timeIntensitiesList, interpolationParams);
            var startTimes = chromatograms.TimeIntervalStartTimes;
            if (startTimes != null)
            {
                var endTimes = chromatograms.TimeIntervalEndTimes;
                var timeIntervals = TimeIntervals.FromIntervals(Enumerable.Range(0, startTimes.Length)
                    .Select(i => new KeyValuePair<float, float>(startTimes[i], endTimes[i])));
                rawTimeIntensities = rawTimeIntensities.ChangeTimeIntervals(timeIntervals);
            }
            return rawTimeIntensities;
        }

        public override TimeIntensitiesGroup Truncate(float newStartTime, float newEndTime)
        {
            InterpolationParams interpolationParams;
            if (InterpolationParams == null)
            {
                interpolationParams = null;
            }
            else
            {
                var interpolatedTimes = GetInterpolatedTimes();
                int startIndex = CollectionUtil.BinarySearch(interpolatedTimes, newStartTime);
                if (startIndex < 0)
                {
                    startIndex = ~startIndex - 1;
                }
                int endIndex = CollectionUtil.BinarySearch(interpolatedTimes, newEndTime);
                if (endIndex < 0)
                {
                    endIndex = ~endIndex;
                }
                startIndex = Math.Max(startIndex, 0);
                endIndex = Math.Min(Math.Max(startIndex, endIndex), interpolatedTimes.Count - 1);
                interpolationParams = InterpolationParams
                    .ChangeStartTime(interpolatedTimes[startIndex])
                    .ChangeEndTime(interpolatedTimes[endIndex])
                    .ChangeNumPoints(endIndex - startIndex + 1);
            }
            return new RawTimeIntensities(
                TransitionTimeIntensities.Select(timeIntensities=>timeIntensities.Truncate(newStartTime, newEndTime)),
                interpolationParams);
        }

        public override TimeIntensitiesGroup RetainTransitionIndexes(ISet<int> transitionIndexes)
        {
            var newIndexes = Enumerable.Range(0, TransitionTimeIntensities.Count).Where(transitionIndexes.Contains).ToArray();
            if (newIndexes.Length == 0)
            {
                return EMPTY;
            }
            return new RawTimeIntensities(newIndexes.Select(i => TransitionTimeIntensities[i]), InterpolationParams);
        }

        public override int NumInterpolatedPoints
        {
            get
            {
                if (null == InterpolationParams)
                {
                    return 0;
                }
                return InterpolationParams.NumPoints;
            }
        }
    }

    public class InterpolationParams : Immutable
    {
        public InterpolationParams(double startTime, double endTime, int numPoints, double intervalDelta)
        {
            StartTime = startTime;
            EndTime = endTime;
            NumPoints = numPoints;
            if (intervalDelta == 0 && numPoints > 1)
            {
                IntervalDelta = (EndTime - StartTime) / (NumPoints - 1);
            }
            else
            {
                IntervalDelta = intervalDelta;
            }
        }

        public double StartTime { get; private set; }

        public InterpolationParams ChangeStartTime(double startTime)
        {
            return ChangeProp(ImClone(this), im => im.StartTime = startTime);
        }
        public double EndTime { get; private set; }

        public InterpolationParams ChangeEndTime(double endTime)
        {
            return ChangeProp(ImClone(this), im => im.EndTime = endTime);
        }
        public int NumPoints { get; private set; }

        public InterpolationParams ChangeNumPoints(int numPoints)
        {
            return ChangeProp(ImClone(this), im => im.NumPoints = numPoints);
        }
        public double IntervalDelta { get; private set; }

        public InterpolationParams ChangeIntervalDelta(double intervalDelta)
        {
            return ChangeProp(ImClone(this), im => im.IntervalDelta = intervalDelta);
        }

        public bool InferZeroes { get; private set; }

        public InterpolationParams ChangeInferZeroes(bool inferZeroes)
        {
            return ChangeProp(ImClone(this), im => im.InferZeroes = inferZeroes);
        }

        public InterpolationParams ChangeStartEndIndex(int startIndex, int endIndex)
        {
            if (startIndex == 0 && endIndex == NumPoints - 1)
            {
                return this;
            }
            double[] times = GetEvenlySpacedTimes();
            return ChangeProp(ImClone(this), im =>
            {
                im.StartTime = times[startIndex];
                im.EndTime = times[endIndex];
                im.NumPoints = endIndex - startIndex + 1;
            });
        }

        public double[] GetEvenlySpacedTimes()
        {
            double[] result = new double[NumPoints];
            var current = StartTime;
            for (int i = 0; i < NumPoints; i++)
            {
                result[i] = current;
                current += IntervalDelta;
            }
            return result;
        }

        public IEnumerable<float> GetEvenlySpacedTimesFloat()
        {
            return GetEvenlySpacedTimes().Select(t => (float) t);
        }

        public static InterpolationParams WithInterval(double start, double end, double delta)
        {
            int numPoints = 0;
            double lastTime = start;

            for (double nextTime = start; nextTime <= end; nextTime += delta)
            {
                lastTime = nextTime;
                numPoints++;
            }
            return new InterpolationParams(start, lastTime, numPoints, delta);
        }
    }
}
