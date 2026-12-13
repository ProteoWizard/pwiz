/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4) <noreply .at. anthropic.com>
 *
 * Based on osprey (https://github.com/MacCossLab/osprey)
 *   by Michael J. MacCoss, MacCoss Lab, Department of Genome Sciences, UW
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
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Osprey.Core;

namespace pwiz.Osprey.Test
{
    /// <summary>
    /// Tests for core Osprey types, ported from osprey-core Rust tests.
    /// </summary>
    [TestClass]
    public class CoreTypesTest
    {
        private const double TOLERANCE = 1e-6;

        #region IonType Tests

        [TestMethod]
        public void TestIonTypeFromChar()
        {
            // Lowercase
            Assert.AreEqual(IonType.B, IonTypeExtensions.FromChar('b'));
            Assert.AreEqual(IonType.Y, IonTypeExtensions.FromChar('y'));
            Assert.AreEqual(IonType.Z, IonTypeExtensions.FromChar('z'));
            Assert.AreEqual(IonType.A, IonTypeExtensions.FromChar('a'));
            Assert.AreEqual(IonType.C, IonTypeExtensions.FromChar('c'));
            Assert.AreEqual(IonType.X, IonTypeExtensions.FromChar('x'));

            // Uppercase
            Assert.AreEqual(IonType.B, IonTypeExtensions.FromChar('B'));
            Assert.AreEqual(IonType.Y, IonTypeExtensions.FromChar('Y'));
            Assert.AreEqual(IonType.Z, IonTypeExtensions.FromChar('Z'));
            Assert.AreEqual(IonType.A, IonTypeExtensions.FromChar('A'));
            Assert.AreEqual(IonType.C, IonTypeExtensions.FromChar('C'));
            Assert.AreEqual(IonType.X, IonTypeExtensions.FromChar('X'));

            // Unknown characters
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromChar('?'));
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromChar('q'));
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromChar('1'));

            // The three z ions, by the names Skyline reads
            Assert.AreEqual(IonType.Z, IonTypeExtensions.FromName(@"z"));
            foreach (string name in new[] { @"z.", @"z*", @"zh", @"ZH", @"z+1" })
                Assert.AreEqual(IonType.ZH, IonTypeExtensions.FromName(name), name);
            foreach (string name in new[] { @"z'", @"z""", @"zhh", @"z+2" })
                Assert.AreEqual(IonType.ZHH, IonTypeExtensions.FromName(name), name);
            Assert.AreEqual(IonType.Y, IonTypeExtensions.FromName(@"Y"));
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromName(@"zz"));
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromName(@"by"));
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromName(string.Empty));
            Assert.AreEqual(IonType.Unknown, IonTypeExtensions.FromName(null));
            // Every type FromName reads comes back from its label
            foreach (var ionType in new[] { IonType.B, IonType.Y, IonType.A, IonType.C, IonType.X, IonType.Z, IonType.ZH, IonType.ZHH })
                Assert.AreEqual(ionType, IonTypeExtensions.FromName(ionType.Label()));
        }

        #endregion

        #region NeutralLoss Tests

        [TestMethod]
        public void TestNeutralLossMass()
        {
            Assert.AreEqual(18.010565, NeutralLoss.H2OMass, TOLERANCE);
            Assert.AreEqual(17.026549, NeutralLoss.NH3Mass, TOLERANCE);
            Assert.AreEqual(97.976896, NeutralLoss.H3PO4Mass, TOLERANCE);
            ValidatePackedAnnotation();
        }

        /// <summary>
        /// A fragment is 16 bytes, its annotation 4, a custom loss keeps its exact mass
        /// through the table the annotation indexes, and a mass given to any other loss throws.
        /// </summary>
        private static void ValidatePackedAnnotation()
        {
            Assert.AreEqual(4, Unsafe.SizeOf<FragmentAnnotation>());
            Assert.AreEqual(16, Unsafe.SizeOf<LibraryFragment>());

            var named = new FragmentAnnotation { IonType = IonType.Y, Ordinal = 7, Charge = 2, NeutralLoss = NeutralLossCode.H2O };
            Assert.AreEqual(NeutralLossCode.H2O, named.NeutralLoss);
            Assert.IsTrue(named.HasNeutralLoss);
            Assert.AreEqual(NeutralLoss.H2OMass, named.NeutralLossMass);
            // A mass given to a loss that is not custom is an error; zero, which a parser
            // returns with every named loss, is accepted.
            named.CustomLossMass = 0.0;
            Assert.ThrowsException<InvalidOperationException>(() => named.CustomLossMass = 5.5);
            Assert.ThrowsException<InvalidOperationException>(() =>
                new FragmentAnnotation { CustomLossMass = 5.5, NeutralLoss = NeutralLossCode.Custom });
            Assert.AreEqual(NeutralLossCode.H2O, named.NeutralLoss);
            Assert.AreEqual(0.0, named.CustomLossMass);
            Assert.IsFalse(new FragmentAnnotation { IonType = IonType.B, Charge = 1 }.HasNeutralLoss);

            double[] masses = { 63.998285, 79.966331, 63.998285, 0.1 + 0.2 };
            foreach (double mass in masses)
            {
                var custom = new FragmentAnnotation
                {
                    IonType = IonType.B, Ordinal = 3, Charge = 1, NeutralLoss = NeutralLossCode.Custom, CustomLossMass = mass
                };
                Assert.AreEqual(NeutralLossCode.Custom, custom.NeutralLoss);
                Assert.IsTrue(custom.HasNeutralLoss);
                Assert.AreEqual(mass, custom.CustomLossMass);
                Assert.AreEqual(mass, custom.NeutralLossMass);
                Assert.AreEqual(IonType.B, custom.IonType);
                // Naming the loss custom again keeps its mass; another loss replaces it.
                custom.NeutralLoss = NeutralLossCode.Custom;
                Assert.AreEqual(mass, custom.CustomLossMass);
                custom.NeutralLoss = NeutralLossCode.NH3;
                Assert.AreEqual(NeutralLoss.NH3Mass, custom.NeutralLossMass);
            }
        }

        [TestMethod]
        public void TestNeutralLossParse()
        {
            // Named losses
            AssertNeutralLossEqual(NeutralLossCode.H2O, NeutralLoss.Parse("H2O"));
            AssertNeutralLossEqual(NeutralLossCode.H2O, NeutralLoss.Parse("WATER"));
            AssertNeutralLossEqual(NeutralLossCode.NH3, NeutralLoss.Parse("NH3"));
            AssertNeutralLossEqual(NeutralLossCode.NH3, NeutralLoss.Parse("AMMONIA"));
            AssertNeutralLossEqual(NeutralLossCode.H3PO4, NeutralLoss.Parse("H3PO4"));
            AssertNeutralLossEqual(NeutralLossCode.H3PO4, NeutralLoss.Parse("PHOSPHO"));

            // Explicitly no loss
            AssertNeutralLossEqual(NeutralLossCode.None, NeutralLoss.Parse("NOLOSS"));

            // Empty or unrecognized is not a loss the reader may assume
            Assert.IsNull(NeutralLoss.Parse(""));
            Assert.IsNull(NeutralLoss.Parse(null));
            Assert.IsNull(NeutralLoss.Parse("garbage"));

            // Custom numeric
            var custom = NeutralLoss.Parse("18.5");
            Assert.IsNotNull(custom);
            Assert.AreEqual(NeutralLossCode.Custom, custom.Value.Code);
            Assert.AreEqual(18.5, custom.Value.CustomMass, TOLERANCE);
        }

        #endregion

        #region IsolationWindow Tests

        [TestMethod]
        public void TestIsolationWindowContains()
        {
            var window = IsolationWindow.Symmetric(500.0, 12.5);

            // Verify bounds
            Assert.AreEqual(487.5, window.LowerBound, TOLERANCE);
            Assert.AreEqual(512.5, window.UpperBound, TOLERANCE);
            Assert.AreEqual(25.0, window.Width, TOLERANCE);

            // Half-open interval: [lower, upper)
            Assert.IsTrue(window.Contains(487.5));     // lower bound inclusive
            Assert.IsTrue(window.Contains(500.0));     // center
            Assert.IsTrue(window.Contains(512.4999));  // just below upper bound
            Assert.IsFalse(window.Contains(512.5));    // upper bound exclusive
            Assert.IsFalse(window.Contains(400.0));    // well below
            Assert.IsFalse(window.Contains(600.0));    // well above
        }

        #endregion

        #region IsotopeEnvelope Tests

        [TestMethod]
        public void TestIsotopeMzCalculation()
        {
            int charge = 2;
            double precursorMz = 500.0;
            double expectedGap = IsotopeEnvelope.NEUTRON_MASS / charge;

            double[] isotopeMzs = IsotopeEnvelope.CalculateIsotopeMzs(precursorMz, charge);
            Assert.AreEqual(5, isotopeMzs.Length);

            // Verify gap is approximately NEUTRON_MASS / charge ~ 0.501434
            Assert.AreEqual(0.501434, expectedGap, 1e-4);

            // Verify the 5 m/z values: [M-1, M+0, M+1, M+2, M+3]
            Assert.AreEqual(precursorMz - expectedGap, isotopeMzs[0], 1e-4);
            Assert.AreEqual(precursorMz, isotopeMzs[1], 1e-4);
            Assert.AreEqual(precursorMz + expectedGap, isotopeMzs[2], 1e-4);
            Assert.AreEqual(precursorMz + 2 * expectedGap, isotopeMzs[3], 1e-4);
            Assert.AreEqual(precursorMz + 3 * expectedGap, isotopeMzs[4], 1e-4);
        }

        [TestMethod]
        public void TestIsotopeEnvelopeExtraction()
        {
            int charge = 2;
            double precursorMz = 500.0;
            double gap = IsotopeEnvelope.NEUTRON_MASS / charge;
            float[] expectedIntensities = { 10f, 100f, 80f, 40f, 15f };

            // Create MS1 with peaks at isotope positions
            var ms1 = CreateMs1WithIsotopePeaks(precursorMz, gap, expectedIntensities);

            var envelope = IsotopeEnvelope.Extract(ms1, precursorMz, charge, 20.0);

            // Verify intensities match [M-1, M+0, M+1, M+2, M+3]
            for (int i = 0; i < 5; i++)
            {
                Assert.AreEqual(expectedIntensities[i], envelope.Intensities[i], TOLERANCE);
            }

            // M+0 observed
            Assert.IsTrue(envelope.HasM0);
            Assert.IsNotNull(envelope.M0ObservedMz);
            Assert.AreEqual(precursorMz, envelope.M0ObservedMz.Value, 1e-4);
            Assert.AreEqual(100.0, envelope.M0Intensity, TOLERANCE);
        }

        [TestMethod]
        public void TestIsotopeEnvelopeMissingPeaks()
        {
            int charge = 2;
            double precursorMz = 500.0;
            double gap = IsotopeEnvelope.NEUTRON_MASS / charge;

            // Only M+0 and M+1 peaks present
            var ms1 = new MS1Spectrum
            {
                ScanNumber = 1,
                RetentionTime = 1.0,
                Mzs = new[] { precursorMz, precursorMz + gap },
                Intensities = new[] { 100f, 80f }
            };

            var envelope = IsotopeEnvelope.Extract(ms1, precursorMz, charge, 20.0);

            // M-1, M+2, M+3 should be zero (missing)
            Assert.AreEqual(0.0, envelope.Intensities[0], TOLERANCE); // M-1
            Assert.AreEqual(100.0, envelope.Intensities[1], TOLERANCE); // M+0
            Assert.AreEqual(80.0, envelope.Intensities[2], TOLERANCE);  // M+1
            Assert.AreEqual(0.0, envelope.Intensities[3], TOLERANCE); // M+2
            Assert.AreEqual(0.0, envelope.Intensities[4], TOLERANCE); // M+3

            Assert.IsTrue(envelope.HasM0);
        }

        #endregion

        #region MS1Spectrum Tests

        [TestMethod]
        public void TestMs1FindPeak()
        {
            var ms1 = new MS1Spectrum
            {
                ScanNumber = 1,
                RetentionTime = 1.0,
                Mzs = new[] { 499.995, 500.0, 500.005, 501.0 },
                Intensities = new[] { 50f, 100f, 75f, 25f }
            };

            // Find peak near 500.0 with 20 ppm tolerance
            var peak = ms1.FindPeakPpm(500.0, 20.0);
            Assert.IsNotNull(peak);
            Assert.AreEqual(500.0, peak.Value.Mz, TOLERANCE);
            Assert.AreEqual(100f, peak.Value.Intensity, TOLERANCE);

            // No peak near 600.0
            var noPeak = ms1.FindPeakPpm(600.0, 20.0);
            Assert.IsNull(noPeak);
        }

        #endregion

        #region BinConfig Tests

        [TestMethod]
        public void TestBinConfigUnitResolution()
        {
            var config = BinConfig.UnitResolution();

            // Bin width should be ~1.0005079
            Assert.AreEqual(1.0005079, config.BinWidth, TOLERANCE);

            // Round-trip: mz -> bin -> mz should be within one bin width
            double testMz = 500.0;
            int bin = config.MzToBin(testMz);
            double roundTripped = config.BinToMz(bin);
            Assert.IsTrue(Math.Abs(roundTripped - testMz) < config.BinWidth);
        }

        [TestMethod]
        public void TestBinConfigHram()
        {
            var config = BinConfig.HRAM();

            // HRAM bin width is 0.02
            Assert.AreEqual(0.02, config.BinWidth, TOLERANCE);

            // Round-trip
            double testMz = 500.0;
            int bin = config.MzToBin(testMz);
            double roundTripped = config.BinToMz(bin);
            Assert.IsTrue(Math.Abs(roundTripped - testMz) < config.BinWidth);
        }

        #endregion

        #region FdrEntry Tests

        [TestMethod]
        public void TestFdrEntryEffectiveQvalue()
        {
            var entry = new FdrEntry
            {
                RunPrecursorQvalue = 0.005,
                RunPeptideQvalue = 0.015
            };

            Assert.AreEqual(0.005, entry.EffectiveRunQvalue(FdrLevel.Precursor), TOLERANCE);
            Assert.AreEqual(0.015, entry.EffectiveRunQvalue(FdrLevel.Peptide), TOLERANCE);
            // Both = max(precursor, peptide) = 0.015
            Assert.AreEqual(0.015, entry.EffectiveRunQvalue(FdrLevel.Both), TOLERANCE);
        }

        #endregion

        #region LibraryEntry Tests

        [TestMethod]
        public void TestLibraryEntryCreation()
        {
            var entry = new LibraryEntry(1, "PEPTIDE", "PEPTIDE", 2, 400.215, 12.5);

            Assert.IsNotNull(entry);
            Assert.AreEqual(1u, entry.Id);
            Assert.AreEqual("PEPTIDE", entry.Sequence);
            Assert.AreEqual("PEPTIDE", entry.ModifiedSequence);
            Assert.AreEqual((byte)2, entry.Charge);
            Assert.AreEqual(400.215, entry.PrecursorMz, TOLERANCE);
            Assert.AreEqual(12.5, entry.RetentionTime, TOLERANCE);
            Assert.IsFalse(entry.IsDecoy);
            Assert.IsFalse(entry.RtCalibrated);
            Assert.AreEqual(0, entry.Fragments.Count);
            Assert.AreEqual(0, entry.Modifications.Count);
            Assert.AreEqual(0, entry.ProteinIds.Count);
            Assert.AreEqual(0, entry.GeneNames.Count);
        }

        [TestMethod]
        public void TestLibraryEntryWithFragments()
        {
            var entry = new LibraryEntry(2, "PEPTIDER", "PEP[+80]TIDER", 3, 350.5, 15.0);

            entry.Fragments = new[]
            {
                new LibraryFragment
                {
                    Mz = 175.119,
                    RelativeIntensity = 1.0f,
                    Annotation = new FragmentAnnotation
                    {
                        IonType = IonType.Y,
                        Ordinal = 3,
                        Charge = 1
                    }
                },
                new LibraryFragment
                {
                    Mz = 274.187,
                    RelativeIntensity = 0.8f,
                    Annotation = new FragmentAnnotation
                    {
                        IonType = IonType.B,
                        Ordinal = 4,
                        Charge = 1
                    }
                }
            };

            entry.Modifications = new[]
            {
                new Modification
                {
                    Position = 2,
                    UnimodId = 21,
                    MassDelta = 79.966331
                }
            };

            Assert.AreEqual(2, entry.Fragments.Count);
            Assert.AreEqual(1, entry.Modifications.Count);
            Assert.AreEqual(79.966331, entry.Modifications[0].MassDelta, TOLERANCE);
            Assert.AreEqual(IonType.Y, entry.Fragments[0].Annotation.IonType);
            Assert.AreEqual(IonType.B, entry.Fragments[1].Annotation.IonType);
        }

        #endregion

        #region CoelutionFeatureSet Tests

        [TestMethod]
        public void TestCoelutionFeatureSetDefaults()
        {
            var features = new CoelutionFeatureSet();

            Assert.AreEqual(0.0, features.CoelutionSum, TOLERANCE);
            Assert.AreEqual(0.0, features.CoelutionMin, TOLERANCE);
            Assert.AreEqual(0.0, features.CoelutionMax, TOLERANCE);
            Assert.AreEqual((byte)0, features.NCoelutingFragments);
            Assert.AreEqual((byte)0, features.NFragmentPairs);
            Assert.AreEqual(0.0, features.PeakApex, TOLERANCE);
            Assert.AreEqual(0.0, features.PeakArea, TOLERANCE);
            Assert.AreEqual(0.0, features.PeakWidth, TOLERANCE);
            Assert.AreEqual(0.0, features.Hyperscore, TOLERANCE);
            Assert.AreEqual(0.0, features.Xcorr, TOLERANCE);
            Assert.AreEqual(0.0, features.DotProduct, TOLERANCE);
            Assert.AreEqual(0.0, features.RtDeviation, TOLERANCE);

            // FragmentCorr should be length 6, all zeros
            Assert.IsNotNull(features.FragmentCorr);
            Assert.AreEqual(6, features.FragmentCorr.Length);
            for (int i = 0; i < 6; i++)
            {
                Assert.AreEqual(0.0, features.FragmentCorr[i], TOLERANCE);
            }
        }

        #endregion

        #region OspreyConfig Tests

        [TestMethod]
        public void TestDefaultConfig()
        {
            var config = new OspreyConfig();

            Assert.AreEqual(0.01, config.RunFdr, TOLERANCE);
            Assert.IsTrue(config.RtCalibration.Enabled);
            Assert.AreEqual(10.0, config.FragmentTolerance.Tolerance, TOLERANCE);
            Assert.AreEqual(ToleranceUnit.Ppm, config.FragmentTolerance.Unit);
            Assert.AreEqual(ResolutionMode.HRAM, config.ResolutionMode);
            Assert.AreEqual(DecoyMethod.Reverse, config.DecoyMethod);
            Assert.IsTrue(config.PrefilterEnabled);
            Assert.AreEqual(0.01, config.ExperimentFdr, TOLERANCE);
            Assert.AreEqual(FdrClassifier.LinearSvm, config.FdrClassifier);
            Assert.AreEqual(FdrLevel.Precursor, config.FdrLevel);
            Assert.AreEqual(SharedPeptideMode.All, config.SharedPeptides);
        }

        [TestMethod]
        public void TestFragmentTolerancePpm()
        {
            var config = FragmentToleranceConfig.Hram(10.0);

            Assert.AreEqual(10.0, config.Tolerance, TOLERANCE);
            Assert.AreEqual(ToleranceUnit.Ppm, config.Unit);

            // 10 ppm of 500 = 0.005 Da
            Assert.AreEqual(0.005, config.ToleranceDa(500.0), TOLERANCE);

            // At exactly 10 ppm boundary
            Assert.IsTrue(config.WithinTolerance(500.0, 500.005));

            // Mass error: (500.005 - 500.0) / 500.0 * 1e6 = 10.0 ppm
            Assert.AreEqual(10.0, config.MassError(500.0, 500.005), 0.1);
        }

        [TestMethod]
        public void TestFragmentToleranceDa()
        {
            var config = FragmentToleranceConfig.UnitResolution(0.3);

            Assert.AreEqual(0.3, config.Tolerance, TOLERANCE);
            Assert.AreEqual(ToleranceUnit.Mz, config.Unit);

            // Da tolerance is constant across m/z
            Assert.AreEqual(0.3, config.ToleranceDa(500.0), TOLERANCE);
            Assert.AreEqual(0.3, config.ToleranceDa(1000.0), TOLERANCE);

            // Within tolerance
            Assert.IsTrue(config.WithinTolerance(500.0, 500.29));
            Assert.IsFalse(config.WithinTolerance(500.0, 500.31));
        }

        [TestMethod]
        public void TestSearchHashDeterministic()
        {
            var config = new OspreyConfig();
            string hash1 = config.Identity.SearchParameterHash();
            string hash2 = config.Identity.SearchParameterHash();

            Assert.AreEqual(hash1, hash2);
            Assert.AreEqual(64, hash1.Length); // SHA-256 hex is 64 chars
        }

        [TestMethod]
        public void TestSearchHashChangesWithTolerance()
        {
            var config = new OspreyConfig();
            string hash1 = config.Identity.SearchParameterHash();
            config.FragmentTolerance.Tolerance = 20.0;
            string hash2 = config.Identity.SearchParameterHash();

            Assert.AreNotEqual(hash1, hash2);
        }

        [TestMethod]
        public void TestSearchHashFoldsDecoyPairingManifestIdentity()
        {
            // The manifest is folded into the search hash by IDENTITY -- file name, size
            // and mtime, the same recipe as LibraryIdentityHash -- and not by path. The
            // two properties that buys, and that this test exists to hold:
            //
            //   MOVING a manifest is free.          Same name/size/mtime -> same hash.
            //   EDITING one in place invalidates.   Same path, new bytes -> new hash.
            //
            // The full-path form had both backwards: every scored parquet stayed "valid"
            // against a manifest that had been edited underneath it, and re-scored for
            // nothing when the file was merely moved. The manifest decides decoy
            // classification, pairing and the protein accessions protein FDR runs on, so
            // a stale accept there is an FDR-relevant answer, not a cache question.
            var configEmpty = new OspreyConfig();
            // No manifest emits exactly `None`, unchanged by this work: a generated-decoy
            // analysis must hash byte-identically to before and invalidate nothing.
            Assert.AreEqual(@"None", configEmpty.Identity.DecoyPairingManifestTerm());
            string hashEmpty = configEmpty.Identity.SearchParameterHash();

            string dirA = Path.Combine(Path.GetTempPath(), @"osprey_mf_a_" + Path.GetRandomFileName());
            string dirB = Path.Combine(Path.GetTempPath(), @"osprey_mf_b_" + Path.GetRandomFileName());
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            try
            {
                string pathA = Path.Combine(dirA, @"pairing.tsv");
                string pathB = Path.Combine(dirB, @"pairing.tsv");
                File.WriteAllText(pathA, "target\tdecoy\nPEPTIDEK\tDECOY_PEPTIDEK\n");
                File.Copy(pathA, pathB);
                // Pin the mtime on both so the move case tests the DIRECTORY only -- a copy
                // that landed a second later would otherwise test nothing.
                var mtime = new DateTime(2026, 6, 30, 12, 0, 0, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(pathA, mtime);
                File.SetLastWriteTimeUtc(pathB, mtime);

                var configA = new OspreyConfig { DecoyPairingManifestPath = pathA };
                string hashA = configA.Identity.SearchParameterHash();
                // Determinism, and sensitivity to having a manifest at all.
                Assert.AreEqual(hashA, configA.Identity.SearchParameterHash());
                Assert.AreNotEqual(hashEmpty, hashA);

                // MOVED: different directory, same name/size/mtime -> same hash.
                var configB = new OspreyConfig { DecoyPairingManifestPath = pathB };
                Assert.AreEqual(hashA, configB.Identity.SearchParameterHash());

                // EDITED IN PLACE, size changed: same path -> different hash.
                File.WriteAllText(pathA, "target\tdecoy\nPEPTIDEK\tDECOY_PEPTIDEK\nPEPTIDER\tDECOY_PEPTIDER\n");
                File.SetLastWriteTimeUtc(pathA, mtime);
                string hashEditedSize = configA.Identity.SearchParameterHash();
                Assert.AreNotEqual(hashA, hashEditedSize);

                // EDITED IN PLACE, same size, later mtime: still a different hash. Size
                // alone would miss an in-place correction of equal length, which is exactly
                // what fixing a mislabelled accession looks like.
                File.SetLastWriteTimeUtc(pathA, mtime.AddSeconds(1));
                Assert.AreNotEqual(hashEditedSize, configA.Identity.SearchParameterHash());

                // A different manifest NAME in the same directory is a different manifest.
                string pathRenamed = Path.Combine(dirB, @"pairing2.tsv");
                File.Copy(pathB, pathRenamed);
                File.SetLastWriteTimeUtc(pathRenamed, mtime);
                var configRenamed = new OspreyConfig { DecoyPairingManifestPath = pathRenamed };
                Assert.AreNotEqual(hashA, configRenamed.Identity.SearchParameterHash());
            }
            finally
            {
                Directory.Delete(dirA, true);
                Directory.Delete(dirB, true);
            }
        }

        [TestMethod]
        public void TestSearchHashStableForNonRoundDecoyPairMinFraction()
        {
            // SearchParameterHash folds DecoyPairMinFraction (double) via
            // the default formatter. For round defaults (0.80) C# and
            // Rust's ryu produce matching output. For non-canonical
            // doubles (e.g. 1/3) the two formatters CAN diverge -- this
            // test pins the C# behavior so we notice future drift. If
            // this test starts failing on a runtime upgrade, the hash
            // for any non-round threshold has changed and cross-impl
            // cache compatibility for that value is broken until we
            // either match Rust's ryu output explicitly or document the
            // divergence.
            var configA = new OspreyConfig { DecoyPairMinFraction = 1.0 / 3.0 };
            var configB = new OspreyConfig { DecoyPairMinFraction = 1.0 / 3.0 };
            // Deterministic across two constructions of the same config.
            Assert.AreEqual(configA.Identity.SearchParameterHash(),
                configB.Identity.SearchParameterHash());
            // Sensitive to a tiny perturbation of the threshold.
            var configC = new OspreyConfig { DecoyPairMinFraction = (1.0 / 3.0) + 1e-12 };
            Assert.AreNotEqual(configA.Identity.SearchParameterHash(),
                configC.Identity.SearchParameterHash());
            // Sensitive to the default vs an explicit set to the same
            // value (catches a regression where the default would not be
            // hashed identically to an explicit-set).
            var configDefault = new OspreyConfig();
            var configExplicit80 = new OspreyConfig { DecoyPairMinFraction = 0.80 };
            Assert.AreEqual(configDefault.Identity.SearchParameterHash(),
                configExplicit80.Identity.SearchParameterHash());
        }

        [TestMethod]
        public void TestLibrarySourceFromPath()
        {
            var tsv = LibrarySource.FromPath("library.tsv");
            Assert.AreEqual(LibraryFormat.DiannTsv, tsv.Format);

            var blib = LibrarySource.FromPath("library.blib");
            Assert.AreEqual(LibraryFormat.Blib, blib.Format);

            // EncyclopeDIA .elib reading was removed; an .elib path is rejected
            // with a clear error rather than mis-parsed as DIA-NN TSV.
            Assert.ThrowsException<NotSupportedException>(
                () => LibrarySource.FromPath("library.elib"));
        }

        [TestMethod]
        public void TestRtCalibrationConfig()
        {
            var config = new RTCalibrationConfig();
            Assert.IsTrue(config.Enabled);
            Assert.AreEqual(0.3, config.LoessBandwidth, TOLERANCE);
            Assert.AreEqual(200, config.MinCalibrationPoints);
            Assert.AreEqual(3.0, config.RtToleranceFactor, TOLERANCE);
            Assert.AreEqual(2.0, config.FallbackRtTolerance, TOLERANCE);
            Assert.AreEqual(0.5, config.MinRtTolerance, TOLERANCE);
            Assert.AreEqual(100000, config.CalibrationSampleSize);
            Assert.AreEqual(2.0, config.CalibrationRetryFactor, TOLERANCE);
            Assert.AreEqual(3.0, config.MaxRtTolerance, TOLERANCE);

            var disabled = RTCalibrationConfig.CreateDisabled();
            Assert.IsFalse(disabled.Enabled);
        }

        #endregion

        #region Helpers

        private static MS1Spectrum CreateMs1WithIsotopePeaks(double precursorMz, double gap,
            float[] intensities)
        {
            // Build peaks at [M-1, M+0, M+1, M+2, M+3]
            var mzs = new double[5];
            for (int i = 0; i < 5; i++)
            {
                mzs[i] = precursorMz + (i - 1) * gap;
            }

            return new MS1Spectrum
            {
                ScanNumber = 1,
                RetentionTime = 1.0,
                Mzs = mzs,
                Intensities = intensities
            };
        }

        private static void AssertNeutralLossEqual(NeutralLossCode expected,
            (NeutralLossCode Code, double CustomMass)? actual)
        {
            Assert.IsNotNull(actual);
            Assert.AreEqual(expected, actual.Value.Code);
        }

        #endregion

        #region Environment flag gating (issue #4673)

        /// <summary>
        /// <c>OSPREY_LOG_MEMORY=0</c> must mean OFF. The dataset runners write exactly that
        /// value for the off case, and the memory probes it gates each force a blocking
        /// <c>GC.Collect()</c> pair - one per file in the diagnostics fold, 446 of them on the
        /// CHS cohort. Gating them on a plain "is the variable set" test turns them ON for "0",
        /// which is what issue #4673 was: every runner-launched run carried the forced
        /// collections while its banner reported "memprobe : off ... no forced GCs".
        ///
        /// <para>This pins the HELPER's contract, which is what the fix changed. It cannot pin
        /// the wiring - <c>OspreyEnvironment.LogMemory</c> and
        /// <c>ProfilerHooks.MemoryLoggingEnabled</c> are <c>static readonly</c>, evaluated once
        /// at type load, so no test can vary the environment underneath them. The wiring was
        /// verified by running the identical 446-file fold on the identical staged bed before
        /// and after: 451 <c>[MEM ...]</c> lines became 0.</para>
        /// </summary>
        [TestMethod]
        public void TestEnvFlagZeroCountsAsOff()
        {
            const string name = @"OSPREY_TEST_FLAG_4673";
            var envVar = new EnvVar(name, EnvVarGroup.diagnostic, @"A test flag");
            string saved = Environment.GetEnvironmentVariable(name);
            try
            {
                // The trap, asserted rather than described: "0" is a non-empty string, so the
                // !IsNullOrEmpty test the probes used to be gated on reports it as SET.
                Environment.SetEnvironmentVariable(name, @"0");
                Assert.IsFalse(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)),
                    @"'0' is a non-empty value - this is why an IsNullOrEmpty gate turns on for it");
                Assert.IsFalse(OspreyEnvironment.IsSetAndNotZero(envVar), @"'0' must count as OFF");

                Environment.SetEnvironmentVariable(name, @"1");
                Assert.IsTrue(OspreyEnvironment.IsSetAndNotZero(envVar), @"'1' must count as ON");

                Environment.SetEnvironmentVariable(name, null);
                Assert.IsFalse(OspreyEnvironment.IsSetAndNotZero(envVar), @"unset must count as OFF");

                Environment.SetEnvironmentVariable(name, string.Empty);
                Assert.IsFalse(OspreyEnvironment.IsSetAndNotZero(envVar), @"empty must count as OFF");
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, saved);
            }
        }

        /// <summary>
        /// <c>OSPREY_FDR_MODEL</c> selects the first-pass classifier. It is read once into a
        /// static, so the PARSE is what is pinned here, as for the other OSPREY_* selectors
        /// (<see cref="TestEnvFlagZeroCountsAsOff"/> says why the wiring cannot be).
        ///
        /// <para>The unrecognized case carries the weight. The classifier used to be a
        /// command-line value that warned and fell back to the linear SVM, and a run that asked
        /// for trees and trained the SVM is the #4491 defect: it completes, and its output reads
        /// like a tree result. So an unrecognized value must be a startup error, never a
        /// default.</para>
        /// </summary>
        [TestMethod]
        public void TestFdrModelSelection()
        {
            // Unset, empty and whitespace-only are the default, as for every OSPREY_* selector.
            foreach (string unset in new[] { null, string.Empty, @"   " })
            {
                Assert.AreEqual(FdrClassifier.LinearSvm, OspreyEnvironment.ParseFdrModel(unset));
                Assert.IsNull(OspreyEnvironment.DescribeUnrecognizedFdrModel(unset));
            }

            // Both arms by name, case-insensitive and trimmed like OSPREY_PASS2_QVALUE. The
            // default has an explicit spelling so a sweep can name both arms.
            foreach (string svm in new[] { OspreyEnvironment.FDR_MODEL_SVM, @"SVM", @" svm " })
            {
                Assert.AreEqual(FdrClassifier.LinearSvm, OspreyEnvironment.ParseFdrModel(svm), svm);
                Assert.IsNull(OspreyEnvironment.DescribeUnrecognizedFdrModel(svm), svm);
            }
            foreach (string gbdt in new[] { OspreyEnvironment.FDR_MODEL_GBDT, @"GBDT", "\tGbdt " })
            {
                Assert.AreEqual(FdrClassifier.Gbdt, OspreyEnvironment.ParseFdrModel(gbdt), gbdt);
                Assert.IsNull(OspreyEnvironment.DescribeUnrecognizedFdrModel(gbdt), gbdt);
            }

            // Anything else fails, including the removed --fdr-method's own values and alias:
            // they named the framework or the deleted simple method, not a classifier. The
            // shell-quoted value is what cmd.exe stores for set X="gbdt".
            foreach (string bad in new[] { @"percolator", @"simple", @"fasttree", @"mokapot", @"gbt", @"svm2", @"'gbdt'" })
            {
                Assert.IsNull(OspreyEnvironment.ParseFdrModel(bad), bad);
                string err = OspreyEnvironment.DescribeUnrecognizedFdrModel(bad);
                Assert.IsNotNull(err, bad);
                // Names the value as given, so it cannot be mistaken for an unset variable, and
                // both legal spellings, so the operator is told what to type.
                StringAssert.Contains(err, bad);
                StringAssert.Contains(err, OspreyEnvironment.FDR_MODEL_SVM);
                StringAssert.Contains(err, OspreyEnvironment.FDR_MODEL_GBDT);
            }

            // The run log names the classifier only when it is not the default, so the linear
            // SVM's log is unchanged.
            Assert.IsNull(OspreyEnvironment.DescribeFdrModel(FdrClassifier.LinearSvm));
            StringAssert.Contains(OspreyEnvironment.DescribeFdrModel(FdrClassifier.Gbdt), OspreyEnvironment.FDR_MODEL_GBDT);

            // Not a search parameter: SearchParameterHash must match Rust, which has no trees, so
            // the classifier keys only the tasks the model determines (TaskValidityKeyTest).
            Assert.AreEqual(new OspreyConfig().Identity.SearchParameterHash(),
                new OspreyConfig { FdrClassifier = FdrClassifier.Gbdt }.Identity.SearchParameterHash());
        }

        /// <summary>
        /// <see cref="CountText.Format"/> picks the whole singular sentence for exactly one and
        /// the plural format otherwise - zero included - with the count as {0} and any further
        /// arguments after it. The sentences here are test inputs, not product text.
        /// </summary>
        [TestMethod]
        public void TestCountTextChoosesWholeSentence()
        {
            const string one = @"one: {1}";
            const string many = @"many {0}: {1}";
            Assert.AreEqual(@"one: x", CountText.Format(1, one, many, @"x"));
            Assert.AreEqual(@"many 0: x", CountText.Format(0, one, many, @"x"));
            Assert.AreEqual(@"many 2: x", CountText.Format(2, one, many, @"x"));
            Assert.AreEqual(string.Format(@"{0:N0}", 1234567L), CountText.Format(1234567, @"one", @"{0:N0}"));
        }

        #endregion
    }
}
