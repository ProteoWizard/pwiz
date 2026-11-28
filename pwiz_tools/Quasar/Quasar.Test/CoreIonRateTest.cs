/*
 * Original author: Michael MacCoss <maccoss .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features;
using pwiz.Quasar.Features.Data;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Ion rates (2026-11-28): every scan has its own injection time, so traces are ion rates (ions
    /// per second) and each scan's exposure (its injection time in seconds) carries the ions it
    /// counted to the noise model. A peak sampled with a random injection time on every scan gives a
    /// rate trace whose fitted area (rate integrated over seconds) is unbiased, and whose fits weight each point by the
    /// counting variance of its own scan in rate units, (rate x s + 1) / s^2; without injection
    /// times nothing changes. Scans are 1.2 s apart, the peak about 4 scans wide at half height.
    /// </summary>
    [TestClass]
    public class CoreIonRateTest
    {
        private const double CYCLE_MINUTES = 0.02;
        private const int SCAN_COUNT = 60;

        /// <summary>Alpha of the Orbitrap Astral's Astral analyzer (Hsu et al. 2025, Table 1).</summary>
        private const double ALPHA = 1.53;

        private const double FRAGMENT_MZ = 500.25;
        private static readonly EmgShape PEAK = new EmgShape(0.0, 0.03, 0.015).WithModeAt(20.6);
        private static readonly NoiseModel COUNTS = new NoiseModel(1.0, 1.0);

        [TestMethod]
        public void TestIonRatesWithRandomInjectionTimes()
        {
            var rt = Enumerable.Range(0, SCAN_COUNT).Select(i => 20.0 + i * CYCLE_MINUTES).ToArray();
            var settings = new WindowClusterSettings(new EmgShapePrior(PEAK.Sigma, PEAK.Tau), COUNTS, CYCLE_MINUTES);
            var segment = new WindowClusterer(settings).Segment(PEAK, rt);
            RandomInjectionTimesGiveUnbiasedAreas(rt, segment, settings);
            FitsWeighEachScanByItsExposure(rt, segment);
            PooledFitWeighsEachScanByItsExposure(rt, segment);
            WithoutInjectionTimesNothingChanges(rt, segment);
        }

        /// <summary>
        /// 400 runs of one fragment of 200,000 ions, each scan with a random injection time from 1 to
        /// 20 ms (so 40 to 800 ions at the apex), counted with Poisson noise and converted the way the
        /// pipeline converts them. The rate trace is the counts over the exposures, its fitted area x
        /// 60 is the fragment's ions within 2% (the template's segment fit, with its non-negative
        /// baseline, was 0.6% low in a 1,000-run prototype), and the weighted residuals have about unit
        /// variance. A model blind to the exposures misjudges the variance by orders of magnitude, and
        /// the same counts kept per scan, as Quasar did before, carry each scan's injection time: their
        /// areas scatter ten times more (36% against 3% in the prototype).
        /// </summary>
        private static void RandomInjectionTimesGiveUnbiasedAreas(double[] rt, (int Start, int End) segment,
            WindowClusterSettings settings)
        {
            const double area = 200000.0;
            const int runs = 400;
            var random = new Random(11);
            var traceSettings = new TraceBuilderSettings { GapTolerance = SCAN_COUNT, MinScans = 1, IntensityFloorQuantile = 0.0 };
            int freedom = segment.End - segment.Start + 1 - 3;
            var areas = new List<double>();
            var perScanAreas = new List<double>();
            var chiSquares = new List<double>();
            var blindChiSquares = new List<double>();
            for (int run = 0; run < runs; run++)
            {
                var exposure = rt.Select(_ => 0.001 * Math.Pow(20.0, random.NextDouble())).ToArray();
                var counts = rt.Select((t, i) => (double)SyntheticCounts.Poisson(random,
                    area / ClusterMember.SECONDS_PER_MINUTE * PEAK.Density(t) * exposure[i])).ToArray();
                var scans = Scans(rt, i => counts[i] * ALPHA / exposure[i], IonCalibration.Conversion, exposure);
                var trace = TraceBuilder.Build(scans, traceSettings).Single();
                var rates = trace.Dense();
                for (int i = 0; i < SCAN_COUNT; i++)
                    Assert.AreEqual(counts[i] / exposure[i], rates[i], 1e-9 * Math.Max(1.0, rates[i]), @"rate at scan " + i);

                // The clusterer of a window with these exposures fits with them.
                var noise = new WindowClusterer(settings, scans.Select(s => s.Exposure).ToArray()).Noise;
                var fit = TemplateFit.Fit(rt, rates, segment.Start, segment.End, new[] { PEAK }, noise);
                areas.Add(fit.Amplitudes[0] * ClusterMember.SECONDS_PER_MINUTE);
                chiSquares.Add(fit.ChiSquare / freedom);
                blindChiSquares.Add(TemplateFit.Fit(rt, rates, segment.Start, segment.End, new[] { PEAK }, COUNTS).ChiSquare / freedom);
                perScanAreas.Add(TemplateFit.Fit(rt, counts, segment.Start, segment.End, new[] { PEAK }, COUNTS).Amplitudes[0]);
            }

            Assert.AreEqual(area, areas.Average(), 0.02 * area);
            Assert.AreEqual(1.0, chiSquares.Average(), 0.2);
            Assert.IsTrue(blindChiSquares.Average() > 100.0, @"blind chi-square per degree of freedom " + blindChiSquares.Average());
            Assert.IsTrue(RelativeSd(perScanAreas) > 5.0 * RelativeSd(areas),
                @"per-scan " + RelativeSd(perScanAreas) + @", rates " + RelativeSd(areas));
        }

        /// <summary>
        /// Each point's weight is the counting variance of its own scan, (rate x s + 1) / s^2: a point
        /// whose scan counted for a nanosecond carries no weight, whatever its value, while the same
        /// point counted for its scan's injection time (1 to 20 ms) dominates the chi-square; and an
        /// exposure of c on every scan is the model without exposures with c^-1 per ion and c^-2
        /// baseline.
        /// </summary>
        private static void FitsWeighEachScanByItsExposure(double[] rt, (int Start, int End) segment)
        {
            var random = new Random(3);
            var exposure = rt.Select(_ => 0.001 * Math.Pow(20.0, random.NextDouble())).ToArray();
            var rates = rt.Select((t, i) => SyntheticCounts.Poisson(random,
                3000.0 * PEAK.Density(t) * exposure[i]) / exposure[i]).ToArray();
            int spike = segment.End - 1;
            var spiked = (double[])rates.Clone();
            spiked[spike] += 1e6;

            var blind = (double[])exposure.Clone();
            blind[spike] = 1e-9;
            var clean = TemplateFit.Fit(rt, rates, segment.Start, segment.End, new[] { PEAK }, COUNTS.WithExposure(blind));
            var ignored = TemplateFit.Fit(rt, spiked, segment.Start, segment.End, new[] { PEAK }, COUNTS.WithExposure(blind));
            Assert.AreEqual(clean.Amplitudes[0], ignored.Amplitudes[0], 1e-6 * clean.Amplitudes[0]);
            var weighed = TemplateFit.Fit(rt, spiked, segment.Start, segment.End, new[] { PEAK }, COUNTS.WithExposure(exposure));
            var cleanWeighed = TemplateFit.Fit(rt, rates, segment.Start, segment.End, new[] { PEAK }, COUNTS.WithExposure(exposure));
            Assert.IsTrue(weighed.ChiSquare > 100.0 * cleanWeighed.ChiSquare, @"the spike counted for its scan's exposure");

            foreach (double c in new[] { 0.004, 0.25, 3.0 })
            {
                var constant = TemplateFit.Fit(rt, rates, segment.Start, segment.End, new[] { PEAK },
                    COUNTS.WithExposure(rt.Select(_ => c).ToArray()));
                var scaled = TemplateFit.Fit(rt, rates, segment.Start, segment.End, new[] { PEAK }, new NoiseModel(1.0 / c, 1.0 / (c * c)));
                Assert.AreEqual(scaled.Amplitudes[0], constant.Amplitudes[0], 1e-9 * scaled.Amplitudes[0], @"exposure " + c);
                Assert.AreEqual(scaled.ChiSquare, constant.ChiSquare, 1e-9 * scaled.ChiSquare, @"exposure " + c);
            }
        }

        /// <summary>
        /// The pooled template fit weighs every trace's points by their scans' exposures, in its first
        /// pass and in its reweighting: an interference spike on a scan that counted for a nanosecond
        /// leaves the shape as it is without the spike; counted for its injection time, it moves it.
        /// </summary>
        private static void PooledFitWeighsEachScanByItsExposure(double[] rt, (int Start, int End) segment)
        {
            var random = new Random(7);
            var exposure = rt.Select(_ => 0.001 * Math.Pow(20.0, random.NextDouble())).ToArray();
            var traces = new[] { 300000.0, 200000.0, 120000.0 }.Select(area => rt.Select((t, i) =>
                SyntheticCounts.Poisson(random, area / ClusterMember.SECONDS_PER_MINUTE * PEAK.Density(t) * exposure[i]) /
                exposure[i]).ToArray()).ToList();
            int spike = segment.End - 2;
            var spiked = traces.Select(t => (double[])t.Clone()).ToList();
            spiked[1][spike] += 50.0 * spiked[1].Max();

            var blind = (double[])exposure.Clone();
            blind[spike] = 1e-9;
            var clean = PooledEmgFit.Fit(rt, traces, segment.Start, segment.End, COUNTS.WithExposure(blind), null, PEAK);
            var ignored = PooledEmgFit.Fit(rt, spiked, segment.Start, segment.End, COUNTS.WithExposure(blind), null, PEAK);
            Assert.IsNotNull(clean);
            Assert.IsNotNull(ignored);
            Assert.AreEqual(clean.Shape.Mode, ignored.Shape.Mode, 1e-6);
            Assert.AreEqual(clean.Shape.Sigma, ignored.Shape.Sigma, 1e-6 * clean.Shape.Sigma);
            Assert.AreEqual(clean.Shape.Tau, ignored.Shape.Tau, 1e-6 * clean.Shape.Tau);

            var counted = PooledEmgFit.Fit(rt, spiked, segment.Start, segment.End, COUNTS.WithExposure(exposure), null, PEAK);
            var cleanCounted = PooledEmgFit.Fit(rt, traces, segment.Start, segment.End, COUNTS.WithExposure(exposure), null, PEAK);
            Assert.IsNotNull(counted);
            Assert.IsNotNull(cleanCounted);
            Assert.IsTrue(Math.Abs(counted.Shape.Mode - cleanCounted.Shape.Mode) > 1e-4 ||
                          Math.Abs(counted.Shape.Tau - cleanCounted.Shape.Tau) > 0.01 * cleanCounted.Shape.Tau,
                counted.Shape + @" against " + cleanCounted.Shape);
        }

        /// <summary>
        /// A scan without an injection time keeps today's behavior exactly: its intensities are the
        /// trace's values and its exposure is 1 s, which the noise model reads as no exposure at all.
        /// </summary>
        private static void WithoutInjectionTimesNothingChanges(double[] rt, (int Start, int End) segment)
        {
            var random = new Random(5);
            var intensities = rt.Select(t => (double)SyntheticCounts.Poisson(random, 50.0 * PEAK.Density(t) + 3.0)).ToArray();
            var scans = Scans(rt, i => intensities[i], (_, alpha) => IonCalibration.Conversion(float.NaN, alpha),
                rt.Select(_ => double.NaN).ToArray());
            foreach (var scan in scans)
            {
                Assert.AreEqual(1.0, scan.RatePerIntensity);
                Assert.AreEqual(1.0, scan.Exposure);
            }

            var traceSettings = new TraceBuilderSettings { GapTolerance = SCAN_COUNT, MinScans = 1, IntensityFloorQuantile = 0.0 };
            var values = TraceBuilder.Build(scans, traceSettings).Single().Dense();
            CollectionAssert.AreEqual(intensities, values);

            var ones = COUNTS.WithExposure(scans.Select(s => s.Exposure).ToArray());
            var without = TemplateFit.Fit(rt, values, segment.Start, segment.End, new[] { PEAK }, COUNTS);
            var withOnes = TemplateFit.Fit(rt, values, segment.Start, segment.End, new[] { PEAK }, ones);
            CollectionAssert.AreEqual(without.Amplitudes, withOnes.Amplitudes);
            CollectionAssert.AreEqual(without.Fitted, withOnes.Fitted);
            Assert.AreEqual(without.ChiSquare, withOnes.ChiSquare);
            Assert.AreEqual(without.DeltaChiSquare[0], withOnes.DeltaChiSquare[0]);

            var traces = new[] { values, values.Select(v => 0.5 * v).ToArray() };
            var pooled = PooledEmgFit.Fit(rt, traces, segment.Start, segment.End, COUNTS, null, PEAK);
            var pooledOnes = PooledEmgFit.Fit(rt, traces, segment.Start, segment.End, ones, null, PEAK);
            Assert.IsNotNull(pooled);
            Assert.IsNotNull(pooledOnes);
            Assert.AreEqual(pooled.Shape.Mu, pooledOnes.Shape.Mu);
            Assert.AreEqual(pooled.Shape.Sigma, pooledOnes.Shape.Sigma);
            Assert.AreEqual(pooled.Shape.Tau, pooledOnes.Shape.Tau);
            Assert.AreEqual(pooled.ChiSquare, pooledOnes.ChiSquare);
        }

        /// <summary>
        /// One scan per time in <paramref name="rt"/>, each holding one centroid at
        /// <see cref="FRAGMENT_MZ"/> of the intensity <paramref name="intensityOf"/> gives (none when it
        /// is zero), with the conversion <paramref name="conversion"/> makes of its injection time,
        /// <paramref name="exposure"/> (s) x 1000, on the Astral.
        /// </summary>
        private static List<WindowScan> Scans(double[] rt, Func<int, double> intensityOf,
            Func<float, double, (double RatePerIntensity, double Exposure)> conversion, double[] exposure)
        {
            return rt.Select((t, i) =>
            {
                var (ratePerIntensity, scanExposure) = conversion((float)(exposure[i] * 1000.0), ALPHA);
                double intensity = intensityOf(i);
                var mzs = intensity > 0.0 ? new[] { FRAGMENT_MZ } : Array.Empty<double>();
                var intensities = intensity > 0.0 ? new[] { intensity } : Array.Empty<double>();
                return new WindowScan(t, ratePerIntensity, scanExposure, mzs, intensities, Array.Empty<IsotopeEnvelope>());
            }).ToList();
        }

        private static double RelativeSd(List<double> values)
        {
            double mean = values.Average();
            return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1)) / mean;
        }
    }
}
