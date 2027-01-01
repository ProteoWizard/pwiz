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

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Quasar.Search;

namespace pwiz.Quasar.Test
{
    /// <summary>
    /// Quasar Search's m/z (Th) fragment tolerance, which Sage does not have: fragments compared as
    /// m/z at their charge, and the PSM errors reported in Th. A 2+ fragment observed 0.3 Th
    /// high is 0.6 Da high as a neutral mass, so a 0.5 Th tolerance matches it and Sage's 0.5 Da
    /// tolerance does not.
    /// </summary>
    [TestClass]
    public class QuasarSearchMzToleranceTest
    {
        private const string SEQUENCE = @"LGEYGFQNALIVR";
        private const float FRAGMENT_SHIFT_MZ = 0.3f;
        private const float PRECURSOR_SHIFT_MZ = 0.01f;
        private const int PRECURSOR_CHARGE = 3;

        [TestMethod]
        public void TestMzFragmentTolerance()
        {
            SelectsCharge2PeakWithinThNotDa();
            SearchesCharge2FragmentsAndReportsThErrors();
            ReadsMzToleranceFromConfig();
        }

        /// <summary>One deisotoped 2+ peak, 0.3 Th (0.6 Da as a neutral mass) above the fragment.</summary>
        private static void SelectsCharge2PeakWithinThNotDa()
        {
            const float fragmentMass = 1000.0f;
            var masses = new[] { (fragmentMass / 2 + FRAGMENT_SHIFT_MZ) * 2 };
            var intensities = new[] { 100.0f };
            var charges = new byte[] { 2 };
            Assert.AreEqual(-1, SpectrumProcessor.SelectMostIntensePeak(masses, intensities, fragmentMass, Tolerance.Da(-0.5f, 0.5f)));
            Assert.AreEqual(0, SpectrumProcessor.SelectMostIntensePeakMz(masses, intensities, charges, fragmentMass,
                Tolerance.Mz(-0.5f, 0.5f), 2));
            Assert.AreEqual(-1, SpectrumProcessor.SelectMostIntensePeakMz(masses, intensities, charges, fragmentMass,
                Tolerance.Mz(-0.25f, 0.25f), 2));
        }

        /// <summary>
        /// Every b and y ion of a peptide, observed only as a 2+ isotope envelope 0.3 Th high and
        /// deisotoped: found with a 0.5 Th tolerance, with errors of 0.3 Th (fragments) and 0.01 Th
        /// (precursor); not found with Sage's 0.5 Da.
        /// </summary>
        private static void SearchesCharge2FragmentsAndReportsThErrors()
        {
            var db = SinglePeptideDatabase(out var peptide);
            var spectrum = Charge2Spectrum(db, peptide);
            Assert.IsTrue(spectrum.Charges.All(c => c == 2));

            Assert.AreEqual(0, CreateScorer(db, Tolerance.Da(-0.5f, 0.5f)).Score(spectrum).Count);

            var features = CreateScorer(db, Tolerance.Mz(-0.5f, 0.5f)).Score(spectrum);
            Assert.AreEqual(1, features.Count);
            var psm = features[0];
            Assert.AreEqual(SEQUENCE, db[psm.PeptideIdx].SequenceString);
            Assert.AreEqual(2 * (peptide.Length - 1), psm.MatchedPeaks);
            Assert.IsTrue(psm.Fragments.Charges.All(c => c == 2));
            for (int i = 0; i < psm.Fragments.Charges.Count; i++)
                Assert.AreEqual(FRAGMENT_SHIFT_MZ, psm.Fragments.MzExperimental[i] - psm.Fragments.MzCalculated[i], 1e-3);
            Assert.IsNotNull(psm.FragmentMzError);
            Assert.IsNotNull(psm.PrecursorMzError);
            Assert.AreEqual(FRAGMENT_SHIFT_MZ, psm.FragmentMzError.Value, 1e-3);
            Assert.AreEqual(PRECURSOR_SHIFT_MZ, psm.PrecursorMzError.Value, 1e-3);

            // Sage's ppm features are still computed as Sage does; the Th ones only for m/z tolerances.
            Assert.IsTrue(psm.AveragePpm > 0);
            var ppmScorer = CreateScorer(db, Tolerance.Ppm(-1000.0f, 1000.0f));
            foreach (var feature in ppmScorer.Score(spectrum))
            {
                Assert.IsNull(feature.FragmentMzError);
                Assert.IsNull(feature.PrecursorMzError);
            }
        }

        private static void ReadsMzToleranceFromConfig()
        {
            const string config = @"{""database"": {""fasta"": ""none""}, ""precursor_tol"": {""da"": [-1.6, 1.6]},
                ""fragment_tol"": {""mz"": [-0.5, 0.5]}}";
            var settings = SearchSettings.Parse(config);
            Assert.AreEqual(Tolerance.Mz(-0.5f, 0.5f), settings.FragmentTol);
            Assert.IsTrue(settings.MzErrors);
            Assert.IsFalse(SearchSettings.Parse(config.Replace(@"""mz""", @"""da""")).MzErrors);

            var error = Assert.ThrowsException<SageConfigException>(() =>
                SearchSettings.Parse(config.Replace(@"{""da"": [-1.6, 1.6]}", @"{""mz"": [-1.6, 1.6]}")));
            Assert.AreEqual(QuasarSearchResources.Config_MzPrecursorTolerance, error.Message);
        }

        private static IndexedDatabase SinglePeptideDatabase(out Peptide peptide)
        {
            var parameters = new DatabaseParameters
            {
                BucketSize = 8192,
                Enzyme = EnzymeBuilder.Default(),
                PeptideMinMass = 500.0f,
                PeptideMaxMass = 5000.0f,
                IonKinds = new List<Kind> { Kind.b, Kind.y },
                MinIonIndex = 2,
                Modifications = ResolvedModifications.Create(new Dictionary<ModificationSpecificity, ModEntry>(),
                    new Dictionary<ModificationSpecificity, List<ModEntry>>()),
                MaxVariableMods = 2,
                DecoyTag = @"rev_",
                GenerateDecoys = false,
                Fasta = @"none"
            };
            peptide = Peptide.FromDigest(new Digest(SEQUENCE));
            return parameters.BuildFromPeptides(new List<Peptide> { peptide });
        }

        /// <summary>
        /// Each b and y ion as a 2+ envelope (monoisotopic peak 0.3 Th high and its 13C peak), and a
        /// 3+ precursor 0.01 Th high, deisotoped as Sage does.
        /// </summary>
        private static ProcessedSpectrum Charge2Spectrum(IndexedDatabase db, Peptide peptide)
        {
            var peaks = new List<(float Mz, float Intensity)>();
            foreach (var kind in db.IonKinds)
            {
                foreach (var ion in IonSeries.All(peptide, kind, db.Modifications))
                {
                    float mz = ion.MonoisotopicMass / 2 + Mass.PROTON + FRAGMENT_SHIFT_MZ;
                    peaks.Add((mz, 100.0f));
                    peaks.Add((mz + Mass.NEUTRON / 2, 50.0f));
                }
            }

            peaks.Sort((a, b) => a.Mz.CompareTo(b.Mz));
            var raw = new RawSpectrum
            {
                MsLevel = 2,
                Id = @"charge2",
                Representation = Representation.centroid,
                Mz = peaks.Select(p => p.Mz).ToArray(),
                Intensity = peaks.Select(p => p.Intensity).ToArray(),
                Precursors =
                {
                    new Precursor
                    {
                        Mz = peptide.Monoisotopic / PRECURSOR_CHARGE + Mass.PROTON + PRECURSOR_SHIFT_MZ,
                        Charge = PRECURSOR_CHARGE
                    }
                }
            };
            return new SpectrumProcessor(150, true, 0.0f).Process(raw);
        }

        private static Scorer CreateScorer(IndexedDatabase db, Tolerance fragmentTol)
        {
            return new Scorer(db)
            {
                PrecursorTol = Tolerance.Da(-1.0f, 1.0f),
                FragmentTol = fragmentTol,
                MinMatchedPeaks = 4,
                MaxFragmentCharge = 1,
                ReportPsms = 1,
                AnnotateMatches = true
            };
        }
    }
}
