/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2020 University of Washington - Seattle, WA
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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Chemistry;
using pwiz.Common.DataBinding.Attributes;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    [TestClass]
    public class ChromPeakTest : AbstractUnitTest
    {
        [TestMethod]
        public void TestMobilogramPeakMetrics()
        {
            // Well-formed peak over a baseline of 5, sampled finely enough that >= 3 bins clear
            // half-max.  IM: 0..10   int: 5 10 25 60 90 100 90 60 25 10 5
            var peak = new[]
            {
                new KeyValuePair<double, double>(0, 5),
                new KeyValuePair<double, double>(1, 10),
                new KeyValuePair<double, double>(2, 25),
                new KeyValuePair<double, double>(3, 60),
                new KeyValuePair<double, double>(4, 90),
                new KeyValuePair<double, double>(5, 100),
                new KeyValuePair<double, double>(6, 90),
                new KeyValuePair<double, double>(7, 60),
                new KeyValuePair<double, double>(8, 25),
                new KeyValuePair<double, double>(9, 10),
                new KeyValuePair<double, double>(10, 5),
            };
            var m = MobilogramPeakMetrics.Compute(peak);
            Assert.IsTrue(m.HasValue);
            Assert.AreEqual(95, m.Value.Height, 1e-9);  // apex 100 - baseline 5
            Assert.AreEqual(425, m.Value.Area, 1e-9);   // baseline-subtracted trapezoids
            Assert.IsTrue(m.Value.FullWidthHalfMax.HasValue);
            // Half-max level = 5 + 95/2 = 52.5; crossings on the 25->60 rise and 60->25 fall.
            var left = 2 + (52.5 - 25) / (60 - 25.0);
            var right = 7 + (52.5 - 60) / (25 - 60.0);
            Assert.AreEqual(right - left, m.Value.FullWidthHalfMax.Value, 1e-9);

            // Ill-formed: a single spike over a noise floor - only one bin clears half-max, so FWHM
            // is withheld, while baseline-subtracted area/height still report.
            var spike = new[]
            {
                new KeyValuePair<double, double>(0, 2),
                new KeyValuePair<double, double>(1, 3),
                new KeyValuePair<double, double>(2, 100),
                new KeyValuePair<double, double>(3, 3),
                new KeyValuePair<double, double>(4, 2),
            };
            var ms = MobilogramPeakMetrics.Compute(spike);
            Assert.IsTrue(ms.HasValue);
            Assert.AreEqual(98, ms.Value.Height, 1e-9); // apex 100 - baseline 2
            Assert.AreEqual(100, ms.Value.Area, 1e-9);  // trapezoids of (v - 2)
            Assert.IsFalse(ms.Value.FullWidthHalfMax.HasValue);

            // Degenerate inputs return null.
            Assert.IsFalse(MobilogramPeakMetrics.Compute(null).HasValue);
            Assert.IsFalse(MobilogramPeakMetrics.Compute(new KeyValuePair<double, double>[0]).HasValue);
            Assert.IsFalse(MobilogramPeakMetrics.Compute(
                new[] { new KeyValuePair<double, double>(1, 100) }).HasValue);
        }

        [TestMethod]
        public void TestObservedIonMobilityCcsErrorPrecision()
        {
            // Regression: the observed-vs-target IM/CCS percent error was formatted with the
            // ppm-grade Formats.MASS_ERROR ("0.#"), which rounds sub-0.05% differences to "0" -
            // so a real gap (observed IM 33.79 vs target 33.805) read as "0% error" even though
            // the observed and target values plainly differ. It now uses Formats.PercentError
            // ("0.##") so small differences stay visible.
            var culture = CultureInfo.CurrentCulture;
            string zeroPct = (0.0).ToString(Formats.PercentError, culture);

            const double observedIm = 33.79, targetIm = 33.805;
            double imPct = 100.0 * (observedIm - targetIm) / targetIm; // ~ -0.044%
            string imPctText = imPct.ToString(Formats.PercentError, culture);
            Assert.AreNotEqual(zeroPct, imPctText); // the format itself must not round this away

            // A negative error too small to show must read as zero, not "-0" (.NET Core keeps
            // the sign of a negative value that rounds to zero under a single-section format).
            const double tinyObservedIm = 1.0, tinyTargetIm = 1.00004; // ~ -0.004%
            double tinyPct = 100.0 * (tinyObservedIm - tinyTargetIm) / tinyTargetIm;
            Assert.AreEqual(zeroPct, tinyPct.ToString(Formats.PercentError, culture));
            Assert.AreEqual((-0.25).ToString(@"0.##", culture), (-0.25).ToString(Formats.PercentError, culture));

            // The Document Grid columns (and report exports) must use the same precision.
            foreach (var propertyName in new[] { nameof(PrecursorResult.IonMobilityErrorPercent), nameof(PrecursorResult.CcsErrorPercent) })
            {
                var formatAttribute = typeof(PrecursorResult).GetProperty(propertyName)?.GetCustomAttribute<FormatAttribute>();
                Assert.IsNotNull(formatAttribute);
                Assert.AreEqual(Formats.PercentError, formatAttribute.Format, propertyName);
            }
        }

        [TestMethod]
        public void TestChromPeakIntegration()
        {
            var times = Enumerable.Range(0, 12).Select(i => (float) i).ToArray();
            var timeIntensities = new TimeIntensities(times, times.Select(t => 36 - (t - 6) * (t - 6)), null, null);
            var chromPeak = ChromPeak.IntegrateWithoutBackground(timeIntensities, 1, 11, 0, null);
            Assert.AreEqual(36f, chromPeak.Height);
            Assert.AreEqual(11, timeIntensities.Intensities[1]);
            Assert.AreEqual(20, timeIntensities.Intensities[2]);
            var fwhmStart = (7 * 2 + 2 * 1) / 9.0;
            Assert.AreEqual(20, timeIntensities.Intensities[10]);
            Assert.AreEqual(11, timeIntensities.Intensities[11]);
            var fwhmEnd = (7 * 10 + 2 * 11) / 9.0;
            Assert.AreEqual(fwhmEnd-fwhmStart, chromPeak.Fwhm, .00001);
            Assert.AreEqual(false, chromPeak.IsFwhmDegenerate);
            var chromPeak2 = ChromPeak.IntegrateWithoutBackground(timeIntensities, 2, 10, 0, null);
            Assert.AreEqual(8, chromPeak2.Fwhm);
            Assert.AreEqual(true, chromPeak2.IsFwhmDegenerate);
        }

        [TestMethod]
        public void TestPeakIntegrator()
        {
            var times = Enumerable.Range(0, 12).Select(i => i / 7f).ToList();
            var timeIntensities = new TimeIntensities(times, Enumerable.Range(0, 12).Select(t => 36f - (t - 6) * (t - 6)), null, null);
            var peakIntegrator = new PeakIntegrator(timeIntensities);
            var flagValues = ChromPeak.FlagValues.time_normalized;
            var peakStartTime = times[1];
            var peakEndTime = times[times.Count - 2];
            var peakWithBackground = peakIntegrator.IntegratePeak(peakStartTime, peakEndTime, flagValues);
            Assert.AreNotEqual(0, peakWithBackground.BackgroundArea);

            // Set the TimeIntervals so the peakIntegrator will use "IntegratePeakWithoutBackground" 
            var peakIntegratorWithTimeIntervals = new PeakIntegrator(
                new PeakGroupIntegrator(FullScanAcquisitionMethod.None, TimeIntervals.EMPTY),
                ChromSource.unknown, null, timeIntensities, null);
            var peakWithoutBackground = peakIntegratorWithTimeIntervals.IntegratePeak(peakStartTime, peakEndTime, flagValues);
            Assert.AreEqual(0, peakWithoutBackground.BackgroundArea);
            var expectedArea = peakWithBackground.Area + peakWithBackground.BackgroundArea;
            Assert.AreEqual(expectedArea, peakWithoutBackground.Area, .01);
        }

        [TestMethod]
        public void TestFlatChromatogramIntegration()
        {
            const float constantIntensity = 8;
            var times = new [] {0, 1.5f, 2, 3};
            var intensities = Enumerable.Repeat(constantIntensity, times.Length);
            var timeIntensities = new TimeIntensities(times, intensities, null, null);
            var peakIntegrator = new PeakIntegrator(
                new PeakGroupIntegrator(FullScanAcquisitionMethod.None, TimeIntervals.EMPTY),
                ChromSource.unknown, null, timeIntensities, null);
            var flagValues = ChromPeak.FlagValues.time_normalized;
            for (float peakStartTime = 0; peakStartTime < 3; peakStartTime += .1f)
            {
                var zeroLengthPeak = peakIntegrator.IntegratePeak(peakStartTime, peakStartTime, flagValues);
                Assert.AreEqual(0, zeroLengthPeak.Area);
                for (float peakEndTime = peakStartTime + .1f; peakEndTime < 3; peakEndTime += .1f)
                {
                    var peak = peakIntegrator.IntegratePeak(peakStartTime, peakEndTime, flagValues);
                    AssertEx.AreEqual(60 * constantIntensity * (peakEndTime - peakStartTime), peak.Area, .001);
                }
            }            
        }

        [TestMethod]
        public void TestConstantSlopePeakIntegration()
        {
            const double slope = 8;
            var times = new[] { 0, 1.5f, 2, 3 };
            var intensities = times.Select(time => (float) (time * slope)).ToList();
            var timeIntensities = new TimeIntensities(times, intensities, null, null);
            var peakIntegrator = new PeakIntegrator(new PeakGroupIntegrator(FullScanAcquisitionMethod.None, TimeIntervals.EMPTY), 
                ChromSource.unknown, null, timeIntensities, null);
            var flagValues = ChromPeak.FlagValues.time_normalized;
            for (float peakStartTime = 0; peakStartTime < 3; peakStartTime += .1f)
            {
                var zeroLengthPeak = peakIntegrator.IntegratePeak(peakStartTime, peakStartTime, flagValues);
                Assert.AreEqual(0, zeroLengthPeak.Area);
                for (float peakEndTime = peakStartTime + .1f; peakEndTime < 3; peakEndTime += .1f)
                {
                    var peak = peakIntegrator.IntegratePeak(peakStartTime, peakEndTime, flagValues);
                    AssertEx.AreEqual(60 * slope * (peakStartTime + peakEndTime) / 2 * (peakEndTime - peakStartTime), peak.Area, .001);
                }
            }
        }

        [TestMethod]
        public void TestChromPeakCurrentFormatRoundTrip()
        {
            // A peak written at the current size keeps its observed IM and CCS errors, and which of
            // them were unknown: fragment peaks have IM but no CCS, and non-IM peaks have neither.
            var peak = new ChromPeak(10f, 9.5f, 10.5f, 100f, 5f, 50f, 0.5f,
                ChromPeak.FlagValues.time_normalized, 1.5, 7, null);
            var filter = IonMobilityFilter.GetIonMobilityFilter(1.2, eIonMobilityUnits.inverse_K0_Vsec_per_cm2, 0.04, 340.0);
            var peaks = new[]
            {
                peak.WithObservedValues(1.25, 345.5, filter),
                peak.WithObservedValues(1.25, null, filter),
                peak
            };
            Assert.AreEqual(56, ChromPeak.GetStructSize(CacheFormatVersion.CURRENT));
            var serializer = CacheFormat.CURRENT.ChromPeakSerializer();
            using (var stream = new MemoryStream())
            {
                serializer.WriteItems(stream, peaks);
                Assert.AreEqual(peaks.Length * ChromPeak.GetStructSize(CacheFormatVersion.CURRENT), stream.Length);
                stream.Position = 0;
                var roundTripped = serializer.ReadArray(stream, peaks.Length);
                for (int i = 0; i < peaks.Length; i++)
                {
                    Assert.AreEqual(peaks[i].RetentionTime, roundTripped[i].RetentionTime);
                    Assert.AreEqual(peaks[i].Area, roundTripped[i].Area);
                    Assert.AreEqual(peaks[i].MassError, roundTripped[i].MassError);
                    Assert.AreEqual(peaks[i].PointsAcross, roundTripped[i].PointsAcross);
                    Assert.AreEqual(peaks[i].ObservedIonMobilityErrorPercent, roundTripped[i].ObservedIonMobilityErrorPercent);
                    Assert.AreEqual(peaks[i].ObservedCcsErrorPercent, roundTripped[i].ObservedCcsErrorPercent);
                }
            }
            // Stored as percent error in 0.01% steps: (1.25 - 1.2) / 1.2 = 4.17%, (345.5 - 340) / 340 = 1.62%
            Assert.AreEqual(4.17f, peaks[0].ObservedIonMobilityErrorPercent.Value, 1e-5);
            Assert.AreEqual(1.62f, peaks[0].ObservedCcsErrorPercent.Value, 1e-5);
            // Decoded against the same filter, to within half a step
            Assert.AreEqual(1.25, peaks[0].GetObservedIonMobility(filter).Value, 1.2 * 0.5e-4);
            Assert.AreEqual(345.5, peaks[0].GetObservedCcs(filter).Value, 340 * 0.5e-4);
            Assert.IsNotNull(peaks[1].ObservedIonMobilityErrorPercent);
            Assert.IsNull(peaks[1].ObservedCcsErrorPercent);
            Assert.IsNull(peaks[2].ObservedIonMobilityErrorPercent);
            Assert.IsNull(peaks[2].GetObservedIonMobility(filter));
            // No CCS on the filter leaves nothing to store a CCS error against
            var filterWithoutCcs = IonMobilityFilter.GetIonMobilityFilter(1.2, eIonMobilityUnits.inverse_K0_Vsec_per_cm2, 0.04, null);
            var peakWithoutCcs = peak.WithObservedValues(1.25, 345.5, filterWithoutCcs);
            Assert.IsNotNull(peakWithoutCcs.ObservedIonMobilityErrorPercent);
            Assert.IsNull(peakWithoutCcs.ObservedCcsErrorPercent);
            Assert.IsNull(peaks[0].GetObservedCcs(filterWithoutCcs));
        }

        [TestMethod]
        public void TestChromPeakV19CacheCompat()
        {
            // A v19 cache wrote ChromPeak as 52 bytes - the observed IM/CCS errors and the
            // observed_ion_mobility_known / observed_ccs_known flag bits did not exist. The IM error
            // fills what was 2 bytes of padding inside those 52 bytes, and the CCS error follows them.
            // This locks in that a 52-byte record reads back with neither, by round-tripping through
            // a 52-byte StructSerializer, which truncates on write and zero-pads on read - the same
            // shape as a real v19-on-disk record.
            Assert.AreEqual(52, ChromPeak.GetStructSize(CacheFormatVersion.Nineteen));

            // Build a peak with mass error set but no observed IM/CCS, as a v19 record has.
            var peak = new ChromPeak(1f, 0.5f, 1.5f, 100f, 5f, 50f, 0.5f,
                ChromPeak.FlagValues.time_normalized, 0.0, 1, null);
            Assert.IsNull(peak.ObservedIonMobilityErrorPercent);
            Assert.IsNull(peak.ObservedCcsErrorPercent);

            var v19Serializer = ChromPeak.StructSerializer(52);
            using (var stream = new MemoryStream())
            {
                v19Serializer.WriteItems(stream, new[] { peak });
                Assert.AreEqual(52, stream.Length);
                stream.Position = 0;
                var roundTripped = v19Serializer.ReadArray(stream, 1)[0];
                Assert.IsNull(roundTripped.ObservedIonMobilityErrorPercent);
                Assert.IsNull(roundTripped.ObservedCcsErrorPercent);
                // Sanity: data that did fit in 52 bytes round-trips intact.
                Assert.AreEqual(peak.RetentionTime, roundTripped.RetentionTime);
                Assert.AreEqual(peak.Area, roundTripped.Area);
                Assert.AreEqual(peak.MassError, roundTripped.MassError);
            }

            // A v20 peak written into an older cache (e.g. Share as a previous version) loses the
            // CCS error, and its IM error lands in what older readers treat as padding, so the
            // flag bits (which do fit) must not survive either - otherwise the values read back as
            // 0% error, or the IM error survives in a format that does not define it.
            var filter = IonMobilityFilter.GetIonMobilityFilter(1.2, eIonMobilityUnits.inverse_K0_Vsec_per_cm2, 0.04, 340.0);
            var peakWithObserved = peak.WithObservedValues(1.25, 345.67, filter);
            using (var stream = new MemoryStream())
            {
                v19Serializer.WriteItems(stream, new[] { peakWithObserved });
                stream.Position = 0;
                var roundTripped = v19Serializer.ReadArray(stream, 1)[0];
                Assert.IsNull(roundTripped.ObservedIonMobilityErrorPercent);
                Assert.IsNull(roundTripped.ObservedCcsErrorPercent);
                Assert.AreEqual(peak.MassError, roundTripped.MassError);
                Assert.AreEqual(peak.PointsAcross, roundTripped.PointsAcross);
            }
        }

        [TestMethod]
        public void TestTransitionChromInfoEquivalentTolerantObservedIonMobility()
        {
            // EquivalentTolerant decides whether re-applying a peak (e.g. importing unchanged peak
            // boundaries) is a no-op. Observed IM/CCS are derived from the peak, so they must not
            // make an otherwise identical peak look different.
            var fileId = new ChromFileInfoId();
            var ionMobilityFilter = IonMobilityFilter.GetIonMobilityFilter(0.95, eIonMobilityUnits.inverse_K0_Vsec_per_cm2, 0.04, 300.0);
            var peak = new ChromPeak(10f, 9.5f, 10.5f, 1000f, 50f, 500f, 0.4f, 0, 1.5, 7, null);
            var chromInfo = new TransitionChromInfo(fileId, 0, peak.WithObservedValues(0.95123, 301.2, ionMobilityFilter),
                ionMobilityFilter, Annotations.EMPTY, UserSet.TRUE);
            // Decoded from the error against the filter, to within half a 0.01% step
            Assert.AreEqual(0.95123, chromInfo.ObservedIonMobility.Value, 0.95 * 0.5e-4);
            Assert.AreEqual(301.2, chromInfo.ObservedCcs.Value, 300 * 0.5e-4);

            // Measured again with a difference smaller than one stored step
            Assert.IsTrue(chromInfo.EquivalentTolerant(fileId, 0, peak.WithObservedValues(0.9512, 301.2, ionMobilityFilter)));
            // Stored results from before observed IM was tracked
            var chromInfoWithoutObserved = chromInfo.ChangeObservedIonMobility(null, null);
            Assert.IsTrue(chromInfoWithoutObserved.EquivalentTolerant(fileId, 0, peak.WithObservedValues(0.9512, null, ionMobilityFilter)));
            // A genuinely different observed IM is a different peak
            Assert.IsFalse(chromInfo.EquivalentTolerant(fileId, 0, peak.WithObservedValues(0.97, null, ionMobilityFilter)));

            // A peak found at import brings its own observed IM and CCS, which replace the old ones,
            // while one picked again from the cache (rescore, manual integration) has none, which
            // clears them
            var reintegrated = chromInfo.ChangePeak(peak.WithObservedValues(0.97, 305.4, ionMobilityFilter), UserSet.TRUE);
            Assert.AreEqual(0.97, reintegrated.ObservedIonMobility.Value, 0.95 * 0.5e-4);
            Assert.AreEqual(305.4, reintegrated.ObservedCcs.Value, 300 * 0.5e-4);
            var pickedFromCache = chromInfo.ChangePeak(peak, UserSet.TRUE);
            Assert.IsNull(pickedFromCache.ObservedIonMobility);
            Assert.IsNull(pickedFromCache.ObservedCcs);

            // Observed IM and CCS ride along with the ion mobility filter, which is unchanged
            Assert.AreSame(ionMobilityFilter, chromInfo.IonMobility);
            Assert.AreSame(ionMobilityFilter, reintegrated.IonMobility);
            Assert.AreSame(ionMobilityFilter, chromInfoWithoutObserved.IonMobility);
            Assert.IsNull(chromInfoWithoutObserved.ObservedIonMobility);
            Assert.IsNull(chromInfoWithoutObserved.ObservedCcs);
            Assert.AreSame(IonMobilityFilter.EMPTY,
                new TransitionChromInfo(fileId, 0, peak, null, Annotations.EMPTY, UserSet.FALSE).IonMobility);
        }

        [TestMethod]
        public void TestChromPeakObservedCcsRoundTrip()
        {
            // Empty peak with no CCS should report null; WithObservedValues sets the flag and the
            // error, and clearing with null clears both.
            var filter = IonMobilityFilter.GetIonMobilityFilter(1.05, eIonMobilityUnits.inverse_K0_Vsec_per_cm2, 0.04, 340.0);
            ChromPeak peak = ChromPeak.EMPTY;
            Assert.IsNull(peak.ObservedCcsErrorPercent);
            Assert.IsNull(peak.GetObservedCcs(filter));

            peak = peak.WithObservedValues(null, 345.67, filter);
            Assert.IsNotNull(peak.ObservedCcsErrorPercent);
            Assert.AreEqual(345.67, peak.GetObservedCcs(filter).Value, 340 * 0.5e-4);
            Assert.IsNull(peak.ObservedIonMobilityErrorPercent);

            peak = peak.WithObservedValues(null, null, filter);
            Assert.IsNull(peak.ObservedCcsErrorPercent);

            // A value too far from the filter for a short to hold its error is not stored, rather
            // than stored wrapped around
            Assert.IsNull(peak.WithObservedValues(null, 340.0 * 4.5, filter).ObservedCcsErrorPercent);
            Assert.AreEqual(-50f, peak.WithObservedValues(null, 170.0, filter).ObservedCcsErrorPercent.Value);
            Assert.AreEqual(32700, (int) ChromPeak.ToPercentError100x(4.27, 1.0).Value);
            Assert.IsNull(ChromPeak.ToPercentError100x(4.28, 1.0));
            Assert.IsNull(ChromPeak.ToPercentError100x(1.0, 0.0));
            Assert.IsNull(ChromPeak.ToPercentError100x(0.0, 1.0));

            // The vendor IM->CCS conversion of each point at import: a value passes through, while
            // no value (0 or NaN, which is also what a failed conversion gives) leaves the point
            // without CCS.
            var im = IonMobilityValue.GetIonMobilityValue(1.05, eIonMobilityUnits.inverse_K0_Vsec_per_cm2);
            Assert.AreEqual(345.67, ChromDataSet.GetObservedCcs(new FakeCcsConverter(() => 345.67), im, 500, 2, null));
            Assert.IsNull(ChromDataSet.GetObservedCcs(new FakeCcsConverter(() => 0), im, 500, 2, null));
            Assert.IsNull(ChromDataSet.GetObservedCcs(new FakeCcsConverter(() => double.NaN), im, 500, 2, null));
        }

        [TestMethod]
        public void TestTimeIntensitiesInterpolatePreservesObservedIonMobilities()
        {
            // Regression: ChromData.Interpolate used to drop ObservedIonMobilities
            // by reconstructing a TimeIntensities from individual fields without it,
            // which silently zeroed observed IM through the entire cache build.
            // The fix is to interpolate directly off RawTimeIntensities, but this
            // also exercises that TimeIntensities.Interpolate itself preserves the
            // ObservedIonMobilities array (interpolating values along with intensities).
            var times = new[] { 1f, 2f, 3f };
            var intensities = new[] { 10f, 20f, 30f };
            var observedIms = new[] { 1.10f, 1.20f, 1.30f };
            var ti = new TimeIntensities(times, intensities, null, null, observedIms);
            Assert.IsNotNull(ti.ObservedIonMobilities);
            Assert.AreEqual(3, ti.ObservedIonMobilities.Count);

            // Interpolating onto the same time grid should preserve all 3 values.
            var same = ti.Interpolate(times, false);
            Assert.IsNotNull(same.ObservedIonMobilities);
            Assert.AreEqual(3, same.ObservedIonMobilities.Count);
            for (int i = 0; i < 3; i++)
                Assert.AreEqual(observedIms[i], same.ObservedIonMobilities[i], .0001);

            // Interpolating onto a finer grid also preserves the array (size grows).
            var finer = ti.Interpolate(new[] { 1f, 1.5f, 2f, 2.5f, 3f }, false);
            Assert.IsNotNull(finer.ObservedIonMobilities);
            Assert.AreEqual(5, finer.ObservedIonMobilities.Count);

            // A scan without an observed IM (stored as 0) must not be averaged in when several
            // scans collapse onto one interpolated point - that would fabricate an IM between
            // 0 and the real value.
            var withGap = new TimeIntensities(times, intensities, null, null, new[] { 1.10f, 0f, 1.30f });
            var coarser = withGap.Interpolate(new[] { 1f, 3f }, false);
            Assert.AreEqual(1.30f, coarser.ObservedIonMobilities[1], .0001);
            var allGaps = new TimeIntensities(times, intensities, null, null, new[] { 0f, 0f, 0f });
            Assert.AreEqual(0f, allGaps.Interpolate(new[] { 1f, 3f }, false).ObservedIonMobilities[1]);

            // Observed CCS is interpolated the same way, skipping points the conversion gave no value
            var withCcs = new TimeIntensities(times, intensities, null, null, observedIms, new[] { 300f, 0f, 320f });
            var coarserCcs = withCcs.Interpolate(new[] { 1f, 3f }, false).ObservedCcs;
            Assert.AreEqual(2, coarserCcs.Count);
            Assert.AreEqual(320f, coarserCcs[1], .0001);
            Assert.IsNull(withGap.Interpolate(new[] { 1f, 3f }, false).ObservedCcs);
        }

        [TestMethod]
        public void TestTimeIntensitiesTruncatePreservesObservedIonMobilities()
        {
            var times = new[] { 1f, 2f, 3f, 4f, 5f };
            var intensities = new[] { 10f, 20f, 30f, 40f, 50f };
            var observedIms = new[] { 1.1f, 1.2f, 1.3f, 1.4f, 1.5f };
            var ti = new TimeIntensities(times, intensities, null, null, observedIms);

            var truncated = ti.Truncate(2.0, 4.0);
            Assert.IsNotNull(truncated.ObservedIonMobilities);
            Assert.AreEqual(truncated.NumPoints, truncated.ObservedIonMobilities.Count);
            // Slice should be {1.2, 1.3, 1.4}
            Assert.AreEqual(1.2f, truncated.ObservedIonMobilities[0], .0001);
            Assert.AreEqual(1.4f, truncated.ObservedIonMobilities[truncated.NumPoints - 1], .0001);

            var truncatedCcs = ti.ChangeObservedCcs(new[] { 310f, 320f, 330f, 340f, 350f }).Truncate(2.0, 4.0).ObservedCcs;
            AssertFloatsEqual(new[] { 320f, 330f, 340f }, truncatedCcs);
        }

        [TestMethod]
        public void TestTimeIntensitiesInterpolateTimePreservesObservedIonMobilities()
        {
            var times = new[] { 1f, 2f };
            var intensities = new[] { 10f, 20f };
            var observedIms = new[] { 1.0f, 2.0f };
            var ti = new TimeIntensities(times, intensities, null, null, observedIms);

            // Insert a midpoint via InterpolateTime; the new point should get an
            // intensity-weighted observed IM (the single-point variant Skyline
            // already uses elsewhere in the constructor).
            var withMidpoint = ti.InterpolateTime(1.5f);
            Assert.AreEqual(3, withMidpoint.NumPoints);
            Assert.IsNotNull(withMidpoint.ObservedIonMobilities);
            Assert.AreEqual(3, withMidpoint.ObservedIonMobilities.Count);
            Assert.AreEqual(1.0f, withMidpoint.ObservedIonMobilities[0]);
            Assert.AreEqual(2.0f, withMidpoint.ObservedIonMobilities[2]);
            // Midpoint value falls between the bracketing values (the precise number
            // depends on the intensity-weighted formula in TimeIntensities, but it
            // must be in [1.0, 2.0]).
            float mid = withMidpoint.ObservedIonMobilities[1];
            Assert.IsTrue(mid >= 1.0f && mid <= 2.0f, $@"midpoint observed IM {mid} not bracketed");

            // A neighbor without an observed IM (0) contributes nothing, rather than pulling
            // the new point toward 0.
            var withGap = new TimeIntensities(times, intensities, null, null, new[] { 0f, 2.0f });
            Assert.AreEqual(2.0f, withGap.InterpolateTime(1.5f).ObservedIonMobilities[1], .0001);

            // Observed CCS gets the same treatment
            var withCcs = new TimeIntensities(times, intensities, null, null, observedIms, new[] { 0f, 330f });
            var withCcsMidpoint = withCcs.InterpolateTime(1.5f).ObservedCcs;
            AssertFloatsEqual(new[] { 0f, 330f, 330f }, withCcsMidpoint);
        }

        [TestMethod]
        public void TestTimeIntensitiesInterpolateTime()
        {
            var timeIntensities = new TimeIntensities(new[] {1f, 2f}, new[] {15f, 25f}, new[] {5, -5f}, new[] {1, 2});

            var timeIntensities2 = timeIntensities.InterpolateTime(1.5f);
            Assert.AreEqual(3, timeIntensities2.NumPoints);
            Assert.AreEqual(1.5f, timeIntensities2.Times[1]);
            Assert.AreEqual(20f, timeIntensities2.Intensities[1]);
            Assert.AreEqual(-1.25f, timeIntensities2.MassErrors[1]);

            var timeIntensities3 = timeIntensities.InterpolateTime(1.25f);
            Assert.AreEqual(3, timeIntensities3.NumPoints);
            Assert.AreEqual(1.25f, timeIntensities3.Times[1]);
            Assert.AreEqual(17.5, timeIntensities3.Intensities[1]);
            Assert.AreEqual((float) (10.0/7), timeIntensities3.MassErrors[1]);
            Assert.AreEqual(1, timeIntensities3.ScanIds[1]);

            var timeIntensities4 = timeIntensities.InterpolateTime(1.75f);
            Assert.AreEqual(3, timeIntensities4.NumPoints);
            Assert.AreEqual(1.75f, timeIntensities4.Times[1]);
            Assert.AreEqual(22.5f, timeIntensities4.Intensities[1]);
            Assert.AreEqual((float) (-10.0 / 3), timeIntensities4.MassErrors[1]);
            Assert.AreEqual(2, timeIntensities4.ScanIds[1]);

            var timeIntensities5 = timeIntensities.InterpolateTime(1.00001f);
            Assert.AreEqual(1.00001f, timeIntensities5.Times[1]);
            Assert.AreEqual(15f, timeIntensities5.Intensities[1], .01);
            Assert.AreEqual(5f, timeIntensities5.MassErrors[1], .01);

            var timeIntensities6 = timeIntensities.InterpolateTime(1.99999f);
            Assert.AreEqual(1.99999f, timeIntensities6.Times[1]);
            Assert.AreEqual(25f, timeIntensities6.Intensities[1], .01);
            Assert.AreEqual(-5f, timeIntensities6.MassErrors[1], .01);

            var timeIntensities7 = timeIntensities.InterpolateTime(-1f);
            Assert.AreEqual(-1f, timeIntensities7.Times[0]);
            Assert.AreEqual(15f, timeIntensities7.Intensities[0]);
            Assert.AreEqual(5f, timeIntensities7.MassErrors[0]);
            Assert.AreEqual(1, timeIntensities7.ScanIds[0]);

            var timeIntensities8 = timeIntensities.InterpolateTime(4f);
            Assert.AreEqual(4f, timeIntensities8.Times[2]);
            Assert.AreEqual(25f, timeIntensities8.Intensities[2]);
            Assert.AreEqual(-5f, timeIntensities8.MassErrors[2]);
            Assert.AreEqual(2, timeIntensities8.ScanIds[2]);
        }

        [TestMethod]
        public void TestTrackedObservedIonMobilityUnits()
        {
            // Observed IM is extracted only for units that are ion mobility. FAIMS and Waters SONAR
            // are not, so false.
            Assert.IsTrue(RawTimeIntensities.IsTrackedObservedIonMobilityUnit(eIonMobilityUnits.inverse_K0_Vsec_per_cm2));
            Assert.IsTrue(RawTimeIntensities.IsTrackedObservedIonMobilityUnit(eIonMobilityUnits.drift_time_msec));
            Assert.IsFalse(RawTimeIntensities.IsTrackedObservedIonMobilityUnit(eIonMobilityUnits.compensation_V));
            Assert.IsFalse(RawTimeIntensities.IsTrackedObservedIonMobilityUnit(eIonMobilityUnits.waters_sonar));
            Assert.IsFalse(RawTimeIntensities.IsTrackedObservedIonMobilityUnit(eIonMobilityUnits.none));
            Assert.IsFalse(RawTimeIntensities.IsTrackedObservedIonMobilityUnit(eIonMobilityUnits.unknown));
        }

        [TestMethod]
        public void TestRawTimeIntensitiesDropsObservedIonMobility()
        {
            // Per-point observed IM and CCS exist only in memory during extraction; the cache keeps
            // just each peak's errors, so the chromatogram points read back without them.
            var ti = new TimeIntensities(new[] { 0f, 1f }, new[] { 10f, 20f }, null, null,
                new[] { 1.1f, 1.2f }, new[] { 300f, 310f });
            var raw = new RawTimeIntensities(new[] { ti }, null);

            var decoded = RawTimeIntensities.FromChromatogramGroupData(raw.ToChromatogramGroupData());
            CollectionAssert.AreEqual(ti.Intensities.ToArray(), decoded.TransitionTimeIntensities[0].Intensities.ToArray());
            Assert.IsNull(decoded.TransitionTimeIntensities[0].ObservedIonMobilities);
            Assert.IsNull(decoded.TransitionTimeIntensities[0].ObservedCcs);
        }

        [TestMethod]
        public void TestApexObservedIonMobilityOfValid()
        {
            // Observed IM for a peak is read at the apex - but at the highest-intensity scan
            // that carries a VALID observed IM, so a gap (0/NaN) at the literal max-intensity
            // scan can't suppress an otherwise-measurable value.
            var intensities = new[] { 10f, 30f, 100f, 90f, 5f }; // apex at index 2, runner-up index 3

            // Apex scan (index 2) has a valid IM -> read it directly.
            var imAllValid = new[] { 4.1f, 4.2f, 4.3f, 4.4f, 4.5f };
            Assert.AreEqual(4.3f, ChromPeak.ApexObservedIonMobility(intensities, imAllValid, 0, 4));

            // Apex scan is a gap (0): fall back to the next-highest-intensity valid scan
            // (index 3), not to null and not to a weaker valid scan.
            var imGapAtMax = new[] { 4.1f, 4.2f, 0f, 4.4f, 4.5f };
            Assert.AreEqual(4.4f, ChromPeak.ApexObservedIonMobility(intensities, imGapAtMax, 0, 4));

            // Apex scan is NaN: same fallback to the strongest valid scan.
            var imNanAtMax = new[] { 4.1f, 4.2f, float.NaN, 4.4f, 4.5f };
            Assert.AreEqual(4.4f, ChromPeak.ApexObservedIonMobility(intensities, imNanAtMax, 0, 4));

            // No valid IM anywhere in the window -> null (don't fabricate a value).
            var imNone = new[] { 0f, 0f, float.NaN, 0f, 0f };
            Assert.IsNull(ChromPeak.ApexObservedIonMobility(intensities, imNone, 0, 4));

            // No signal anywhere in the window -> null, even where the scans carry an IM
            // (interpolation copies a neighbor's IM onto the zero-intensity points it fills in).
            var zeroIntensities = new[] { 0f, 0f, 0f, 0f, 0f };
            Assert.IsNull(ChromPeak.ApexObservedIonMobility(zeroIntensities, imAllValid, 0, 4));

            // Windowing: a stronger valid scan outside [startIndex, endIndex] is ignored.
            // Restricted to indices 0..1, the apex-of-valid is index 1 (30), not index 2 (100).
            Assert.AreEqual(4.2f, ChromPeak.ApexObservedIonMobility(intensities, imAllValid, 0, 1));

            // Peaks integrated without background subtraction (e.g. DDA fragments, triggered
            // acquisition) report the same apex-of-valid observed IM.
            var times = new[] { 1f, 2f, 3f, 4f, 5f };
            var filter = IonMobilityFilter.GetIonMobilityFilter(4.0, eIonMobilityUnits.drift_time_msec, 0.5, 300.0);
            var timeIntensities = new TimeIntensities(times, intensities, null, null, imGapAtMax);
            var peak = ChromPeak.IntegrateWithoutBackground(timeIntensities, 1f, 5f, 0, null, filter);
            Assert.AreEqual(4.4f, peak.GetObservedIonMobility(filter).Value, 4.0 * 0.5e-4);
            Assert.AreEqual(10f, peak.ObservedIonMobilityErrorPercent.Value, 1e-5);
            Assert.IsNull(peak.GetObservedCcs(filter));
            Assert.IsNull(ChromPeak.IntegrateWithoutBackground(new TimeIntensities(times, intensities), 1f, 5f, 0, null, filter)
                .ObservedIonMobilityErrorPercent);
            // Without the chromatogram's filter there is nothing to store the error against
            Assert.IsNull(ChromPeak.IntegrateWithoutBackground(timeIntensities, 1f, 5f, 0, null)
                .ObservedIonMobilityErrorPercent);

            // The observed CCS is the one converted from the apex point's IM
            var withCcs = timeIntensities.ChangeObservedCcs(new[] { 301f, 302f, 0f, 304f, 305f });
            var peakWithCcs = ChromPeak.IntegrateWithoutBackground(withCcs, 1f, 5f, 0, null, filter);
            Assert.AreEqual(4.4f, peakWithCcs.GetObservedIonMobility(filter).Value, 4.0 * 0.5e-4);
            Assert.AreEqual(304f, peakWithCcs.GetObservedCcs(filter).Value, 300 * 0.5e-4);
            Assert.AreEqual(302f, ChromPeak.IntegrateWithoutBackground(withCcs, 1f, 2f, 0, null, filter)
                .GetObservedCcs(filter).Value, 300 * 0.5e-4);
            // An apex point the conversion gave no value has no CCS, rather than a neighbor's
            var gapAtApex = timeIntensities.ChangeObservedCcs(new[] { 301f, 302f, 0f, 0f, 305f });
            Assert.IsNull(ChromPeak.IntegrateWithoutBackground(gapAtApex, 1f, 5f, 0, null, filter).ObservedCcsErrorPercent);
        }

        [TestMethod]
        public void TestInterpolatedTimeIntensitiesMixedGroupStreamRoundTrip()
        {
            // A chromatogram group can carry the has_mass_errors flag at the group level while some
            // transitions lack the array (e.g. after merging a cache that has the data with one that
            // doesn't). WriteToStream skips those transitions, so ReadFromStream must honor the
            // per-transition MissingMassErrors flag - otherwise it over-reads and corrupts every
            // transition after the gap. Observed IM is never written in this layout, which exists
            // only for compatibility with older Skyline versions.
            var times = new[] { 0f, 1f, 2f, 3f };
            int numPoints = times.Length;
            // Transitions 0 and 2 carry mass errors and observed IM; transition 1 carries neither.
            var ti0 = new TimeIntensities(times, new[] { 1f, 2f, 3f, 4f },
                new[] { 0.1f, 0.2f, 0.3f, 0.4f }, null, new[] { 1.1f, 1.2f, 1.3f, 1.4f });
            var ti1 = new TimeIntensities(times, new[] { 5f, 6f, 7f, 8f }, null, null);
            var ti2 = new TimeIntensities(times, new[] { 9f, 10f, 11f, 12f },
                new[] { 0.5f, 0.6f, 0.7f, 0.8f }, null, new[] { 2.1f, 2.2f, 2.3f, 2.4f });
            var group = new InterpolatedTimeIntensities(new[] { ti0, ti1, ti2 },
                new[] { ChromSource.fragment, ChromSource.fragment, ChromSource.fragment });

            var stream = new MemoryStream();
            group.WriteToStream(stream);
            stream.Position = 0;

            var header = new ChromGroupHeaderInfo(new SignedMz(500.0), 3, 0, 0, null, 0, 0, numPoints,
                ChromGroupHeaderInfo.FlagValues.has_mass_errors,
                null, null, null, eIonMobilityUnits.none);
            var t1Missing = new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0)
            {
                MissingMassErrors = true
            };
            var chromTransitions = new[]
            {
                new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0),
                t1Missing,
                new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0)
            };

            var result = InterpolatedTimeIntensities.ReadFromStream(stream, header, chromTransitions)
                .TransitionTimeIntensities;
            Assert.AreEqual(stream.Length, stream.Position);
            Assert.AreEqual(3, result.Count);
            // Transition 1's missing mass errors come back null...
            Assert.IsNull(result[1].MassErrors);
            // ...and transitions 0 and 2 round-trip intact (2 would be corrupt if 1 had consumed bytes).
            AssertFloatsEqual(ti0.MassErrors, result[0].MassErrors);
            AssertFloatsEqual(ti2.MassErrors, result[2].MassErrors);
            foreach (var timeIntensities in result)
                Assert.IsNull(timeIntensities.ObservedIonMobilities);

            // Skyline 3.6 (cache v11) wrote the same flags with a different layout: a zero-filled
            // mass-error slot for every transition, including those flagged MissingMassErrors.
            // Reading that layout by the flags alone would shift the scan IDs out of place.
            var scanIds = new int[3][];
            scanIds[(int)ChromSource.fragment] = new[] { 10, 11, 12, 13 };
            var legacyBytes = ChromatogramCache.TimeIntensitiesToBytes(times,
                new[] { ti0.Intensities.ToArray(), ti1.Intensities.ToArray(), ti2.Intensities.ToArray() },
                new[] { ToLegacyMassErrors(ti0.MassErrors), null, ToLegacyMassErrors(ti2.MassErrors) },
                scanIds);
            var legacyHeader = new ChromGroupHeaderInfo(new SignedMz(500.0), 3, 0, 0, null, 0, 0, numPoints,
                ChromGroupHeaderInfo.FlagValues.has_mass_errors | ChromGroupHeaderInfo.FlagValues.has_frag_scan_ids,
                null, null, null, eIonMobilityUnits.none);
            var t1MissingMassErrors = new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0)
            {
                MissingMassErrors = true
            };
            var legacyTransitions = new[]
            {
                new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0),
                t1MissingMassErrors,
                new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0)
            };
            var legacyGroup = InterpolatedTimeIntensities.ReadFromStream(new MemoryStream(legacyBytes),
                legacyHeader, legacyTransitions);
            var legacyResult = legacyGroup.TransitionTimeIntensities;
            AssertFloatsEqual(ti0.MassErrors, legacyResult[0].MassErrors);
            AssertFloatsEqual(ti2.MassErrors, legacyResult[2].MassErrors);
            foreach (var timeIntensities in legacyResult)
                AssertEx.AreEqualDeep(scanIds[(int)ChromSource.fragment], timeIntensities.ScanIds.ToArray());
            // Minimizing re-writes such a group, under the same flags, and older Skyline versions
            // read it with a mass-error slot per transition, so the rewrite must keep every slot.
            var rewritten = new MemoryStream();
            legacyGroup.WriteToStream(rewritten);
            AssertEx.AreEqualDeep(legacyBytes, rewritten.ToArray());

            // Older Skyline versions read this layout, so a group with observed IM must be written
            // without it, or they take it for the scan IDs that follow.
            var fragmentScanIds = scanIds[(int)ChromSource.fragment];
            var groupWithScanIds = new InterpolatedTimeIntensities(
                new[] { ti0.ChangeScanIds(fragmentScanIds), ti2.ChangeScanIds(fragmentScanIds) },
                new[] { ChromSource.fragment, ChromSource.fragment });
            var olderFormatStream = new MemoryStream();
            groupWithScanIds.WriteToStream(olderFormatStream);
            olderFormatStream.Position = 0;
            var olderFormatHeader = new ChromGroupHeaderInfo(new SignedMz(500.0), 2, 0, 0, null, 0, 0, numPoints,
                ChromGroupHeaderInfo.FlagValues.has_mass_errors | ChromGroupHeaderInfo.FlagValues.has_frag_scan_ids,
                null, null, null, eIonMobilityUnits.none);
            var olderFormatResult = InterpolatedTimeIntensities.ReadFromStream(olderFormatStream, olderFormatHeader,
                new[]
                {
                    new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0),
                    new ChromTransition(0, 0, 0, 0, ChromSource.fragment, 0)
                }).TransitionTimeIntensities;
            Assert.AreEqual(olderFormatStream.Length, olderFormatStream.Position);
            AssertFloatsEqual(ti2.MassErrors, olderFormatResult[1].MassErrors);
            foreach (var timeIntensities in olderFormatResult)
            {
                Assert.IsNull(timeIntensities.ObservedIonMobilities);
                AssertEx.AreEqualDeep(fragmentScanIds, timeIntensities.ScanIds.ToArray());
            }
        }

        private static short[] ToLegacyMassErrors(IEnumerable<float> massErrors)
        {
            return massErrors.Select(massError => ChromPeak.To10x(massError)).ToArray();
        }

        private static void AssertFloatsEqual(IReadOnlyList<float> expected, IReadOnlyList<float> actual, float delta = 1e-4f)
        {
            Assert.IsNotNull(actual);
            Assert.AreEqual(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
                Assert.AreEqual(expected[i], actual[i], delta);
        }

        // A vendor IM->CCS converter whose conversion result (or failure) a test controls
        private class FakeCcsConverter : IIonMobilityFunctionsProvider
        {
            private readonly Func<double> _ccs;

            public FakeCcsConverter(Func<double> ccs)
            {
                _ccs = ccs;
            }

            public bool ProvidesCollisionalCrossSectionConverter => true;
            public eIonMobilityUnits IonMobilityUnits => eIonMobilityUnits.inverse_K0_Vsec_per_cm2;
            public bool HasCombinedIonMobility => true;
            public IonMobilityValue IonMobilityFromCCS(double ccs, double mz, int charge, object obj) => IonMobilityValue.EMPTY;
            public double CCSFromIonMobility(IonMobilityValue im, double mz, int charge, object obj) => _ccs();
            public bool IsWatersSonarData => false;
            public Tuple<int, int> SonarMzToBinRange(double mz, double tolerance) => null;
            public bool IsValidDiaPasefPoint(int windowGroup, double im, double isoMzLow, double isoMzHigh) => true;
        }
    }
}
