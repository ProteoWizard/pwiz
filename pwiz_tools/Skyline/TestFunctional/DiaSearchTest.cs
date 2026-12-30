/*
 * Original author: Matt Chambers <matt.chambers42 .at. gmail.com >
 *
 * Copyright 2020 University of Washington - Seattle, WA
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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.Chemistry;
using pwiz.CommonMsData;
using pwiz.ProteowizardWrapper;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.FileUI.PeptideSearch;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.SettingsUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class DiaSearchTest : AbstractFunctionalTest
    {
        private class TestDetails
        {
            public string DocumentPath { get; set; }
            public IEnumerable<string> SearchFiles { get; set; }
            public string FastaPath { get; set; }
            public SearchEngine SearchEngine { get; set; }
            public MzTolerance PrecursorMzTolerance { get; set; }
            public MzTolerance FragmentMzTolerance { get; set; }
            public List<KeyValuePair<string, string>> AdditionalSettings { get; set; }

            public class DocumentCounts
            {
                public int ProteinCount;
                public int PeptideCount;
                public int PrecursorCount;
                public int TransitionCount;

                public override string ToString()
                {
                    return $@"{{ ProteinCount={ProteinCount}, PeptideCount={PeptideCount}, PrecursorCount={PrecursorCount}, TransitionCount={TransitionCount} }}";
                }
            }
            public DocumentCounts Initial { get; set; }
            public DocumentCounts Final { get; set; }

            public Action<RunPeptideSearchDlg, EditIsolationSchemeDlg> EditIsolationSchemeAction { get; set; }

            public Action TestAction { get; set; }
        }

        private void SetupDiaSearchVariableWindows()
        {
            _testDetails = new TestDetails
            {
                DocumentPath = "TestVariableWindowDiaUmpire.sky",
                SearchFiles = new[]
                {
                    "collinsb_I180316_001_SW-A-subset.mzML",
                    "collinsb_I180316_002_SW-B-subset.mzML"
                },
                FastaPath = "collinsb_I180316.fasta",
                PrecursorMzTolerance = new MzTolerance(50, MzTolerance.Units.ppm),
                FragmentMzTolerance = new MzTolerance(50, MzTolerance.Units.ppm),

                EditIsolationSchemeAction = (importPeptideSearchDlg, isolationScheme) =>
                {
                    RunDlg<OpenDataSourceDialog>(isolationScheme.ImportRanges, importRangesDlg =>
                    {
                        var diaSource = importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources[0];
                        importRangesDlg.SetCurrentDirectory(
                            new MsDataFilePath(Path.GetDirectoryName(diaSource.GetFilePath())));
                        importRangesDlg.SelectFile(importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources.First().GetFileName());
                        importRangesDlg.Open();
                    });
                },

                TestAction = TestDiaUmpireSearch
            };
        }

        public bool HasMissingDependencies() => CallUI(() => !SearchSettingsControl.HasRequiredFilesDownloaded(_testDetails.SearchEngine));

        [TestMethod,
         NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDiaSearchVariableWindows()
        {
            TestFilesZip = @"TestFunctional\DiaSearchTest.zip";

            SetupDiaSearchVariableWindows();
            _testDetails.SearchFiles = _testDetails.SearchFiles.Take(1);
            _testDetails.Initial = new TestDetails.DocumentCounts { ProteinCount = 877, PeptideCount = 82, PrecursorCount = 89, TransitionCount = 801 };
            // net8: standalone MS Amanda 3.0.22.864 + bundled Percolator is more conservative on the noisy collinsb
            // DIA-Umpire pseudo-spectra than the retired in-process integration (only percolator-validated PSMs enter
            // the library), so these are deterministically lower. Same OOP re-baseline as TestDdaSearch. (64-bit only.)
            _testDetails.Final = new TestDetails.DocumentCounts { ProteinCount = 48, PeptideCount = 53, PrecursorCount = 64, TransitionCount = 576 };

            RunFunctionalTest();
        }

        [TestMethod,
         NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDiaSearchVariableWindowsMsgfPlus()
        {
            TestFilesZip = @"TestFunctional\DiaSearchTest.zip";

            SetupDiaSearchVariableWindows();
            _testDetails.SearchFiles = _testDetails.SearchFiles.Take(1);
            _testDetails.SearchEngine = SearchEngine.MSGFPlus;
            _testDetails.Initial = new TestDetails.DocumentCounts { ProteinCount = 877, PeptideCount = 38, PrecursorCount = 38, TransitionCount = 342 };
            _testDetails.Final = new TestDetails.DocumentCounts { ProteinCount = 38, PeptideCount = 38, PrecursorCount = 38, TransitionCount = 342 };

            RunFunctionalTest();
        }

        [TestMethod,
         NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDiaSearchVariableWindowsMsFragger()
        {
            TestFilesZip = @"TestFunctional\DiaSearchTest.zip";

            SetupDiaSearchVariableWindows();
            _testDetails.SearchEngine = SearchEngine.MSFragger;
            _testDetails.PrecursorMzTolerance = new MzTolerance(25, MzTolerance.Units.ppm);
            _testDetails.FragmentMzTolerance = new MzTolerance(25, MzTolerance.Units.ppm);
            _testDetails.Initial = new TestDetails.DocumentCounts { ProteinCount = 877, PeptideCount = 78, PrecursorCount = 91, TransitionCount = 819 };
            _testDetails.Final = new TestDetails.DocumentCounts { ProteinCount = 89, PeptideCount = 94, PrecursorCount = 113, TransitionCount = 1017 };
            _testDetails.AdditionalSettings = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("check_spectral_files", "0"),
                new KeyValuePair<string, string>("remove_precursor_peak", "0")
            };

            _testDetails.TestAction = () =>
            {
                // run it twice to make sure logic still works
                TestDiaUmpireSearch();
                if (TestPass == 1)
                    TestDiaUmpireSearch();
            };

            RunFunctionalTest();
        }

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDiaSearchFixedWindows()
        {
            TestFilesZip = @"TestFunctional\DiaSearchTest.zip";

            string diaUmpireTestDataPath = TestFilesDir.GetVendorTestData(TestFilesDir.VendorDir.DiaUmpire);

            _testDetails = new TestDetails
            {
                DocumentPath = "TestFixedWindowDiaUmpire.sky",
                SearchFiles = new[]
                {
                    // CONSIDER: test automatic fixed window as well as manually calculated?
                    //Path.Combine(TestFilesDir.GetVendorTestData(TestFilesDir.VendorDir.Sciex), "swath.api.wiff2")

                    "Hoofnagle_10xDil_SWATH_01-20130327_Hoofnagle_10xDil_SWATH_1_01.mzXML"
                },

                FastaPath = Path.Combine(diaUmpireTestDataPath, "Hoofnagle_10xDil_SWATH.fasta"),
                PrecursorMzTolerance = new MzTolerance(50, MzTolerance.Units.ppm),
                FragmentMzTolerance = new MzTolerance(50, MzTolerance.Units.ppm),

                Initial = new TestDetails.DocumentCounts { ProteinCount = 268, PeptideCount = 93, PrecursorCount = 94, TransitionCount = 846 },
                Final = new TestDetails.DocumentCounts { ProteinCount = 108, PeptideCount = 114, PrecursorCount = 119, TransitionCount = 1071 },

                EditIsolationSchemeAction = (importPeptideSearchDlg, isolationScheme) =>
                {
                    RunDlg<CalculateIsolationSchemeDlg>(isolationScheme.Calculate, calculateIsolationSchemeDlg =>
                    {
                        calculateIsolationSchemeDlg.Start = 400;
                        calculateIsolationSchemeDlg.End = 1100;
                        calculateIsolationSchemeDlg.WindowWidth = 25;
                        calculateIsolationSchemeDlg.OkDialog();
                    });
                },

                TestAction = TestDiaUmpireSearch
            };

            RunFunctionalTest();
        }

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)]
        public void TestDiaSearch()
        {
            TestFilesZip = @"TestFunctional\DiaSearchTest.zip";

            _testDetails = new TestDetails
            {
                DocumentPath = "TestVariableWindowMsFragger.sky",
                SearchFiles = new[]
                {
                    "collinsb_I180316_001_SW-A-subset.mzML",
                    "collinsb_I180316_002_SW-B-subset.mzML"
                },
                FastaPath = "collinsb_I180316.fasta",

                EditIsolationSchemeAction = (importPeptideSearchDlg, editIsolationSchemeDlg) =>
                {
                    RunDlg<OpenDataSourceDialog>(editIsolationSchemeDlg.ImportRanges, importRangesDlg =>
                    {
                        var diaSource = importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources[0];
                        importRangesDlg.SetCurrentDirectory(new MsDataFilePath(Path.GetDirectoryName(diaSource.GetFilePath())));
                        importRangesDlg.SelectFile(importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources.First().GetFileName());
                        importRangesDlg.Open();
                    });
                },
            };
            _testDetails.SearchEngine = SearchEngine.MSFragger;
            _testDetails.PrecursorMzTolerance = new MzTolerance(25, MzTolerance.Units.ppm);
            _testDetails.FragmentMzTolerance = new MzTolerance(25, MzTolerance.Units.ppm);
            _testDetails.Final = new TestDetails.DocumentCounts { ProteinCount = 128, PeptideCount = 137, PrecursorCount = 163, TransitionCount = 1467 };
            _testDetails.AdditionalSettings = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("check_spectral_files", "0"),
                //new KeyValuePair<string, string>("keep-intermediate-files", "True")
            };

            _testDetails.TestAction = TestDiaSearchPredicate;

            RunFunctionalTest();
        }

        private string GetTestPath(string path)
        {
            if (File.Exists(path))
                return path;
            return TestFilesDir.GetTestPath(path);
        }

        private TestDetails _testDetails;
        protected override bool IsRecordMode => false;

        protected override void DoTest()
        {
            _testDetails.TestAction();
        }

        private void ValidateTargets(TestDetails.DocumentCounts targetCounts, TestDetails.DocumentCounts actualCounts, string propName)
        {
            if (IsRecordMode)
                Console.WriteLine(@"{0} = new TestDetails.DocumentCounts {1},", propName, actualCounts);
            else
            {
                string msg = null;
                if (targetCounts.ToString() != actualCounts.ToString())
                    msg = $@"Expected target counts <{targetCounts}> do not match actual <{actualCounts}>.";
                Assert.IsTrue(Math.Abs(targetCounts.ProteinCount - actualCounts.ProteinCount) <= 10,
                    msg ?? string.Format($"ProteinCount expected<{targetCounts.ProteinCount}>, actual<{actualCounts.ProteinCount}>"));
                Assert.IsTrue(Math.Abs(targetCounts.PeptideCount - actualCounts.PeptideCount) <= 10,
                    msg ?? string.Format($"PeptideCount expected<{targetCounts.PeptideCount}>, actual<{actualCounts.PeptideCount}>"));
                Assert.IsTrue(Math.Abs(targetCounts.PrecursorCount - actualCounts.PrecursorCount) <= 10,
                    msg ?? string.Format($"PrecursorCount expected<{targetCounts.PrecursorCount}>, actual<{actualCounts.PrecursorCount}>"));
                Assert.IsTrue(Math.Abs(targetCounts.TransitionCount - actualCounts.TransitionCount) <= 100,
                    msg ?? string.Format($"TransitionCount expected<{targetCounts.TransitionCount}>, actual<{actualCounts.TransitionCount}>"));
                //Assert.Fail($@"Expected target counts <{targetCounts}> do not match actual <{actualCounts}>.");}
            }
        }

        /// <summary>
        /// Quick test that DDA search works with MSAmanda.
        /// </summary>
        private void TestDiaUmpireSearch()
        {
            var testDetails = _testDetails;
            PrepareDocument(testDetails.DocumentPath);

            // copy files from core to test location (otherwise Skyline's DiaUmpire output will overwrite core test reference files)
            string diaUmpireTestDataPath = TestFilesDir.GetVendorTestData(TestFilesDir.VendorDir.DiaUmpire);
            foreach (var sourceName in testDetails.SearchFiles)
                if (File.Exists(Path.Combine(diaUmpireTestDataPath, sourceName)))
                    File.Copy(Path.Combine(diaUmpireTestDataPath, sourceName), Path.Combine(TestFilesDir.FullPath, sourceName), true);

            // delete -diaumpire files so they get regenerated instead of reused
            //foreach (var file in Directory.GetFiles(TestFilesDir.FullPath, "*-diaumpire.*"))
            //    FileEx.SafeDelete(file);

            // Launch the wizard
            var importPeptideSearchDlg = ShowDialog<RunPeptideSearchDlg>(SkylineWindow.ShowRunPeptideSearchDlg);

            // We're on the "Build Spectral Library" page of the wizard.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.spectra_page);
                importPeptideSearchDlg.BuildPepSearchLibControl.InputFileType = PeptideSearchWizardDlg.InputFile.dia_raw;
                importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources = testDetails.SearchFiles
                    .Select(o => (MsDataFileUri) new MsDataFilePath(GetTestPath(o))).Take(1).ToArray();
                importPeptideSearchDlg.BuildPepSearchLibControl.WorkflowType = PeptideSearchWizardDlg.Workflow.dia;
                // Only DDA spectra are asked whether the library keeps ambiguous matches
                importPeptideSearchDlg.BuildPepSearchLibControl.IncludeAmbiguousMatches = true;
                Assert.IsFalse(importPeptideSearchDlg.BuildPepSearchLibControl.IncludeAmbiguousMatches);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // With only 1 source, no add/remove prefix/suffix dialog

            // We're on the "Select FASTA" page.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.import_fasta_page);
                importPeptideSearchDlg.ImportFastaControl.SetFastaContent(GetTestPath(testDetails.FastaPath));
                importPeptideSearchDlg.ImportFastaControl.MaxMissedCleavages = 0;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the "Match Modifications" page. Add M+16 mod.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.match_modifications_page);
            });

            bool secondLoop = importPeptideSearchDlg.MatchModificationsControl.MatchedModifications.Contains(m => m == "Oxidation (M)");
            // In PerformDDASearch mode, ClickAddStructuralModification launches edit list dialog
            if (!secondLoop)
            {
                var editListUI =
                    ShowDialog<EditListDlg<SettingsListBase<StaticMod>, StaticMod>>(importPeptideSearchDlg.MatchModificationsControl.ClickAddStructuralModification);
                RunDlg<EditStaticModDlg>(editListUI.AddItem, editModDlg =>
                {
                    editModDlg.SetModification("Oxidation (M)"); // Not L10N
                    editModDlg.OkDialog();
                });

                // Test a non-Unimod mod that won't affect the search
                RunDlg<EditStaticModDlg>(editListUI.AddItem, editModDlg =>
                {
                    editModDlg.Modification = new StaticMod("NotUniModMod (U)", "U", null, "C3P1O1", LabelAtoms.None, null, null);
                    editModDlg.OkDialog();
                });
                OkDialog(editListUI, editListUI.OkDialog);
            }

            // Test back/next buttons
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton());
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());

                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.match_modifications_page);

                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the Adjust search settings page
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.dda_search_settings_page);
            });

            RunUI(() =>
            {
                importPeptideSearchDlg.SearchSettingsControl.SelectedSearchEngine = testDetails.SearchEngine;
                importPeptideSearchDlg.SearchSettingsControl.PrecursorTolerance = testDetails.PrecursorMzTolerance;
                importPeptideSearchDlg.SearchSettingsControl.FragmentTolerance = testDetails.FragmentMzTolerance;
                if (_testDetails.AdditionalSettings != null)
                    foreach(var additionalSetting in  testDetails.AdditionalSettings)
                        importPeptideSearchDlg.SearchSettingsControl.SetAdditionalSetting(additionalSetting.Key, additionalSetting.Value);
                //importPeptideSearchDlg.SearchSettingsControl.FragmentIons = "b, y";
            });

            WaitForConditionUI(() => testDetails.FragmentMzTolerance.Unit == importPeptideSearchDlg.SearchSettingsControl.FragmentTolerance.Unit);

            // Leaving the search settings page makes sure the search tools are installed
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            if (HasMissingDependencies())
                AcceptSearchToolDownloads(testDetails.SearchEngine);

            // We're on the DIA Workflow page: DIA-Umpire makes pseudo-DDA spectra for the engine
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.converter_settings_page);
            TryWaitForOpenForm(typeof(PeptideSearchWizardDlg.ConverterSettingsPage));   // Stop to show this form during form testing
            RunUI(() =>
            {
                // An engine of DDA spectra alone always goes through DIA-Umpire; MSFragger is given the choice
                if (testDetails.SearchEngine == SearchEngine.MSFragger)
                    importPeptideSearchDlg.ConverterSettingsControl.UseDiaUmpire = true;
                Assert.IsTrue(importPeptideSearchDlg.ConverterSettingsControl.UseDiaUmpire);
                importPeptideSearchDlg.ConverterSettingsControl.InstrumentPreset = DiaUmpire.Config.InstrumentPreset.TripleTOF;
                importPeptideSearchDlg.ConverterSettingsControl.EstimateBackground = false;
                importPeptideSearchDlg.ConverterSettingsControl.UseMzMlSpillFile = true; // mz5 spill file leaks
                importPeptideSearchDlg.ConverterSettingsControl.AdditionalSettings =
                    new Dictionary<string, AbstractDdaSearchEngine.Setting>
                    {
                        {"MS1PPM", new AbstractDdaSearchEngine.Setting("MS1PPM", 50, 0, 1000)},
                        {"MS2PPM", new AbstractDdaSearchEngine.Setting("MS2PPM", 50, 0, 1000)},
                        //{"NoMissedScan", new AbstractDdaSearchEngine.Setting("NoMissedScan", 2, 0, 10)},
                        {"MaxCurveRTRange", new AbstractDdaSearchEngine.Setting("MaxCurveRTRange", 4, 0, 10)},
                        {"RTOverlap", new AbstractDdaSearchEngine.Setting("RTOverlap", 0.05, 0, 10)},
                        {"CorrThreshold", new AbstractDdaSearchEngine.Setting("CorrThreshold", 0.1, 0, 10)},
                        {"DeltaApex", new AbstractDdaSearchEngine.Setting("DeltaApex", 0.6, 0, 10)},
                    };
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the protein import settings page, which offers no decoys in Run Peptide Search
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.protein_import_page);
            RunUI(() =>
            {
                Assert.IsFalse(importPeptideSearchDlg.ImportFastaControl.DecoyGenerationEnabled);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the transition settings page.
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.transition_settings_page);
            RunUI(() => Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()));

            // We're on the MS1 full scan settings page, the last page before the run.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.full_scan_settings_page);
            });

            string isolationSchemeName = "DiaUmpire Test Scheme";
            if (secondLoop)
            {
                RunUI(() =>
                {
                    importPeptideSearchDlg.FullScanSettingsControl.ComboIsolationSchemeSetFocus();
                    importPeptideSearchDlg.FullScanSettingsControl.IsolationSchemeName = isolationSchemeName;
                });
            }
            else
            {
                RunUI(() => importPeptideSearchDlg.FullScanSettingsControl.ComboIsolationSchemeSetFocus());
                var isolationScheme = ShowDialog<EditIsolationSchemeDlg>(importPeptideSearchDlg.FullScanSettingsControl.AddIsolationScheme);

                RunUI(() =>
                {
                    isolationScheme.IsolationSchemeName = isolationSchemeName;
                    isolationScheme.UseResults = false;
                });

                testDetails.EditIsolationSchemeAction(importPeptideSearchDlg, isolationScheme);
                WaitForConditionUI(10000, () => isolationScheme.GetIsolationWindows().Any());

                var isolationGraph = ShowDialog<DiaIsolationWindowsGraphForm>(isolationScheme.OpenGraph);

                OkDialog(isolationGraph, isolationGraph.CloseButton);
                OkDialog(isolationScheme, isolationScheme.OkDialog);
            }

            // Run, then cancel the run, which must stop after the search if it finishes first
            RunUI(() => importPeptideSearchDlg.AcceptSearchResults = () => false);
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.dda_search_page);
            RunUI(importPeptideSearchDlg.SearchControl.Cancel);

            WaitForConditionUI(60000, () => importPeptideSearchDlg.RunSucceeded.HasValue,
                () => importPeptideSearchDlg.SearchControl.LogText);
            RunUI(() => Assert.IsFalse(importPeptideSearchDlg.RunSucceeded.Value, importPeptideSearchDlg.SearchControl.LogText));

            // Go back and add another file
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on full scan settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on transition settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on protein import settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on DIA Workflow
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on search settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on modifications
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on Select FASTA
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on input files
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.spectra_page);

                importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources = testDetails.SearchFiles.Select(o => (MsDataFileUri) new MsDataFilePath(GetTestPath(o))).ToArray();
            });

            // With 2 sources, we get the remove prefix/suffix dialog; accept default behavior
            if (testDetails.SearchFiles.Count() > 1)
            {
                var removeSuffix = ShowDialog<ImportResultsNameDlg>(() => importPeptideSearchDlg.ClickNextButton()); // now on remove prefix/suffix dialog
                OkDialog(removeSuffix, () => removeSuffix.YesDialog()); // now on Select FASTA
                WaitForDocumentLoaded();
            }
            else
                RunUI(() => importPeptideSearchDlg.ClickNextButton());

            RunUI(() =>
            {
                // We're on the "Select FASTA" page again.
                Assert.AreEqual(PeptideSearchWizardDlg.Pages.import_fasta_page, importPeptideSearchDlg.CurrentPage);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on modifications
                importPeptideSearchDlg.MatchModificationsControl.ChangeItem(0, true); // uncheck C+57
                importPeptideSearchDlg.MatchModificationsControl.ChangeItem(1, true); // check M+16
                importPeptideSearchDlg.MatchModificationsControl.ChangeItem(2, true); // check U+C3P0

                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on search settings
                importPeptideSearchDlg.SearchSettingsControl.CutoffScore = 0.05;    // default q value is 0.01
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on DIA Workflow
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on protein import settings
                Assert.IsFalse(importPeptideSearchDlg.ImportFastaControl.DecoyGenerationEnabled);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on transition settings
                importPeptideSearchDlg.TransitionSettingsControl.IonRangeFrom = TransitionFilter.StartFragmentFinder.ION_1.Label;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on full scan settings

                // re-select isolation scheme after FullScanSettingsControl reset
                importPeptideSearchDlg.FullScanSettingsControl.IsolationSchemeName = isolationSchemeName;
            });

            // Run
            RunUI(() => importPeptideSearchDlg.AcceptSearchResults = null);
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            WaitForConditionUI(120000, () => importPeptideSearchDlg.RunSucceeded.HasValue, () => importPeptideSearchDlg.SearchControl.LogText);

            RunUI(() => Assert.IsTrue(importPeptideSearchDlg.RunSucceeded.Value, importPeptideSearchDlg.SearchControl.LogText));

            if(IsRecordMode)
                Console.WriteLine();

            RunUI(() =>
            {
                var aic = new TestDetails.DocumentCounts();
                var proteinAssociation = importPeptideSearchDlg.LastRunResult.ProteinAssociation;
                AssociateProteinsResults.GetFinalTargetCounts(proteinAssociation.DocumentFinal, proteinAssociation.ProteinAssociation,
                    out aic.ProteinCount, out aic.PeptideCount, out aic.PrecursorCount, out aic.TransitionCount, out _);

                if (Environment.Is64BitProcess)
                    ValidateTargets(testDetails.Final, aic, "_testDetails.Final");
            });
            OkDialog(importPeptideSearchDlg, () => importPeptideSearchDlg.ClickNextButton()); // Finish

            WaitForDocumentLoaded();
            RunUI(() => SkylineWindow.SaveDocument());
        }

        /// <summary>
        /// Answers the search tool download prompts that leaving the search settings page shows when
        /// a tool is missing.
        /// </summary>
        private void AcceptSearchToolDownloads(SearchEngine searchEngine)
        {
            if (searchEngine == SearchEngine.MSFragger)
            {
                var msfraggerDownloaderDlg = TryWaitForOpenForm<MsFraggerDownloadDlg>(2000);
                if (msfraggerDownloaderDlg != null)
                {
                    RunUI(() => msfraggerDownloaderDlg.SetValues("Matt (testing download from Skyline)", "Chambers", "chambem2@uw.edu", "UW"));
                    OkDialog(msfraggerDownloaderDlg, msfraggerDownloaderDlg.ClickAccept);
                }
            }

            // All engines reaching here may still need the generic download-confirmation
            // dialog handled (MSAmanda and MSFragger's Java/Crux deps are on-demand on net8);
            // excluding an engine leaves its "Download <engine>" dialog open -> 10s timeout.
            var downloaderDlg = TryWaitForOpenForm<MultiButtonMsgDlg>(2000);
            if (downloaderDlg != null)
            {
                OkDialog(downloaderDlg, downloaderDlg.ClickYes);
                var waitDlg = WaitForOpenForm<LongWaitDlg>();
                WaitForClosedForm(waitDlg);
            }
        }

        private void TestDiaSearchPredicate()
        {
            var testDetails = _testDetails;
            PrepareDocument(testDetails.DocumentPath);

            // Launch the wizard
            var importPeptideSearchDlg = ShowDialog<RunPeptideSearchDlg>(SkylineWindow.ShowRunPeptideSearchDlg);

            // We're on the "Build Spectral Library" page of the wizard.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.spectra_page);
                importPeptideSearchDlg.BuildPepSearchLibControl.InputFileType = PeptideSearchWizardDlg.InputFile.dia_raw;
                importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources = testDetails.SearchFiles
                    .Select(o => (MsDataFileUri)new MsDataFilePath(GetTestPath(o))).Take(1).ToArray();
                importPeptideSearchDlg.BuildPepSearchLibControl.WorkflowType = PeptideSearchWizardDlg.Workflow.dia;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // With only 1 source, no add/remove prefix/suffix dialog

            // We're on the "Select FASTA" page.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.import_fasta_page);
                importPeptideSearchDlg.ImportFastaControl.SetFastaContent(GetTestPath(testDetails.FastaPath));
                importPeptideSearchDlg.ImportFastaControl.MaxMissedCleavages = 0;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the "Match Modifications" page. Add M+16 mod.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.match_modifications_page);
            });

            bool secondLoop = importPeptideSearchDlg.MatchModificationsControl.MatchedModifications.Contains(m => m == "Oxidation (M)");
            // In PerformDDASearch mode, ClickAddStructuralModification launches edit list dialog
            if (!secondLoop)
            {
                var editListUI =
                    ShowDialog<EditListDlg<SettingsListBase<StaticMod>, StaticMod>>(importPeptideSearchDlg.MatchModificationsControl.ClickAddStructuralModification);
                RunDlg<EditStaticModDlg>(editListUI.AddItem, editModDlg =>
                {
                    editModDlg.SetModification("Oxidation (M)"); // Not L10N
                    editModDlg.OkDialog();
                });

                // Test a non-Unimod mod that won't affect the search
                RunDlg<EditStaticModDlg>(editListUI.AddItem, editModDlg =>
                {
                    editModDlg.Modification = new StaticMod("NotUniModMod (U)", "U", null, "C3P1O1", LabelAtoms.None, null, null);
                    editModDlg.OkDialog();
                });
                OkDialog(editListUI, editListUI.OkDialog);
            }

            // Test back/next buttons
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton());
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());

                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.match_modifications_page);

                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the Adjust search settings page, which offers every engine for DIA spectra
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.dda_search_settings_page);
                AssertEx.AreEqualDeep(new[]
                    {
                        SearchEngine.MSAmanda, SearchEngine.MSGFPlus, SearchEngine.MSFragger, SearchEngine.Comet,
                        SearchEngine.Tide, SearchEngine.DIANN, SearchEngine.Osprey
                    },
                    importPeptideSearchDlg.SearchSettingsControl.SearchEngineChoices.ToArray());
                importPeptideSearchDlg.SearchSettingsControl.SelectedSearchEngine = SearchEngine.MSFragger;
            });

            RunUI(() =>
            {
                importPeptideSearchDlg.SearchSettingsControl.PrecursorTolerance = testDetails.PrecursorMzTolerance;
                importPeptideSearchDlg.SearchSettingsControl.FragmentTolerance = testDetails.FragmentMzTolerance;
                importPeptideSearchDlg.SearchSettingsControl.CutoffScore = 0.05;    // default q value is 0.01
                if (_testDetails.AdditionalSettings != null)
                    foreach (var additionalSetting in testDetails.AdditionalSettings)
                        importPeptideSearchDlg.SearchSettingsControl.SetAdditionalSetting(additionalSetting.Key, additionalSetting.Value);
                //importPeptideSearchDlg.SearchSettingsControl.FragmentIons = "b, y";
            });

            WaitForConditionUI(() => testDetails.FragmentMzTolerance.Unit == importPeptideSearchDlg.SearchSettingsControl.FragmentTolerance.Unit);

            // Leaving the search settings page makes sure the search tools are installed
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            if (HasMissingDependencies())
                AcceptSearchToolDownloads(testDetails.SearchEngine);

            // We're on the DIA Workflow page: MSFragger searches the DIA spectra directly unless DIA-Umpire is chosen
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.converter_settings_page);
            RunUI(() =>
            {
                Assert.IsFalse(importPeptideSearchDlg.ConverterSettingsControl.UseDiaUmpire);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the protein import settings page, which offers no decoys in Run Peptide Search
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.protein_import_page);
            RunUI(() =>
            {
                Assert.IsFalse(importPeptideSearchDlg.ImportFastaControl.DecoyGenerationEnabled);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton());
            });

            // We're on the transition settings page.
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.transition_settings_page);
            RunUI(() => Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()));

            // We're on the MS1 full scan settings page, the last page before the run.
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.full_scan_settings_page);
            });

            string isolationSchemeName = "TestDiaSearch";
            if (secondLoop)
            {
                RunUI(() =>
                {
                    importPeptideSearchDlg.FullScanSettingsControl.ComboIsolationSchemeSetFocus();
                    importPeptideSearchDlg.FullScanSettingsControl.IsolationSchemeName = isolationSchemeName;
                });
            }
            else
            {
                RunUI(() => importPeptideSearchDlg.FullScanSettingsControl.ComboIsolationSchemeSetFocus());
                var isolationScheme = ShowDialog<EditIsolationSchemeDlg>(importPeptideSearchDlg.FullScanSettingsControl.AddIsolationScheme);

                RunUI(() =>
                {
                    isolationScheme.IsolationSchemeName = isolationSchemeName;
                    isolationScheme.UseResults = false;
                });

                if (testDetails.EditIsolationSchemeAction != null)
                    testDetails.EditIsolationSchemeAction(importPeptideSearchDlg, isolationScheme);
                WaitForConditionUI(10000, () => isolationScheme.GetIsolationWindows().Any());

                var isolationGraph = ShowDialog<DiaIsolationWindowsGraphForm>(isolationScheme.OpenGraph);

                OkDialog(isolationGraph, isolationGraph.CloseButton);
                OkDialog(isolationScheme, isolationScheme.OkDialog);
            }

            // Run, then cancel the run, which must stop after the search if it finishes first
            RunUI(() => importPeptideSearchDlg.AcceptSearchResults = () => false);
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            WaitForConditionUI(() => importPeptideSearchDlg.CurrentPage == PeptideSearchWizardDlg.Pages.dda_search_page);
            RunUI(importPeptideSearchDlg.SearchControl.Cancel);

            WaitForConditionUI(60000, () => importPeptideSearchDlg.RunSucceeded.HasValue,
                () => importPeptideSearchDlg.SearchControl.LogText);
            RunUI(() => Assert.IsFalse(importPeptideSearchDlg.RunSucceeded.Value, importPeptideSearchDlg.SearchControl.LogText));

            // Go back and add another file
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on full scan settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on transition settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on protein import settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on DIA Workflow
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on search settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on modifications
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on Select FASTA
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on input files
                Assert.AreEqual(PeptideSearchWizardDlg.Pages.spectra_page, importPeptideSearchDlg.CurrentPage);

                importPeptideSearchDlg.BuildPepSearchLibControl.DdaSearchDataSources = testDetails.SearchFiles.Select(o => (MsDataFileUri)new MsDataFilePath(GetTestPath(o))).ToArray();
            });

            // With 2 sources, we get the remove prefix/suffix dialog; accept default behavior
            if (testDetails.SearchFiles.Count() > 1)
            {
                var removeSuffix = ShowDialog<ImportResultsNameDlg>(() => importPeptideSearchDlg.ClickNextButton()); // now on remove prefix/suffix dialog
                OkDialog(removeSuffix, () => removeSuffix.YesDialog()); // now on Select FASTA
                WaitForDocumentLoaded();
            }
            else
                RunUI(() => importPeptideSearchDlg.ClickNextButton());

            string noTargetsFastaPath = GetTestPath("no-targets.fasta");
            File.WriteAllText(noTargetsFastaPath, string.Empty);
            RunUI(() =>
            {
                // We're on the "Select FASTA" page again.
                Assert.AreEqual(PeptideSearchWizardDlg.Pages.import_fasta_page, importPeptideSearchDlg.CurrentPage);
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on modifications
                importPeptideSearchDlg.MatchModificationsControl.ChangeItem(0, true); // uncheck C+57
                importPeptideSearchDlg.MatchModificationsControl.ChangeItem(1, true); // check M+16
                importPeptideSearchDlg.MatchModificationsControl.ChangeItem(2, true); // check U+C3P0

                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on search settings
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on DIA Workflow
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on protein import settings
                // Targets from a FASTA with no proteins fail after the search, to test running again
                importPeptideSearchDlg.ImportFastaControl.FastaImportTargetsFile = noTargetsFastaPath;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on transition settings
                importPeptideSearchDlg.TransitionSettingsControl.IonRangeFrom = TransitionFilter.StartFragmentFinder.ION_1.Label;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on full scan settings

                // re-select isolation scheme after FullScanSettingsControl reset
                importPeptideSearchDlg.FullScanSettingsControl.IsolationSchemeName = isolationSchemeName;
            });

            // Run: the search succeeds and the steps after it fail
            RunUI(() => importPeptideSearchDlg.AcceptSearchResults = null);
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            var errorDlg = WaitForOpenForm<MessageDlg>(120000);
            RunUI(() => AssertEx.Contains(errorDlg.Message,
                Resources.ImportFastaControl_ImportFasta_Importing_the_FASTA_did_not_create_any_target_proteins_));
            OkDialog(errorDlg, errorDlg.OkDialog);
            WaitForConditionUI(() => importPeptideSearchDlg.RunSucceeded.HasValue);
            RunUI(() => Assert.IsFalse(importPeptideSearchDlg.RunSucceeded.Value));

            // Go back to import the targets from the searched FASTA, which leaves the search inputs as they were
            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on full scan settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on transition settings
                Assert.IsTrue(importPeptideSearchDlg.ClickBackButton()); // now on protein import settings
                Assert.AreEqual(PeptideSearchWizardDlg.Pages.protein_import_page, importPeptideSearchDlg.CurrentPage);
                importPeptideSearchDlg.ImportFastaControl.FastaImportTargetsFile = null;
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on transition settings
                Assert.IsTrue(importPeptideSearchDlg.ClickNextButton()); // now on full scan settings
                importPeptideSearchDlg.FullScanSettingsControl.IsolationSchemeName = isolationSchemeName;
            });

            // Run again: the search results are reused
            SkylineWindow.BeginInvoke(() => importPeptideSearchDlg.ClickNextButton());
            WaitForConditionUI(120000, () => importPeptideSearchDlg.RunSucceeded.HasValue, () => importPeptideSearchDlg.SearchControl.LogText);

            RunUI(() =>
            {
                Assert.IsTrue(importPeptideSearchDlg.RunSucceeded.Value, importPeptideSearchDlg.SearchControl.LogText);
                AssertEx.Contains(importPeptideSearchDlg.SearchControl.LogText,
                    PeptideSearchResources.RunPeptideSearchDlg_StartRun_The_search_settings_and_files_have_not_changed_since_the_last_search__using_its_results_);
            });

            if (IsRecordMode)
                Console.WriteLine();

            RunUI(() =>
            {
                var aic = new TestDetails.DocumentCounts();
                var proteinAssociation = importPeptideSearchDlg.LastRunResult.ProteinAssociation;
                AssociateProteinsResults.GetFinalTargetCounts(proteinAssociation.DocumentFinal, proteinAssociation.ProteinAssociation,
                    out aic.ProteinCount, out aic.PeptideCount, out aic.PrecursorCount, out aic.TransitionCount, out _);
                ValidateTargets(testDetails.Final, aic, "_testDetails.Final");
            });
            OkDialog(importPeptideSearchDlg, () => importPeptideSearchDlg.ClickNextButton()); // Finish

            WaitForDocumentLoaded();
            RunUI(() => SkylineWindow.SaveDocument());
        }

        private void PrepareDocument(string documentFile)
        {
            RunUI(() => SkylineWindow.NewDocument(true));
            RunUI(() => SkylineWindow.ModifyDocument("Set default settings", 
                doc => doc.ChangeSettings(SrmSettingsList.GetDefault())));
            RunUI(() => SkylineWindow.SaveDocument(GetTestPath(documentFile)));
        }
    }
}
