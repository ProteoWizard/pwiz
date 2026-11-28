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
using pwiz.Osprey.Chromatography;
using pwiz.Quasar.Core.Clustering;
using pwiz.Quasar.Core.Elution;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// The steps of the window clustering (spec Stages 2c to 3d) one at a time, each on a
    /// synthetic window built so the answer is known: the sub-scan apex, the segments, the
    /// sampled window layout and its forward selection, the correlation prescreen, the anchor
    /// components, grouping with and without the template refit, the residual pass, and the
    /// acceptance settings. Windows are sampled every 1.1 s with peaks about 4 s wide.
    /// </summary>
    [TestClass]
    public class CoreWindowClustererTest
    {
        private const double CYCLE_MINUTES = 1.1 / 60.0;

        /// <summary>The run's typical shape, the prior of every test here.</summary>
        private static readonly EmgShape TYPICAL = new EmgShape(0.0, 0.028, 0.014);

        private static readonly NoiseModel COUNTS = new NoiseModel(1.0, 1.0);

        [TestMethod]
        public void TestSubScanApexAndSegment()
        {
            var rt = new[] { 10.0, 10.1, 10.2, 10.3, 10.4 };

            // A symmetric triplet: the vertex is the scan itself.
            Assert.AreEqual(10.2, WindowClusterer.SubScanApex(rt, new[] { 0.0, 1.0, 2.0, 1.0, 0.0 }, 2), 1e-12);

            // An asymmetric one: the parabola through (-1, 1), (0, 3), (1, 2) peaks at +1/6 scan,
            // and its mirror image at -1/6.
            Assert.AreEqual(10.2 + 0.1 / 6.0, WindowClusterer.SubScanApex(rt, new[] { 0.0, 1.0, 3.0, 2.0, 0.0 }, 2), 1e-12);
            Assert.AreEqual(10.2 - 0.1 / 6.0, WindowClusterer.SubScanApex(rt, new[] { 0.0, 2.0, 3.0, 1.0, 0.0 }, 2), 1e-12);

            // A vertex more than half a scan away is held at half a scan.
            Assert.AreEqual(10.25, WindowClusterer.SubScanApex(rt, new[] { 0.0, 0.0, 2.0, 3.0, 0.0 }, 2), 1e-12);
            Assert.AreEqual(10.15, WindowClusterer.SubScanApex(rt, new[] { 0.0, 3.0, 2.0, 0.0, 0.0 }, 2), 1e-12);

            // Each side uses its own spacing on an uneven axis.
            var uneven = new[] { 10.0, 10.1, 10.4 };
            Assert.AreEqual(10.1 + 0.3 / 6.0, WindowClusterer.SubScanApex(uneven, new[] { 1.0, 3.0, 2.0 }, 1), 1e-12);
            Assert.AreEqual(10.1 - 0.1 / 6.0, WindowClusterer.SubScanApex(uneven, new[] { 2.0, 3.0, 1.0 }, 1), 1e-12);

            // No maximum (flat, or a valley), and the two ends: the scan itself.
            Assert.AreEqual(10.2, WindowClusterer.SubScanApex(rt, new[] { 0.0, 2.0, 2.0, 2.0, 0.0 }, 2));
            Assert.AreEqual(10.2, WindowClusterer.SubScanApex(rt, new[] { 0.0, 2.0, 1.0, 2.0, 0.0 }, 2));
            Assert.AreEqual(10.0, WindowClusterer.SubScanApex(rt, new[] { 3.0, 1.0, 0.0, 0.0, 0.0 }, 0));
            Assert.AreEqual(10.4, WindowClusterer.SubScanApex(rt, new[] { 0.0, 0.0, 0.0, 1.0, 3.0 }, 4));

            // The segment: the scans inside the template's 5% crossings, padded on both sides and
            // clamped to the axis.
            var axis = Axis(60);
            var settings = Settings();
            var clusterer = new WindowClusterer(settings);
            foreach (double apex in new[] { axis[1], axis[30] + 0.37 * CYCLE_MINUTES, axis[58] })
            {
                var shape = TYPICAL.WithModeAt(apex);
                var (left, right) = shape.HeightCrossings(TemplateFit.SUPPORT_FRACTION);
                int firstInside = Array.FindIndex(axis, t => t >= left);
                int lastInside = Array.FindLastIndex(axis, t => t < right);
                foreach (int padding in new[] { 0, 2, 5 })
                {
                    settings.SegmentPadding = padding;
                    var (start, end) = clusterer.Segment(shape, axis);
                    Assert.AreEqual(Math.Max(0, firstInside - padding), start, @"start at " + apex + @" padding " + padding);
                    Assert.AreEqual(Math.Min(axis.Length - 1, lastInside + padding), end, @"end at " + apex + @" padding " + padding);
                }
            }
        }

        [TestMethod]
        public void TestWindowLayoutLocalFits()
        {
            var rt = Axis(120);
            var settings = Settings();
            var clusterer = new WindowClusterer(settings);
            var first = TYPICAL.WithModeAt(rt[40] + 0.3 * CYCLE_MINUTES);
            var next = first.WithModeAt(first.Mode + CYCLE_MINUTES);
            var far = TYPICAL.WithModeAt(rt[80]);
            var farNeighbor = TYPICAL.WithModeAt(rt[83]);
            var shapes = new[] { first, next, far, farNeighbor };
            var layout = Layout(clusterer, rt, shapes);

            // Each segment is the clusterer's, and each template is sampled, over its own segment
            // and those of the templates overlapping it, to exactly its density at the scan times.
            for (int k = 0; k < shapes.Length; k++)
            {
                Assert.AreEqual(clusterer.Segment(shapes[k], rt), layout.Segments[k]);
                var (from, to) = layout.Segments[k];
                foreach (var (start, end) in layout.Segments.Where(s => s.End >= layout.Segments[k].Start &&
                                                                        s.Start <= layout.Segments[k].End))
                {
                    from = Math.Min(from, start);
                    to = Math.Max(to, end);
                }

                for (int scan = from; scan <= to; scan++)
                    Assert.AreEqual(shapes[k].Density(rt[scan]), layout.Density(k, scan), @"template " + k + @" scan " + scan);
            }

            Assert.IsTrue(layout.Segments[0].End >= layout.Segments[1].Start, @"the first two overlap");
            Assert.IsTrue(layout.Segments[1].End < layout.Segments[2].Start, @"the last two are apart");

            // Forward selection between two templates a scan apart: a trace of the first peptide
            // only is fitted to the first template alone, exactly as a direct fit to it.
            var random = new Random(5);
            var single = rt.Select(t => (double)SyntheticCounts.Poisson(random, 40.0 * first.Density(t) + 2.0)).ToArray();
            var singleFits = layout.LocalFits(single);
            Assert.AreEqual(1, singleFits.Count, Describe(singleFits));
            Assert.AreEqual(0, singleFits[0].Template);
            AssertSameAsDirect(singleFits[0].Fit, rt, single, layout.Segments[0], new[] { first }, settings);
            Assert.AreEqual(40.0, singleFits[0].Fit.Amplitude, 0.15 * 40.0);

            // A trace of both peptides is fitted to both, each in a fit with the other.
            var both = rt.Select(t => 40.0 * first.Density(t) + 25.0 * next.Density(t) + 2.0).ToArray();
            var bothFits = layout.LocalFits(both);
            Assert.AreEqual(2, bothFits.Count, Describe(bothFits));
            var firstFit = bothFits.Single(f => f.Template == 0).Fit;
            var nextFit = bothFits.Single(f => f.Template == 1).Fit;
            Assert.AreEqual(40.0, firstFit.Amplitude, 1e-6);
            Assert.AreEqual(25.0, nextFit.Amplitude, 1e-6);
            Assert.IsTrue(firstFit.IsMember && nextFit.IsMember);
            AssertSameAsDirect(firstFit, rt, both, layout.Segments[0], new[] { first, next }, settings);
            AssertSameAsDirect(nextFit, rt, both, layout.Segments[1], new[] { next, first }, settings);

            // The clusterer of a window whose scans have their own exposures fits with them: its
            // noise is the run's with the window's exposures, and its local fits are the direct fits
            // with that noise, weighted differently from the fits without them.
            var exposure = rt.Select((_, i) => 0.5 + 0.1 * (i % 7)).ToArray();
            var exposed = new WindowClusterer(settings, exposure);
            Assert.IsNull(clusterer.Noise.Exposure);
            CollectionAssert.AreEqual(exposure, exposed.Noise.Exposure.ToArray());
            Assert.AreEqual(settings.Noise.IntensityPerIon, exposed.Noise.IntensityPerIon);
            Assert.AreEqual(settings.Noise.BaselineVariance, exposed.Noise.BaselineVariance);
            var exposedFits = Layout(exposed, rt, shapes).LocalFits(single);
            Assert.AreEqual(1, exposedFits.Count, Describe(exposedFits));
            Assert.AreEqual(0, exposedFits[0].Template);
            AssertSameAsDirect(exposedFits[0].Fit, rt, single, layout.Segments[0], new[] { first }, settings, exposed.Noise);
            Assert.AreNotEqual(singleFits[0].Fit.Amplitude, exposedFits[0].Fit.Amplitude);

            // The prescreen: a template at the start of the axis, whose segment is clamped there so
            // its peak sits in the segment's first third, and a trace of its peptide on a steep
            // rising baseline. The baseline columns take the rise exactly, so the template explains
            // the trace, but over the segment the trace correlates negatively with it. Without the
            // prescreen it is a member; at a prescreen of 0 it is never fitted.
            var early = TYPICAL.WithModeAt(rt[2] + 0.3 * CYCLE_MINUTES);
            var earlyLayout = Layout(clusterer, rt, new[] { early });
            var (earlyStart, earlyEnd) = earlyLayout.Segments[0];
            Assert.AreEqual(0, earlyStart);
            var rising = rt.Select(t => 30.0 * early.Density(t) + 2000.0 * (t - rt[0]) / (rt[earlyEnd] - rt[0])).ToArray();
            Assert.IsTrue(Pearson(rising, earlyLayout, 0) < 0.0, @"correlation " + Pearson(rising, earlyLayout, 0));
            var unscreened = earlyLayout.LocalFits(rising);
            Assert.AreEqual(1, unscreened.Count(f => f.Fit.IsMember), Describe(unscreened));
            Assert.AreEqual(30.0, unscreened[0].Fit.Amplitude, 1e-6);
            settings.PrescreenCorrelation = 0.0;
            Assert.AreEqual(0, earlyLayout.LocalFits(rising).Count);
            // A positively correlated trace passes the same prescreen unchanged.
            AssertSameFits(singleFits, layout.LocalFits(single));

            // Negative infinity skips the correlation altogether, and gives what any threshold
            // below -1 does.
            foreach (var (traceLayout, trace) in new[] { (layout, single), (layout, both), (earlyLayout, rising) })
            {
                settings.PrescreenCorrelation = double.NegativeInfinity;
                var skipped = traceLayout.LocalFits(trace);
                settings.PrescreenCorrelation = -1.5;
                AssertSameFits(skipped, traceLayout.LocalFits(trace));
            }

            settings.PrescreenCorrelation = double.NegativeInfinity;

            // MinMemberPoints: a trace with two points under the first template joins it only when
            // two points are enough.
            int apex = Array.FindIndex(rt, t => t >= first.Mode);
            var twoPoints = new double[rt.Length];
            twoPoints[apex - 1] = 250.0;
            twoPoints[apex] = 300.0;
            Assert.AreEqual(0, layout.LocalFits(twoPoints).Count);
            settings.MinMemberPoints = 2;
            var twoPointFits = layout.LocalFits(twoPoints);
            Assert.AreEqual(1, twoPointFits.Count(f => f.Fit.IsMember), Describe(twoPointFits));
            settings.MinMemberPoints = WindowClusterSettings.DEFAULT_MIN_MEMBER_POINTS;

            // MinSupportPoints: one more than the templates' significant scans admits no member.
            int support = Enumerable.Range(0, 2).Max(k =>
            {
                var (left, right) = shapes[k].HeightCrossings(TemplateFit.SUPPORT_FRACTION);
                return TemplateFit.CountWithin(rt, layout.Segments[k].Start, layout.Segments[k].End, left, right);
            });
            settings.MinSupportPoints = support;
            Assert.IsTrue(layout.LocalFits(single).Any(f => f.Fit.IsMember));
            settings.MinSupportPoints = support + 1;
            Assert.AreEqual(0, layout.LocalFits(single).Count);
            Assert.AreEqual(0, layout.LocalFits(both).Count);
        }

        [TestMethod]
        public void TestAnchorComponentsAndGrouping()
        {
            // Lone anchors, noiseless, peaking 0.4 scan after a scan. Only anchor peaks the run's
            // typical shape explains become components: a peak of area 3 (apex about 35 ions) does,
            // a peak of area 0.2 (apex about 2 ions) does not though the wavelet finds it, and a
            // peak on a centroid trace is never searched. An anchor with two peaks gives two.
            var rt = Axis(150);
            var settings = Settings();
            settings.MaxResidualPasses = 0;
            settings.RefitTemplates = true;
            var traces = new List<Trace>();
            int strong = AddTrace(traces, rt, true, (TYPICAL.WithModeAt(rt[30] + 0.4 * CYCLE_MINUTES), 3.0));
            int weak = AddTrace(traces, rt, true, (TYPICAL.WithModeAt(rt[60] + 0.4 * CYCLE_MINUTES), 0.2));
            AddTrace(traces, rt, false, (TYPICAL.WithModeAt(rt[90] + 0.4 * CYCLE_MINUTES), 30.0));
            int twoPeaks = AddTrace(traces, rt, true, (TYPICAL.WithModeAt(rt[110] + 0.4 * CYCLE_MINUTES), 3.0),
                (TYPICAL.WithModeAt(rt[130] + 0.4 * CYCLE_MINUTES), 3.0));

            // The preconditions of the weak anchor: the wavelet finds its peak, the template fit
            // does not explain it.
            var weakValues = traces[weak].Dense();
            var kernel = CwtPeakDetector.MexicanHatKernel(settings.CwtScaleScans,
                (int)Math.Ceiling(5.0 * settings.CwtScaleScans));
            var weakPeaks = CwtPeakDetector.FindPeaks(CwtPeakDetector.Convolve(weakValues, kernel), weakValues, rt, 0.0);
            Assert.AreEqual(1, weakPeaks.Count);
            var weakProvisional = TYPICAL.WithModeAt(rt[weakPeaks[0].ApexIndex]);
            var (weakStart, weakEnd) = new WindowClusterer(settings).Segment(weakProvisional, rt);
            var weakFit = TemplateFit.Fit(rt, weakValues, weakStart, weakEnd, new[] { weakProvisional }, COUNTS);
            Assert.IsTrue(weakFit.DeltaChiSquare[0] < settings.MembershipThreshold, @"weak statistic " + weakFit.DeltaChiSquare[0]);

            var result = new WindowClusterer(settings).Run(rt, traces, Array.Empty<EmgShape>());
            Assert.AreEqual(3, result.Templates.Count, string.Join(@"; ", result.Templates));
            Assert.IsTrue(result.Templates.All(t => t.Source == TemplateSource.anchors));
            var byMode = result.Templates.OrderBy(t => t.Shape.Mode).ToList();
            CollectionAssert.AreEqual(new[] { strong }, byMode[0].AnchorTraceIds.ToArray());
            CollectionAssert.AreEqual(new[] { twoPeaks }, byMode[1].AnchorTraceIds.ToArray());
            CollectionAssert.AreEqual(new[] { twoPeaks }, byMode[2].AnchorTraceIds.ToArray());

            // With the refit, a lone anchor keeps the run's typical shape, at its peak's highest scan.
            var peakScans = new[]
            {
                ArgMax(traces[strong].Dense(), 20, 40), ArgMax(traces[twoPeaks].Dense(), 100, 120),
                ArgMax(traces[twoPeaks].Dense(), 120, 140)
            };
            foreach (var (template, scan) in byMode.Zip(peakScans, (t, s) => (t, s)))
            {
                Assert.AreEqual(rt[scan], template.Shape.Mode, 1e-12);
                Assert.AreEqual(TYPICAL.Sigma, template.Shape.Sigma);
                Assert.AreEqual(TYPICAL.Tau, template.Shape.Tau);
            }

            // Without the refit, a lone anchor's template keeps the typical shape but sits at the
            // peak's apex between scans: the vertex of the wavelet response around its highest scan.
            var fixedLoneSettings = Settings();
            fixedLoneSettings.MaxResidualPasses = 0;
            fixedLoneSettings.RefitTemplates = false;
            var fixedLone = new WindowClusterer(fixedLoneSettings).Run(rt, traces, Array.Empty<EmgShape>())
                .Templates.OrderBy(t => t.Shape.Mode).ToList();
            Assert.AreEqual(3, fixedLone.Count, string.Join(@"; ", fixedLone));
            var loneKernel = CwtPeakDetector.MexicanHatKernel(fixedLoneSettings.CwtScaleScans,
                (int)Math.Ceiling(5.0 * fixedLoneSettings.CwtScaleScans));
            var loneTraces = new[] { strong, twoPeaks, twoPeaks };
            for (int i = 0; i < fixedLone.Count; i++)
            {
                var cwt = CwtPeakDetector.Convolve(traces[loneTraces[i]].Dense(), loneKernel);
                double expected = WindowClusterer.SubScanApex(rt, cwt, peakScans[i]);
                Assert.AreEqual(expected, fixedLone[i].Shape.Mode, 1e-12);
                Assert.AreNotEqual(rt[peakScans[i]], fixedLone[i].Shape.Mode);
                Assert.AreEqual(TYPICAL.Sigma, fixedLone[i].Shape.Sigma);
                Assert.AreEqual(TYPICAL.Tau, fixedLone[i].Shape.Tau);
            }

            // Grouping without the refit: two symmetric anchor peaks centered on consecutive
            // scans, 3:1, under constant noise so their component areas are exactly 3:1. The
            // template keeps the typical shape and sits at the amplitude-weighted apex.
            var fixedSettings = Settings(new NoiseModel(0.0, 1.0));
            fixedSettings.MaxResidualPasses = 0;
            fixedSettings.RefitTemplates = false;
            var pair = new List<Trace>
            {
                new Trace(0, true, 500.0, 1, GaussianOnScans(rt.Length, 60, 300.0, fixedSettings.CwtScaleScans)),
                new Trace(1, true, 600.0, 1, GaussianOnScans(rt.Length, 61, 100.0, fixedSettings.CwtScaleScans))
            };
            var fixedResult = new WindowClusterer(fixedSettings).Run(rt, pair, Array.Empty<EmgShape>());
            Assert.AreEqual(1, fixedResult.Templates.Count, string.Join(@"; ", fixedResult.Templates));
            var fixedTemplate = fixedResult.Templates[0].Shape;
            CollectionAssert.AreEquivalent(new[] { 0, 1 }, fixedResult.Templates[0].AnchorTraceIds.ToArray());
            Assert.AreEqual((3.0 * rt[60] + rt[61]) / 4.0, fixedTemplate.Mode, 1e-9);
            Assert.AreEqual(TYPICAL.Sigma, fixedTemplate.Sigma);
            Assert.AreEqual(TYPICAL.Tau, fixedTemplate.Tau);

            // With the refit, four anchors of a wider true shape than the run's typical one give a
            // template at the true apex and width, its tail most of the way from the typical one
            // to the truth (over the segment the baseline can take part of a tail, and the prior
            // keeps a share). Without the refit the template keeps the typical shape, placed within
            // half a scan of the true apex.
            var truth = new EmgShape(0.0, 0.034, 0.02).WithModeAt(rt[70] + 0.3 * CYCLE_MINUTES);
            var group = new List<Trace>();
            foreach (double area in new[] { 30.0, 20.0, 15.0, 10.0 })
                AddTrace(group, rt, true, (truth, area));
            var refitSettings = Settings();
            refitSettings.MaxResidualPasses = 0;
            refitSettings.RefitTemplates = true;
            var refit =new WindowClusterer(refitSettings).Run(rt, group, Array.Empty<EmgShape>());
            Assert.AreEqual(1, refit.Templates.Count, string.Join(@"; ", refit.Templates));
            Assert.AreEqual(4, refit.Templates[0].AnchorTraceIds.Count);
            var refitShape = refit.Templates[0].Shape;
            Assert.AreEqual(truth.Mode, refitShape.Mode, 0.05 * truth.Sigma, refitShape.ToString());
            Assert.AreEqual(truth.Sigma, refitShape.Sigma, 0.03 * truth.Sigma, refitShape.ToString());
            Assert.IsTrue(Math.Abs(refitShape.Tau - truth.Tau) < 0.75 * Math.Abs(TYPICAL.Tau - truth.Tau),
                refitShape.ToString());
            refitSettings.RefitTemplates = false;
            var unrefit = new WindowClusterer(refitSettings).Run(rt, group, Array.Empty<EmgShape>());
            Assert.AreEqual(1, unrefit.Templates.Count, string.Join(@"; ", unrefit.Templates));
            Assert.AreEqual(TYPICAL.Sigma, unrefit.Templates[0].Shape.Sigma);
            Assert.AreEqual(TYPICAL.Tau, unrefit.Templates[0].Shape.Tau);
            Assert.AreEqual(truth.Mode, unrefit.Templates[0].Shape.Mode, 0.5 * CYCLE_MINUTES);

            // Members are rechecked after the refit. Three anchors peak half a scan before their
            // highest scan, where the provisional template sits; a weak anchor peaks 1.3 scans
            // after that scan. The provisional template explains the weak one and it joins; the
            // refit moves the template to the group's true apex, which no longer explains it, so
            // it is released and seeds a template of its own.
            var groupShape = TYPICAL.WithModeAt(rt[59] + 0.5 * CYCLE_MINUTES);
            var recheck = new List<Trace>();
            foreach (double area in new[] { 30.0, 25.0, 20.0 })
                AddTrace(recheck, rt, true, (groupShape, area));
            int released = AddTrace(recheck, rt, true, (TYPICAL.WithModeAt(rt[61] + 0.3 * CYCLE_MINUTES), 0.6));
            var recheckSettings = Settings();
            recheckSettings.MaxResidualPasses = 0;
            recheckSettings.RefitTemplates = true;
            var recheckClusterer = new WindowClusterer(recheckSettings);
            var recheckResult = recheckClusterer.Run(rt, recheck, Array.Empty<EmgShape>());
            Assert.AreEqual(2, recheckResult.Templates.Count, string.Join(@"; ", recheckResult.Templates));
            CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, recheckResult.Templates[0].AnchorTraceIds.ToArray());
            CollectionAssert.AreEqual(new[] { released }, recheckResult.Templates[1].AnchorTraceIds.ToArray());
            Assert.AreEqual(groupShape.Mode, recheckResult.Templates[0].Shape.Mode, 0.02 * CYCLE_MINUTES);

            // The preconditions: the weak anchor's peak is a component, within the apex tolerance
            // of the provisional template, which explains it; the refitted template does not.
            var weakTrace = recheck[released].Dense();
            int groupScan = ArgMax(recheck[0].Dense(), 50, 70);
            int weakScan = ArgMax(weakTrace, 50, 70);
            Assert.AreEqual(60, groupScan);
            Assert.IsTrue(rt[weakScan] - rt[groupScan] <= recheckSettings.ApexTolerance);
            double threshold = recheckSettings.MembershipThreshold;
            Assert.IsTrue(DeltaChiSquare(recheckClusterer, rt, weakTrace, TYPICAL.WithModeAt(rt[weakScan])) > threshold);
            Assert.IsTrue(DeltaChiSquare(recheckClusterer, rt, weakTrace, TYPICAL.WithModeAt(rt[groupScan])) > threshold);
            Assert.IsTrue(DeltaChiSquare(recheckClusterer, rt, weakTrace, recheckResult.Templates[0].Shape) < threshold);
        }

        [TestMethod]
        public void TestResidualPass()
        {
            // A weak peptide 3 scans after a strong one, whose three anchors are all shared with the
            // strong peptide's fragments, so in the first pass its signal is a shoulder on the
            // strong peaks. Its own fragments are centroid traces, which never seed a template.
            var rt = Axis(150);
            var strong = TYPICAL.WithModeAt(rt[60] + 0.3 * CYCLE_MINUTES);
            var weak = TYPICAL.WithModeAt(strong.Mode + 3.0 * CYCLE_MINUTES);
            var traces = new List<Trace>();
            var strongIds = new List<int>();
            var weakIds = new List<int>();
            foreach (double area in new[] { 30.0, 22.0, 15.0 })
                strongIds.Add(AddTrace(traces, rt, true, (strong, area)));
            foreach (double area in new[] { 25.0, 18.0, 12.0, 9.0, 7.0 })
                strongIds.Add(AddTrace(traces, rt, false, (strong, area)));
            foreach (var (strongArea, weakArea) in new[] { (20.0, 5.0), (16.0, 4.0), (12.0, 3.0) })
            {
                int shared = AddTrace(traces, rt, true, (strong, strongArea), (weak, weakArea));
                strongIds.Add(shared);
                weakIds.Add(shared);
            }

            foreach (double area in new[] { 8.0, 6.0, 5.0, 4.0, 3.0, 2.5 })
                weakIds.Add(AddTrace(traces, rt, false, (weak, area)));

            // One pass finds only the strong peptide.
            var settings = Settings();
            settings.MaxResidualPasses = 0;
            var firstPass = new WindowClusterer(settings).Run(rt, traces, Array.Empty<EmgShape>());
            Assert.AreEqual(1, firstPass.Templates.Count, string.Join(@"; ", firstPass.Templates));
            Assert.AreEqual(strong.Mode, firstPass.Templates[0].Shape.Mode, 0.5 * CYCLE_MINUTES);

            // The residual pass finds the weak one in what the strong template leaves, and its
            // cluster is accepted with its own fragments and the shared anchors.
            settings.MaxResidualPasses = 1;
            var progress = new List<string>();
            var clusterer = new WindowClusterer(settings) { Progress = progress.Add };
            var result = clusterer.Run(rt, traces, Array.Empty<EmgShape>());
            Assert.AreEqual(2, result.Templates.Count, string.Join(@"; ", result.Templates));
            Assert.AreEqual(result.Profile, string.Concat(progress), @"each stage is reported as it finishes");
            var found = result.Templates[1];
            Assert.AreEqual(TemplateSource.residual_pass, found.Source);
            Assert.AreEqual(weak.Mode, found.Shape.Mode, CYCLE_MINUTES);
            CollectionAssert.AreEquivalent(weakIds.Take(3).ToArray(), found.AnchorTraceIds.ToArray());
            var weakCluster = result.Clusters.Single(c => c.Template == found);
            Assert.IsTrue(weakCluster.IsAccepted, weakCluster.ToString());
            var weakMembers = weakCluster.Members.Select(m => m.Trace.Id).ToHashSet();
            Assert.IsTrue(weakIds.All(weakMembers.Contains), weakCluster.ToString());
            var strongCluster = result.Clusters.Single(c => c.Template == result.Templates[0]);
            Assert.IsTrue(strongCluster.IsAccepted);
            Assert.IsTrue(strongIds.All(strongCluster.Members.Select(m => m.Trace.Id).Contains));
        }

        [TestMethod]
        public void TestAcceptanceAndClusterCounts()
        {
            // One noiseless peptide: three anchors and five centroid fragments, all members.
            var rt = Axis(100);
            var peptide = TYPICAL.WithModeAt(rt[50] + 0.2 * CYCLE_MINUTES);
            var traces = new List<Trace>();
            foreach (double area in new[] { 30.0, 22.0, 15.0 })
                AddTrace(traces, rt, true, (peptide, area));
            foreach (double area in new[] { 25.0, 18.0, 12.0, 9.0, 7.0 })
                AddTrace(traces, rt, false, (peptide, area));

            foreach (var (minMembers, minAnchors, rejection) in new[]
                     {
                         (WindowClusterSettings.DEFAULT_MIN_MEMBERS, WindowClusterSettings.DEFAULT_MIN_ANCHORS, ClusterRejection.none),
                         (8, 3, ClusterRejection.none),
                         (9, 3, ClusterRejection.too_few_members),
                         (8, 4, ClusterRejection.no_anchor_member),
                         (9, 4, ClusterRejection.no_anchor_member)
                     })
            {
                var settings = Settings();
                settings.MinMembers = minMembers;
                settings.MinAnchors = minAnchors;
                var result = new WindowClusterer(settings).Run(rt, traces, Array.Empty<EmgShape>());
                var cluster = result.Clusters.Single();
                Assert.AreEqual(rejection, cluster.Rejection, @"members " + minMembers + @" anchors " + minAnchors);
                Assert.AreEqual(rejection == ClusterRejection.none, cluster.IsAccepted);
                Assert.AreEqual(8, cluster.Members.Count);
                Assert.AreEqual(3, cluster.AnchorCount);
                Assert.AreEqual(0, cluster.SharedCount);
                Assert.IsTrue(cluster.Members.Zip(cluster.Members.Skip(1), (a, b) => a.Amplitude >= b.Amplitude).All(x => x),
                    @"members by descending amplitude");
            }

            // MinSupportPoints at the anchor components: the provisional template at the peak's
            // scan is significant on a known number of scans; one more admits no component.
            var provisional = TYPICAL.WithModeAt(rt[Array.FindIndex(traces[0].Dense(), v => v == traces[0].Dense().Max())]);
            int support = TemplateFit.SupportPointCount(provisional, rt);
            var supportSettings = Settings();
            supportSettings.MinSupportPoints = support;
            Assert.AreEqual(1, new WindowClusterer(supportSettings).Run(rt, traces, Array.Empty<EmgShape>()).Templates.Count);
            supportSettings.MinSupportPoints = support + 1;
            var none = new WindowClusterer(supportSettings).Run(rt, traces, Array.Empty<EmgShape>());
            Assert.AreEqual(0, none.Templates.Count);
            Assert.AreEqual(0, none.Clusters.Count);

            // A fragment shared by two co-eluting peptides is a member of both, at about its true
            // areas, each cluster's share being its amplitude over the two.
            var second = TYPICAL.WithModeAt(peptide.Mode + 0.1);
            var two = new List<Trace>(traces);
            foreach (double area in new[] { 28.0, 20.0, 14.0 })
                AddTrace(two, rt, true, (second, area));
            foreach (double area in new[] { 24.0, 17.0, 11.0, 8.0, 6.0 })
                AddTrace(two, rt, false, (second, area));
            int sharedId = AddTrace(two, rt, false, (peptide, 12.0), (second, 8.0));
            var shared = new WindowClusterer(Settings()).Run(rt, two, Array.Empty<EmgShape>());
            var accepted = shared.Clusters.Where(c => c.IsAccepted).OrderBy(c => c.Template.Shape.Mode).ToList();
            Assert.AreEqual(2, accepted.Count, string.Join(@"; ", shared.Clusters));
            var inFirst = accepted[0].Members.Single(m => m.Trace.Id == sharedId);
            var inSecond = accepted[1].Members.Single(m => m.Trace.Id == sharedId);
            Assert.AreEqual(12.0, inFirst.Amplitude, 0.05 * 12.0);
            Assert.AreEqual(8.0, inSecond.Amplitude, 0.05 * 8.0);
            Assert.AreEqual(inFirst.Amplitude / (inFirst.Amplitude + inSecond.Amplitude), inFirst.SharedFraction, 1e-12);
            Assert.AreEqual(1.0, inFirst.SharedFraction + inSecond.SharedFraction, 1e-12);
            Assert.IsTrue(inFirst.IsShared && inSecond.IsShared);
            Assert.AreEqual(1, accepted[0].SharedCount);
            Assert.AreEqual(1, accepted[1].SharedCount);

            // The counts of a cluster built directly.
            var template = new ElutionTemplate(5, TYPICAL, new[] { 1, 2 }, TemplateSource.anchors);
            var members = new[]
            {
                Member(1, true, 1.0), Member(2, true, 0.4), Member(3, false, 1.0), Member(4, false, 0.7),
                Member(5, false, 0.999999)
            };
            var built = new Cluster(template, members, ClusterRejection.none);
            Assert.AreEqual(2, built.AnchorCount);
            Assert.AreEqual(3, built.SharedCount);
            Assert.IsTrue(built.IsAccepted);
            Assert.IsFalse(members[0].IsShared);
            Assert.IsTrue(members[4].IsShared);
            Assert.IsFalse(new Cluster(template, members, ClusterRejection.too_few_members).IsAccepted);
        }

        [TestMethod]
        public void TestWindowClusterSettings()
        {
            // The apex tolerance is half the typical shape's FWHM, and the wavelet scale is its
            // sigma in scans.
            var settings = Settings();
            var (left, right) = TYPICAL.HeightCrossings(0.5);
            Assert.AreEqual(0.5 * (right - left), settings.ApexTolerance, 1e-15);
            Assert.AreEqual(TYPICAL.Sigma / CYCLE_MINUTES, settings.CwtScaleScans, 1e-12);
            Assert.AreEqual(CYCLE_MINUTES, settings.CycleTime);

            // Near the Gaussian limit, half the FWHM is sqrt(2 ln 2) sigma.
            var gaussian = new WindowClusterSettings(new EmgShapePrior(0.03, 0.03e-4), COUNTS, CYCLE_MINUTES);
            Assert.AreEqual(Math.Sqrt(2.0 * Math.Log(2.0)) * 0.03, gaussian.ApexTolerance, 3e-4 * 0.03);

            Assert.AreEqual(TemplateFit.DEFAULT_MEMBERSHIP_THRESHOLD, settings.MembershipThreshold);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_MIN_MEMBERS, settings.MinMembers);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_MIN_ANCHORS, settings.MinAnchors);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_MAX_RESIDUAL_PASSES, settings.MaxResidualPasses);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_SEGMENT_PADDING, settings.SegmentPadding);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_MAX_GROUPING_ROUNDS, settings.MaxGroupingRounds);
            Assert.AreEqual(WindowClusterSettings.DEFAULT_MIN_MEMBER_POINTS, settings.MinMemberPoints);
            Assert.AreEqual(TemplateFit.MIN_SUPPORT_POINTS, settings.MinSupportPoints);
            Assert.IsFalse(settings.RefitTemplates);
            Assert.IsTrue(double.IsNegativeInfinity(settings.PrescreenCorrelation));

            var prior = new EmgShapePrior(TYPICAL.Sigma, TYPICAL.Tau);
            Assert.ThrowsException<ArgumentNullException>(() => new WindowClusterSettings(null, COUNTS, CYCLE_MINUTES));
            Assert.ThrowsException<ArgumentNullException>(() => new WindowClusterSettings(prior, null, CYCLE_MINUTES));
            foreach (double bad in new[] { 0.0, -1.0, double.NaN })
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new WindowClusterSettings(prior, COUNTS, bad));
        }

        private static WindowClusterSettings Settings(NoiseModel noise = null)
        {
            return new WindowClusterSettings(new EmgShapePrior(TYPICAL.Sigma, TYPICAL.Tau), noise ?? COUNTS, CYCLE_MINUTES);
        }

        /// <summary><paramref name="n"/> scans of one window, one cycle apart from 19 minutes.</summary>
        private static double[] Axis(int n)
        {
            return Enumerable.Range(0, n).Select(i => 19.0 + i * CYCLE_MINUTES).ToArray();
        }

        private static WindowClusterer.WindowLayout Layout(WindowClusterer clusterer, double[] rt, IEnumerable<EmgShape> shapes)
        {
            var templates = shapes.Select((s, k) => new ElutionTemplate(k, s, Array.Empty<int>(), TemplateSource.anchors)).ToList();
            return new WindowClusterer.WindowLayout(clusterer, rt, templates);
        }

        /// <summary>Adds a noiseless trace: the sum of the contributions, at the next id, which it returns.</summary>
        private static int AddTrace(List<Trace> traces, double[] rt, bool isAnchor,
            params (EmgShape Shape, double Area)[] contributions)
        {
            int id = traces.Count;
            var values = rt.Select(t => contributions.Sum(c => c.Area * c.Shape.Density(t))).ToArray();
            traces.Add(new Trace(id, isAnchor, 300.0 + 7.1 * id, isAnchor ? 1 : 0, values));
            return id;
        }

        /// <summary>The membership statistic of a template fitted alone over its segment of the trace.</summary>
        private static double DeltaChiSquare(WindowClusterer clusterer, double[] rt, double[] values, EmgShape shape)
        {
            var (start, end) = clusterer.Segment(shape, rt);
            return TemplateFit.Fit(rt, values, start, end, new[] { shape }, COUNTS).DeltaChiSquare[0];
        }

        /// <summary>The scan of the highest value from <paramref name="from"/> to <paramref name="to"/>.</summary>
        private static int ArgMax(double[] values, int from, int to)
        {
            int best = from;
            for (int i = from + 1; i <= to; i++)
            {
                if (values[i] > values[best])
                    best = i;
            }

            return best;
        }

        /// <summary>A Gaussian of the given height and width (in scans) centered exactly on scan <paramref name="center"/>.</summary>
        private static double[] GaussianOnScans(int length, int center, double height, double widthScans)
        {
            return Enumerable.Range(0, length)
                .Select(s => height * Math.Exp(-0.5 * Math.Pow((s - center) / widthScans, 2)))
                .ToArray();
        }

        private static ClusterMember Member(int id, bool isAnchor, double sharedFraction)
        {
            return new ClusterMember(new Trace(id, isAnchor, 400.0 + id, isAnchor ? 2 : 0, new[] { 1.0 }), 10.0, 50.0,
                sharedFraction);
        }

        /// <summary>The Pearson correlation of the trace with template <paramref name="k"/>'s density over its segment.</summary>
        private static double Pearson(double[] values, WindowClusterer.WindowLayout layout, int k)
        {
            var (start, end) = layout.Segments[k];
            var x = values.Skip(start).Take(end - start + 1).ToArray();
            var y = Enumerable.Range(start, end - start + 1).Select(s => layout.Density(k, s)).ToArray();
            double mx = x.Average();
            double my = y.Average();
            double sxy = x.Select((v, i) => (v - mx) * (y[i] - my)).Sum();
            double sxx = x.Sum(v => (v - mx) * (v - mx));
            double syy = y.Sum(v => (v - my) * (v - my));
            return sxy / Math.Sqrt(sxx * syy);
        }

        /// <summary>
        /// A local fit is the direct template fit over the segment, with the template first and the
        /// others overlapping it after.
        /// </summary>
        private static void AssertSameAsDirect(WindowClusterer.LocalFit fit, double[] rt, double[] values,
            (int Start, int End) segment, EmgShape[] templates, WindowClusterSettings settings, NoiseModel noise = null)
        {
            var direct = TemplateFit.Fit(rt, values, segment.Start, segment.End, templates, noise ?? settings.Noise, null, 1);
            Assert.AreEqual(direct.Amplitudes[0], fit.Amplitude);
            Assert.AreEqual(direct.DeltaChiSquare[0], fit.DeltaChiSquare);
            Assert.AreEqual(direct.IsMember(0, settings.MembershipThreshold, settings.MinSupportPoints), fit.IsMember);
        }

        private static void AssertSameFits(List<(int Template, WindowClusterer.LocalFit Fit)> expected,
            List<(int Template, WindowClusterer.LocalFit Fit)> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count, Describe(actual));
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].Template, actual[i].Template);
                Assert.AreEqual(expected[i].Fit.Amplitude, actual[i].Fit.Amplitude);
                Assert.AreEqual(expected[i].Fit.DeltaChiSquare, actual[i].Fit.DeltaChiSquare);
                Assert.AreEqual(expected[i].Fit.IsMember, actual[i].Fit.IsMember);
            }
        }

        private static string Describe(IEnumerable<(int Template, WindowClusterer.LocalFit Fit)> fits)
        {
            return string.Join(@"; ", fits.Select(f =>
                f.Template + @": " + f.Fit.Amplitude + @" " + f.Fit.DeltaChiSquare + @" " + f.Fit.IsMember));
        }
    }
}
