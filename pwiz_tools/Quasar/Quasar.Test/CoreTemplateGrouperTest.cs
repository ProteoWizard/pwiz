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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Grouping a window's templates by their whole elution (<see cref="WindowClusterSettings.GroupTemplates"/>):
    /// the complete and single linkages, the likelihood-ratio statistic and its null, looser thresholds, the
    /// group profiles, and the window fit on groups. Windows are sampled every 1.1 s with peaks about 4 s wide.
    /// </summary>
    [TestClass]
    public class CoreTemplateGrouperTest
    {
        private const double CYCLE_MINUTES = 1.1 / 60.0;
        private static readonly EmgShape TYPICAL = new EmgShape(0.0, 0.028, 0.014);
        private static readonly NoiseModel COUNTS = new NoiseModel(1.0, 1.0);

        [TestMethod]
        public void TestCompleteLinkage()
        {
            // Pairs merge closest first, and only when every pair across the two groups is joinable:
            // 2-3 first, then 0-1; 1-2 would join them all, but 0-2 is not joinable.
            var joinable = new Dictionary<(int, int), double> { [(0, 1)] = 1.0, [(1, 2)] = 2.0, [(2, 3)] = 0.5 };
            AssertGroups(new[] { new[] { 0, 1 }, new[] { 2, 3 } }, TemplateGrouper.CompleteLinkage(4, joinable));

            // A chain of joinable neighbors does not become one group: 1-2 is closer, so 0 stays out.
            var chain = new Dictionary<(int, int), double> { [(0, 1)] = 1.0, [(1, 2)] = 0.5 };
            AssertGroups(new[] { new[] { 0 }, new[] { 1, 2 } }, TemplateGrouper.CompleteLinkage(3, chain));

            // When every pair is joinable, all three are one group; items in no pair stay alone, in order.
            var triangle = new Dictionary<(int, int), double> { [(0, 2)] = 1.0, [(0, 3)] = 2.0, [(2, 3)] = 3.0 };
            AssertGroups(new[] { new[] { 0, 2, 3 }, new[] { 1 }, new[] { 4 } }, TemplateGrouper.CompleteLinkage(5, triangle));

            // Single linkage lets the chain join step by step, while the merged group's modes span at most
            // the limit: 1-2 first (span 1), then 0 only when a span of 2 is allowed.
            var modes = new[] { 0.0, 1.0, 2.0 };
            AssertGroups(new[] { new[] { 0, 1, 2 } }, TemplateGrouper.SingleLinkage(3, chain, modes, 2.0));
            AssertGroups(new[] { new[] { 0 }, new[] { 1, 2 } }, TemplateGrouper.SingleLinkage(3, chain, modes, 1.5));
            AssertGroups(new[] { new[] { 0, 1 }, new[] { 2, 3 } },
                TemplateGrouper.SingleLinkage(4, joinable, new[] { 0.0, 1.0, 2.0, 3.0 }, 1.0));

            // The null's quantile: the order statistic at or below q of the way up; infinity for no pairs.
            var nulls = new List<double> { 5.0, 1.0, 3.0, 2.0, 4.0 };
            Assert.AreEqual(1.0, TemplateGrouper.Quantile(nulls, 0.05));
            Assert.AreEqual(3.0, TemplateGrouper.Quantile(nulls, 0.5));
            Assert.AreEqual(5.0, TemplateGrouper.Quantile(nulls, 1.0));
            Assert.IsTrue(double.IsPositiveInfinity(TemplateGrouper.Quantile(new List<double>(), 0.05)));
        }

        [TestMethod]
        public void TestGroupingByElution()
        {
            // Peptide P's three anchors, two templates of it a fraction of a scan apart (a near-copy, as
            // grouping one envelope at a time makes them), a strong peptide Q 0.8 peak width later, and a
            // peptide R beyond a peak width from both.
            var rt = Axis(200);
            var settings = Settings();
            var clusterer = new WindowClusterer(settings);
            double fwhm = 2.0 * settings.ApexTolerance;
            var p = TYPICAL.WithModeAt(rt[60] + 0.3 * CYCLE_MINUTES);
            var q = TYPICAL.WithModeAt(p.Mode + 0.8 * fwhm);
            var r = TYPICAL.WithModeAt(p.Mode + 3.0 * fwhm);
            var values = new List<double[]>();
            int p0 = Add(values, rt, p, 30.0), p1 = Add(values, rt, p, 20.0), p2 = Add(values, rt, p, 10.0);
            int q0 = Add(values, rt, q, 300.0), q1 = Add(values, rt, q, 200.0);
            int r0 = Add(values, rt, r, 25.0);
            var traceIndex = Enumerable.Range(0, values.Count).ToDictionary(t => 100 + t, t => t);
            var templates = new List<ElutionTemplate>
            {
                new ElutionTemplate(0, p, new[] { 100 + p0, 100 + p1 }, TemplateSource.anchors),
                new ElutionTemplate(1, p.WithModeAt(p.Mode + 0.4 * CYCLE_MINUTES), new[] { 100 + p2 }, TemplateSource.anchors),
                new ElutionTemplate(2, q, new[] { 100 + q0, 100 + q1 }, TemplateSource.anchors),
                new ElutionTemplate(3, r, new[] { 100 + r0 }, TemplateSource.anchors)
            };

            // The statistic: small for the two templates of P, large for P against Q, and large again for
            // P's near-copy moved a peak width later (the null).
            var grouper = new TemplateGrouper(clusterer, settings);
            int[] anchorsP = { p0, p1 }, anchorsCopy = { p2 }, anchorsQ = { q0, q1 };
            double same = grouper.JoinStatistic(rt, values, anchorsP, templates[0].Shape, 50.0, anchorsCopy, templates[1].Shape, 10.0, 0);
            double distinct = grouper.JoinStatistic(rt, values, anchorsP, templates[0].Shape, 50.0, anchorsQ, q, 500.0, 0);
            int shift = (int)Math.Round(fwhm / CYCLE_MINUTES);
            double moved = grouper.JoinStatistic(rt, values, anchorsP, templates[0].Shape, 50.0, anchorsCopy, templates[1].Shape, 10.0, shift);
            Assert.IsTrue(same < settings.MembershipThreshold, same.ToString(CultureInfo.InvariantCulture));
            Assert.IsTrue(distinct > settings.MembershipThreshold, distinct.ToString(CultureInfo.InvariantCulture));
            Assert.IsTrue(moved > settings.MembershipThreshold, moved.ToString(CultureInfo.InvariantCulture));

            // With the window's exposures, the null moves each point of the second template's anchors
            // with the exposure of the scan it was counted in: the statistic of the copy's anchors alone
            // (P's template still weighs the shared apex) moved by the null is that of the copy and the
            // exposures moved by hand, and not that of the moved copy against the exposures left in place.
            var exposure = rt.Select((_, i) => 0.5 + 0.1 * (i % 7)).ToArray();
            var movedExposure = exposure.Select((s, i) => i >= shift ? exposure[i - shift] : s).ToArray();
            var movedValues = values.Select(v => v.Select((_, i) => i >= shift ? v[i - shift] : 0.0).ToArray()).ToList();
            var movedCopy = templates[1].Shape.WithModeAt(templates[1].Shape.Mode + shift * CYCLE_MINUTES);
            double byNull = new TemplateGrouper(new WindowClusterer(settings, exposure), settings).JoinStatistic(rt, values,
                Array.Empty<int>(), templates[0].Shape, 50.0, anchorsCopy, templates[1].Shape, 10.0, shift);
            double byHand = new TemplateGrouper(new WindowClusterer(settings, movedExposure), settings).JoinStatistic(rt,
                movedValues, Array.Empty<int>(), templates[0].Shape, 50.0, anchorsCopy, movedCopy, 10.0, 0);
            double inPlace = new TemplateGrouper(new WindowClusterer(settings, exposure), settings).JoinStatistic(rt,
                movedValues, Array.Empty<int>(), templates[0].Shape, 50.0, anchorsCopy, movedCopy, 10.0, 0);
            Assert.AreEqual(byHand, byNull, 1e-9 * Math.Abs(byHand));
            Assert.AreNotEqual(inPlace, byNull);

            // The groups: P's two templates as one, numbered from 7, at their weighted apex with both sets of
            // anchors and the two as its parts; Q and R kept as they were.
            var groups = grouper.Group(rt, values, traceIndex, templates, 7);
            Assert.AreEqual(3, groups.Count, string.Join(@"; ", groups));
            CollectionAssert.AreEqual(new[] { 7, 8, 9 }, groups.Select(g => g.Id).ToArray());
            var pGroup = groups[0];
            CollectionAssert.AreEqual(new[] { templates[0], templates[1] }, pGroup.Parts.ToArray());
            CollectionAssert.AreEquivalent(new[] { 100 + p0, 100 + p1, 100 + p2 }, pGroup.AnchorTraceIds.ToArray());
            Assert.IsTrue(pGroup.Shape.Mode > templates[0].Shape.Mode && pGroup.Shape.Mode < templates[1].Shape.Mode);
            Assert.IsTrue(pGroup.Shape.Mode - templates[0].Shape.Mode < templates[1].Shape.Mode - pGroup.Shape.Mode,
                @"P's first template holds more of its signal");
            Assert.AreEqual(TYPICAL.Sigma, pGroup.Shape.Sigma, 1e-12);
            Assert.AreEqual(TYPICAL.Tau, pGroup.Shape.Tau, 1e-12);
            foreach (var (group, template) in new[] { (groups[1], templates[2]), (groups[2], templates[3]) })
            {
                Assert.AreSame(template.Shape, group.Shape);
                CollectionAssert.AreEqual(template.AnchorTraceIds.ToArray(), group.AnchorTraceIds.ToArray());
                Assert.AreEqual(0, group.Parts.Count);
            }

            // The counts: the three pairs within a peak width (R is beyond it), one joinable, and none of the
            // three joinable once moved a peak width apart.
            Assert.AreEqual(3, grouper.PairCount);
            Assert.AreEqual(1, grouper.Joinable);
            Assert.AreEqual(0, grouper.NullJoined);
            Assert.AreEqual(0, grouper.Apart);
            StringAssert.Contains(grouper.Summary, @"3 pairs, 1 joinable below");
            Assert.IsTrue(grouper.Threshold <= settings.MembershipThreshold);
            Assert.IsTrue(same < grouper.Threshold);

            // Looser settings join a superset of the pairs. Quantile 1 sets no threshold from the null, which
            // leaves the membership threshold; a cap above it joins P with Q as well.
            var strict = grouper.JoinableStatistics.Keys.ToList();
            settings.GroupNullQuantile = 1.0;
            var noNull = new TemplateGrouper(clusterer, settings);
            noNull.Group(rt, values, traceIndex, templates, 7);
            Assert.AreEqual(settings.MembershipThreshold, noNull.Threshold);
            settings.GroupThresholdFactor = 4.0 * distinct / settings.MembershipThreshold;
            var loose = new TemplateGrouper(clusterer, settings);
            loose.Group(rt, values, traceIndex, templates, 7);
            Assert.AreEqual(4.0 * distinct, loose.Threshold, 1e-9 * distinct);
            Assert.IsTrue(loose.JoinableStatistics.ContainsKey((0, 2)), string.Join(@"; ", loose.JoinableStatistics));
            foreach (var looser in new[] { noNull, loose })
            {
                Assert.IsTrue(strict.All(looser.JoinableStatistics.ContainsKey), looser.Summary);
                Assert.IsTrue(looser.Joinable >= strict.Count);
            }

            Assert.IsTrue(loose.Joinable > strict.Count);
        }

        [TestMethod]
        public void TestWindowFitOnGroups()
        {
            // One peptide sampled as on the Astral (peaks 2.6 s wide, a window's scans 1.14 s apart), eight
            // weak anchors and five centroid fragments under counting noise. With this seed, grouping one
            // envelope at a time makes two templates of it, a fraction of a peak width apart.
            const double cycle = 1.14 / 60.0;
            var shape = new EmgShape(0.0, 0.0185, 0.0092);
            var rt = Enumerable.Range(0, 150).Select(i => 19.0 + i * cycle).ToArray();
            var peptide = shape.WithModeAt(rt[60] + 0.3 * cycle);
            var random = new Random(48);
            var traces = new List<Trace>();
            foreach (double area in new[] { 3.0, 2.5, 2.0, 1.5, 1.5, 1.0, 1.0, 0.8 })
                AddNoisy(traces, rt, true, peptide, area, random);
            foreach (double area in new[] { 2.5, 2.0, 1.5, 1.5, 1.0 })
                AddNoisy(traces, rt, false, peptide, area, random);
            var settings = new WindowClusterSettings(new EmgShapePrior(shape.Sigma, shape.Tau), COUNTS, cycle)
            {
                MaxResidualPasses = 0,
                RefitTemplates = false
            };
            var separate = new WindowClusterer(settings).Run(rt, traces, Array.Empty<EmgShape>());
            Assert.AreEqual(2, separate.Templates.Count, string.Join(@"; ", separate.Templates));
            Assert.IsTrue(Math.Abs(separate.Templates[1].Shape.Mode - separate.Templates[0].Shape.Mode) < 2.0 * settings.ApexTolerance);

            // Grouped: one template with the two as its parts and all their anchors, at an apex between
            // theirs, and one cluster holding every trace either of the two clusters held.
            settings.GroupTemplates = true;
            var grouped = new WindowClusterer(settings).Run(rt, traces, Array.Empty<EmgShape>());
            var template = grouped.Templates.Single();
            CollectionAssert.AreEqual(separate.Templates.Select(t => t.Shape.Mode).ToArray(),
                template.Parts.Select(t => t.Shape.Mode).ToArray());
            CollectionAssert.AreEquivalent(separate.Templates.SelectMany(t => t.AnchorTraceIds).Distinct().ToArray(),
                template.AnchorTraceIds.ToArray());
            double low = separate.Templates.Min(t => t.Shape.Mode);
            double high = separate.Templates.Max(t => t.Shape.Mode);
            Assert.IsTrue(template.Shape.Mode >= low && template.Shape.Mode <= high);
            StringAssert.Contains(grouped.Profile, @"1 groups (1 pairs, 1 joinable below");
            var members = grouped.Clusters.Single().Members.Select(m => m.Trace.Id).ToHashSet();
            var separateMembers = separate.Clusters.SelectMany(c => c.Members).Select(m => m.Trace.Id).ToHashSet();
            Assert.IsTrue(separateMembers.All(members.Contains), string.Join(@"; ", grouped.Clusters));

            // The residual pass makes no new template near the group's own mode or near either template it was
            // grouped from, so it does not split the group again.
            var expectedModes = template.Parts.Select(t => t.Shape.Mode).Append(template.Shape.Mode).OrderBy(m => m).ToArray();
            CollectionAssert.AreEqual(expectedModes, WindowClusterer.OccupiedModes(grouped.Templates));
            CollectionAssert.AreEqual(separate.Templates.Select(t => t.Shape.Mode).OrderBy(m => m).ToArray(),
                WindowClusterer.OccupiedModes(separate.Templates));
        }

        /// <summary>Adds a trace of <paramref name="area"/> under <paramref name="shape"/> on a baseline of 1, under counting noise.</summary>
        private static void AddNoisy(List<Trace> traces, double[] rt, bool isAnchor, EmgShape shape, double area, Random random)
        {
            int id = traces.Count;
            traces.Add(new Trace(id, isAnchor, 300.0 + 7.1 * id, isAnchor ? 1 : 0,
                rt.Select(t => (double)SyntheticCounts.Poisson(random, area * shape.Density(t) + 1.0)).ToArray()));
        }

        private static WindowClusterSettings Settings()
        {
            return new WindowClusterSettings(new EmgShapePrior(TYPICAL.Sigma, TYPICAL.Tau), COUNTS, CYCLE_MINUTES);
        }

        private static double[] Axis(int n)
        {
            return Enumerable.Range(0, n).Select(i => 19.0 + i * CYCLE_MINUTES).ToArray();
        }

        /// <summary>Adds a noiseless trace of <paramref name="area"/> under <paramref name="shape"/>, returning its index.</summary>
        private static int Add(List<double[]> values, double[] rt, EmgShape shape, double area)
        {
            values.Add(rt.Select(t => area * shape.Density(t)).ToArray());
            return values.Count - 1;
        }

        private static void AssertGroups(int[][] expected, List<List<int>> actual)
        {
            Assert.AreEqual(expected.Length, actual.Count, string.Join(@" | ", actual.Select(g => string.Join(@",", g))));
            for (int i = 0; i < expected.Length; i++)
                CollectionAssert.AreEqual(expected[i], actual[i].ToArray());
        }
    }
}
