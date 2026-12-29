/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Xml.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.BiblioSpec.IO;
using pwiz.Common.Chemistry;
using pwiz.Common.Collections;
using pwiz.Common.Spectra;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData.Results
{
    /// <summary>
    /// Tests extracting chromatograms from where a spectral library says its search tool looked
    /// (<see cref="TransitionFullScan.UseLibraryExtractionParameters"/>).
    /// </summary>
    [TestClass]
    public class LibraryExtractionTest : AbstractUnitTestEx
    {
        // The m/z values in DOCUMENT_XML
        private const double PRECURSOR_MZ = 280.66814;
        private const double Y3_MZ = 318.202347;
        private const double Y4_MZ = 431.286411;

        /// <summary>
        /// Tests which points of a spectrum each extractor uses, when the window is off center by
        /// an amount that depends on m/z.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionWindow()
        {
            // Offsets of 0.05 at y3 and 0.1 at y4 fall between, and exactly on, the points of the axis.
            var mzs = new[] { Y3_MZ - 100, Y3_MZ + 100, Y4_MZ, 1000 };
            var windows = new[] { 0.02, 0.08, 0.1, 0.5 }
                .Select(offset => new ExtractionParameters.ExtractionWindow { MzOffset = offset, MzTolerance = 0.2 }).ToArray();
            var spectrum = new MsDataSpectrum(
                new[] { Y3_MZ - 0.16, Y3_MZ, Y3_MZ + 0.04, Y3_MZ + 0.2, Y3_MZ + 0.26, Y4_MZ + 0.04, Y4_MZ + 0.15, Y4_MZ + 0.29 },
                new double[] { 5000, 100, 7, 900, 6000, 20, 30, 40 })
            {
                Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) }),
                Level = 2
            };

            VerifyExtractedIntensities(ExtractionParameters.EXTRACTOR_SUMMED, 1007, 90);
            VerifyExtractedIntensities(ExtractionParameters.EXTRACTOR_BASE_PEAK, 900, 40);
            VerifyExtractedIntensities(ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID, 7, 30);

            void VerifyExtractedIntensities(string extractor, double y3Intensity, double y4Intensity)
            {
                var extractedSpectrum = Extract(spectrum, new ExtractionParameters
                {
                    Mzs = mzs, Windows = windows, Extractor = extractor
                });
                CollectionAssert.AreEqual(new[] { (float)y3Intensity, (float)y4Intensity }, extractedSpectrum.Intensities, extractor);
                Assert.IsNull(extractedSpectrum.MassErrors);
            }
        }

        /// <summary>
        /// Tests windows that move with retention time by an amount that depends on m/z.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionRetentionTime()
        {
            var parameters = new ExtractionParameters
            {
                RetentionTimes = new[] { 10.0, 20 },
                Mzs = new[] { Y3_MZ, Y4_MZ },
                Windows = new[] { CreateWindow(0), CreateWindow(0), CreateWindow(0.2), CreateWindow(0.4) }
            };
            VerifyExtractedIntensities(5, 1, 10);
            VerifyExtractedIntensities(10, 1, 10);
            VerifyExtractedIntensities(15, 2, 20);
            VerifyExtractedIntensities(20, 3, 30);
            VerifyExtractedIntensities(25, 3, 30);

            ExtractionParameters.ExtractionWindow CreateWindow(double offset)
            {
                return new ExtractionParameters.ExtractionWindow { MzOffset = offset, MzTolerance = 0.04 };
            }

            void VerifyExtractedIntensities(double retentionTime, float y3Intensity, float y4Intensity)
            {
                var spectrum = new MsDataSpectrum(
                    new[] { Y3_MZ, Y3_MZ + 0.1, Y3_MZ + 0.2, Y4_MZ, Y4_MZ + 0.2, Y4_MZ + 0.4 }, new double[] { 1, 2, 3, 10, 20, 30 })
                {
                    Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) }),
                    Level = 2, RetentionTime = retentionTime
                };
                CollectionAssert.AreEqual(new[] { y3Intensity, y4Intensity }, Extract(spectrum, parameters).Intensities, retentionTime.ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>
        /// Tests that the lower m/z is used when two peaks are equally close to the center.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionTie()
        {
            var transitions = DeserializeDocument().MoleculeTransitions.ToArray();
            // Powers of two, so that the peaks are exactly as far from the center as each other
            const double offset = 0.125;
            const double distance = 0.0625;
            var spectrum = new MsDataSpectrum(
                transitions.Select(transition => transition.Mz.Value).OrderBy(mz => mz)
                    .SelectMany(mz => new[] { mz + offset - distance, mz + offset + distance }).ToArray(),
                new double[] { 10, 20, 30, 40 })
            {
                Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) }),
                Level = 2
            };
            var extractedSpectrum = Extract(spectrum, new ExtractionParameters
            {
                Windows = new[] { new ExtractionParameters.ExtractionWindow { MzOffset = offset, MzTolerance = 0.2 } },
                Extractor = ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID
            });
            CollectionAssert.AreEqual(new[] { 10f, 30f }, extractedSpectrum.Intensities);
        }

        /// <summary>
        /// Tests that peaks are corrected by the offset at their own m/z and not at that of the ion,
        /// and that both ends of the window are in it.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionObservedMz()
        {
            // An offset of zero at y3, which changes by half as much as the m/z does
            var steep = new ExtractionParameters
            {
                Mzs = new[] { Y3_MZ - 10, Y3_MZ + 10 },
                Windows = new[] { -5.0, 5 }.Select(offset => new ExtractionParameters.ExtractionWindow { MzOffset = offset, MzTolerance = 0.2 }).ToArray()
            };
            Assert.AreEqual(6, ExtractY3(steep, -0.41, -0.39, 0.39, 0.41));

            var constant = new ExtractionParameters
            {
                Windows = new[] { new ExtractionParameters.ExtractionWindow { MzTolerance = 0.25 } }
            };
            Assert.AreEqual(6, ExtractY3(constant, -0.2501, -0.25, 0.25, 0.2501));

            // The peaks have intensities of 1, 2, 4 and 8, so that the sum says which were used
            float ExtractY3(ExtractionParameters parameters, params double[] distances)
            {
                double y3Mz = DeserializeDocument().MoleculeTransitions.Select(transition => transition.Mz.Value).Min();
                var spectrum = new MsDataSpectrum(distances.Select(distance => y3Mz + distance).ToArray(), new double[] { 1, 2, 4, 8 })
                {
                    Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) }),
                    Level = 2
                };
                return Extract(spectrum, parameters).Intensities[0];
            }
        }

        /// <summary>
        /// Tests that mass errors are measured after the m/z values are corrected.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionMassError()
        {
            var spectrum = new MsDataSpectrum(new[] { Y3_MZ * (1 + 8E-6), Y4_MZ * (1 + 2E-6) }, new double[] { 10, 20 })
            {
                Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) }),
                Level = 2
            };
            foreach (var extractor in new[] { ExtractionParameters.EXTRACTOR_SUMMED, ExtractionParameters.EXTRACTOR_BASE_PEAK,
                         ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID })
            {
                var extractedSpectrum = Extract(spectrum, new ExtractionParameters
                {
                    Windows = new[] { new ExtractionParameters.ExtractionWindow { MzOffsetPpm = 5, MzTolerancePpm = 4 } }, Extractor = extractor
                });
                CollectionAssert.AreEqual(new[] { 10f, 20f }, extractedSpectrum.Intensities, extractor);
                Assert.AreEqual(3, extractedSpectrum.MassErrors[0], 1E-3, extractor);
                Assert.AreEqual(-3, extractedSpectrum.MassErrors[1], 1E-3, extractor);
            }
        }

        /// <summary>
        /// Tests centering windows on the m/z values in a library instead of the calculated ones.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionLibraryMzs()
        {
            // The closest peak within the tolerance, or the calculated m/z if there is none
            var peakMzs = LibraryMzs.FromPeaks(new[] { Y4_MZ + 0.03, Y3_MZ - 0.05, Y3_MZ + 0.02 }, new MzTolerance(0.1));
            Assert.AreEqual(Y3_MZ + 0.02, peakMzs.FindMz(Y3_MZ));
            Assert.AreEqual(Y4_MZ + 0.03, peakMzs.FindMz(Y4_MZ));
            Assert.AreEqual(Y3_MZ + 0.5, peakMzs.FindMz(Y3_MZ + 0.5));
            Assert.AreEqual(100, peakMzs.FindMz(100));
            Assert.AreEqual(1000, peakMzs.FindMz(1000));
            // Every isotope is moved by as much as the one in the library, unless that is too far away
            var precursorMzs = LibraryMzs.FromPrecursor(PRECURSOR_MZ, PRECURSOR_MZ + 0.01, new MzTolerance(50, MzTolerance.Units.ppm));
            Assert.AreEqual(PRECURSOR_MZ + 0.51, precursorMzs.FindMz(PRECURSOR_MZ + 0.5), 1e-9);
            precursorMzs = LibraryMzs.FromPrecursor(PRECURSOR_MZ, PRECURSOR_MZ + 0.01, new MzTolerance(5, MzTolerance.Units.ppm));
            Assert.AreEqual(PRECURSOR_MZ, precursorMzs.FindMz(PRECURSOR_MZ));

            var parameters = new ExtractionParameters
            {
                Windows = new[] { new ExtractionParameters.ExtractionWindow { MzTolerancePpm = 20 } },
                Extractor = ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID
            };
            var spectrum = new MsDataSpectrum(new[] { Y3_MZ, Y3_MZ + 0.021, Y4_MZ, Y4_MZ + 0.028 }, new double[] { 1, 2, 3, 4 })
            {
                Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) })
            };
            var calculated = CreateExtraction(parameters, 2);
            CollectionAssert.AreEqual(new[] { 1f, 3f }, ExtractWith(calculated).Intensities);
            var extracted = ExtractWith(calculated.ChangeLibraryMzs(peakMzs));
            CollectionAssert.AreEqual(new[] { 2f, 4f }, extracted.Intensities);
            // The calculated m/z values still identify the chromatograms, but mass errors are from the library's
            Assert.AreEqual(Y3_MZ, extracted.ProductFilters[0].TargetMz.Value, 1e-6);
            Assert.AreEqual(0.001 / Y3_MZ * 1e6, extracted.MassErrors[0], 0.01);
            Assert.AreEqual(-0.002 / Y4_MZ * 1e6, extracted.MassErrors[1], 0.01);

            ExtractedSpectrum ExtractWith(ExtractionSettings settings)
            {
                return new SpectrumFilter(DeserializeDocument(), null, null, null, null, null, false, null, null, settings)
                    .Extract(0, new[] { spectrum }).Single();
            }
        }

        /// <summary>
        /// Tests that a .skyd file has the library m/z values of a precursor whose other settings are
        /// those of the file.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionInfoLibraryMzs()
        {
            var fileMs1 = CreateExtraction(CreateParameters(3), 1);
            var fileMs2 = CreateExtraction(CreateParameters(5), 2);
            var fileInfo = ExtractionInfo.Create(fileMs1, fileMs2);
            Assert.IsNull(ExtractionInfo.CreateForPrecursor(fileMs1, fileMs2, fileMs1, fileMs2));

            var ms1 = fileMs1.ChangeLibraryMzs(LibraryMzs.FromPrecursor(PRECURSOR_MZ, PRECURSOR_MZ + 0.01, new MzTolerance(0.1)));
            var ms2 = fileMs2.ChangeLibraryMzs(LibraryMzs.FromPeaks(new[] { Y3_MZ + 0.02, Y4_MZ + 0.01 }, new MzTolerance(100, MzTolerance.Units.ppm)));
            var precursorInfo = RoundTrip(ExtractionInfo.CreateForPrecursor(ms1, ms2, fileMs1, fileMs2));
            Assert.IsNull(precursorInfo.Ms1);
            Assert.IsNull(precursorInfo.Ms2);
            VerifySame(ms1, precursorInfo.GetSettings(ChromSource.ms1, fileInfo), PRECURSOR_MZ);
            VerifySame(ms2, precursorInfo.GetSettings(ChromSource.fragment, fileInfo), Y3_MZ);
            VerifySame(ms2, precursorInfo.GetSettings(ChromSource.fragment, fileInfo), Y4_MZ);

            // A precursor with its own parameters as well
            var ownMs2 = CreateExtraction(CreateParameters(7), 2).ChangeLibraryMzs(ms2.LibraryMzs);
            precursorInfo = RoundTrip(ExtractionInfo.CreateForPrecursor(fileMs1, ownMs2, fileMs1, fileMs2));
            VerifySame(fileMs1, precursorInfo.GetSettings(ChromSource.ms1, fileInfo), PRECURSOR_MZ);
            VerifySame(ownMs2, precursorInfo.GetSettings(ChromSource.fragment, fileInfo), Y3_MZ);

            ExtractionParameters CreateParameters(double tolerance)
            {
                return new ExtractionParameters { Windows = new[] { new ExtractionParameters.ExtractionWindow { MzTolerancePpm = tolerance } } };
            }

            ExtractionInfo RoundTrip(ExtractionInfo extractionInfo)
            {
                var stream = new MemoryStream();
                new RawTimeIntensities(new[] { new TimeIntensities(new[] { 1f, 2 }, new[] { 3f, 4 }, null, null) }, null)
                    .ChangeExtractionInfo(extractionInfo).WriteToStream(stream);
                stream.Position = 0;
                return RawTimeIntensities.ReadFromStream(stream).ExtractionInfo;
            }

            void VerifySame(ExtractionSettings expected, ExtractionSettings actual, double mz)
            {
                Assert.AreEqual(expected.GetTargetMz(mz), actual.GetTargetMz(mz));
                Assert.AreEqual(expected.GetWidth(mz, 0), actual.GetWidth(mz, 0));
            }
        }

        /// <summary>
        /// Tests that MS1 is skipped when the library only has parameters for MS2, and that the
        /// precursor is not extracted from MS2 instead.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionWithoutMs1()
        {
            var document = DeserializeDocument(DOCUMENT_XML
                .Replace("<transition_full_scan ", "<transition_full_scan precursor_isotopes='Count' precursor_isotope_filter='1' precursor_mass_analyzer='qit' precursor_res='0.7' ")
                .Replace("<transition fragment_type='y' fragment_ordinal='4'", "<transition fragment_type='precursor' /><transition fragment_type='y' fragment_ordinal='4'"));
            Assert.AreEqual(1, document.MoleculeTransitions.Count(transition => transition.IsMs1));
            var ms2Spectrum = new MsDataSpectrum(new[] { PRECURSOR_MZ, Y3_MZ, Y4_MZ }, new double[] { 10, 20, 30 })
            {
                Precursors = ImmutableList<MsPrecursor>.Singleton(new MsPrecursor { PrecursorMz = new SignedMz(280.66) }),
                Level = 2
            };
            var ms1Spectrum = new MsDataSpectrum(new[] { PRECURSOR_MZ }, new double[] { 40 }) { Level = 1 };
            var parameters = new ExtractionParameters { Windows = new[] { new ExtractionParameters.ExtractionWindow { MzTolerance = 0.3 } } };
            foreach (var hasMs1 in new[] { true, false })
            {
                var spectrumFilter = new SpectrumFilter(document, null, null, null, null, null, false, null,
                    hasMs1 ? CreateExtraction(parameters, 1) : null, CreateExtraction(parameters, 2));
                Assert.AreEqual(hasMs1, spectrumFilter.EnabledMs);
                CollectionAssert.AreEqual(new[] { 20f, 30f }, spectrumFilter.Extract(0, new[] { ms2Spectrum }).Single().Intensities);
                var precursorIntensities = spectrumFilter.SrmSpectraFromMs1Scan(0, null, new[] { ms1Spectrum })
                    .Where(spectrum => spectrum.PrecursorMz != SignedMz.ZERO) // Not the TIC
                    .SelectMany(spectrum => spectrum.Intensities).ToArray();
                CollectionAssert.AreEqual(hasMs1 ? new[] { 40f } : Array.Empty<float>(), precursorIntensities);
            }
        }

        /// <summary>
        /// Tests that the windows are the same after being written to a .skyd file, for a whole
        /// file and for a precursor, with different settings for each MS level.
        /// </summary>
        [TestMethod]
        public void TestLibraryExtractionInfo()
        {
            var ms1Settings = CreateExtraction(new ExtractionParameters
            {
                Windows = new[] { new ExtractionParameters.ExtractionWindow { MzOffset = 0.01, MzTolerance = 0.2 } },
                Extractor = ExtractionParameters.EXTRACTOR_BASE_PEAK
            }, 1);
            var ms2Settings = CreateExtraction(new ExtractionParameters
            {
                Mzs = new[] { 300.0, 500 }, RetentionTimes = new[] { 10.0, 20, 30 },
                Windows = new[] { 0.0, 1, -2, 3, 4, 5 }.Select(offset =>
                    new ExtractionParameters.ExtractionWindow { MzOffsetPpm = offset, MzTolerancePpm = 10 + offset }).ToArray(),
                Extractor = ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID
            }, 2);
            VerifyExtractionInfo(ms1Settings, ms2Settings);
            VerifyExtractionInfo(null, ms2Settings);
            VerifyExtractionInfo(ms1Settings, null);
            // The mass analyzer settings are not stored
            VerifyExtractionInfo(new CenteredExtractionSettings(mz => 1, true), null);

            void VerifyExtractionInfo(ExtractionSettings ms1, ExtractionSettings ms2)
            {
                var extractionInfo = ExtractionInfo.Create(ms1, ms2);
                var fileMetaData = ResultFileMetaData.FromByteArray(new ResultFileMetaData(Array.Empty<SpectrumMetadata>())
                    .ChangeExtractionInfo(extractionInfo).ToByteArray());
                VerifySettings(fileMetaData.ExtractionInfo);

                var stream = new MemoryStream();
                new RawTimeIntensities(new[] { new TimeIntensities(new[] { 1f, 2 }, new[] { 3f, 4 }, null, null) }, null)
                    .ChangeExtractionInfo(extractionInfo).WriteToStream(stream);
                stream.Position = 0;
                VerifySettings(RawTimeIntensities.ReadFromStream(stream).ExtractionInfo);

                void VerifySettings(ExtractionInfo actual)
                {
                    VerifySameWindows(ms1 as LibraryExtractionSettings, actual?.GetSettings(ChromSource.ms1));
                    VerifySameWindows(ms1 as LibraryExtractionSettings, actual?.GetSettings(ChromSource.sim));
                    VerifySameWindows(ms2, actual?.GetSettings(ChromSource.fragment));
                }
            }

            void VerifySameWindows(ExtractionSettings expected, ExtractionSettings actual)
            {
                Assert.AreEqual(expected == null, actual == null);
                if (expected == null)
                    return;
                Assert.AreEqual(expected.Extractor, actual.Extractor);
                Assert.AreEqual(expected.IsHighAccuracy, actual.IsHighAccuracy);
                Assert.AreEqual(expected.DependsOnRetentionTime, actual.DependsOnRetentionTime);
                foreach (double mz in new[] { 200.0, 300, 410, 600 })
                {
                    foreach (double retentionTime in new[] { 0.0, 10, 17, 25, 40 })
                    {
                        Assert.AreEqual(expected.GetWidth(mz, retentionTime), actual.GetWidth(mz, retentionTime));
                        Assert.AreEqual(expected.CorrectMz(mz, retentionTime), actual.CorrectMz(mz, retentionTime));
                    }
                }
            }
        }

        /// <summary>
        /// Tests importing results with a library that has parameters for only one of the files, with
        /// different ones for one of the precursors, and that a library minimized for sharing keeps them.
        /// </summary>
        [TestMethod]
        public void TestImportUsingLibraryExtraction()
        {
            const string withParameters = "Dora_10152022_DIA_HeLa_100pct_A02_27";
            const string withoutParameters = "Dora_10152022_DIA_HeLa_50pct_B04_43";
            const double offsetPpm = 3;
            const double precursorOffsetPpm = -2;
            const double tolerancePpm = 6;
            TestFilesDir = new TestFilesDir(TestContext, @"TestFunctional\ExplicitMissingPeakBoundsTest.zip");
            string blibPath = TestFilesDir.GetTestPath("DiaNN_search_1_percent_FDR.blib");
            AddFileParameters(blibPath, withParameters, new BlibParameterSet(new ExtractionParameters
            {
                Windows = new[] { new ExtractionParameters.ExtractionWindow { MzOffsetPpm = offsetPpm, MzTolerancePpm = tolerancePpm } },
                Centroided = true, Extractor = ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID
            }));

            string docPath = TestFilesDir.GetTestPath("ExplicitMissingPeakBoundsTest.sky");
            var (precursor, refSpectraId) = FindLibraryPrecursor(docPath, blibPath);
            var precursorParameterSet = new BlibParameterSet(new ExtractionParameters
            {
                Windows = new[] { new ExtractionParameters.ExtractionWindow { MzOffsetPpm = precursorOffsetPpm, MzTolerancePpm = tolerancePpm } },
                Centroided = true, Extractor = ExtractionParameters.EXTRACTOR_CLOSEST_CENTROID
            }) { RefSpectraId = refSpectraId };
            AddFileParameters(blibPath, withParameters, precursorParameterSet);

            string docWithoutOptionPath = TestFilesDir.GetTestPath("WithoutOption.sky");
            File.Copy(docPath, docWithoutOptionPath);
            File.WriteAllText(docPath, File.ReadAllText(docPath).Replace("<transition_full_scan ",
                "<transition_full_scan use_library_extraction_parameters=\"true\" "));

            string output = RunCommand(false, "--in=" + docPath,
                "--import-file=" + TestFilesDir.GetTestPath(withoutParameters + ".mzML"));
            var expectedMessage = string.Format(
                ResultsResources.NoLibraryExtractionException_NoLibraryExtractionException_,
                TestFilesDir.GetTestPath(withoutParameters + ".mzML"), 2);
            StringAssert.Contains(output, expectedMessage);

            string mzmlPath = TestFilesDir.GetTestPath(withParameters + ".mzML");
            string outPath = TestFilesDir.GetTestPath("Imported.sky");
            string zipPath = TestFilesDir.GetTestPath("Imported.sky.zip");
            RunCommand(true, "--in=" + docPath, "--import-file=" + mzmlPath, "--out=" + outPath,
                "--share-zip=" + zipPath, "--share-type=minimal");
            VerifyChromatograms(outPath, mzmlPath,
                nodeGroup => Equals(nodeGroup.PrecursorMz, precursor.PrecursorMz) ? precursorOffsetPpm : offsetPpm, tolerancePpm);

            string minimizedPath = TestFilesDir.GetTestPath("Minimized.blib");
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                zip.Entries.Single(entry => entry.Name == Path.GetFileName(blibPath)).ExtractToFile(minimizedPath);
            }
            using (var reader = new BlibReader(minimizedPath))
            {
                var fileId = reader.ReadSourceFiles().Single(file => file.FileName == withParameters).Id;
                var parameterSets = reader.ReadParameterSets();
                Assert.AreEqual(2, parameterSets.Count);
                Assert.IsTrue(parameterSets.All(set => set.SpectrumSourceId == fileId));
                var fileParameters = reader.ReadFileParameters(fileId);
                Assert.AreEqual(offsetPpm, fileParameters.FindExtractionParameters(1).Windows.Single().MzOffsetPpm);
                long minimizedId = parameterSets.Single(set => set.RefSpectraId.HasValue).RefSpectraId.Value;
                Assert.AreEqual(precursor.PrecursorMz, reader.ReadSpectrum(minimizedId, false).PrecursorMz, .001);
                Assert.AreEqual(precursorOffsetPpm, fileParameters.FindExtractionParameters(1, minimizedId).Windows.Single().MzOffsetPpm);
            }

            // Parameters for only one precursor are not enough to import a file
            string importOtherFile = "--import-file=" + TestFilesDir.GetTestPath(withoutParameters + ".mzML");
            AddFileParameters(blibPath, withoutParameters, precursorParameterSet);
            output = RunCommand(false, "--in=" + docPath, importOtherFile);
            Assert.IsTrue(new[] { 1, 2 }.Any(msLevel => output.Contains(string.Format(
                ResultsResources.NoLibraryExtractionException_NoLibraryExtractionException_Precursor,
                TestFilesDir.GetTestPath(withoutParameters + ".mzML"), msLevel, "|").Split('|')[0])), output);

            // Parameters which cannot be read only matter to a document that uses them
            const string badJson = "{";
            AddFileParameters(blibPath, withoutParameters, new BlibParameterSet(BlibParameterSet.TYPE_EXTRACTION_PARAMETERS, badJson));
            RunCommand(true, "--in=" + docWithoutOptionPath, importOtherFile, "--out=" + TestFilesDir.GetTestPath("ImportedWithoutOption.sky"));
            output = RunCommand(false, "--in=" + docPath, importOtherFile);
            StringAssert.Contains(output, Assert.ThrowsException<JsonException>(() => ExtractionParameters.FromJson(badJson)).Message);
        }

        private static void AddFileParameters(string blibPath, string fileName, BlibParameterSet parameterSet)
        {
            long fileId = ReadSourceFileId(blibPath, fileName);
            using var writer = BlibWriter.Open(blibPath, true);
            writer.DropIndexes();
            writer.AddParameterSet(parameterSet with { SpectrumSourceId = fileId });
            writer.Complete();
        }

        /// <summary>A precursor of the document, but not its only one, and the id of its library spectrum.</summary>
        private static (TransitionGroupDocNode Precursor, long RefSpectraId) FindLibraryPrecursor(string docPath, string blibPath)
        {
            var doc = ResultsUtil.DeserializeDocument(docPath);
            Assert.AreNotEqual(1, doc.MoleculeTransitionGroupCount);
            using var reader = new BlibReader(blibPath);
            var spectra = reader.ReadSpectra(false).ToLookup(spectrum => (spectrum.PeptideSeq, spectrum.PrecursorCharge), spectrum => spectrum.Id);
            return doc.Molecules.SelectMany(nodePep => nodePep.TransitionGroups.Select(nodeGroup =>
                    (nodeGroup, spectra[(nodePep.Peptide.Sequence, nodeGroup.PrecursorCharge)].ToArray())))
                .Where(tuple => tuple.Item2.Length == 1).Select(tuple => (tuple.nodeGroup, tuple.Item2[0])).First();
        }

        private static long ReadSourceFileId(string blibPath, string fileName)
        {
            using var reader = new BlibReader(blibPath);
            return reader.ReadSourceFiles().Single(file => file.FileName == fileName).Id;
        }

        /// <summary>
        /// Compares every point of the document's chromatograms with the peaks in the data file.
        /// </summary>
        private static void VerifyChromatograms(string docPath, string mzmlPath,
            Func<TransitionGroupDocNode, double> getOffsetPpm, double tolerancePpm)
        {
            var doc = ResultsUtil.DeserializeDocument(docPath);
            // Nothing here says where the library file is, and loading would wait for it
            doc = doc.ChangeSettings(doc.Settings.ChangePeptideLibraries(libraries =>
                libraries.ChangeLibraries(Array.Empty<LibrarySpec>(), Array.Empty<Library>())));
            using var docContainer = new ResultsTestDocumentContainer(null, docPath);
            docContainer.SetDocument(doc, null, true);
            docContainer.AssertComplete();
            doc = docContainer.Document;
            using var dataFile = new MsDataFileImpl(mzmlPath);
            var spectra = Enumerable.Range(0, dataFile.SpectrumCount).Select(dataFile.GetSpectrum)
                .ToDictionary(spectrum => (float)spectrum.RetentionTime.GetValueOrDefault());
            float tolerance = (float)doc.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            int nonZeroCount = 0;
            foreach (var nodePep in doc.Molecules)
            {
                foreach (var nodeGroup in nodePep.TransitionGroups)
                {
                    Assert.IsTrue(doc.MeasuredResults.TryLoadChromatogram(0, nodePep, nodeGroup, tolerance, out var chromatograms));
                    foreach (var transition in nodeGroup.Transitions.Where(transition => transition.IsMs1))
                    {
                        var timeIntensities = chromatograms.Single()
                            .GetTransitionInfo(transition, tolerance, TransformChrom.raw).TimeIntensities;
                        double center = transition.Mz * (1 + getOffsetPpm(nodeGroup) / 1E6);
                        for (int i = 0; i < timeIntensities.NumPoints; i++)
                        {
                            var spectrum = spectra[timeIntensities.Times[i]];
                            int closest = Enumerable.Range(0, spectrum.Mzs.Length)
                                .Where(peak => Math.Abs(spectrum.Mzs[peak] - center) < transition.Mz * tolerancePpm / 1E6)
                                .OrderBy(peak => Math.Abs(spectrum.Mzs[peak] - center))
                                .DefaultIfEmpty(-1).First();
                            Assert.AreEqual(closest < 0 ? 0 : (float)spectrum.Intensities[closest], timeIntensities.Intensities[i]);
                            if (closest >= 0)
                                nonZeroCount++;
                        }
                    }
                }
            }
            Assert.AreNotEqual(0, nonZeroCount);
        }

        private static ExtractedSpectrum Extract(MsDataSpectrum spectrum, ExtractionParameters parameters)
        {
            var spectrumFilter = new SpectrumFilter(DeserializeDocument(), null, null, null, null, null, false, null, null,
                CreateExtraction(parameters, 2));
            return spectrumFilter.Extract(0, new[] { spectrum }).Single();
        }

        private static LibraryExtractionSettings CreateExtraction(ExtractionParameters parameters, int msLevel)
        {
            return new LibraryExtractionSettings(new MsDataFilePath("test.mzML"), parameters, msLevel);
        }

        private static SrmDocument DeserializeDocument(string xml = DOCUMENT_XML)
        {
            return (SrmDocument)new XmlSerializer(typeof(SrmDocument)).Deserialize(new StringReader(xml));
        }

        private const string DOCUMENT_XML = @"<srm_settings format_version='21.1'>
  <settings_summary name='Default'>
    <peptide_settings>
      <enzyme name='Trypsin' cut='KR' no_cut='P' sense='C' />
    </peptide_settings>
    <transition_settings>
      <transition_prediction precursor_mass_type='Monoisotopic' fragment_mass_type='Monoisotopic' optimize_by='None' />
      <transition_filter precursor_charges='2' product_charges='1' fragment_types='y' fragment_range_first='m/z &gt; precursor' fragment_range_last='3 ions' precursor_mz_window='0' auto_select='true' />
      <transition_instrument min_mz='150' max_mz='2000' mz_match_tolerance='0.055' />
      <transition_full_scan acquisition_method='Targeted' product_mass_analyzer='qit' product_res='0.7' />
    </transition_settings>
  </settings_summary>
  <peptide_list label_name='peptides1' auto_manage_children='false'>
    <peptide sequence='ELVIS' modified_sequence='ELVIS'>
      <precursor charge='2' precursor_mz='280.66814' modified_sequence='ELVIS'>
        <transition fragment_type='y' fragment_ordinal='4' product_charge='1' />
        <transition fragment_type='y' fragment_ordinal='3' product_charge='1' />
      </precursor>
    </peptide>
  </peptide_list>
</srm_settings>";
    }
}
