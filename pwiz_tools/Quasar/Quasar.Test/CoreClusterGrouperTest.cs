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

using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Pooling a window's accepted clusters after the window fit (<see cref="ClusterGrouper"/>): a peptide whose
    /// fragments the fit split over two co-eluting templates, a quarter of a peak width apart, and an unrelated
    /// peptide two peak widths later. Scans every 0.01 min; peaks 0.04 min wide at half height.
    /// </summary>
    [TestClass]
    public class CoreClusterGrouperTest
    {
        private const double CYCLE_MINUTES = 0.01;
        private const int SCANS = 300;
        private static readonly EmgShape PEAK = new EmgShape(0.0, 0.016, 0.004);

        [TestMethod]
        public void TestClusterGrouper()
        {
            var rt = Enumerable.Range(0, SCANS).Select(i => i * CYCLE_MINUTES).ToArray();
            double fwhm = Fwhm();
            Assert.AreEqual(0.04, fwhm, 0.005);

            // Peptide P split over templates A and B (B a quarter peak width later, and more intense), trace 7 a
            // member of both; peptide R (cluster C) two peak widths after A.
            double modeA = 1.0, modeB = modeA + 0.25 * fwhm, modeC = modeA + 2.0 * fwhm;
            var shared = Peak(7, false, 450.0, modeA, 60.0);
            var a = Cluster(1, modeA, new[] { Peak(1, true, 300.0, modeA, 100.0), Peak(2, true, 350.0, modeA, 80.0),
                Peak(3, false, 400.0, modeA, 50.0) }, shared, 30.0);
            var b = Cluster(2, modeB, new[] { Peak(4, true, 500.0, modeB, 300.0), Peak(5, false, 550.0, modeB, 90.0),
                Peak(6, false, 600.0, modeB, 70.0) }, shared, 30.0);
            var c = Cluster(3, modeC, new[] { Peak(8, true, 650.0, modeC, 200.0), Peak(9, true, 700.0, modeC, 100.0) },
                null, 0.0);
            var clusters = new[] { c, a, b };
            var bounds = clusters.Select(k => Bounds(k)).ToArray();

            // Apex within 1 FWHM, neighborhoods (the defaults): A and B each lead a group of both; C, 2 FWHM away, none.
            var settings = new PostGroupSettings();
            Assert.AreEqual(PostGroupRule.apex, settings.Rule);
            Assert.AreEqual(PostGroupForm.neighborhood, settings.Form);
            Assert.IsTrue(settings.IsOn);
            Assert.IsFalse(new PostGroupSettings { Rule = PostGroupRule.off }.IsOn);
            var grouper = new ClusterGrouper(settings, fwhm, CYCLE_MINUTES);
            Assert.AreEqual(4, grouper.ShiftScans);
            var groups = grouper.Group(rt, clusters, bounds);
            Assert.AreEqual(2, groups.Count);
            AssertParts(groups[0], a, a, b);
            AssertParts(groups[1], b, b, a);
            Assert.IsFalse(groups.Any(g => g.Parts.Contains(c)));
            Assert.AreEqual(1, grouper.PairCount);
            Assert.AreEqual(1, grouper.Joinable);
            Assert.IsTrue(double.IsNaN(grouper.Threshold));

            // The group spectrum holds every fragment of P once; trace 7 at the sum of its two apex rates.
            GroupHoldsTheUnion(groups[0], a, b, shared);

            // Half a peak width still joins A and B; a fifth does not; two and a quarter reach C from both.
            Assert.AreEqual(2, new ClusterGrouper(new PostGroupSettings { Rule = PostGroupRule.apex, Width = 0.5 },
                fwhm, CYCLE_MINUTES).Group(rt, clusters, bounds).Count);
            Assert.AreEqual(0, new ClusterGrouper(new PostGroupSettings { Rule = PostGroupRule.apex, Width = 0.2 },
                fwhm, CYCLE_MINUTES).Group(rt, clusters, bounds).Count);
            var wide = new ClusterGrouper(new PostGroupSettings { Rule = PostGroupRule.apex, Width = 2.25 },
                fwhm, CYCLE_MINUTES).Group(rt, clusters, bounds);
            Assert.AreEqual(3, wide.Count);
            AssertParts(wide[2], c, c, a, b);

            // Seeded: a partition led by the most intense cluster, B; C, with no partner left, is in none.
            var seeded = new ClusterGrouper(new PostGroupSettings { Rule = PostGroupRule.apex, Form = PostGroupForm.seeded },
                fwhm, CYCLE_MINUTES).Group(rt, clusters, bounds);
            Assert.AreEqual(1, seeded.Count);
            AssertParts(seeded[0], b, b, a);
            Assert.IsTrue(ClusterGrouper.Intensity(b) > ClusterGrouper.Intensity(a));

            CoElution(rt, fwhm, a, b, c, clusters, bounds);
        }

        /// <summary>
        /// The co-elution rule: A and B's own anchors (trace 7, in both, is no anchor), a quarter peak width apart, correlate well,
        /// far better than with B moved a peak width later, which sets the window's threshold, so they join; C is too
        /// far to test. A cluster whose only anchor is in the other cluster too cannot be tested.
        /// </summary>
        private static void CoElution(double[] rt, double fwhm, Cluster a, Cluster b, Cluster c, Cluster[] clusters,
            (double Start, double End)[] bounds)
        {
            double together = ClusterGrouper.CoElution(rt, a, Bounds(a), b, Bounds(b), 0);
            double apart = ClusterGrouper.CoElution(rt, a, Bounds(a), b, Bounds(b), 4);
            Assert.IsTrue(together > 0.7, together.ToString(CultureInfo.InvariantCulture));
            Assert.IsTrue(apart < together - 0.3, apart.ToString(CultureInfo.InvariantCulture));
            var grouper = new ClusterGrouper(new PostGroupSettings { Rule = PostGroupRule.coelution }, fwhm, CYCLE_MINUTES);
            var groups = grouper.Group(rt, clusters, bounds);
            Assert.AreEqual(2, groups.Count);
            AssertParts(groups[0], a, a, b);
            Assert.AreEqual(1, grouper.PairCount);
            Assert.AreEqual(1, grouper.Joinable);
            Assert.AreEqual(apart, grouper.Threshold, 1e-12);
            Assert.IsFalse(groups.Any(g => g.Parts.Contains(c)));

            var onlyShared = new Cluster(new ElutionTemplate(4, b.Template.Shape, new[] { 1 }, TemplateSource.anchors),
                new[] { a.Members[0], b.Members[1] }, ClusterRejection.none);
            Assert.IsTrue(double.IsNaN(ClusterGrouper.CoElution(rt, a, Bounds(a), onlyShared, Bounds(b), 0)));
        }

        private static void GroupHoldsTheUnion(ClusterGroup group, Cluster a, Cluster b, Trace shared)
        {
            var (mzs, rates, partCounts) = group.Union();
            CollectionAssert.AreEqual(new[] { 300.0, 350.0, 400.0, 450.0, 500.0, 550.0, 600.0 }, mzs);
            var expected = a.Members.Concat(b.Members)
                .GroupBy(m => m.Trace.Id)
                .OrderBy(g => g.First().Trace.Mz)
                .Select(g => g.Sum(m => m.ApexRate(a.Members.Contains(m) ? a.Template.Shape : b.Template.Shape)))
                .ToArray();
            CollectionAssert.AreEqual(expected, rates);
            CollectionAssert.AreEqual(new[] { 1, 1, 1, 2, 1, 1, 1 }, partCounts);
            Assert.AreEqual(a.Members.Single(m => m.Trace == shared).ApexRate(a.Template.Shape) +
                            b.Members.Single(m => m.Trace == shared).ApexRate(b.Template.Shape), rates[3], 1e-9);

            // A tier 2 precursor's trace is left out.
            var (without, _, _) = group.Union(2);
            CollectionAssert.AreEqual(new[] { 300.0, 400.0, 450.0, 500.0, 550.0, 600.0 }, without);
        }

        private static void AssertParts(ClusterGroup group, Cluster lead, params Cluster[] parts)
        {
            Assert.AreSame(lead, group.Lead);
            CollectionAssert.AreEqual(parts, group.Parts.ToArray());
        }

        /// <summary>A cluster at <paramref name="mode"/>: its members' traces fitted at their areas, and the shared trace at <paramref name="sharedArea"/>.</summary>
        private static Cluster Cluster(int id, double mode, Trace[] traces, Trace shared, double sharedArea)
        {
            var members = traces.Select(t => new ClusterMember(t, Area(t), 20.0, 1.0)).ToList();
            if (shared != null)
                members.Add(new ClusterMember(shared, sharedArea, 10.0, 0.5));
            return new Cluster(new ElutionTemplate(id, PEAK.WithModeAt(mode), traces.Where(t => t.IsAnchor).Select(t => t.Id).ToList(),
                TemplateSource.anchors), members.OrderByDescending(m => m.Amplitude).ToList(), ClusterRejection.none);
        }

        /// <summary>A trace of the run's peak at <paramref name="mode"/> with area <paramref name="area"/>.</summary>
        private static Trace Peak(int id, bool isAnchor, double mz, double mode, double area)
        {
            var shape = PEAK.WithModeAt(mode);
            return new Trace(id, isAnchor, mz, 1, Enumerable.Range(0, SCANS).Select(i => area * shape.Density(i * CYCLE_MINUTES)).ToArray());
        }

        private static double Area(Trace trace)
        {
            return trace.Dense().Sum() * CYCLE_MINUTES;
        }

        /// <summary>A cluster's boundaries: its template's 5% height crossings.</summary>
        private static (double Start, double End) Bounds(Cluster cluster)
        {
            return cluster.Template.Shape.HeightCrossings(0.05);
        }

        private static double Fwhm()
        {
            var (left, right) = PEAK.HeightCrossings(0.5);
            return right - left;
        }
    }
}
