/*
 * Original author: Brian Pratt <bspratt .at. proteinms.net>,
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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Chemistry;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTest
{
    [TestClass]
    public class IntensityAccumulatorTest : AbstractUnitTest
    {
        private const double TARGET_MZ = 500.0;
        private const double EPSILON = 1e-9;

        [TestMethod]
        public void TestIntensityAccumulator()
        {
            TestSummedIntensityWeightedMean();
            TestSummedSingleIonMobility();
            TestBasePeakKeepsMostIntense();
            TestNotTracking();
            TestNullIonMobilityIgnored();
            TestObservedIonMobilityAggregate();
            TestObservedIonMobilityHighEnergyOffset();
            TestObservedIonMobilityNeutralLoss();
        }

        // A precursor transition with a neutral loss is a fragment ion with its own mobility, extracted
        // from MS2 spectra rather than MS1, and has no isotope distribution. It is left out of the
        // observed IM when the precursor has MS1 isotope transitions (where its area weight would
        // otherwise swamp their abundance weights), and counts only when it is all there is.
        private static void TestObservedIonMobilityNeutralLoss()
        {
            const double precursorIm = 3.477, window = 0.2;
            var peptide = new Peptide(@"PEPTIDEK");
            var transitionGroup = new TransitionGroup(peptide, Adduct.DOUBLY_PROTONATED, IsotopeLabelType.light);
            var nodeM = MakeIsotopeTransition(transitionGroup, 0, 0.6f);
            var nodeM1 = MakeIsotopeTransition(transitionGroup, 1, 0.3f);
            var waterLoss = new TransitionLosses(new List<TransitionLoss>
                { new TransitionLoss(null, new FragmentLoss(@"H2O"), MassType.Monoisotopic) }, MassType.Monoisotopic);
            var nodeLoss = new TransitionDocNode(new Transition(transitionGroup, IonType.precursor, 7, 0, Adduct.DOUBLY_PROTONATED),
                waterLoss, TypedMass.ZERO_MONO_MASSH, TransitionDocNode.TransitionQuantInfo.DEFAULT, ExplicitTransitionValues.EMPTY);
            Assert.IsFalse(nodeLoss.HasDistInfo);
            Assert.IsFalse(nodeLoss.IsMs1);
            var fileId = new ChromFileInfoId();

            // The large loss area would otherwise make the mean nearly the loss ion's IM (3.10)
            var withIsotopes = new[]
            {
                (nodeLoss, MakeChromInfo(fileId, precursorIm, window, 3.10f, 100000)),
                (nodeM, MakeChromInfo(fileId, precursorIm, window, 3.40f, 1000)),
                (nodeM1, MakeChromInfo(fileId, precursorIm, window, 3.43f, 500))
            };
            var result = ObservedIonMobilityCalculator.Calculate(withIsotopes, true, () => 0);
            Assert.AreEqual((0.6 * 3.40 + 0.3 * 3.43) / 0.9, result.IonMobility.Value, 1e-5);
            Assert.AreEqual(precursorIm, result.Target.IonMobility.Mobility.Value, 1e-9);

            // With no MS1 transitions, the loss transition is the observed IM, like a fragment (no offset here)
            var lossOnly = new[]
            {
                (nodeLoss, MakeChromInfo(fileId, precursorIm, window, 3.10f, 100000))
            };
            result = ObservedIonMobilityCalculator.Calculate(lossOnly, true, () => 0);
            Assert.AreEqual(3.10, result.IonMobility.Value, 1e-5);
        }

        private static TransitionDocNode MakeIsotopeTransition(TransitionGroup transitionGroup, int massIndex, float proportion)
        {
            return new TransitionDocNode(new Transition(transitionGroup, IonType.precursor, 7, massIndex, Adduct.DOUBLY_PROTONATED),
                null, TypedMass.ZERO_MONO_MASSH,
                new TransitionDocNode.TransitionQuantInfo(new TransitionIsotopeDistInfo(massIndex + 1, proportion), null, true),
                ExplicitTransitionValues.EMPTY);
        }

        // Fragments are extracted in the high-energy frame: their stored IM filter is centered on
        // precursor IM + offset, and the offset itself is not stored with the results. Calculate
        // must use the offset the extraction used (explicit per-transition, else the precursor's)
        // to correct fragment observed IM, and must measure error against the precursor's IM.
        private static void TestObservedIonMobilityHighEnergyOffset()
        {
            const double precursorIm = 3.477, groupOffset = -0.151, explicitOffset = -0.2, window = 0.2;
            var peptide = new Peptide(@"PEPTIDEK");
            var transitionGroup = new TransitionGroup(peptide, Adduct.DOUBLY_PROTONATED, IsotopeLabelType.light);
            var nodePrecursor = MakeTransition(new Transition(transitionGroup, IonType.precursor, 7, 0, Adduct.DOUBLY_PROTONATED),
                ExplicitTransitionValues.EMPTY);
            var nodeFragment = MakeTransition(new Transition(transitionGroup, IonType.y, 3, 0, Adduct.SINGLY_PROTONATED),
                ExplicitTransitionValues.EMPTY);
            var nodeFragmentExplicit = MakeTransition(new Transition(transitionGroup, IonType.y, 4, 0, Adduct.SINGLY_PROTONATED),
                ExplicitTransitionValues.EMPTY.ChangeIonMobilityHighEnergyOffset(explicitOffset));
            var fileId = new ChromFileInfoId();

            // MS2-only: each fragment is corrected by its own offset, and the target is the precursor IM
            var ms2Only = new[]
            {
                (nodeFragment, MakeChromInfo(fileId, precursorIm + groupOffset, window, 3.37f, 100)),
                (nodeFragmentExplicit, MakeChromInfo(fileId, precursorIm + explicitOffset, window, 3.30f, 100))
            };
            var result = ObservedIonMobilityCalculator.Calculate(ms2Only, true, () => groupOffset);
            Assert.AreEqual((3.37 - groupOffset + 3.30 - explicitOffset) / 2, result.IonMobility.Value, 1e-5);
            Assert.AreEqual(precursorIm, result.Target.IonMobility.Mobility.Value, 1e-9);

            // With MS1 filtering, the precursor channel sets the target even when a fragment is listed first
            var withMs1 = new[]
            {
                (nodeFragment, MakeChromInfo(fileId, precursorIm + groupOffset, window, 3.37f, 100)),
                (nodePrecursor, MakeChromInfo(fileId, precursorIm, window, 3.383f, 100))
            };
            // and the precursor offset, which can need a spectral library lookup, is never fetched
            int offsetLookups = 0;
            result = ObservedIonMobilityCalculator.Calculate(withMs1, true, () => { offsetLookups++; return groupOffset; });
            Assert.AreEqual(3.383, result.IonMobility.Value, 1e-5);
            Assert.AreEqual(precursorIm, result.Target.IonMobility.Mobility.Value, 1e-9);
            Assert.AreEqual(0, offsetLookups);

            // Without MS1 filtering the precursor ion is extracted from MS2 spectra, in the high-energy frame
            var noMs1Filtering = new[]
            {
                (nodePrecursor, MakeChromInfo(fileId, precursorIm + groupOffset, window, 3.33f, 100))
            };
            result = ObservedIonMobilityCalculator.Calculate(noMs1Filtering, false, () => groupOffset);
            Assert.AreEqual(3.33 - groupOffset, result.IonMobility.Value, 1e-5);
            Assert.AreEqual(precursorIm, result.Target.IonMobility.Mobility.Value, 1e-9);
        }

        private static TransitionDocNode MakeTransition(Transition transition, ExplicitTransitionValues explicitValues)
        {
            return new TransitionDocNode(transition, null, TypedMass.ZERO_MONO_MASSH,
                TransitionDocNode.TransitionQuantInfo.DEFAULT, explicitValues);
        }

        private static TransitionChromInfo MakeChromInfo(ChromFileInfoId fileId, double filterIonMobility, double window,
            float observedIonMobility, float area)
        {
            // Set on the chrom info directly, since a peak would round it to its 0.01% error steps
            var peak = new ChromPeak(10f, 9.5f, 10.5f, area, 0f, area / 2, 0.4f, 0, null, 7, null);
            var filter = IonMobilityFilter.GetIonMobilityFilter(filterIonMobility, eIonMobilityUnits.drift_time_msec, window, null);
            return new TransitionChromInfo(fileId, 0, peak, filter, Annotations.EMPTY, UserSet.FALSE)
                .ChangeObservedIonMobility(observedIonMobility, null);
        }

        // The per-ion value combines the per-transition observed IMs: MS1 isotope channels
        // weighted by predicted abundance, falling back to the offset-corrected fragment
        // channels (area-weighted) for MS2-only data.
        private static void TestObservedIonMobilityAggregate()
        {
            // MS1 isotopes, abundance-weighted: 0.7*1.00 + 0.3*1.20 = 1.06
            var ms1 = new[]
            {
                new ObservedIonMobilityCalculator.Channel(true, 1.00, null, 0.7, 0),
                new ObservedIonMobilityCalculator.Channel(true, 1.20, null, 0.3, 0),
            };
            Assert.AreEqual(0.7 * 1.00 + 0.3 * 1.20, ObservedIonMobilityCalculator.Aggregate(ms1).Value, EPSILON);

            // MS2-only fallback: each fragment corrected by removing its high-energy offset
            // (-0.05 here, so 2.05 -> 2.10), then area-weighted: (100*2.10 + 50*2.20)/150.
            var ms2 = new[]
            {
                new ObservedIonMobilityCalculator.Channel(false, 2.05, null, 100, -0.05),
                new ObservedIonMobilityCalculator.Channel(false, 2.15, null, 50, -0.05),
            };
            Assert.AreEqual((100 * 2.10 + 50 * 2.20) / 150, ObservedIonMobilityCalculator.Aggregate(ms2).Value, EPSILON);

            // MS1 is preferred over MS2 when both are present (fragments ignored).
            var both = new[]
            {
                new ObservedIonMobilityCalculator.Channel(true, 1.00, null, 1.0, 0),
                new ObservedIonMobilityCalculator.Channel(false, 9.99, null, 100, 0),
            };
            Assert.AreEqual(1.00, ObservedIonMobilityCalculator.Aggregate(both).Value, EPSILON);

            // MS1 channels present but valueless keep the aggregate null - no silent MS2
            // fallback - so observed IM and the MS1-only observed CCS stay consistent (the
            // fragment fallback is only for genuinely MS2-only precursors, the ms2 case above).
            var ms1NoValue = new[]
            {
                new ObservedIonMobilityCalculator.Channel(true, null, null, 0.7, 0),
                new ObservedIonMobilityCalculator.Channel(false, 2.00, null, 100, 0),
            };
            Assert.IsNull(ObservedIonMobilityCalculator.Aggregate(ms1NoValue));

            // MS1 channel without isotope dist info (m/z-only small molecule) still
            // contributes, area-weighted, rather than being dropped.
            var ms1NoDistInfo = new[]
            {
                new ObservedIonMobilityCalculator.Channel(true, 1.33, null, 500, 0),
            };
            Assert.AreEqual(1.33, ObservedIonMobilityCalculator.Aggregate(ms1NoDistInfo).Value, EPSILON);

            // No usable channels -> null.
            Assert.IsNull(ObservedIonMobilityCalculator.Aggregate(Array.Empty<ObservedIonMobilityCalculator.Channel>()));
        }

        // Summed extractor: ObservedIonMobility is the intensity-weighted mean of the
        // IM values across the extraction band - the "intensity center of gravity" of
        // the mobilogram, accumulated the same way as mass error. Averaging the IM
        // values directly is valid because the tracked units (1/K0, drift time) map
        // linearly to CCS.
        private static void TestSummedIntensityWeightedMean()
        {
            var acc = new IntensityAccumulator(false, ChromExtractor.summed, TARGET_MZ, true);
            acc.AddPoint(TARGET_MZ, 10, 1.10);
            acc.AddPoint(TARGET_MZ, 20, 0.90);
            acc.AddPoint(TARGET_MZ, 5, 1.05);
            // Intensity-weighted mean = (10*1.10 + 20*0.90 + 5*1.05) / 35 = 34.25/35
            Assert.AreEqual(35.0, acc.TotalIntensity, EPSILON);
            Assert.AreEqual(34.25 / 35.0, acc.ObservedIonMobility, EPSILON);
        }

        // All observations at a single IM collapse to that IM regardless of intensity.
        // Covers binned drift-time data (one IM per spectrum) and single-observation cases.
        private static void TestSummedSingleIonMobility()
        {
            var acc = new IntensityAccumulator(false, ChromExtractor.summed, TARGET_MZ, true);
            acc.AddPoint(TARGET_MZ, 10, 0.7);
            acc.AddPoint(TARGET_MZ, 100, 0.7);
            Assert.AreEqual(0.7, acc.ObservedIonMobility, EPSILON);
        }

        // Base-peak extractor: IM tracks the single highest-intensity peak, with
        // resets when a stronger peak arrives.
        private static void TestBasePeakKeepsMostIntense()
        {
            var acc = new IntensityAccumulator(false, ChromExtractor.base_peak, TARGET_MZ, true);
            acc.AddPoint(TARGET_MZ, 10, 1.1);  // first hit, becomes the running max
            acc.AddPoint(TARGET_MZ, 5, 0.5);   // weaker, ignored
            Assert.AreEqual(10.0, acc.TotalIntensity, EPSILON);
            Assert.AreEqual(1.1, acc.ObservedIonMobility, EPSILON);

            acc.AddPoint(TARGET_MZ, 50, 0.8);  // stronger, resets
            Assert.AreEqual(50.0, acc.TotalIntensity, EPSILON);
            Assert.AreEqual(0.8, acc.ObservedIonMobility, EPSILON);
        }

        // Constructor with trackIonMobility=false: IM is never tracked.
        private static void TestNotTracking()
        {
            var acc = new IntensityAccumulator(false, ChromExtractor.summed, TARGET_MZ);
            acc.AddPoint(TARGET_MZ, 10, 1.5);
            acc.AddPoint(TARGET_MZ, 20, 0.5);
            Assert.AreEqual(0.0, acc.ObservedIonMobility, EPSILON);
        }

        // Per-point null IM (e.g. spectra without IM arrays) must not contribute to the
        // observed-IM mean, regardless of ordering: a null-IM point's intensity must not
        // dilute the mean of the IM-bearing points even when it arrives first or between them.
        private static void TestNullIonMobilityIgnored()
        {
            var acc = new IntensityAccumulator(false, ChromExtractor.summed, TARGET_MZ, true);
            acc.AddPoint(TARGET_MZ, 10, 1.4);  // contributes
            acc.AddPoint(TARGET_MZ, 30);       // no IM, must not perturb the mean
            Assert.AreEqual(1.4, acc.ObservedIonMobility, EPSILON);

            // Null-IM point FIRST: its intensity must not dilute the later IM-bearing point.
            var accNullFirst = new IntensityAccumulator(false, ChromExtractor.summed, TARGET_MZ, true);
            accNullFirst.AddPoint(TARGET_MZ, 1000);       // no IM
            accNullFirst.AddPoint(TARGET_MZ, 1000, 1.20); // the only IM-bearing point
            Assert.AreEqual(1.20, accNullFirst.ObservedIonMobility, EPSILON);

            // Null-IM point BETWEEN two IM-bearing points: mean is over the IM-bearing points only.
            var accNullMiddle = new IntensityAccumulator(false, ChromExtractor.summed, TARGET_MZ, true);
            accNullMiddle.AddPoint(TARGET_MZ, 100, 1.00);
            accNullMiddle.AddPoint(TARGET_MZ, 1000);      // no IM
            accNullMiddle.AddPoint(TARGET_MZ, 100, 2.00);
            Assert.AreEqual((100 * 1.00 + 100 * 2.00) / 200, accNullMiddle.ObservedIonMobility, EPSILON);
        }
    }
}
