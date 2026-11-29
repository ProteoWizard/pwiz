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
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;
using pwiz.Quasar.Core.Output;
using pwiz.Quasar.Core.Traces;
using pwiz.Quasar.Features;
using pwiz.Quasar.Features.Data;
using pwiz.Quasar.IO;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The pipeline's own steps, each on known inputs: the run's peak shape (spec 2a), the
    /// half-height width and median it is measured with, a trace's maximum, the MS1 traces for
    /// the precursor tiers, a cluster's boundaries and its pseudo-spectrum (spec 3e and 4).
    /// </summary>
    [TestClass]
    public class PipelineHelpersTest
    {
        private const double CYCLE_MINUTES = 0.02;
        private static readonly EmgShape SHAPE = new EmgShape(0.0, 0.03, 0.015).WithModeAt(10.6);

        [TestMethod]
        public void TestPipelineHelpers()
        {
            MedianOfOddEvenAndNoValues();
            MaxValueOfATrace();
            HalfHeightWidthOfPeaks();
            Ms1TracesKeepThePrecursorRange();
            PseudoSpectrumCarriesTheCluster();
            GroupSpectrumIsTheUnionOfItsParts();
            BoundariesFromTheMembersOrTheTemplate();
        }

        /// <summary>
        /// The run's shape at unit resolution: the median half-height width of the traces of the
        /// sampled windows only, and the median scan spacing; with no peak to measure, 4 scans;
        /// with no scan spacing, an error.
        /// </summary>
        [TestMethod]
        public void TestMeasureRunShape()
        {
            WidthFromTheSampledWindowsOnly();
            NoPeakFallsBackToFourScans();
            TooFewScansIsAnError();
        }

        private static void MedianOfOddEvenAndNoValues()
        {
            Assert.AreEqual(2.0, QuasarPipeline.Median(new List<double> { 3.0, 1.0, 2.0 }));
            Assert.AreEqual(2.5, QuasarPipeline.Median(new List<double> { 4.0, 1.0, 3.0, 2.0 }));
            Assert.AreEqual(5.0, QuasarPipeline.Median(new List<double> { 5.0 }));
            Assert.IsTrue(double.IsNaN(QuasarPipeline.Median(new List<double>())));

            // It sorts the list it is given.
            var values = new List<double> { 3.0, 1.0, 2.0 };
            QuasarPipeline.Median(values);
            CollectionAssert.AreEqual(new[] { 1.0, 2.0, 3.0 }, values);
        }

        private static void MaxValueOfATrace()
        {
            Assert.AreEqual(5.0, QuasarPipeline.MaxValue(new Trace(0, false, 500.0, 0, 10, 3, new[] { 1.0, 5.0, 2.0 })));
            Assert.AreEqual(7.0, QuasarPipeline.MaxValue(new Trace(1, false, 500.0, 0, new[] { 0.0, 7.0, 0.0, 6.0 })));
            Assert.AreEqual(0.0, QuasarPipeline.MaxValue(new Trace(2, false, 500.0, 0, new double[10])));
        }

        private static void HalfHeightWidthOfPeaks()
        {
            var rt = Enumerable.Range(0, 7).Select(i => (double)i).ToArray();

            // Half height on samples: from 2 to 4. Between samples: interpolated, 1.5 to 4.5.
            Assert.AreEqual(2.0, QuasarPipeline.HalfHeightWidth(rt, new[] { 0.0, 1.0, 2.0, 4.0, 2.0, 1.0, 0.0 }), 1e-12);
            Assert.AreEqual(3.0, QuasarPipeline.HalfHeightWidth(rt, new[] { 0.0, 1.0, 3.0, 4.0, 3.0, 1.0, 0.0 }), 1e-12);

            // Uneven times: crossings at 1.5 and 6 (halfway to the next scan, 2 units on).
            var uneven = new[] { 0.0, 1.0, 2.0, 3.0, 4.0, 5.0, 7.0 };
            Assert.AreEqual(4.5, QuasarPipeline.HalfHeightWidth(uneven, new[] { 0.0, 1.0, 3.0, 4.0, 3.0, 3.0, 1.0 }), 1e-12);

            // The highest peak is measured, not the first.
            var two = Enumerable.Range(0, 12).Select(i => (double)i).ToArray();
            Assert.AreEqual(3.0, QuasarPipeline.HalfHeightWidth(two,
                new[] { 0.0, 1.0, 2.0, 1.0, 0.0, 0.0, 1.0, 3.0, 4.0, 3.0, 1.0, 0.0 }), 1e-12);

            // A Gaussian sampled finely: 2.3548 sigma.
            var fine = Enumerable.Range(0, 201).Select(i => i * 0.05).ToArray();
            var gaussian = fine.Select(t => Math.Exp(-0.5 * (t - 5.0) * (t - 5.0))).ToArray();
            Assert.AreEqual(2.3548, QuasarPipeline.HalfHeightWidth(fine, gaussian), 1e-3);

            // Not measurable: fewer than 5 points with signal, or a half-height crossing past either end.
            Assert.IsTrue(double.IsNaN(QuasarPipeline.HalfHeightWidth(rt, new[] { 0.0, 0.0, 1.0, 4.0, 1.0, 1.0, 0.0 })));
            Assert.IsTrue(double.IsNaN(QuasarPipeline.HalfHeightWidth(rt, new[] { 4.0, 3.0, 2.0, 1.0, 1.0, 0.5, 0.0 })));
            Assert.IsTrue(double.IsNaN(QuasarPipeline.HalfHeightWidth(rt, new[] { 0.0, 0.5, 1.0, 1.0, 2.0, 3.0, 4.0 })));
        }

        private static void Ms1TracesKeepThePrecursorRange()
        {
            // Window [460, 480]: MS1 peaks from 2 isotopes (doubly charged) below it to 1 above.
            const double low = 460.0;
            const double high = 480.0;
            var (from, to) = PrecursorFinder.Ms1Range(low, high);
            Assert.AreEqual(low - 2 * PrecursorFinder.ISOTOPE_SPACING / 2 - 0.01, from, 1e-12);
            Assert.AreEqual(high + PrecursorFinder.ISOTOPE_SPACING / 2 + 0.01, to, 1e-12);
            var mzs = new[] { from - 0.005, from + 0.005, 470.0, to - 0.005, to + 0.005 };
            var scans = Enumerable.Range(0, 6).Select(i => new WindowScan(10.0 + i * CYCLE_MINUTES, 0.5, 0.01 * (i + 1), mzs,
                mzs.Select(_ => 100.0 + i).ToArray(), Array.Empty<IsotopeEnvelope>())).ToList();
            var traces = QuasarPipeline.Ms1Traces(scans, low, high, new TraceBuilderSettings { IntensityFloorQuantile = 0.0 })
                .OrderBy(t => t.Mz).ToList();
            Assert.AreEqual(3, traces.Count);
            var expected = new[] { from + 0.005, 470.0, to - 0.005 };
            for (int i = 0; i < expected.Length; i++)
            {
                var trace = traces[i];
                Assert.AreEqual(expected[i], trace.Mz, 1e-9);
                Assert.IsFalse(trace.IsAnchor);
                Assert.AreEqual(scans.Count, trace.ScanCount);
                // In ion rates: intensity times the scan's rate per intensity, whatever its exposure.
                CollectionAssert.AreEqual(Enumerable.Range(0, 6).Select(s => (100.0 + s) * 0.5).ToArray(), trace.Dense());
            }

            // The scans themselves are not changed.
            Assert.AreEqual(5, scans[0].Mzs.Length);
        }

        private static void PseudoSpectrumCarriesTheCluster()
        {
            const double precursorMz = 610.3;
            var anchor = new Trace(0, true, 300.15, 1, new double[20]);
            var centroid = new Trace(1, false, 400.2, 0, new double[20]);
            var unfragmented = new Trace(2, true, (precursorMz - TraceBuilder.PROTON) * 2 + TraceBuilder.PROTON, 2, new double[20]);
            var members = new[]
            {
                new ClusterMember(anchor, 50.0, 30.0, 1.0),
                new ClusterMember(centroid, 30.0, 12.0, 0.5),
                new ClusterMember(unfragmented, 10.0, 8.0, 1.0)
            };
            var cluster = new Cluster(new ElutionTemplate(7, SHAPE, new[] { 0, 2 }, TemplateSource.anchors), members,
                ClusterRejection.none);
            var window = new WindowScans(4, 610.0, 10.0, 12.0, Array.Empty<SpectrumData>());
            var bounds = (10.45, 10.75);

            // Tier 3: the isolation window as the precursor, every member a peak at its apex rate in ions
            // per second: the amplitude (ions/s x minutes; templates have unit area in minutes) times the
            // template's height at its mode (per minute).
            var tier3 = QuasarPipeline.ToPseudoSpectrum(@"run", window, bounds, cluster, null, null);
            Assert.AreEqual(@"run=run window=4 cluster=7", tier3.NativeId);
            Assert.AreEqual(SHAPE.Mode, tier3.RetentionTime);
            Assert.AreEqual(610.0, tier3.IsolationTarget);
            Assert.AreEqual(10.0, tier3.IsolationLowerOffset);
            Assert.AreEqual(12.0, tier3.IsolationUpperOffset);
            Assert.AreEqual(0, tier3.Precursors.Count);
            CollectionAssert.AreEqual(members.Select(m => m.Trace.Mz).ToArray(), tier3.Mzs);
            double height = SHAPE.Density(SHAPE.Mode);
            CollectionAssert.AreEqual(new[] { 50.0 * height, 30.0 * height, 10.0 * height }, tier3.Intensities);
            CollectionAssert.AreEqual(members.Select(m => m.Amplitude * height).ToArray(),
                members.Select(m => m.ApexRate(SHAPE)).ToArray());
            CollectionAssert.AreEqual(UserParams(bounds, 3, 2, 1), tier3.UserParams.ToList());

            // Tier 1: one candidate, in the id and as the precursor; the same peaks.
            var ms1Candidate = new PrecursorCandidate(precursorMz, 2, PrecursorFinder.TIER_MS1);
            var tier1 = QuasarPipeline.ToPseudoSpectrum(@"run", window, bounds, cluster, ms1Candidate, null);
            Assert.AreEqual(@"run=run window=4 cluster=7 precursor=610.3000/2 tier=1", tier1.NativeId);
            Assert.AreSame(ms1Candidate, tier1.Precursors.Single());
            CollectionAssert.AreEqual(tier3.Mzs, tier1.Mzs);

            // Tier 2: the unfragmented precursor is the candidate and not a peak; n_anchors counts
            // the cluster's anchors, it among them.
            var ms2Candidate = new PrecursorCandidate(precursorMz, 2, PrecursorFinder.TIER_UNFRAGMENTED);
            var tier2 = QuasarPipeline.ToPseudoSpectrum(@"run", window, bounds, cluster, ms2Candidate, members[2]);
            // The same precursor as tier 1, told apart by the tier.
            Assert.AreEqual(@"run=run window=4 cluster=7 precursor=610.3000/2 tier=2", tier2.NativeId);
            Assert.AreSame(ms2Candidate, tier2.Precursors.Single());
            CollectionAssert.AreEqual(new[] { anchor.Mz, centroid.Mz }, tier2.Mzs);
            CollectionAssert.AreEqual(new[] { 50.0 * height, 30.0 * height }, tier2.Intensities);
            CollectionAssert.AreEqual(UserParams(bounds, 2, 2, 1), tier2.UserParams.ToList());
            Assert.IsFalse(tier1.WindowPrecursor);
            Assert.IsFalse(tier2.WindowPrecursor);

            // Without the copies: the cluster's own spectrum lists both candidates after the isolation window,
            // with its own id and every member a peak.
            var listed = QuasarPipeline.ToPseudoSpectrum(@"run", window, bounds, cluster, null, null,
                new[] { ms1Candidate, ms2Candidate });
            Assert.AreEqual(tier3.NativeId, listed.NativeId);
            Assert.IsTrue(listed.WindowPrecursor);
            CollectionAssert.AreEqual(new[] { ms1Candidate, ms2Candidate }, listed.Precursors.ToArray());
            CollectionAssert.AreEqual(tier3.Mzs, listed.Mzs);
            CollectionAssert.AreEqual(tier3.Intensities, listed.Intensities);
            CollectionAssert.AreEqual(tier3.UserParams.ToList(), listed.UserParams.ToList());
        }

        /// <summary>
        /// A post-fit group (<see cref="ClusterGrouper"/>) of two clusters that share a centroid trace: its spectrum
        /// is the union of their members, the shared trace once at the sum of its apex rates, at the lead's apex, with
        /// its parts named; its candidates are both clusters', each m/z, charge and tier once; its sidecar rows are
        /// both clusters' rows under the group's id.
        /// </summary>
        private static void GroupSpectrumIsTheUnionOfItsParts()
        {
            const double precursorMz = 610.3;
            var shapeB = SHAPE.WithModeAt(SHAPE.Mode + CYCLE_MINUTES);
            var anchorA = new Trace(0, true, 300.15, 1, new double[20]);
            var shared = new Trace(1, false, 400.2, 0, new double[20]);
            var unfragmented = new Trace(2, true, (precursorMz - TraceBuilder.PROTON) * 2 + TraceBuilder.PROTON, 2, new double[20]);
            var anchorB = new Trace(3, true, 500.3, 1, new double[20]);
            var a = new Cluster(new ElutionTemplate(7, SHAPE, new[] { 0, 2 }, TemplateSource.anchors), new[]
            {
                new ClusterMember(anchorA, 50.0, 30.0, 1.0),
                new ClusterMember(shared, 30.0, 12.0, 0.6),
                new ClusterMember(unfragmented, 10.0, 8.0, 1.0)
            }, ClusterRejection.none);
            var b = new Cluster(new ElutionTemplate(9, shapeB, new[] { 3 }, TemplateSource.anchors), new[]
            {
                new ClusterMember(anchorB, 40.0, 25.0, 1.0),
                new ClusterMember(shared, 20.0, 9.0, 0.4)
            }, ClusterRejection.none);
            var group = new ClusterGroup(a, new[] { a, b });
            var boundsOf = new Dictionary<Cluster, (double Start, double End)> { [a] = (10.45, 10.75), [b] = (10.5, 10.8) };
            var bounds = QuasarPipeline.GroupBoundaries(group, boundsOf);
            Assert.AreEqual((10.45, 10.8), bounds);
            var window = new WindowScans(4, 610.0, 10.0, 12.0, Array.Empty<SpectrumData>());

            var spectrum = QuasarPipeline.ToGroupSpectrum(@"run", window, bounds, group, null, null);
            Assert.AreEqual(@"run=run window=4 group=7", spectrum.NativeId);
            Assert.AreEqual(QuasarPipeline.GroupId(@"run", 4, 7), spectrum.NativeId);
            Assert.AreEqual(SHAPE.Mode, spectrum.RetentionTime);
            Assert.AreEqual(0, spectrum.Precursors.Count);
            CollectionAssert.AreEqual(new[] { anchorA.Mz, shared.Mz, anchorB.Mz, unfragmented.Mz }, spectrum.Mzs);
            double heightA = SHAPE.Density(SHAPE.Mode);
            double heightB = shapeB.Density(shapeB.Mode);
            CollectionAssert.AreEqual(new[] { 50.0 * heightA, 30.0 * heightA + 20.0 * heightB, 40.0 * heightB, 10.0 * heightA },
                spectrum.Intensities);
            var expected = UserParams(bounds, 4, 3, 1);
            expected.Add(new KeyValuePair<string, double>(@"n_parts", 2));
            expected.Add(new KeyValuePair<string, double>(QuasarPipeline.PartParam(0), 7));
            expected.Add(new KeyValuePair<string, double>(QuasarPipeline.PartParam(1), 9));
            CollectionAssert.AreEqual(expected, spectrum.UserParams.ToList());
            Assert.AreEqual(@"part_2", QuasarPipeline.PartParam(1));

            // Candidates: A's tier 1 and tier 2, B's tier 1 at the same precursor (once) and another; tier 1 first.
            var ms1 = new PrecursorCandidate(precursorMz, 2, PrecursorFinder.TIER_MS1);
            var ms2 = new PrecursorCandidate(precursorMz, 2, PrecursorFinder.TIER_UNFRAGMENTED);
            var other = new PrecursorCandidate(612.8, 2, PrecursorFinder.TIER_MS1);
            var candidates = new Dictionary<Cluster, List<(PrecursorCandidate Candidate, ClusterMember Member)>>
            {
                [a] = new List<(PrecursorCandidate, ClusterMember)> { (ms1, null), (ms2, a.Members[2]) },
                [b] = new List<(PrecursorCandidate, ClusterMember)>
                {
                    (new PrecursorCandidate(precursorMz, 2, PrecursorFinder.TIER_MS1), null), (other, null)
                }
            };
            var groupCandidates = QuasarPipeline.GroupCandidates(group, candidates);
            CollectionAssert.AreEqual(new[] { ms1, other, ms2 }, groupCandidates.Select(c => c.Candidate).ToArray());
            Assert.AreSame(a.Members[2], groupCandidates[2].Member);

            // The tier 2 copy leaves the unfragmented precursor out.
            var tier2 = QuasarPipeline.ToGroupSpectrum(@"run", window, bounds, group, ms2, a.Members[2]);
            Assert.AreEqual(@"run=run window=4 group=7 precursor=610.3000/2 tier=2", tier2.NativeId);
            Assert.AreSame(ms2, tier2.Precursors.Single());
            CollectionAssert.AreEqual(new[] { anchorA.Mz, shared.Mz, anchorB.Mz }, tier2.Mzs);

            // The sidecar rows: every part's members under the group's id, each with its part's rate and apex.
            var rows = group.Parts.SelectMany(p => QuasarPipeline.MemberRows(4, p, spectrum.NativeId, boundsOf[p])).ToList();
            Assert.AreEqual(5, rows.Count);
            Assert.IsTrue(rows.All(r => r.SpectrumId == spectrum.NativeId));
            CollectionAssert.AreEqual(new[] { 7, 7, 7, 9, 9 }, rows.Select(r => r.Cluster).ToArray());
            Assert.AreEqual(spectrum.Intensities[1], rows.Where(r => r.TraceId == shared.Id).Sum(r => r.Rate), 1e-9);
            Assert.AreEqual(shapeB.Mode, rows.Last().ApexRt);
        }

        private static List<KeyValuePair<string, double>> UserParams((double Start, double End) bounds, int members,
            int anchors, int shared)
        {
            return new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>(@"start_rt", bounds.Start),
                new KeyValuePair<string, double>(@"end_rt", bounds.End),
                new KeyValuePair<string, double>(@"emg_mu", SHAPE.Mu),
                new KeyValuePair<string, double>(@"emg_sigma", SHAPE.Sigma),
                new KeyValuePair<string, double>(@"emg_tau", SHAPE.Tau),
                new KeyValuePair<string, double>(@"n_members", members),
                new KeyValuePair<string, double>(@"n_anchors", anchors),
                new KeyValuePair<string, double>(@"n_shared", shared)
            };
        }

        private static void BoundariesFromTheMembersOrTheTemplate()
        {
            var rt = Enumerable.Range(0, 60).Select(i => 10.0 + i * CYCLE_MINUTES).ToArray();
            var template = new ElutionTemplate(0, SHAPE, Array.Empty<int>(), TemplateSource.anchors);
            var crossings = SHAPE.HeightCrossings(TemplateFit.SUPPORT_FRACTION);

            // Members with the template's profile: the median CWT consensus boundaries, scan times
            // around the apex that cover the peak at half height and stay inside its 1% crossings.
            var cluster = ClusterOf(template, rt, SHAPE, 100.0, 60.0, 30.0);
            var (start, end) = QuasarPipeline.Boundaries(rt, cluster);
            Assert.IsTrue(rt.Contains(start) && rt.Contains(end));
            var (halfLeft, halfRight) = SHAPE.HeightCrossings(0.5);
            var (left, right) = SHAPE.HeightCrossings(0.01);
            Assert.IsTrue(left - CYCLE_MINUTES <= start && start <= halfLeft, start.ToString(CultureInfo.InvariantCulture));
            Assert.IsTrue(halfRight <= end && end <= right + CYCLE_MINUTES, end.ToString(CultureInfo.InvariantCulture));

            // One member, too few scans, or members peaking away from the template: its own 5% crossings.
            Assert.AreEqual(crossings, QuasarPipeline.Boundaries(rt, ClusterOf(template, rt, SHAPE, 100.0)));
            var shortRt = rt.Where(t => Math.Abs(t - SHAPE.Mode) < 1.5 * CYCLE_MINUTES).ToArray();
            Assert.AreEqual(3, shortRt.Length);
            Assert.AreEqual(crossings, QuasarPipeline.Boundaries(shortRt, ClusterOf(template, shortRt, SHAPE, 100.0, 60.0)));
            Assert.AreEqual(crossings, QuasarPipeline.Boundaries(rt, ClusterOf(template, rt, SHAPE.WithModeAt(11.0), 100.0, 60.0)));
        }

        /// <summary>A cluster of <paramref name="template"/> whose members' traces follow <paramref name="profile"/> with the given areas.</summary>
        private static Cluster ClusterOf(ElutionTemplate template, double[] rt, EmgShape profile, params double[] areas)
        {
            var members = areas.Select((area, i) => new ClusterMember(
                new Trace(i, true, 500.0 + i, 1, rt.Select(t => area * profile.Density(t)).ToArray()), area, 10.0, 1.0)).ToList();
            return new Cluster(template, members, ClusterRejection.none);
        }

        private static void WidthFromTheSampledWindowsOnly()
        {
            // Ten windows, of which the six spread evenly over the scheme (0, 2, 4, 5, 7 and 9) are
            // sampled. Each has one peak 4 scans wide at half height; the other four have three
            // peaks 8 scans wide, which would make the median 8 scans if they were measured.
            var sampled = new[] { 0, 2, 4, 5, 7, 9 };
            var windows = Enumerable.Range(0, 10).Select(w => sampled.Contains(w)
                ? Window(w, 40, (300.0, 4.0))
                : Window(w, 40, (300.0, 8.0), (400.0, 8.0), (500.0, 8.0))).ToList();
            var log = new StringWriter(CultureInfo.InvariantCulture);
            var (prior, cycle, fwhm) = MeasureUnit(new RunData(@"run.mzML", PipelineSyntheticRun.ION_TRAP_MODEL,
                Array.Empty<SpectrumData>(), windows), log);
            Assert.AreEqual(CYCLE_MINUTES, cycle, 1e-12);
            Assert.AreEqual(4.0 * CYCLE_MINUTES, fwhm, 0.01 * 4.0 * CYCLE_MINUTES);
            Assert.AreEqual(fwhm / 2.3548, prior.Sigma, 1e-12);
            Assert.AreEqual(0.5 * prior.Sigma, prior.Tau, 1e-12);
            Assert.AreEqual(string.Empty, log.ToString());
        }

        private static void NoPeakFallsBackToFourScans()
        {
            // Peaks 3 scans long: too short to measure.
            var windows = Enumerable.Range(0, 3).Select(w => Window(w, 40, (300.0, 0.8))).ToList();
            var log = new StringWriter(CultureInfo.InvariantCulture);
            var (prior, cycle, fwhm) = MeasureUnit(new RunData(@"run.mzML", PipelineSyntheticRun.ION_TRAP_MODEL,
                Array.Empty<SpectrumData>(), windows), log);
            Assert.AreEqual(CYCLE_MINUTES, cycle, 1e-12);
            Assert.AreEqual(QuasarPipeline.FALLBACK_FWHM_SCANS * cycle, fwhm, 1e-12);
            Assert.AreEqual(fwhm / 2.3548, prior.Sigma, 1e-12);
            Assert.AreEqual(string.Format(CultureInfo.InvariantCulture,
                QuasarResources.Pipeline_No_peak_to_measure_the_peak_width__the_FWHM_is_taken_as__0__times_the_time_between_scans_,
                QuasarPipeline.FALLBACK_FWHM_SCANS) + Environment.NewLine, log.ToString());
        }

        private static void TooFewScansIsAnError()
        {
            string expected = string.Format(
                QuasarResources.Pipeline_Cannot_measure_the_peak_shape_of__0___its_isolation_windows_need_at_least_2_MS2_scans_at_different_times_,
                @"run.mzML");
            var oneScan = Enumerable.Range(0, 3).Select(w => Window(w, 1, (300.0, 4.0))).ToList();
            var noWindows = new List<WindowScans>();
            var sameTime = new List<WindowScans>
            {
                new WindowScans(0, 400.0, 10.0, 10.0, Window(0, 3, (300.0, 4.0)).Scans.Select(s => Scan(s.Header.Index, 0, 10.0,
                    s.Mz, s.Intensity)).ToList())
            };
            foreach (var windows in new[] { oneScan, noWindows, sameTime })
            {
                var run = new RunData(@"run.mzML", PipelineSyntheticRun.ION_TRAP_MODEL, Array.Empty<SpectrumData>(), windows);
                var thrown = Assert.ThrowsException<InvalidDataException>(() => MeasureUnit(run, TextWriter.Null));
                Assert.AreEqual(expected, thrown.Message);
            }
        }

        /// <summary>The run's shape measured as the pipeline does it at unit resolution.</summary>
        private static (EmgShapePrior Prior, double Cycle, double Fwhm) MeasureUnit(RunData run, TextWriter log)
        {
            var pipeline = new QuasarPipeline(new PipelineSettings { InputPath = run.SourcePath, Threads = 2 }, log);
            var traceSettings = new TraceBuilderSettings
            {
                MzTolerance = PipelineSettings.DEFAULT_UNIT_MZ_TOLERANCE,
                MinScans = QuasarPipeline.UNIT_MIN_TRACE_SCANS
            };
            return pipeline.MeasureRunShape(run, new AnalyzerEnvelopeFinder(new PwizEnvelopeModel()), traceSettings, true);
        }

        /// <summary>
        /// One window of <paramref name="scanCount"/> ion-trap scans, a cycle apart, with Gaussian
        /// peaks (m/z, FWHM in scans) whose apex is at the middle scan, seen down to 1% of it.
        /// </summary>
        private static WindowScans Window(int index, int scanCount, params (double Mz, double FwhmScans)[] peaks)
        {
            double target = 400.0 + 20.0 * index;
            int apex = scanCount / 2;
            var scans = Enumerable.Range(0, scanCount).Select(s =>
            {
                var seen = peaks.Select(p => (p.Mz, Intensity: 1000.0 * Math.Exp(-0.5 * Math.Pow((s - apex) * 2.3548 / p.FwhmScans, 2))))
                    .Where(p => p.Intensity >= 10.0)
                    .ToList();
                return Scan(index * 1000 + s, target, 10.0 + s * CYCLE_MINUTES + index * 0.001, seen.Select(p => p.Mz).ToArray(),
                    seen.Select(p => p.Intensity).ToArray());
            }).ToList();
            return new WindowScans(index, target, 10.0, 10.0, scans);
        }

        private static SpectrumData Scan(int index, double target, double rt, double[] mzs, double[] intensities)
        {
            var header = new ScanHeader(index, 2, rt, 10f, target, target - 10.0, target + 10.0, intensities.Sum(),
                mzs.Length > 0 ? mzs[0] : double.NaN, intensities.Length > 0 ? (float)intensities.Max() : 0f, mzs.Length,
                Polarity.positive, true, MassAnalyzer.ion_trap);
            return new SpectrumData(header, mzs, intensities, new SpectrumDetails());
        }
    }
}
