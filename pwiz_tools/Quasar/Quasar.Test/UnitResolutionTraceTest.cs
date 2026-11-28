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
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Stage 1 on unit-resolution data: centroids linked within an absolute m/z tolerance, and a
    /// trace made an anchor only when it changes over time and forms a peak (spec, Unit resolution
    /// data): a one-scan spike, a bump on smooth background and a weak blip with empty flanks do not.
    /// </summary>
    [TestClass]
    public class UnitResolutionTraceTest
    {
        /// <summary>A Gaussian of this FWHM (scans), sampled at whole scans, puts about half its height on each neighbor of the apex.</summary>
        private const double WIDTH_SCANS = 1.9;

        /// <summary>The time between scans of one window, in minutes.</summary>
        private const double CYCLE_MINUTES = 0.075;

        [TestMethod]
        public void TestElutionPeaks()
        {
            var settings = new ElutionPeakSettings(WIDTH_SCANS);
            const double floor = 10.0;

            Assert.IsTrue(ElutionPeaks.HasSignalPeak(Peak(30, 15, 1000.0, 0.0), settings, floor),
                "a peak on empty flanks");
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(Peak(30, 15, 1000.0, 50.0), settings, floor),
                "a peak on low background");

            var spike = new double[30];
            spike[15] = 1000.0;
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(spike, settings, floor), "a one-scan spike");

            // Kronik's 2 of 3: a peak that missed the scan after its apex still counts, unless both
            // neighbors are required.
            var missedScan = Peak(30, 15, 1000.0, 0.0);
            missedScan[16] = 0.0;
            Assert.IsTrue(ElutionPeaks.HasSignalPeak(missedScan, settings, floor), "a peak with one scan missed");
            var bothNeighbors = new ElutionPeakSettings(WIDTH_SCANS) { MinNeighbors = 2 };
            Assert.IsFalse(ElutionPeaks.HasSignalPeak(missedScan, bothNeighbors, floor),
                "a peak with one scan missed, both neighbors required");

            Assert.IsFalse(ElutionPeaks.HasSignalPeak(Peak(30, 15, 100.0, 500.0), settings, floor),
                "a bump of 20% on smooth background");

            Assert.IsFalse(ElutionPeaks.HasSignalPeak(Peak(30, 15, 20.0, 0.0), settings, floor),
                "a blip under three times the floor");
        }

        [TestMethod]
        public void TestUnitResolutionLinking()
        {
            const int scanCount = 30;
            var peaks = Enumerable.Range(0, scanCount).Select(_ => new List<(double Mz, double Intensity)>()).ToArray();
            var shape = Peak(scanCount, 15, 1000.0, 0.0);
            var rng = new Random(7);
            for (int s = 0; s < scanCount; s++)
            {
                // A fragment eluting around scan 15, its centroid moving 0.08 m/z from scan to scan:
                // one trace at 0.2 m/z, broken into short pieces at 10 ppm.
                if (shape[s] > 1.0)
                    peaks[s].Add((600.0 + 0.08 * (rng.NextDouble() - 0.5) * 2.0, shape[s]));
                // Steady background in another bin: a trace, but no peak.
                peaks[s].Add((700.0 + 0.05 * (rng.NextDouble() - 0.5) * 2.0, 400.0 + 20.0 * rng.NextDouble()));
            }

            // An ion trap fills to its AGC target, so every scan has its own injection time; the
            // traces are rates and the elution test does not see it.
            var scans = peaks.Select((p, s) =>
            {
                var sorted = p.OrderBy(x => x.Mz).ToArray();
                return new WindowScan(s * CYCLE_MINUTES, 1.0, 0.01 * (1 + s % 5), sorted.Select(x => x.Mz).ToArray(),
                    sorted.Select(x => x.Intensity).ToArray(), Array.Empty<IsotopeEnvelope>());
            }).ToList();

            var unit = new TraceBuilderSettings
            {
                MzTolerance = 0.2,
                IntensityFloorQuantile = 0.0,
                ElutionPeaks = new ElutionPeakSettings(WIDTH_SCANS)
            };
            var traces = TraceBuilder.Build(scans, unit);
            Assert.AreEqual(2, traces.Count);
            var fragment = traces.Single(t => t.Mz < 650.0);
            var background = traces.Single(t => t.Mz > 650.0);
            Assert.IsTrue(fragment.IsAnchor);
            Assert.IsFalse(background.IsAnchor);
            Assert.AreEqual(600.0, fragment.Mz, 0.08);

            var hram = new TraceBuilderSettings { IntensityFloorQuantile = 0.0 };
            Assert.IsTrue(TraceBuilder.Build(scans, hram).Count(t => t.Mz < 650.0) != 1,
                "at 10 ppm the moving centroid does not link into one trace");
            Assert.IsFalse(TraceBuilder.Build(scans, hram).Any(t => t.IsAnchor), "no envelopes, no elution test: no anchors");
        }

        /// <summary>A Gaussian of FWHM <see cref="WIDTH_SCANS"/> and the given height at <paramref name="apex"/>, on a flat baseline.</summary>
        private static double[] Peak(int length, int apex, double height, double baseline)
        {
            double sigma = WIDTH_SCANS / 2.3548;
            return Enumerable.Range(0, length)
                .Select(i => baseline + height * Math.Exp(-0.5 * Math.Pow((i - apex) / sigma, 2)))
                .ToArray();
        }
    }
}
