/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2023 University of Washington - Seattle, WA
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
using pwiz.Common.Chemistry;
using pwiz.Common.Spectra;
using pwiz.CommonMsData;
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData.Results
{
    [TestClass]
    public class ResultFileMetaDataTest : AbstractUnitTest
    {
        [TestMethod]
        public void TestResultFileMetaData()
        {
            var testFilesDir = new TestFilesDir(TestContext, @"TestData\Results\MsxTest.zip");
            TestFilesDirs = new[]
            {
                testFilesDir
            };
            var msDataFileUri = new MsDataFilePath(testFilesDir.GetTestPath("MsxTest.mzML"));
            var openParams = new OpenMsDataFileParams { CentroidMs1 = true };
            using (var msDataFile = openParams.OpenLocalFile(msDataFileUri))
            {
                var spectrumMetadatas = Enumerable.Range(0, msDataFile.SpectrumCount)
                    .Select(i => msDataFile.GetSpectrumMetadata(i)).ToList();
                Assert.AreNotEqual(0, spectrumMetadatas.Count);
                var resultFileData = new ResultFileMetaData(spectrumMetadatas);
                var bytes = resultFileData.ToByteArray();
                var resultFileData2 = ResultFileMetaData.FromByteArray(bytes);
                AssertEx.AreEqual(resultFileData.SpectrumMetadatas, resultFileData2.SpectrumMetadatas);
            }
        }

        /// <summary>
        /// Verifies that each spectrum's <see cref="SpectrumMetadata.OtherParams"/> (the mzML CV /
        /// user-param term bag) survives serialization to the ResultFileMetaData protobuf blob and
        /// reconstruction. Also verifies that spectra carrying no otherParams (e.g. an old cache written
        /// before this field existed) reconstruct to empty per-spectrum lists rather than crashing.
        /// The round-trip goes through the public <see cref="ResultFileMetaData.ToByteArray"/> /
        /// <see cref="ResultFileMetaData.FromByteArray"/> wrapper, which internally exercises
        /// <see cref="SpectrumMetadatas.ToProto"/> and the proto reconstruction constructor.
        /// </summary>
        [TestMethod]
        public void TestResultFileMetaDataOtherParams()
        {
            // A term that is shared by more than one spectrum, to exercise the global distinct pool.
            // Unit accession and definition are DISTINCT non-null fields, so a positional mix-up between
            // them (unit accession vs. definition) is caught by the round trip.
            var basePeakIntensity = new SpectrumMetadataTerm(@"MS:1000505", @"base peak intensity",
                @"12345.6", @"number of detector counts", @"MS:1000131",
                @"The intensity of the greatest peak in the mass spectrum.");
            // A value-less flag term: its value is captured as empty (non-null), and that emptiness must
            // survive the round trip so the term still reads as present (an empty value that came back as
            // null would read as absent, and so as blank, when the filter is evaluated).
            var flag = new SpectrumMetadataTerm(@"MS:1000128", @"profile spectrum", string.Empty, null);
            // A user param with no unit and no definition (null fields must round-trip as null).
            var userParam = new SpectrumMetadataTerm(@"my custom flag", @"my custom flag", @"true", null);
            var totalIonCurrent = new SpectrumMetadataTerm(@"MS:1000285", @"total ion current",
                @"98765.4", @"number of detector counts", @"MS:1000131",
                @"The sum of all the separate ion currents.");

            var spectra = new[]
            {
                new SpectrumMetadata(@"scan=1", 1.0)
                    .ChangeOtherParams(new[] { basePeakIntensity, userParam, flag }),
                new SpectrumMetadata(@"scan=2", 2.0)
                    .ChangeOtherParams(new[] { basePeakIntensity, totalIonCurrent }),
                new SpectrumMetadata(@"scan=3", 3.0), // no otherParams at all
            };

            var roundTripped = RoundTrip(spectra);
            Assert.AreEqual(spectra.Length, roundTripped.Count);
            for (int i = 0; i < spectra.Length; i++)
            {
                AssertOtherParamsEqual(spectra[i].OtherParams, roundTripped[i].OtherParams);
            }

            // Back-compat: spectra with no otherParams at all (as an old cache blob would have) must
            // reconstruct to empty per-spectrum lists.
            var noParamSpectra = new[]
            {
                new SpectrumMetadata(@"scan=1", 1.0),
                new SpectrumMetadata(@"scan=2", 2.0),
                new SpectrumMetadata(@"scan=3", 3.0),
            };
            var fromOld = RoundTrip(noParamSpectra);
            Assert.AreEqual(noParamSpectra.Length, fromOld.Count);
            for (int i = 0; i < fromOld.Count; i++)
            {
                Assert.AreEqual(0, fromOld[i].OtherParams.Count);
            }

            // A term whose value differs in every spectrum (as base peak intensity does) stores its name,
            // unit and definition once, not once per value.
            const int spectrumCount = 50;
            var varyingSpectra = Enumerable.Range(0, spectrumCount).Select(i =>
                new SpectrumMetadata(@"scan=" + i, i).ChangeOtherParams(new[]
                {
                    new SpectrumMetadataTerm(basePeakIntensity.Accession, basePeakIntensity.Name,
                        (1000.5 + i).ToString(CultureInfo.InvariantCulture), basePeakIntensity.Unit,
                        basePeakIntensity.UnitAccession, basePeakIntensity.Definition),
                    flag
                })).ToList();
            var proto = new SpectrumMetadatas(varyingSpectra).ToProto();
            Assert.AreEqual(2, proto.OtherParamTerms.Count);
            Assert.AreEqual(spectrumCount + 1, proto.OtherParams.Count);
            var varyingRoundTripped = RoundTrip(varyingSpectra);
            for (int i = 0; i < spectrumCount; i++)
            {
                AssertOtherParamsEqual(varyingSpectra[i].OtherParams, varyingRoundTripped[i].OtherParams);
            }

            VerifyImportCapture(basePeakIntensity, totalIonCurrent, flag);
        }

        /// <summary>
        /// Import keeps per-spectrum values only for the terms the document filters on, catalogs every term
        /// with a bounded sample of its values, and the catalog survives the round trip through the cache.
        /// </summary>
        private static void VerifyImportCapture(SpectrumMetadataTerm filteredTerm, SpectrumMetadataTerm otherTerm,
            SpectrumMetadataTerm flag)
        {
            // Filtering on one term: every spectrum is examined, only that term is kept on it.
            var capture = OtherParamsCapture.ForImport(new[] { filteredTerm.Accession });
            const int spectrumCount = OtherParamsCapture.SAMPLE_SPECTRA_PER_TYPE + 50;
            var spectra = new List<SpectrumMetadata>();
            for (int i = 0; i < spectrumCount; i++)
            {
                var spectrum = new SpectrumMetadata(@"scan=" + i, i);
                Assert.IsTrue(capture.ShouldCapture(spectrum));
                // Fresh copies of every string, as a reader hands them out
                var terms = new[]
                {
                    WithValue(filteredTerm, (1000.5 + i).ToString(CultureInfo.InvariantCulture)),
                    WithValue(otherTerm, (2000.5 + i).ToString(CultureInfo.InvariantCulture)),
                    WithValue(flag, string.Empty)
                };
                spectra.Add(spectrum.ChangeOtherParams(capture.Capture(terms)));
            }
            foreach (var spectrum in spectra)
            {
                Assert.AreEqual(1, spectrum.OtherParams.Count);
                Assert.AreEqual(filteredTerm.Accession, spectrum.OtherParams[0].Accession);
                // What every value of the term shares is held once, not once per spectrum
                Assert.AreSame(spectra[0].OtherParams[0].Definition, spectrum.OtherParams[0].Definition);
            }
            Assert.AreEqual(@"1100.5", spectra[100].OtherParams[0].Value);

            var catalog = capture.GetCatalog();
            Assert.AreEqual(OtherParamsCapture.MAX_CATALOG_VALUES,
                catalog.Count(term => term.Accession == filteredTerm.Accession));
            Assert.AreEqual(OtherParamsCapture.MAX_CATALOG_VALUES,
                catalog.Count(term => term.Accession == otherTerm.Accession));
            var flagEntry = catalog.Single(term => term.Accession == flag.Accession);
            Assert.AreEqual(string.Empty, flagEntry.Value);
            Assert.AreEqual(otherTerm.Definition, catalog.First(term => term.Accession == otherTerm.Accession).Definition);

            var resultFileMetaData = new ResultFileMetaData(spectra, catalog);
            var roundTripped = ResultFileMetaData.FromByteArray(resultFileMetaData.ToByteArray());
            AssertOtherParamsEqual(catalog, roundTripped.OtherParamCatalog);
            for (int i = 0; i < spectrumCount; i++)
            {
                AssertOtherParamsEqual(spectra[i].OtherParams, roundTripped.SpectrumMetadatas[i].OtherParams);
            }
            // Results imported without a catalog say so, rather than claiming the file carried no terms
            Assert.IsNull(ResultFileMetaData.FromByteArray(new ResultFileMetaData(spectra).ToByteArray()).OtherParamCatalog);
            // A catalog that found nothing is still a catalog
            Assert.AreEqual(0, ResultFileMetaData.FromByteArray(new ResultFileMetaData(
                new[] { new SpectrumMetadata(@"scan=0", 0) },
                Array.Empty<SpectrumMetadataTerm>()).ToByteArray()).OtherParamCatalog.Count);

            // Filtering on nothing: only a sample of each kind of spectrum is examined, and nothing is kept.
            var sampling = OtherParamsCapture.ForImport(Array.Empty<string>());
            var ms1 = new SpectrumMetadata(@"scan=1", 1);
            for (int i = 0; i < OtherParamsCapture.SAMPLE_SPECTRA_PER_TYPE; i++)
            {
                Assert.IsTrue(sampling.ShouldCapture(ms1));
                Assert.AreEqual(0, sampling.Capture(new[] { WithValue(otherTerm, @"1") }).Count);
            }
            Assert.IsFalse(sampling.ShouldCapture(ms1));
            var ms2 = new SpectrumMetadata(@"scan=2", 2).ChangePrecursors(new[]
                { new[] { new SpectrumPrecursor(new SignedMz(500)) } });
            Assert.IsTrue(sampling.ShouldCapture(ms2));
            Assert.AreEqual(1, sampling.GetCatalog().Count);
        }

        private static SpectrumMetadataTerm WithValue(SpectrumMetadataTerm term, string value)
        {
            return new SpectrumMetadataTerm(Copy(term.Accession), Copy(term.Name), value, Copy(term.Unit),
                Copy(term.UnitAccession), Copy(term.Definition));
        }

        private static string Copy(string text)
        {
            return text == null ? null : new string(text.ToCharArray());
        }

        private static SpectrumMetadatas RoundTrip(IEnumerable<SpectrumMetadata> spectra)
        {
            var bytes = new ResultFileMetaData(spectra).ToByteArray();
            return ResultFileMetaData.FromByteArray(bytes).SpectrumMetadatas;
        }

        private static void AssertOtherParamsEqual(IList<SpectrumMetadataTerm> expected,
            IList<SpectrumMetadataTerm> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].Accession, actual[i].Accession);
                Assert.AreEqual(expected[i].Name, actual[i].Name);
                Assert.AreEqual(expected[i].Value, actual[i].Value);
                Assert.AreEqual(expected[i].Unit, actual[i].Unit);
                Assert.AreEqual(expected[i].UnitAccession, actual[i].UnitAccession);
                Assert.AreEqual(expected[i].Definition, actual[i].Definition);
            }
        }
    }
}
