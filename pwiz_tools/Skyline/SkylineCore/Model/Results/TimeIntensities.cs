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
using System.Linq;
using pwiz.Common.Collections;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Results
{
    public class TimeIntensities : Immutable
    {
        public static readonly TimeIntensities EMPTY = new TimeIntensities(ImmutableList<float>.EMPTY, ImmutableList<float>.EMPTY, null, null);

        public TimeIntensities(IEnumerable<float> times, IEnumerable<float> intensities) : this(times, intensities, null, null)
        {
        }

        public TimeIntensities(IEnumerable<float> times, IEnumerable<float> intensities, IEnumerable<float> massErrors, IEnumerable<int> scanIds,
            IEnumerable<float> observedIonMobilities = null, IEnumerable<float> observedCcs = null)
        {
            Times = ArrayImmutableList<float>.ValueOf(times);
            Intensities = ArrayImmutableList<float>.ValueOf(intensities);
            MassErrors = ImmutableList<float>.ValueOf(massErrors);
            ScanIds = ImmutableList<int>.ValueOf(scanIds);
            ObservedIonMobilities = ImmutableList<float>.ValueOf(observedIonMobilities);
            ObservedCcs = ImmutableList<float>.ValueOf(observedCcs);
        }

        /// <summary>
        /// Stored as arrays, so that peak picking and scoring can read them as spans without copying
        /// </summary>
        public ArrayImmutableList<float> Times { get; private set; }
        public ArrayImmutableList<float> Intensities { get; private set; }
        public ImmutableList<float> MassErrors { get; private set; }
        // Per-time-point intensity-weighted observed IM (raw IM units). Null when no IM
        // filter window is in use, or the source uses a non-tracked IM unit - FAIMS
        // (compensation_V), Waters SONAR (waters_sonar), or none/unknown (see
        // RawTimeIntensities.IsTrackedObservedIonMobilityUnit).
        public ImmutableList<float> ObservedIonMobilities { get; private set; }
        // Per-time-point observed CCS (sq Angstroms), converted from ObservedIonMobilities by the
        // data file's vendor IM to CCS conversion while the file is open at import. Present only
        // for precursor chromatograms from files that provide that conversion; 0 marks a point
        // without one.
        public ImmutableList<float> ObservedCcs { get; private set; }
        public ImmutableList<int> ScanIds { get; private set; }
        public int NumPoints { get { return Times.Count; } }

        public TimeIntensities ChangeMassErrors(IEnumerable<float> massErrors)
        {
            return ChangeProp(ImClone(this), im => im.MassErrors = ImmutableList.ValueOf(massErrors));
        }

        public TimeIntensities ChangeObservedIonMobilities(IEnumerable<float> observedIonMobilities)
        {
            return ChangeProp(ImClone(this), im => im.ObservedIonMobilities = ImmutableList.ValueOf(observedIonMobilities));
        }

        public TimeIntensities ChangeObservedCcs(IEnumerable<float> observedCcs)
        {
            return ChangeProp(ImClone(this), im => im.ObservedCcs = ImmutableList.ValueOf(observedCcs));
        }

        public TimeIntensities ChangeScanIds(IEnumerable<int> scanIds)
        {
            return ChangeProp(ImClone(this), im => im.ScanIds = ImmutableList.ValueOf(scanIds));
        }

        public TimeIntensities ChangeIntensities(IEnumerable<float> intensities)
        {
            return ChangeProp(ImClone(this), im => im.Intensities = ArrayImmutableList<float>.ValueOf(intensities));
        }

        public TimeIntensities Interpolate(IList<float> timesNew, bool inferZeros)
        {
            if (timesNew.Count == 0)
                return this;
            if (NumPoints == 0)
                return new TimeIntensities(timesNew, Enumerable.Repeat(0.0f, timesNew.Count));
            double intervalDelta = 0;
            if (timesNew.Count > 1)
            {
                intervalDelta = (timesNew[timesNew.Count - 1] - timesNew[0]) / (timesNew.Count - 1);
            }

            var timesMeasured = Times;
            var intensMeasured = Intensities;
            IList<float> massErrorsMeasured = MassErrors;
            IList<float> observedIonMobilitiesMeasured = ObservedIonMobilities;
            IList<float> observedCcsMeasured = ObservedCcs;

            var intensNew = new List<float>();
            var massErrorsNew = massErrorsMeasured != null ? new List<float>() : null;
            var observedIonMobilitiesNew = observedIonMobilitiesMeasured != null ? new List<float>() : null;
            var observedCcsNew = observedCcsMeasured != null ? new List<float>() : null;

            int iTime = 0;
            double timeLast = timesNew[0];
            double intenLast = 0;
            double massErrorLast = 0;
            double observedIonMobilityLast = 0;
            double observedCcsLast = 0;
            if (!inferZeros && intensMeasured.Count != 0)
            {
                intenLast = intensMeasured[0];
                if (massErrorsMeasured != null)
                    massErrorLast = massErrorsMeasured[0];
                if (observedIonMobilitiesMeasured != null)
                    observedIonMobilityLast = observedIonMobilitiesMeasured[0];
                if (observedCcsMeasured != null)
                    observedCcsLast = observedCcsMeasured[0];
            }
            for (int i = 0; i < timesMeasured.Count && iTime < timesNew.Count; i++)
            {
                double intenNext;
                float time = timesMeasured[i];
                float inten = intensMeasured[i];
                double totalInten = inten;
                double massError = 0;
                var observedIonMobility = new ObservedValueMean();
                var observedCcs = new ObservedValueMean();
                if (massErrorsMeasured != null)
                    massError = massErrorsMeasured[i];
                observedIonMobility.Add(observedIonMobilitiesMeasured, i, inten);
                observedCcs.Add(observedCcsMeasured, i, inten);

                // Continue enumerating points until one is encountered
                // that has a greater time value than the point being assigned.
                while (i < timesMeasured.Count - 1 && time < timesNew[iTime])
                {
                    i++;
                    time = timesMeasured[i];
                    inten = intensMeasured[i];

                    if (massErrorsMeasured != null)
                    {
                        // Average the mass error in these points weigthed by intensity
                        // into the next mass error value
                        totalInten += inten;
                        // TODO: Figure out whether this is an appropriate estimation method
                        massError += (massErrorsMeasured[i] - massError) * inten / totalInten;
                    }
                    observedIonMobility.Add(observedIonMobilitiesMeasured, i, inten);
                    observedCcs.Add(observedCcsMeasured, i, inten);
                }

                if (i >= timesMeasured.Count)
                    break;

                // If the next measured intensity is more than the new delta
                // away from the intensity being assigned, then interpolate
                // the next point toward zero, and set the last intensity to
                // zero.
                if (inferZeros && intenLast > 0 && timesNew[iTime] + intervalDelta < time)
                {
                    intenNext = intenLast +
                                (timesNew[iTime] - timeLast) * (0 - intenLast) /
                                (timesNew[iTime] + intervalDelta - timeLast);
                    intensNew.Add((float)intenNext);
                    AddError(massErrorsNew, massError);
                    AddError(observedIonMobilitiesNew, observedIonMobility.Value);
                    AddError(observedCcsNew, observedCcs.Value);
                    timeLast = timesNew[iTime++];
                    intenLast = 0;
                }

                if (inferZeros)
                {
                    // If the last intensity was zero, and the next measured time
                    // is more than a delta away, assign zeros until within a
                    // delta of the measured intensity.
                    while (intenLast == 0 && iTime < timesNew.Count && timesNew[iTime] + intervalDelta < time)
                    {
                        intensNew.Add(0);
                        AddError(massErrorsNew, massError);
                        AddError(observedIonMobilitiesNew, observedIonMobility.Value);
                        AddError(observedCcsNew, observedCcs.Value);
                        timeLast = timesNew[iTime++];
                    }
                }
                else
                {
                    // Up to just before the current point, project the line from the
                    // last point to the current point at each interval.
                    while (iTime < timesNew.Count && timesNew[iTime] + intervalDelta < time)
                    {
                        intenNext = intenLast + (timesNew[iTime] - timeLast) * (inten - intenLast) / (time - timeLast);
                        intensNew.Add((float)intenNext);
                        AddError(massErrorsNew, massError);
                        AddError(observedIonMobilitiesNew, observedIonMobility.Value);
                        AddError(observedCcsNew, observedCcs.Value);
                        iTime++;
                    }
                }

                if (iTime >= timesNew.Count)
                    break;

                // Interpolate from the last intensity toward the measured
                // intenisty now within a delta of the point being assigned.
                if (time == timeLast)
                    intenNext = intenLast;
                else
                    intenNext = intenLast + (timesNew[iTime] - timeLast) * (inten - intenLast) / (time - timeLast);
                intensNew.Add((float)intenNext);
                massErrorLast = AddError(massErrorsNew, massError);
                observedIonMobilityLast = AddError(observedIonMobilitiesNew, observedIonMobility.Value);
                observedCcsLast = AddError(observedCcsNew, observedCcs.Value);
                iTime++;
                intenLast = inten;
                timeLast = time;
            }

            // Fill any unassigned intensities with zeros.
            while (intensNew.Count < timesNew.Count)
            {
                intensNew.Add(0);
                AddError(massErrorsNew, massErrorLast);
                AddError(observedIonMobilitiesNew, observedIonMobilityLast);
                AddError(observedCcsNew, observedCcsLast);
            }
            int[] scanIndexesNew = null;
            // Replicate scan ids to match new times.
            if (ScanIds != null)
            {
                scanIndexesNew = new int[timesNew.Count];
                int rawIndex = 0;
                for (int i = 0; i < timesNew.Count; i++)
                {
                    // Choose the RawScanId corresponding to the closest RawTime to the new time.
                    float newTime = timesNew[i];
                    while (rawIndex < Times.Count && Times[rawIndex] <= newTime)
                        rawIndex++;
                    if (rawIndex >= Times.Count)
                        rawIndex--;
                    if (rawIndex > 0 && newTime - Times[rawIndex - 1] < Times[rawIndex] - newTime)
                        rawIndex--;
                    scanIndexesNew[i] = ScanIds[rawIndex];
                }
            }

            IEnumerable<float> massErrorsNewTruncated = null;
            if (massErrorsNew != null)
            {
                // Round off all the mass errors, since that is what will be persisted in the .skyd file
                massErrorsNewTruncated = massErrorsNew.Select(error => ChromPeak.To10x(error)/10f);
            }
            return new TimeIntensities(timesNew, intensNew, massErrorsNewTruncated, scanIndexesNew, observedIonMobilitiesNew, observedCcsNew);
        }

        /// <summary>
        /// Scans without an observed value store 0 (or NaN) in <see cref="ObservedIonMobilities"/>
        /// and <see cref="ObservedCcs"/>.
        /// </summary>
        private static bool IsObservedValue(float observedValue)
        {
            return observedValue > 0;
        }

        /// <summary>
        /// Intensity-weighted mean of the observed IM or CCS of the scans merged into one
        /// interpolated point. Scans without an observed value carry no weight, so they cannot
        /// pull the mean toward 0. The mean stays 0 when no scan has an observed value.
        /// </summary>
        private struct ObservedValueMean
        {
            private double _totalIntensity;

            public double Value { get; private set; }

            public void Add(IList<float> observedValues, int index, float intensity)
            {
                if (observedValues == null || !IsObservedValue(observedValues[index]))
                    return;
                if (Value == 0)
                {
                    // First scan with an observed value
                    Value = observedValues[index];
                    _totalIntensity = intensity;
                }
                else if (intensity > 0)
                {
                    _totalIntensity += intensity;
                    Value += (observedValues[index] - Value) * intensity / _totalIntensity;
                }
            }
        }

        private static float AddError(ICollection<float> errors, double error)
        {
            if (errors != null)
            {
                errors.Add((float) error);
                return (float) error;
            }
            return 0;
        }

        /// <summary>
        /// Adds the intensities from the other TimeIntensities to the intensities in this.
        /// The returned TimeIntensities will have the same set of times as this.
        /// </summary>
        public TimeIntensities AddIntensities(TimeIntensities other)
        {
            if (!Times.Equals(other.Times))
            {
                other = other.Interpolate(Times, false);
            }
            float[] newIntensities = new float[Times.Count];
            for (int i = 0; i < Times.Count; i++)
            {
                // Avoid arithmetic overflow
                double intensitySum = Intensities[i] + other.Intensities[i];
                newIntensities[i] = intensitySum < float.MaxValue ? (float)intensitySum : float.MaxValue;
            }
            return new TimeIntensities(Times, newIntensities);
        }

        /// <summary>
        /// Adds the intensities from the other TimeIntensities to the intensities in this.
        /// The returned TimeIntensities whill have a set of times which is the union of the 
        /// times in this and <paramref name="other"/>.
        /// </summary>
        public TimeIntensities MergeTimesAndAddIntensities(TimeIntensities other)
        {
            if (Times.Equals(other.Times))
            {
                return AddIntensities(other);
            }
            var mergedTimes = ImmutableList.ValueOf(Times.Concat(other.Times).Distinct().OrderBy(time => time));
            if (mergedTimes.Equals(Times))
            {
                return AddIntensities(other);
            }
            return Interpolate(mergedTimes, false).AddIntensities(other);
        }

        public TimeIntensities Truncate(double minRetentionTime, double maxRetentionTime)
        {
            int firstIndex = CollectionUtil.BinarySearch(Times, (float) minRetentionTime);
            if (firstIndex < 0)
            {
                firstIndex = ~firstIndex - 1;
            }
            firstIndex = Math.Max(firstIndex, 0);
            int lastIndex = CollectionUtil.BinarySearch(Times, (float) maxRetentionTime);
            if (lastIndex < 0)
            {
                lastIndex = ~lastIndex;
            }
            lastIndex = Math.Min(lastIndex, NumPoints - 1);
            if (firstIndex == 0 && lastIndex == NumPoints - 1)
            {
                return this;
            }
            return new TimeIntensities(
                SubList(Times, firstIndex, lastIndex),
                SubList(Intensities, firstIndex, lastIndex),
                SubList(MassErrors, firstIndex, lastIndex),
                SubList(ScanIds, firstIndex, lastIndex),
                SubList(ObservedIonMobilities, firstIndex, lastIndex),
                SubList(ObservedCcs, firstIndex, lastIndex));
        }

        private static IEnumerable<T> SubList<T>(IList<T> list, int firstIndex, int lastIndex)
        {
            if (list == null)
            {
                return null;
            }
            return list.Skip(firstIndex).Take(lastIndex - firstIndex + 1);
        }

        public double Integral(int startIndex, int endIndex)
        {
            if (startIndex >= endIndex)
            {
                return 0;
            }

            double total = 0;
            
            for (int i = startIndex + 1; i < endIndex; i++)
            {
                total += Intensities[i] * (Times[i + 1] - Times[i - 1]) / 2;
            }
            total += Intensities[startIndex] * (Times[startIndex + 1] - Times[startIndex]) / 2;
            total += Intensities[endIndex] * (Times[endIndex] - Times[endIndex - 1]) / 2;
            return total;
        }

        public int IndexOfNearestTime(float time)
        {
            int iTime = CollectionUtil.BinarySearch(Times, time);
            if (iTime < 0)
            {
                // Get index of first time greater than time argument
                iTime = ~iTime;
                // If the value before it was closer, then use that time
                if (iTime == Times.Count || (iTime > 0 && Times[iTime] - time > time - Times[iTime - 1]))
                    iTime--;
            }
            return iTime;
        }

        /// <summary>
        /// Return a new TimeIntensities which includes the specified time point.
        /// The intensities and mass errors will be interpolated using the two values on either side
        /// of the inserted time.
        /// </summary>
        public TimeIntensities InterpolateTime(float newTime)
        {
            if (Times.Count == 0)
            {
                return new TimeIntensities(new[] { newTime }, new[] { 0f }, null, null);
            }
            int index = CollectionUtil.BinarySearch(Times, newTime);
            if (index >= 0)
            {
                return this;
            }

            index = ~index;
            double newIntensity;
            double newMassError = 0;
            double newObservedIonMobility = 0;
            double newObservedCcs = 0;
            int newScanId = 0;
            if (index == 0)
            {
                newIntensity = Intensities[0];
                newMassError = MassErrors?[0] ?? 0;
                newObservedIonMobility = ObservedIonMobilities?[0] ?? 0;
                newObservedCcs = ObservedCcs?[0] ?? 0;
                newScanId = ScanIds?[0] ?? 0;
            }
            else if (index >= Times.Count)
            {
                newIntensity = Intensities[NumPoints - 1];
                newMassError = MassErrors?[NumPoints - 1] ?? 0;
                newObservedIonMobility = ObservedIonMobilities?[NumPoints - 1] ?? 0;
                newObservedCcs = ObservedCcs?[NumPoints - 1] ?? 0;
                newScanId = ScanIds?[NumPoints - 1] ?? 0;
            }
            else
            {
                double intensity1 = Intensities[index - 1];
                double intensity2 = Intensities[index];
                double time1 = Times[index - 1];
                double time2 = Times[index];
                double width = time2 - time1;
                newIntensity = (intensity2 * (newTime - time1) + intensity1 * (time2 - newTime)) / width;
                double weight1 = intensity1 * (time2 - newTime);
                double weight2 = intensity2 * (newTime - time1);
                double weightTotal = weight1 + weight2;
                if (MassErrors != null && weightTotal > 0)
                {
                    newMassError = (weight1 * MassErrors[index - 1] + weight2 * MassErrors[index]) / weightTotal;
                }
                newObservedIonMobility = InterpolateObservedValue(ObservedIonMobilities, index, weight1, weight2);
                newObservedCcs = InterpolateObservedValue(ObservedCcs, index, weight1, weight2);

                if (ScanIds != null)
                {
                    if (newTime - time1 < time2 - newTime)
                    {
                        newScanId = ScanIds[index - 1];
                    }
                    else
                    {
                        newScanId = ScanIds[index];
                    }
                }
            }

            var newTimes = Times.ToList();
            newTimes.Insert(index, newTime);
            var newIntensities = Intensities.ToList();
            newIntensities.Insert(index, (float) newIntensity);
            IList<float> newMassErrors = null;
            if (MassErrors != null)
            {
                newMassErrors = MassErrors.ToList();
                newMassErrors.Insert(index, (float) newMassError);
            }
            IList<int> newScanIds = null;
            if (ScanIds != null)
            {
                newScanIds = ScanIds.ToList();
                newScanIds.Insert(index, newScanId);
            }

            return new TimeIntensities(newTimes, newIntensities, newMassErrors, newScanIds,
                InsertObservedValue(ObservedIonMobilities, index, newObservedIonMobility),
                InsertObservedValue(ObservedCcs, index, newObservedCcs));
        }

        /// <summary>
        /// The observed IM or CCS between the points at index - 1 and index, weighted like the
        /// mass error. A neighbor without an observed value (0) carries no weight.
        /// </summary>
        private static double InterpolateObservedValue(IList<float> observedValues, int index, double weight1, double weight2)
        {
            if (observedValues == null)
                return 0;
            double valueWeight1 = IsObservedValue(observedValues[index - 1]) ? weight1 : 0;
            double valueWeight2 = IsObservedValue(observedValues[index]) ? weight2 : 0;
            if (valueWeight1 + valueWeight2 <= 0)
                return 0;
            return (valueWeight1 * observedValues[index - 1] + valueWeight2 * observedValues[index]) /
                   (valueWeight1 + valueWeight2);
        }

        private static IList<float> InsertObservedValue(IList<float> observedValues, int index, double newValue)
        {
            if (observedValues == null)
                return null;
            var newValues = observedValues.ToList();
            newValues.Insert(index, (float) newValue);
            return newValues;
        }

        public float GetInterpolatedIntensity(float time)
        {
            int index = -1;
            return GetInterpolatedIntensity(Times.AsSpan(), Intensities.AsSpan(), time, ref index);
        }

        public IEnumerable<float> GetInterpolatedIntensities(IEnumerable<float> times)
        {
            int index = -1;
            foreach (var time in times)
            {
                yield return GetInterpolatedIntensity(Times.AsSpan(), Intensities.AsSpan(), time, ref index);
            }
        }

        /// <summary>
        /// Returns the interpolated intensities at a series of times in ascending order, as an array
        /// </summary>
        public float[] GetInterpolatedIntensityArray(ReadOnlySpan<float> times)
        {
            var result = new float[times.Length];
            var timesSpan = Times.AsSpan();
            var intensitiesSpan = Intensities.AsSpan();
            int index = -1;
            for (int i = 0; i < result.Length; i++)
                result[i] = GetInterpolatedIntensity(timesSpan, intensitiesSpan, times[i], ref index);
            return result;
        }

        /// <summary>
        /// Returns the interpolated intensity making use of the passed in hint as to
        /// where to start looking.
        /// </summary>
        private static float GetInterpolatedIntensity(ReadOnlySpan<float> times, ReadOnlySpan<float> intensities,
            float time, ref int index)
        {
            if (index > 0)
            {
                // The element before the passed in value of "index" is not allowed to be greater than "time".
                // If that happens, then it means that the times for which this function was called were not in order.
                Assume.IsTrue(times[index - 1] <= time);
            }
            if (times.Length == 0)
            {
                return 0;
            }

            if (time <= times[0])
            {
                index = 0;
                return intensities[0];
            }

            if (time >= times[times.Length - 1])
            {
                index = times.Length;
                return intensities[times.Length - 1];
            }

            if (index < 0)
                index = ArrayUtil.LowerBound(times, time);

            while (times[index] < time)
            {
                index++;
            }

            if (times[index] == time)
            {
                return intensities[index];
            }
            double intensity1 = intensities[index - 1];
            double intensity2 = intensities[index];
            double time1 = times[index - 1];
            double time2 = times[index];
            double width = time2 - time1;
            return (float)((intensity2 * (time - time1) + intensity1 * (time2 - time)) / width);
        }

        public float MaxIntensityInRange(float startTime, float endTime)
        {
            if (startTime > endTime)
            {
                return 0;
            }
            var times = Times.AsSpan();
            var intensities = Intensities.AsSpan();
            int index = -1;
            float max = GetInterpolatedIntensity(times, intensities, startTime, ref index);
            index = Math.Max(index, 0);

            for (; index < times.Length; index++)
            {
                if (times[index] > endTime)
                {
                    max = Math.Max(max, GetInterpolatedIntensity(times, intensities, endTime, ref index));
                    break;
                }

                max = Math.Max(max, intensities[index]);
                if (times[index] == endTime)
                {
                    break;
                }
            }
            return max;
        }
    }
}