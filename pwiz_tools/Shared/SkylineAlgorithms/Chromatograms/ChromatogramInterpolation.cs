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
using System.Collections.Generic;
using System.Linq;

namespace pwiz.SkylineAlgorithms.Chromatograms
{
    /// <summary>
    /// The points of a chromatogram put onto new times by <see cref="ChromatogramInterpolation.Interpolate"/>.
    /// </summary>
    public class InterpolatedPoints
    {
        public InterpolatedPoints(float[] intensities, float[] massErrors, int[] scanIds)
        {
            Intensities = intensities;
            MassErrors = massErrors;
            ScanIds = scanIds;
        }

        public float[] Intensities { get; }
        /// <summary>Null when the chromatogram had none</summary>
        public float[] MassErrors { get; }
        /// <summary>Null when the chromatogram had none</summary>
        public int[] ScanIds { get; }
    }

    /// <summary>
    /// How Skyline puts chromatograms with their own times (one point per scan) onto one set of
    /// evenly spaced times, so that they can be compared, summed and integrated together.
    /// </summary>
    public static class ChromatogramInterpolation
    {
        /// <summary>
        /// The evenly spaced times of interpolation parameters. An interval of 0 with more than
        /// one point is the interval that spaces the points from start to end.
        /// </summary>
        public static double[] GetEvenlySpacedTimes(double startTime, double endTime, int numPoints, double intervalDelta)
        {
            if (intervalDelta == 0 && numPoints > 1)
            {
                intervalDelta = (endTime - startTime) / (numPoints - 1);
            }
            double[] result = new double[numPoints];
            var current = startTime;
            for (int i = 0; i < numPoints; i++)
            {
                result[i] = current;
                current += intervalDelta;
            }
            return result;
        }

        /// <summary>
        /// Puts a chromatogram's points onto new times. With inferZeros, a gap of more than one
        /// interval between measured points is filled with zeros rather than a straight line.
        /// Mass errors are averaged weighted by intensity and rounded to tenths, as a .skyd file
        /// stores them; each new time gets the scan id of the nearest measured point.
        /// </summary>
        /// <param name="massErrors">Null for none</param>
        /// <param name="scanIds">Null for none</param>
        public static InterpolatedPoints Interpolate(IList<float> times, IList<float> intensities,
            IList<float> massErrors, IList<int> scanIds, IList<float> timesNew, bool inferZeros)
        {
            if (times.Count == 0 || timesNew.Count == 0)
            {
                return new InterpolatedPoints(new float[timesNew.Count], null, null);
            }
            double intervalDelta = 0;
            if (timesNew.Count > 1)
            {
                intervalDelta = (timesNew[timesNew.Count - 1] - timesNew[0]) / (timesNew.Count - 1);
            }

            var timesMeasured = times;
            var intensMeasured = intensities;
            IList<float> massErrorsMeasured = massErrors;

            var intensNew = new List<float>();
            var massErrorsNew = massErrorsMeasured != null ? new List<float>() : null;

            int iTime = 0;
            double timeLast = timesNew[0];
            double intenLast = 0;
            double massErrorLast = 0;
            if (!inferZeros && intensMeasured.Count != 0)
            {
                intenLast = intensMeasured[0];
                if (massErrorsMeasured != null)
                    massErrorLast = massErrorsMeasured[0];
            }
            for (int i = 0; i < timesMeasured.Count && iTime < timesNew.Count; i++)
            {
                double intenNext;
                float time = timesMeasured[i];
                float inten = intensMeasured[i];
                double totalInten = inten;
                double massError = 0;
                if (massErrorsMeasured != null)
                    massError = massErrorsMeasured[i];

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
                        massError += (massErrorsMeasured[i] - massError) * inten / totalInten;
                    }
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
                    AddMassError(massErrorsNew, massError);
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
                        AddMassError(massErrorsNew, massError);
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
                        AddMassError(massErrorsNew, massError);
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
                massErrorLast = AddMassError(massErrorsNew, massError);
                iTime++;
                intenLast = inten;
                timeLast = time;
            }

            // Fill any unassigned intensities with zeros.
            while (intensNew.Count < timesNew.Count)
            {
                intensNew.Add(0);
                AddMassError(massErrorsNew, massErrorLast);
            }
            int[] scanIndexesNew = null;
            // Replicate scan ids to match new times.
            if (scanIds != null)
            {
                scanIndexesNew = new int[timesNew.Count];
                int rawIndex = 0;
                for (int i = 0; i < timesNew.Count; i++)
                {
                    // Choose the RawScanId corresponding to the closest RawTime to the new time.
                    float newTime = timesNew[i];
                    while (rawIndex < times.Count && times[rawIndex] <= newTime)
                        rawIndex++;
                    if (rawIndex >= times.Count)
                        rawIndex--;
                    if (rawIndex > 0 && newTime - times[rawIndex - 1] < times[rawIndex] - newTime)
                        rawIndex--;
                    scanIndexesNew[i] = scanIds[rawIndex];
                }
            }

            float[] massErrorsNewTruncated = null;
            if (massErrorsNew != null)
            {
                // Round off all the mass errors, since that is what will be persisted in the .skyd file
                massErrorsNewTruncated = massErrorsNew.Select(error => (short) Math.Round(error * 10.0) / 10f).ToArray();
            }
            return new InterpolatedPoints(intensNew.ToArray(), massErrorsNewTruncated, scanIndexesNew);
        }

        private static float AddMassError(ICollection<float> massErrors, double massError)
        {
            if (massErrors != null)
            {
                massErrors.Add((float) massError);
                return (float) massError;
            }
            return 0;
        }
    }
}
