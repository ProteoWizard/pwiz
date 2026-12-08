/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.SkylineTestUtil;
using Skyd = pwiz.SkylineAlgorithms.Formats.Skyd;

namespace pwiz.SkylineTest
{
    /// <summary>
    /// Reads a .skyd file of every format version in the test data and checks a digest of
    /// everything in it: the structures, peaks, scores and decoded chromatograms.
    /// <para>
    /// The digests were recorded when the SkylineAlgorithms reader was shown to give the same
    /// values as the reader Skyline had before it, field by field, on these same files.
    /// </para>
    /// </summary>
    [TestClass]
    public class SkydFileTest : AbstractUnitTest
    {
        /// <summary>
        /// A small .skyd of each format version in the test data (no file was ever made with
        /// versions 7, 8 or 17), and the SHA-256 of what SkylineAlgorithms reads from it.
        /// </summary>
        private static readonly (int Version, string Zip, string Entry, string Digest)[] SKYD_FILES =
        {
            (2, @"TestData\Results\WatersCalcurve.zip", @"cache/160109_Mix1_calcurve_rep_calcurve_073.skyd",
                @"5ABCD43C575561F95F9BCCAF8EEC8842B0AF4EABBAE1825D339B6D9D357B1653"),
            (3, @"TestFunctional\ImportDocTest.zip", @"document4.skyd",
                @"5B5A6B7D625DC9B722AB27CBD06DCB832E1AA802ABC4BDE9E84F66979800C06A"),
            (4, @"TestFunctional\ExportMethodDialogTest.zip", @"Bovine_std_curated_seq_small2-missing.skyd",
                @"06CF7EF3F2820B0912DBA57393692F1BF88D4BCF3CB49B902719697482C5FFFD"),
            (5, @"TestFunctional\ExportMethodDialogTest.zip", @"MRM Triggered MRM data imported.skyd",
                @"740093E0FFF4D47EBD0150E016758E9AF940FCB1EFA29F764E3D967E6E07E171"),
            (6, @"TestFunctional\ManageLibraryRunsTest.zip", @"ManageLibraryRunsTest.skyd",
                @"04B46CE5159000F44B046A03E1EE0B02ED263245B90C082EF8824E3D7612FAE4"),
            (9, @"TestFunctional\AccessServerTest.zip", @"skyd9.skyd",
                @"EA631CA605B2D542E3F63CB56557C885CDD522B6FAEB6031E9171767191790F1"),
            (10, @"TestFunctional\ExplicitRTTest.zip", @"test_b.skyd",
                @"8899E533A73F43712CDDA1CFBAD4E9953F5505E5EF919F2C65396B8D0B20E134"),
            (11, @"TestFunctional\InternationalFilenamesTest.zip", @"InternationalFilenamesTest.skyd",
                @"6F7D0C02AC75D2D5257F2C485F101CD0AC46E220BD968007A6A3B1E638592E18"),
            (12, @"TestFunctional\ManageResultsUndoTest.zip", @"ManageResultsUndoTest.skyd",
                @"9FEA00F976F212DCEDE817D132CCEE7AD4FC5F181753DD6A11B96BE33E97F9E9"),
            (13, @"TestFunctional\ExportPropertiesTest.zip", @"ExportPropertiesTest.skyd",
                @"4843D2A6C7F6BB3D0CA2225817C04A663C252DDCF2B2FD644FA094DDCDF9C285"),
            (14, @"TestFunctional\ZedGraphClipboardTest.zip", @"ZedGraphClipboardTest.skyd",
                @"B385A64BFBCD944A5B72B99C883A67F1DF2F971DD25710D7D3A874B061C93F54"),
            (15, @"TestFunctional\TargetRatiosTest.zip", @"Human_plasma.skyd",
                @"B83E866BDA3E5AC1EB6F02E919A069F4C13991B5C5AE00B42126F4AEB8B10BD9"),
            (16, @"TestFunctional\BatchCalibrationGroupComparisonTest.zip", @"BatchCalibrationGroupComparisonTest.skyd",
                @"DD83C28FF5FD9358ACCF5AF96FE0FE31151DD73F880AD019E1A3A7EB7A9F3381"),
            (18, @"TestFunctional\RemoveAnnotationTest.zip", @"RemoveAnnotationTest.skyd",
                @"2156B68782537308D8D79BF65EA7D1E3563D08153BC70BD59AD99E18A91F4B10"),
            (19, @"TestFunctional\RemovePeakFromAllTest.zip", @"RemovePeakFromAllTest.skyd",
                @"DDC7A8F783FBA10215860E26F984BA8E63E575341681D5163FCFE29429957680"),
        };

        [TestMethod]
        public void TestSkydFileVersions()
        {
            var digests = new StringBuilder();
            foreach (var skydFile in SKYD_FILES)
            {
                using var stream = ReadZipEntry(skydFile.Zip, skydFile.Entry);
                var skyd = Skyd.SkydFile.Read(stream);
                var message = string.Format(@"{0} in {1}", skydFile.Entry, skydFile.Zip);
                Assert.AreEqual(skydFile.Version, (int) skyd.FormatVersion, message);
                var digest = GetDigest(stream, skyd);
                digests.AppendLine(string.Format(@"{0}: {1}", skydFile.Version, digest));
                if (skydFile.Digest != null)
                {
                    Assert.AreEqual(skydFile.Digest, digest, message);
                }
            }
            Assert.IsTrue(SKYD_FILES.All(skydFile => skydFile.Digest != null), @"Digests:" + Environment.NewLine + digests);
        }

        /// <summary>
        /// The group ids SkylineAlgorithms gives the same way for every version are what Skyline
        /// itself makes of the protocol buffer (from version 17) or the legacy text ids.
        /// </summary>
        [TestMethod]
        public void TestSkydGroupIds()
        {
            int peptideCount = 0, moleculeCount = 0, qcTraceCount = 0, predicateCount = 0;
            foreach (var skydFile in SKYD_FILES.Select(file => (file.Zip, file.Entry)).Concat(GROUP_ID_FILES))
            {
                using var stream = ReadZipEntry(skydFile.Zip, skydFile.Entry);
                var skyd = Skyd.SkydFile.Read(stream);
                var expectedIds = skyd.GroupIds != null
                    ? ChromatogramGroupId.FromProto(skyd.GroupIds).ToList()
                    : skyd.LegacyTextIds.Select(ChromatogramGroupIds.FromLegacyTextId).ToList();
                var actualIds = skyd.GetGroupIds();
                Assert.AreEqual(expectedIds.Count, actualIds.Count);
                for (int i = 0; i < expectedIds.Count; i++)
                {
                    var message = string.Format(@"Group id {0} of {1}", i, skydFile.Entry);
                    var expected = expectedIds[i];
                    var actual = actualIds[i];
                    Assert.AreEqual(NullIfEmpty(expected.QcTraceName), actual.QcTraceName, message);
                    Assert.AreEqual(NullIfEmpty(expected.QcTraceTypeWithUnits), actual.QcTraceTypeWithUnits, message);
                    if (expected.QcTraceName != null)
                    {
                        qcTraceCount++;
                    }
                    VerifyTarget(expected.Target, actual.Target, message, ref peptideCount, ref moleculeCount);
                    var expectedClauses = expected.SpectrumClassFilter.Clauses;
                    Assert.AreEqual(expectedClauses.Count, actual.SpectrumFilter.Count, message);
                    for (int iClause = 0; iClause < expectedClauses.Count; iClause++)
                    {
                        var expectedSpecs = expectedClauses[iClause].FilterSpecs;
                        var actualPredicates = actual.SpectrumFilter[iClause];
                        Assert.AreEqual(expectedSpecs.Count, actualPredicates.Count, message);
                        for (int iSpec = 0; iSpec < expectedSpecs.Count; iSpec++)
                        {
                            Assert.AreEqual(expectedSpecs[iSpec].Column, actualPredicates[iSpec].PropertyPath, message);
                            Assert.AreEqual(expectedSpecs[iSpec].Predicate.FilterOperation.OpName, actualPredicates[iSpec].Operation, message);
                            Assert.AreEqual(expectedSpecs[iSpec].Predicate.InvariantOperandText ?? string.Empty,
                                actualPredicates[iSpec].Operand ?? string.Empty, message);
                            predicateCount++;
                        }
                    }
                }
            }
            Assert.AreNotEqual(0, peptideCount);
            Assert.AreNotEqual(0, moleculeCount);
            Assert.AreNotEqual(0, qcTraceCount);
            Assert.AreNotEqual(0, predicateCount);
        }

        /// <summary>
        /// Files with the kinds of group ids <see cref="SKYD_FILES"/> lacks: small molecules (by formula, or
        /// by masses only) as legacy text ids and in the protocol buffer, QC traces, and spectrum filters.
        /// </summary>
        private static readonly (string Zip, string Entry)[] GROUP_ID_FILES =
        {
            (@"TestFunctional\BlibMoleculeListsTest.zip", @"MoleculeGroups.skyd"),
            (@"TestFunctional\ExportMethodDialogTest.zip", @"AA-oxylipin-mixture-optimazation_with_sample.skyd"),
            (@"TestFunctional\WatersConnectMethodExportTest.zip", @"MixedPolarity02.skyd"),
            (@"TestFunctional\SurrogateCalibrationCurveTest.zip", @"SurrogateCalibrationCurveTest.skyd"),
            (@"TestFunctional\MultiInjectRescoreTest.zip", @"RescoreTest.skyd"),
            // Made by EditSpectrumFilterTest: precursors with spectrum filters, as peptides and as small molecules
            (@"Test\SkydFileTest.zip", @"SpectrumFilter.skyd"),
            (@"Test\SkydFileTest.zip", @"SpectrumFilterSmallMolecules.skyd"),
        };

        private static void VerifyTarget(Target expected, Skyd.SkydTarget actual, string message, ref int peptideCount,
            ref int moleculeCount)
        {
            if (expected == null)
            {
                Assert.IsNull(actual, message);
                return;
            }
            Assert.IsNotNull(actual, message);
            if (expected.IsProteomic)
            {
                peptideCount++;
                Assert.AreEqual(expected.Sequence, actual.ModifiedPeptideSequence, message);
                return;
            }
            moleculeCount++;
            var molecule = expected.Molecule;
            Assert.IsNull(actual.ModifiedPeptideSequence, message);
            Assert.AreEqual(NullIfEmpty(molecule.Name), actual.Name, message);
            if (molecule.ParsedMolecule.IsMassOnly)
            {
                Assert.IsNull(actual.Formula, message);
                Assert.AreEqual(molecule.MonoisotopicMass.Value, actual.MonoMass ?? 0, 1e-9, message);
                Assert.AreEqual(molecule.AverageMass.Value, actual.AverageMass ?? 0, 1e-9, message);
            }
            else
            {
                Assert.AreEqual(NullIfEmpty(molecule.Formula), actual.Formula, message);
            }
            var accessions = molecule.AccessionNumbers;
            Assert.AreEqual(NullIfEmpty(accessions.GetInChiKey()), actual.InChiKey, message);
            Assert.AreEqual(NullIfEmpty(accessions.GetCAS()), actual.Cas, message);
            Assert.AreEqual(NullIfEmpty(accessions.GetHMDB()), actual.Hmdb, message);
            Assert.AreEqual(NullIfEmpty(accessions.GetInChI()), actual.InChi, message);
            Assert.AreEqual(NullIfEmpty(accessions.GetSMILES()), actual.Smiles, message);
            Assert.AreEqual(NullIfEmpty(accessions.GetKEGG()), actual.Kegg, message);
        }

        private static string NullIfEmpty(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private MemoryStream ReadZipEntry(string zipPath, string entryName)
        {
            using var zip = ZipFile.OpenRead(TestContext.GetProjectDirectory(zipPath));
            var entry = zip.Entries.Single(e => e.FullName == entryName);
            var memoryStream = new MemoryStream();
            using (var entryStream = entry.Open())
            {
                entryStream.CopyTo(memoryStream);
            }
            return memoryStream;
        }

        /// <summary>
        /// SHA-256 of every value read from the file, with every chromatogram decoded.
        /// </summary>
        private static string GetDigest(Stream stream, Skyd.SkydFile skyd)
        {
            using var hashed = new MemoryStream();
            using (var writer = new BinaryWriter(hashed, Encoding.UTF8, true))
            {
                var format = skyd.Format;
                writer.Write((int) format.FormatVersion);
                writer.Write((int) format.VersionRequired);
                writer.Write(format.CachedFileSize);
                writer.Write(format.ChromGroupHeaderSize);
                writer.Write(format.ChromTransitionSize);
                writer.Write(format.ChromPeakSize);
                writer.Write(skyd.DataLength);

                foreach (var file in skyd.Files)
                {
                    WriteText(writer, file.FilePath);
                    writer.Write(file.ModifiedTime);
                    writer.Write(file.RunStartTime);
                    writer.Write(file.ImportTime);
                    writer.Write((int) file.Flags);
                    writer.Write(file.MaxRetentionTime);
                    writer.Write(file.MaxIntensity);
                    writer.Write(file.SizeScanIds);
                    writer.Write(file.LocationScanIds);
                    writer.Write(file.TicArea);
                    WriteText(writer, file.SampleId);
                    WriteText(writer, file.SerialNumber);
                    WriteText(writer, file.InstrumentInfo);
                    writer.Write(skyd.ReadScanIdBytes(stream, file));
                }

                foreach (var scoreType in skyd.ScoreTypes)
                {
                    WriteText(writer, scoreType);
                }
                if (skyd.GroupIds != null)
                {
                    writer.Write(skyd.GroupIds.ToByteArray());
                }
                foreach (var textId in skyd.LegacyTextIds)
                {
                    WriteText(writer, textId.Text);
                    writer.Write(textId.IsQcTrace);
                }

                foreach (var transition in skyd.Transitions)
                {
                    writer.Write(transition.Product);
                    writer.Write(transition.ExtractionWidth);
                    writer.Write(transition.IonMobilityValue);
                    writer.Write(transition.IonMobilityExtractionWidth);
                    writer.Write((ushort) transition.Flags);
                    writer.Write(transition.OptimizationStep);
                }

                foreach (var header in skyd.GroupHeaders)
                {
                    WriteHeader(writer, header);
                    foreach (var peak in skyd.ReadPeaks(stream, header))
                    {
                        WritePeak(writer, peak);
                    }
                    foreach (var score in skyd.ReadScores(stream, header))
                    {
                        writer.Write(score);
                    }
                    if (header.CompressedSize > 0 && header.NumTransitions > 0)
                    {
                        WriteChromatograms(writer, skyd.ReadChromatograms(stream, header));
                    }
                }
            }
            return Convert.ToHexString(SHA256.HashData(hashed.ToArray()));
        }

        private static void WriteHeader(BinaryWriter writer, Skyd.ChromGroupHeader header)
        {
            writer.Write(header.Precursor);
            writer.Write(header.LocationPoints);
            writer.Write(header.UncompressedSize);
            writer.Write(header.StartTransitionIndex);
            writer.Write(header.TextIdIndex);
            writer.Write(header.StartPeakIndex);
            writer.Write(header.StartScoreIndex);
            writer.Write(header.NumPoints);
            writer.Write(header.CompressedSize);
            writer.Write(header.StartTime);
            writer.Write(header.EndTime);
            writer.Write(header.CollisionalCrossSection);
            writer.Write(header.NumTransitions);
            writer.Write((ushort) header.Flags);
            writer.Write(header.FileIndex);
            writer.Write(header.IonMobilityUnits);
            writer.Write(header.NumPeaks);
            writer.Write(header.MaxPeakIndex);
            writer.Write(header.MaxPeakScore);
        }

        private static void WritePeak(BinaryWriter writer, Skyd.ChromPeak peak)
        {
            writer.Write(peak.RetentionTime);
            writer.Write(peak.StartTime);
            writer.Write(peak.EndTime);
            writer.Write(peak.Area);
            writer.Write(peak.BackgroundArea);
            writer.Write(peak.Height);
            writer.Write(peak.Fwhm);
            writer.Write((ushort) peak.Flags);
            writer.Write(peak.MassError10X);
            writer.Write(peak.PointsAcross);
            writer.Write(peak.StdDev);
            writer.Write(peak.Skewness);
            writer.Write(peak.Kurtosis);
            writer.Write(peak.ShapeCorrelation);
        }

        private static void WriteChromatograms(BinaryWriter writer, Skyd.SkydChromatogramGroup group)
        {
            writer.Write(group.HasRawTimes);
            writer.Write(group.InterpolatedNumPoints);
            writer.Write(group.InterpolatedStartTime);
            writer.Write(group.InterpolatedEndTime);
            writer.Write(group.InterpolatedDelta);
            writer.Write(group.InferZeroes);
            WriteValues(writer, group.TimeIntervalStartTimes, writer.Write);
            WriteValues(writer, group.TimeIntervalEndTimes, writer.Write);
            foreach (var chromatogram in group.Chromatograms)
            {
                WriteValues(writer, chromatogram.Times, writer.Write);
                WriteValues(writer, chromatogram.Intensities, writer.Write);
                WriteValues(writer, chromatogram.MassErrors, writer.Write);
                WriteValues(writer, chromatogram.ScanIds, writer.Write);
            }
        }

        /// <summary>
        /// Writes the count, -1 for null, then the values.
        /// </summary>
        private static void WriteValues<T>(BinaryWriter writer, T[] values, Action<T> write)
        {
            writer.Write(values?.Length ?? -1);
            foreach (var value in values ?? Array.Empty<T>())
            {
                write(value);
            }
        }

        private static void WriteText(BinaryWriter writer, string text)
        {
            writer.Write(text != null);
            writer.Write(text ?? string.Empty);
        }
    }
}
