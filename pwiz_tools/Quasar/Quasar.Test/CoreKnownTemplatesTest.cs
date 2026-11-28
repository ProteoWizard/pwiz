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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;
using pwiz.Quasar.Core.Traces;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The matching rules of the known templates (spec Stage 3a) and the limits of the precursor
    /// candidates (spec Stage 3f), each at its boundary: the fragment ppm tolerance, the singly
    /// charged anchor match, the points needed inside the boundaries, the charge range, the
    /// template's segment, the clipped isotopes and the MS1 range.
    /// </summary>
    [TestClass]
    public class CoreKnownTemplatesTest
    {
        private const double CYCLE_MINUTES = 1.14 / 60.0;
        private static readonly EmgShape PRIOR_SHAPE = new EmgShape(0.0, 0.018, 0.009);
        private const double LOW = 643.54;
        private const double HIGH = 646.54;

        [TestMethod]
        public void TestKnownTemplateMatching()
        {
            // A precursor with two library fragments, the second doubly charged. With traces at
            // both, the pooled fit gives the true, wider shape; with one, the run's typical shape at
            // the reported apex.
            var rt = Enumerable.Range(0, 120).Select(i => 19.0 + i * CYCLE_MINUTES).ToArray();
            var truth = new EmgShape(0.0, 0.026, 0.012).WithModeAt(20.0);
            var settings = new WindowClusterSettings(new EmgShapePrior(PRIOR_SHAPE.Sigma, PRIOR_SHAPE.Tau),
                new NoiseModel(1.0, 1.0), CYCLE_MINUTES);
            var clusterer = new WindowClusterer(settings);
            const double fragment = 401.2077;
            const double doubly = 514.7918;
            double singlyCharged = (doubly - TraceBuilder.PROTON) * 2 + TraceBuilder.PROTON;
            var precursor = new KnownPrecursor(@"PEPTIDEK", 645.0, 2, 19.95, 20.07, 20.01, new[] { fragment, doubly });
            var first = Trace(0, false, fragment, truth, 60.0, rt);

            EmgShape FitWith(Trace second)
            {
                var shapes = KnownTemplates.Fit(rt, new[] { first, second }, new[] { precursor }, clusterer, settings);
                Assert.AreEqual(1, shapes.Count);
                return shapes[0];
            }

            // The fragment tolerance is 10 ppm: 9 ppm off matches, 11 ppm does not.
            AssertFitted(FitWith(Trace(1, false, doubly * (1.0 + 9e-6), truth, 50.0, rt)), truth);
            AssertTypical(FitWith(Trace(1, false, doubly * (1.0 + 11e-6), truth, 50.0, rt)), precursor.Apex);
            AssertTypical(FitWith(Trace(1, false, doubly * (1.0 - 11e-6), truth, 50.0, rt)), precursor.Apex);

            // A doubly charged fragment matches an anchor stored singly charged, but not a centroid
            // trace at that m/z.
            AssertFitted(FitWith(Trace(1, true, singlyCharged, truth, 50.0, rt)), truth);
            AssertTypical(FitWith(Trace(1, false, singlyCharged, truth, 50.0, rt)), precursor.Apex);

            // A matched trace counts only with MinMemberPoints positive points inside the
            // boundaries: two are not enough, three are.
            int firstScan = Array.FindIndex(rt, t => t >= precursor.Start);
            int lastScan = Array.FindIndex(rt, t => t >= precursor.End) - 1;
            int apex = Array.FindIndex(rt, t => t >= truth.Mode);
            Assert.IsTrue(firstScan < apex - 1 && apex + 1 <= lastScan);
            var full = Trace(1, false, doubly, truth, 50.0, rt).Dense();
            var two = new double[rt.Length];
            two[apex - 1] = full[apex - 1];
            two[apex] = full[apex];
            AssertTypical(FitWith(new Trace(1, false, doubly, 0, two)), precursor.Apex);
            var three = (double[])two.Clone();
            three[apex + 1] = full[apex + 1];
            Assert.AreNotEqual(PRIOR_SHAPE.Sigma, FitWith(new Trace(1, false, doubly, 0, three)).Sigma);

            // Signal at the fragment's m/z but only outside the boundaries does not count.
            var outside = full.Select((v, i) => i >= firstScan && i <= lastScan ? 0.0 : v).ToArray();
            AssertTypical(FitWith(new Trace(1, false, doubly, 0, outside)), precursor.Apex);
        }

        [TestMethod]
        public void TestPrecursorCandidateLimits()
        {
            // The MS1 range: two clipped isotopes below the window and one above, at charge 2, and
            // 0.01 m/z either way.
            var (low, high) = PrecursorFinder.Ms1Range(LOW, HIGH);
            Assert.AreEqual(LOW - 2 * PrecursorFinder.ISOTOPE_SPACING / 2 - 0.01, low, 1e-12);
            Assert.AreEqual(HIGH + PrecursorFinder.ISOTOPE_SPACING / 2 + 0.01, high, 1e-12);

            var shape = PRIOR_SHAPE.WithModeAt(20.0);
            var ms1Rt = Enumerable.Range(0, 120).Select(i => 19.0 + (i + 0.5) * CYCLE_MINUTES).ToArray();
            var settings = new WindowClusterSettings(new EmgShapePrior(PRIOR_SHAPE.Sigma, PRIOR_SHAPE.Tau),
                new NoiseModel(1.0, 1.0), CYCLE_MINUTES);
            var clusterer = new WindowClusterer(settings);

            // Co-eluting isotope series at charges 1, 4 (two peaks) and 5, and a charge 2 series
            // eluting a minute later, wholly outside the template's segment. Only charges 2 to 4
            // are candidates, and only signal in the segment.
            int id = 100;
            var lateSeries = Series(ref id, 645.5, 2, 3, shape.WithModeAt(21.0), ms1Rt);
            var (segmentStart, segmentEnd) = clusterer.Segment(shape, ms1Rt);
            Assert.IsTrue(lateSeries.All(t => t.First > segmentEnd || t.Last < segmentStart), @"the late series is stored outside");
            var ms1Traces = new[]
                {
                    Series(ref id, 646.0, 1, 3, shape, ms1Rt),
                    Series(ref id, 644.0, 4, 2, shape, ms1Rt),
                    Series(ref id, 645.0, 5, 3, shape, ms1Rt),
                    lateSeries
                }
                .SelectMany(t => t).ToList();
            var cluster = new Cluster(new ElutionTemplate(0, shape, new[] { 1 }, TemplateSource.anchors),
                Array.Empty<ClusterMember>(), ClusterRejection.none);
            var tier1 = PrecursorFinder.FromMs1(cluster, ms1Rt, settings.Noise, ms1Traces, LOW, HIGH, clusterer, settings);
            Assert.AreEqual(1, tier1.Count, string.Join(@"; ", tier1.Select(c => c.Mz + @"/" + c.Charge)));
            Assert.AreEqual(644.0, tier1[0].Mz, 1e-9);
            Assert.AreEqual(4, tier1[0].Charge);

            // Tier 2: anchors of charge 2 or more whose envelope reaches into the window, the
            // monoisotopic peak itself or one of the two isotopes above it.
            var anchors = new[]
            {
                AnchorMember(1, LOW - 0.4, 2, ms1Rt),           // first isotope at LOW + 0.10: in
                AnchorMember(2, LOW - 1.1, 2, ms1Rt),           // second isotope at LOW - 0.10: out
                AnchorMember(3, LOW - 0.6, 3, ms1Rt),           // second isotope at LOW + 0.07: in
                AnchorMember(4, 645.0, 1, ms1Rt),               // charge 1: out
                AnchorMember(5, HIGH + 0.01, 2, ms1Rt),         // above the window: out
                new ClusterMember(new Trace(6, false, 645.0, 0, new[] { 1.0 }), 10.0, 50.0, 1.0)  // not an anchor: out
            };
            var tier2 = PrecursorFinder.UnfragmentedInMs2(
                new Cluster(cluster.Template, anchors, ClusterRejection.none), LOW, HIGH);
            CollectionAssert.AreEqual(new[] { 1, 3 }, tier2.Select(c => c.Member.Trace.Id).ToArray());
            Assert.AreEqual(LOW - 0.4, tier2[0].Candidate.Mz, 1e-9);
            Assert.AreEqual(2, tier2[0].Candidate.Charge);
            Assert.AreEqual(LOW - 0.6, tier2[1].Candidate.Mz, 1e-9);
            Assert.AreEqual(3, tier2[1].Candidate.Charge);
            Assert.IsTrue(tier2.All(c => c.Candidate.Tier == PrecursorFinder.TIER_UNFRAGMENTED));
        }

        private static void AssertFitted(EmgShape shape, EmgShape truth)
        {
            Assert.AreEqual(truth.Mode, shape.Mode, 0.1 * CYCLE_MINUTES, shape.ToString());
            Assert.AreEqual(truth.Sigma, shape.Sigma, 0.1 * truth.Sigma, shape.ToString());
        }

        /// <summary>The run's typical shape at the reported apex: what a precursor without two matched traces gets.</summary>
        private static void AssertTypical(EmgShape shape, double apex)
        {
            Assert.AreEqual(PRIOR_SHAPE.Sigma, shape.Sigma, shape.ToString());
            Assert.AreEqual(PRIOR_SHAPE.Tau, shape.Tau, shape.ToString());
            Assert.AreEqual(apex, shape.Mode, 1e-9, shape.ToString());
        }

        private static Trace Trace(int id, bool isAnchor, double mz, EmgShape shape, double area, double[] rt)
        {
            return new Trace(id, isAnchor, mz, isAnchor ? 1 : 0, rt.Select(t => Math.Round(area * shape.Density(t))).ToArray());
        }

        /// <summary>MS1 centroid traces: the first <paramref name="count"/> isotope peaks of a series of monoisotopic m/z <paramref name="mono"/> at <paramref name="charge"/>.</summary>
        private static Trace[] Series(ref int id, double mono, int charge, int count, EmgShape shape, double[] rt)
        {
            var peaks = new Trace[count];
            for (int i = 0; i < peaks.Length; i++)
            {
                double mz = mono + i * PrecursorFinder.ISOTOPE_SPACING / charge;
                peaks[i] = new Trace(id++, false, mz, 0, rt.Select(t => Math.Round(200.0 * shape.Density(t))).ToArray());
            }

            return peaks;
        }

        /// <summary>An anchor member for an envelope of monoisotopic m/z <paramref name="mono"/> at <paramref name="charge"/>, stored singly charged.</summary>
        private static ClusterMember AnchorMember(int id, double mono, int charge, double[] rt)
        {
            double singlyCharged = (mono - TraceBuilder.PROTON) * charge + TraceBuilder.PROTON;
            var trace = new Trace(id, true, singlyCharged, charge, rt.Select(_ => 1.0).ToArray());
            return new ClusterMember(trace, 10.0, 50.0, 1.0);
        }
    }
}
