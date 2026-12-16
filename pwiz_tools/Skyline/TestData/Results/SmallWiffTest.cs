/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.DocSettings.Extensions;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestData.Results
{
    /// <summary>
    /// Summary description for SmallWiffTest
    /// </summary>
    [TestClass]
    public class SmallWiffTest : AbstractUnitTest
    {
        private const string ZIP_FILE = @"TestData\Results\SmallWiff.zip";

        // TODO: Next time SmallWiff.zip is updated, remove the suffix shenanigans below and rename the mzML files in the zip
        [TestMethod, NoParallelTesting(TestExclusionReason.VENDOR_FILE_LOCKING)]
        public void FileTypeTest()
        {
            if (SkipWiff2TestInTestExplorer(nameof(FileTypeTest)))
                return;
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);

            // wiff1
            {
                string extWiff = ExtensionTestContext.ExtAbWiff;
                string suffix = ExtensionTestContext.CanImportAbWiff ? "" : "-test";

                // Do file type checks
                using (var msData = new MsDataFileImpl(TestFilesDir.GetTestPath("051309_digestion" + suffix + extWiff)))
                {
                    Assert.IsTrue(msData.IsABFile);
                }

                using (var msData = new MsDataFileImpl(TestFilesDir.GetTestPath("051309_digestion-s3.mzXML")))
                {
                    Assert.IsTrue(msData.IsABFile);
                    Assert.IsTrue(msData.IsMzWiffXml);
                }
            }

            // wiff2
            {
                string extWiff2 = ExtensionTestContext.ExtAbWiff2;
                string suffix = ExtensionTestContext.CanImportAbWiff2 ? "" : "-sample-centroid";

                // Do file type checks
                using (var msData = new MsDataFileImpl(TestFilesDir.GetVendorTestData(TestFilesDir.VendorDir.Sciex, "swath.api" + suffix + extWiff2)))
                {
                    Assert.IsTrue(msData.IsABFile);
                }
            }
        }

        [TestMethod, NoParallelTesting(TestExclusionReason.VENDOR_FILE_LOCKING)]
        public void Wiff2ResultsTest()
        {
            if (SkipWiff2TestInTestExplorer(nameof(Wiff2ResultsTest)))
                return;
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);

            string docPath = TestFilesDir.GetTestPath("OnyxTOFMS.sky");
            SrmDocument doc = ResultsUtil.DeserializeDocument(docPath);
            //AssertEx.IsDocumentState(doc, 0, 1, 1, 4);

            using (var docContainer = new ResultsTestDocumentContainer(doc, docPath))
            {
                const string replicateName = "Wiff2Test";
                string extRaw = ExtensionTestContext.ExtAbWiff2;
                string suffix = ExtensionTestContext.CanImportAbWiff2 ? "" : "-sample-centroid";
                var chromSets = new[]
                {
                    new ChromatogramSet(replicateName, new[]
                        { new MsDataFilePath(TestFilesDir.GetVendorTestData(TestFilesDir.VendorDir.Sciex, "swath.api" + suffix + extRaw)),  }),
                };
                var docResults = doc.ChangeMeasuredResults(new MeasuredResults(chromSets));
                Assert.IsTrue(docContainer.SetDocument(docResults, doc, true));
                docContainer.AssertComplete();
                docResults = docContainer.Document;
                //AssertResult.IsDocumentResultsState(docResults, replicateName,
                //    doc.MoleculeCount, doc.MoleculeTransitionGroupCount, 0, doc.MoleculeTransitionCount, 0);
            }
        }

        /// <summary>
        /// A Sciex ZT Scan .wiff2 reaches Skyline as SONAR-style bin spectra: each cycle's
        /// quadrupole bins at the cycle's time, with their bin number as ion mobility, so
        /// extraction reads a cycle's bins as one group and binary-searches the bins that transmit
        /// each precursor. Every chromatogram must therefore have one point per cycle, at the
        /// cycle's time, and not one per bin. The fixture is cycles 0-2 of a 430-experiment ZT Scan
        /// run, cut down by ai/scripts/VendorCut/WiffCut.
        /// </summary>
        [TestMethod, NoParallelTesting(TestExclusionReason.VENDOR_FILE_LOCKING)]
        public void Wiff2ZtScanCycleTest()
        {
            if (SkipWiff2TestInTestExplorer(nameof(Wiff2ZtScanCycleTest)))
                return;
            if (!ExtensionTestContext.CanImportAbWiff2)
                return;
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);
            string path = TestFilesDir.GetVendorTestData(TestFilesDir.VendorDir.Sciex, "ZTScan_3cycles.wiff2");

            // The file as Skyline opens it: three cycles of bins, each a run of spectra at one time
            // with the bin numbers ascending, and a SONAR bin range for a precursor in the sweep.
            var cycleTimes = new List<double>();
            using (var msData = new MsDataFileImpl(path))
            {
                Assert.IsTrue(msData.IsWatersSonarData());
                double lastBin = -1;
                for (int i = 0; i < msData.SpectrumCount; i++)
                {
                    var spectrum = msData.GetSpectrum(i);
                    if (spectrum.Level == 1)
                        continue;
                    double time = spectrum.RetentionTime ?? 0;
                    double bin = spectrum.IonMobility.Mobility ?? -1;
                    if (cycleTimes.Count == 0 || time != cycleTimes[^1])
                    {
                        cycleTimes.Add(time);
                        lastBin = -1;
                    }
                    Assert.IsTrue(bin > lastBin, string.Format(CultureInfo.InvariantCulture, "{0}: bin {1} after {2}", spectrum.Id, bin, lastBin));
                    lastBin = bin;
                }
                var binRange = msData.SonarMzToBinRange(600, 0.01);
                Assert.IsTrue(binRange.Item1 >= 0 && binRange.Item2 > binRange.Item1);
            }
            Assert.AreEqual(3, cycleTimes.Count);

            // Extraction: one point per cycle in every chromatogram of a precursor in the sweep.
            var doc = new SrmDocument(SrmSettingsList.GetDefault());
            doc = doc.ChangeSettings(doc.Settings.ChangeTransitionFullScan(fullScan => fullScan
                .ChangeAcquisitionMethod(FullScanAcquisitionMethod.DIA, new IsolationScheme("Results only"))
                .ChangeProductResolution(FullScanMassAnalyzerType.tof, 30000, null)));
            doc = doc.ImportFasta(new System.IO.StringReader(ZT_SCAN_FASTA), false, IdentityPath.ROOT, out _);
            string docPath = TestFilesDir.GetTestPath("ZtScanCycles.sky");
            using var docContainer = new ResultsTestDocumentContainer(doc, docPath);
            var chromSets = new[] { new ChromatogramSet("ZtScan", new[] { new MsDataFilePath(path) }) };
            Assert.IsTrue(docContainer.SetDocument(doc.ChangeMeasuredResults(new MeasuredResults(chromSets)), doc, true));
            docContainer.AssertComplete();
            var docResults = docContainer.Document;
            float tolerance = (float)docResults.Settings.TransitionSettings.Instrument.MzMatchTolerance;
            int checkedPrecursors = 0;
            foreach (var pair in docResults.MoleculePrecursorPairs)
            {
                double precursorMz = pair.NodeGroup.PrecursorMz;
                if (precursorMz < 400 || precursorMz > 890)
                    continue; // outside the sweep, or transmitted by only part of it
                Assert.IsTrue(docResults.Settings.MeasuredResults.TryLoadChromatogram(0, pair.NodePep, pair.NodeGroup,
                    tolerance, out var chromGroupInfos), pair.NodeGroup.ToString());
                foreach (var chromInfo in chromGroupInfos[0].TransitionPointSets)
                {
                    // The times the points were extracted at, not the interpolated grid Times gives.
                    var times = chromInfo.RawTimes;
                    Assert.IsNotNull(times, pair.NodeGroup.ToString());
                    Assert.AreEqual(cycleTimes.Count, times.Count, pair.NodeGroup + ": times " + string.Join(", ", times) + "; cycles " + string.Join(", ", cycleTimes));
                    for (int i = 0; i < times.Count; i++)
                        Assert.AreEqual(cycleTimes[i], times[i], 1e-4, pair.NodeGroup.ToString());
                }
                checkedPrecursors++;
            }
            Assert.IsTrue(checkedPrecursors > 5, string.Format(CultureInfo.InvariantCulture, "{0} precursors checked", checkedPrecursors));
        }

        // Bovine serum albumin, a fragment: tryptic peptides spread over the ZT Scan sweep.
        private const string ZT_SCAN_FASTA =
            ">sp|P02769|ALBU_BOVIN Albumin (fragment)\n" +
            "DTHKSEIAHRFKDLGEEHFKGLVLIAFSQYLQQCPFDEHVKLVNELTEFAKTCVADESHAGCEKSLHTLFGDELCKVASLRETYGDMADCCEKQEPERNECFLSHKDDSPDLPKLKPDPNTLCDEFKADEKKFWGKYLYEIARRHPYFYAPELLYYANKYNGVFQECCQAEDKGACLLPKIETMREKVLASSARQRLRCASIQKFGERALKAWSVARLSQKFPKAEFVEVTKLVTDLTKVHKECCHGDLLECADDRADLAKYICDNQDTISSKLKECCDKPLLEKSHCIAEVEKDAIPENLPPLTADFAEDKDVCKNYQEAKDAFLGSFLYEYSRRHPEYAVSVLLRLAKEYEATLEECCAKDDPHACYSTVFDKLKHLVDEPQNLIKQNCDQFEKLGEYGFQNALIVRYTRKVPQVSTPTLVEVSRSLGKVGTRCCTKPESERMPCTEDYLSLILNRLCVLHEKTPVSEKVTKCCTESLVNRRPCFSALTPDETYVPKAFDEKLFTFHADICTLPDTEKQIKKQTALVELLKHKPKATEEQLKTVMENFVAFVDKCCAADDKEACFAVEGPKLVVSTQTALA\n";

        [TestMethod]
        public void MsDataFileUriEncodingTest()
        {
            var fname = "test.mzML";
            var pathSample = SampleHelp.LegacyEncodePath(fname, null, -1, null, true, false, false);
            var lockmassParametersA = LockMassParameters.Create(1.23, 3.45, 4.56);
            var lockmassParametersB = LockMassParameters.Create(1.23, null, 4.56);

            Assert.IsTrue(lockmassParametersA.CompareTo(LockMassParameters.EMPTY) > 0);
            Assert.IsTrue(lockmassParametersA.CompareTo(null) < 0);
            Assert.IsTrue(lockmassParametersB.CompareTo(lockmassParametersA) < 0);
            Assert.IsTrue(lockmassParametersA.CompareTo(LockMassParameters.Create(1.23, 3.45, 4.56)) == 0);
            

            var c = new ChromatogramSet("test", new[] { MsDataFileUri.Parse(pathSample) });
            Assert.AreEqual(fname, c.MSDataFilePaths.First().GetFilePath());
            Assert.IsTrue(c.MSDataFilePaths.First().LegacyGetCentroidMs1());
            Assert.IsFalse(c.MSDataFilePaths.First().LegacyGetCentroidMs2());
            Assert.IsFalse(c.MSDataFilePaths.Cast<MsDataFilePath>().First().LegacyCombineIonMobilitySpectra);

            pathSample = SampleHelp.LegacyEncodePath(fname, null, -1, lockmassParametersA, false, true, false);
            c = new ChromatogramSet("test", new[] { MsDataFileUri.Parse(pathSample) });
            Assert.AreEqual(lockmassParametersA, c.MSDataFilePaths.First().GetLockMassParameters());
            Assert.IsTrue(c.MSDataFilePaths.First().LegacyGetCentroidMs2());
            Assert.IsFalse(c.MSDataFilePaths.First().LegacyGetCentroidMs1());
            Assert.IsFalse(c.MSDataFilePaths.Cast<MsDataFilePath>().First().LegacyCombineIonMobilitySpectra);

            pathSample = SampleHelp.LegacyEncodePath(fname, "test_0", 1, lockmassParametersB,false,false, true);
            c = new ChromatogramSet("test", new[] { MsDataFileUri.Parse(pathSample) });
            Assert.AreEqual(lockmassParametersB, c.MSDataFilePaths.First().GetLockMassParameters());
            Assert.AreEqual("test_0", c.MSDataFilePaths.First().GetSampleName());
            Assert.AreEqual(1, c.MSDataFilePaths.First().GetSampleIndex());
            Assert.IsFalse(c.MSDataFilePaths.First().LegacyGetCentroidMs1());
            Assert.IsFalse(c.MSDataFilePaths.First().LegacyGetCentroidMs2());
            Assert.IsTrue(c.MSDataFilePaths.Cast<MsDataFilePath>().First().LegacyCombineIonMobilitySpectra);
        }

        [TestMethod]
        public void WiffResultsTest()
        {
            TestFilesDir = new TestFilesDir(TestContext, ZIP_FILE);

            SrmDocument doc = InitWiffDocument(TestFilesDir);
            using (var docContainer = new ResultsTestDocumentContainer(doc,
                TestFilesDir.GetTestPath("SimpleWiffTest.sky")))
            {
                FileEx.SafeDelete(ChromatogramCache.FinalPathForName(docContainer.DocumentFilePath, null));

                var listChromatograms = new List<ChromatogramSet>();

                if (ExtensionTestContext.CanImportAbWiff)
                {
                    string pathWiff = TestFilesDir.GetTestPath("051309_digestion.wiff");
                    string[] dataIds = MsDataFileImpl.ReadIds(pathWiff);

                    for (int i = 0; i < dataIds.Length; i++)
                    {
                        string nameSample = dataIds[i];
                        if (!Equals(nameSample, "test") && listChromatograms.Count == 0)
                            continue;
                        string pathSample = SampleHelp.EncodePath(pathWiff, nameSample, i, LockMassParameters.EMPTY);
                        listChromatograms.Add(new ChromatogramSet(nameSample, new[] { MsDataFileUri.Parse(pathSample) }));
                    }
                }
                else
                {
                    listChromatograms.Add(new ChromatogramSet("test",
                        new[] { MsDataFileUri.Parse(TestFilesDir.GetTestPath("051309_digestion-test.mzML")) }));
                    listChromatograms.Add(new ChromatogramSet("rfp9,before,h,1",
                        new[] { MsDataFileUri.Parse(TestFilesDir.GetTestPath("051309_digestion-rfp9,before,h,1.mzML")) }));
                }

                // Should have added test and one after
                Assert.AreEqual(2, listChromatograms.Count);

                var docResults = doc.ChangeMeasuredResults(new MeasuredResults(listChromatograms));
                Assert.IsTrue(docContainer.SetDocument(docResults, doc, true));
                docContainer.AssertComplete();

                docResults = docContainer.Document;

                AssertEx.IsDocumentState(docResults, 5, 9, 9, 18, 54);
                Assert.IsTrue(docResults.Settings.MeasuredResults.IsLoaded);

                foreach (var nodeTran in docResults.PeptideTransitions)
                {
                    Assert.IsTrue(nodeTran.HasResults);
                    Assert.AreEqual(2, nodeTran.Results.Count);
                }

                // Remove the last chromatogram
                listChromatograms.RemoveAt(1);

                var docResultsSingle = docResults.ChangeMeasuredResults(new MeasuredResults(listChromatograms));

                AssertResult.IsDocumentResultsState(docResultsSingle, "test", 9, 2, 9, 10, 27);

                // Add mzXML version of test sample
                listChromatograms.Add(new ChromatogramSet("test-mzXML", new[] { MsDataFileUri.Parse(TestFilesDir.GetTestPath("051309_digestion-s3.mzXML")) }));

                var docMzxml = docResults.ChangeMeasuredResults(new MeasuredResults(listChromatograms));
                Assert.IsTrue(docContainer.SetDocument(docMzxml, docResults, true));
                docContainer.AssertComplete();
                docMzxml = docContainer.Document;
                // Verify mzXML and native contained same results
                // Unfortunately mzWiff produces chromatograms with now zeros, which
                // need to be interpolated into place.  This means a .wiff file and
                // its mzWiff mzXML file will never be the same.
                AssertResult.MatchChromatograms(docMzxml, 0, 1, -1, 0);
            }
        }

        private static SrmDocument InitWiffDocument(TestFilesDir testFilesDir)
        {
            const LabelAtoms labelAtoms = LabelAtoms.C13 | LabelAtoms.N15;
            List<StaticMod> heavyMods = new List<StaticMod>
                {
                    new StaticMod("Heavy K", "K", ModTerminus.C, null, labelAtoms, null, null),
                    new StaticMod("Heavy R", "R", ModTerminus.C, null, labelAtoms, null, null),
                };
            SrmSettings settings = SrmSettingsList.GetDefault();
            settings = settings.ChangePeptideModifications(mods => mods.ChangeModifications(IsotopeLabelType.heavy, heavyMods));
            SrmDocument doc = new SrmDocument(settings);

            string path = testFilesDir.GetTestPath("051309_transition list.csv");
            // Product m/z out of range
            var docError = doc;
            List<TransitionImportErrorInfo> errorList;
            var inputs = new MassListInputs(path)
            {
                FormatProvider = CultureInfo.InvariantCulture,
                Separator = TextUtil.SEPARATOR_CSV
            };
            docError.ImportMassList(inputs, null, out _, out _, out _, out errorList);
            Assert.AreEqual(errorList.Count, 1);
            AssertEx.AreComparableStrings(TextUtil.SpaceSeparate(Resources.MassListRowReader_CalcTransitionExplanations_The_product_m_z__0__is_out_of_range_for_the_instrument_settings__in_the_peptide_sequence__1_,
                                                Resources.MassListRowReader_CalcPrecursorExplanations_Check_the_Instrument_tab_in_the_Transition_Settings),
                                            errorList[0].ErrorMessage,
                                            2);
            Assert.AreEqual(errorList[0].Column, 2);
            Assert.AreEqual(errorList[0].LineNum, 19);

            doc = doc.ChangeSettings(settings.ChangeTransitionInstrument(inst => inst.ChangeMaxMz(1800)));
            inputs = new MassListInputs(path)
            {
                FormatProvider = CultureInfo.InvariantCulture,
                Separator = TextUtil.SEPARATOR_CSV
            };
            doc = doc.ImportMassList(inputs, null, null, out _);

            AssertEx.IsDocumentState(doc, 2, 9, 9, 18, 54);
            return doc;
        }
    }
}