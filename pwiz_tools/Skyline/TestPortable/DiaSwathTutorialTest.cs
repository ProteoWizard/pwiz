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

using pwiz.Skyline.Model.Databinding.Entities;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Irt;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Lists;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

namespace TestPerf
{
    /// <summary>
    /// The DIA/SWATH tutorials, as TestPerf's DiaSwathTutorialTest walks them, through <see cref="ISkylineApp"/> alone, so
    /// they run against every user interface: the Import Peptide Search wizard, from the library of DDA search
    /// results calibrated with iRT standards to the peak scoring model trained on the runs it extracts, the
    /// review of the peaks, their mass errors and retention times, and the comparison of two mixtures of three organisms
    /// as a grid, a volcano plot and a bar graph.
    /// </summary>
    [TestClass]
    public class DiaSwathTutorialTest : AbstractTutorialAppTest
    {
        private const string WIZARD = "ImportPeptideSearchDlg";
        private const string ASSOCIATE_PROTEINS = "AssociateProteinsDlg";
        private const string EDIT_MODEL = "EditPeakScoringModelDlg";
        private const string IMPORT_PROGRESS_WINDOW = "AllChromatogramsGraph";
        private const string MODIFICATIONS_LIST = "CheckedListBox";
        private const string CHECKED_LIST = "CheckedListBox";
        private const string LIST_BOX = "ListBox";
        private const string NEXT = "Next >";
        private const string FINISH = "Finish";
        private const string CONDITION = "Condition";
        private const string BIO_REPLICATE = "BioReplicate";
        private const string GROUP_COMPARISON_NAME = "By Condition";
        private const string EXAMPLE_PROTEIN = "sp|P63284|CLPB_ECOLI";
        private const string EXAMPLE_PEPTIDE = "LPQVEGTGGDVQPSQDLVR";
        private const int LOAD_WAIT_MILLIS = 10 * 60 * 1000;
        private const int IMPORT_WAIT_MILLIS = 40 * 60 * 1000;

        /// <summary>What differs between the instruments, and the values the WinForms test expects of each.</summary>
        private class InstrumentValues
        {
            public string TypeName;
            /// <summary>The folder of the data and the name of its ZIP file, when not named for the tutorial.</summary>
            public string DataName;
            public string FileExtension = DataSourceUtil.EXT_MZML;
            public string SearchFile = "interact.pep.xml";
            public IrtStandard IrtStandard = IrtStandard.BIOGNOSYS_11;
            public int IrtStandardCount = 11;
            public bool HasOxidation = true;
            public bool HasIonMobility;
            public string[] DiaFiles;
            public string IsolationSchemeName;
            public string IsolationSchemeFile;
            public char IsolationSchemeSeparator;
            public bool HasAmbiguousMatches;
            public ImportProgressFreeze FrozenProgress;
            public double FullScanTime;
            public int LibraryPeptideCount;
            public double IrtSlope;
            public double IrtIntercept;
            public int[] FinalTargetCounts;
            public double[] ScoringModelCoefficients;
            public double[][] MassErrorStats;
            public int[] DiffPeptideCounts;
            public int UnpolishedProteins;
            public int PolishedProteins;
        }

        private InstrumentValues _values;

        [TestMethod]
        public void TestDiaQeTutorialPortable()
        {
            RunTest(new InstrumentValues
            {
                TypeName = "QE",
                DiaFiles = new[]
                {
                    "collinsb_X1803_171-A", "collinsb_X1803_172-B", "collinsb_X1803_173-A",
                    "collinsb_X1803_174-B", "collinsb_X1803_175-A", "collinsb_X1803_176-B",
                },
                IsolationSchemeName = "ETH QE (18 variable)",
                IsolationSchemeFile = "QE_DIA_18var.tsv",
                IsolationSchemeSeparator = TextUtil.SEPARATOR_TSV,
                FrozenProgress = new ImportProgressFreeze(21, "00:00:12", 3e7f, new Dictionary<string, int>
                {
                    { "collinsb_X1803_171-A", 42 }, { "collinsb_X1803_172-B", 43 }, { "collinsb_X1803_173-A", 43 },
                }),
                FullScanTime = 31.98,
                LibraryPeptideCount = 15855,
                IrtSlope = 2.624,
                IrtIntercept = -48.003,
                FinalTargetCounts = new[] { 13, 271, 331, 1985 },
                ScoringModelCoefficients = new[] { 0.29, -0.7751, 5.1146, -0.4415, -0.0802, 0.7128, 0.106, -0.0559 },
                MassErrorStats = new[]
                {
                    new[] { 1.61, 4.17 }, new[] { 1.35, 4.12 }, new[] { 1.57, 4.36 }, new[] { 1.83, 3.7 },
                    new[] { 1.83, 4.37 }, new[] { 1.83, 4.12 }, new[] { 1.24, 4.36 },
                },
                DiffPeptideCounts = new[] { 139, 47, 29, 52 },
                UnpolishedProteins = 9,
                PolishedProteins = 11,
            });
        }

        [TestMethod]
        public void TestDiaTtofTutorialPortable()
        {
            RunTest(new InstrumentValues
            {
                TypeName = "TTOF",
                DiaFiles = new[]
                {
                    "collinsb_I180316_001_SW-A", "collinsb_I180316_002_SW-B", "collinsb_I180316_003_SW-A",
                    "collinsb_I180316_004_SW-B", "collinsb_I180316_005_SW-A", "collinsb_I180316_006_SW-B",
                },
                IsolationSchemeName = "ETH TTOF (64 variable)",
                IsolationSchemeFile = "64_variable_windows.csv",
                IsolationSchemeSeparator = TextUtil.SEPARATOR_CSV,
                HasAmbiguousMatches = true,
                FrozenProgress = new ImportProgressFreeze(20, "00:00:22", 1.00e4f, new Dictionary<string, int>
                {
                    { "collinsb_I180316_001", 41 }, { "collinsb_I180316_002", 41 }, { "collinsb_I180316_003", 41 },
                }),
                FullScanTime = 34.18,
                LibraryPeptideCount = 18600,
                IrtSlope = 2.926,
                IrtIntercept = -68.85,
                FinalTargetCounts = new[] { 13, 279, 299, 1793 },
                ScoringModelCoefficients = new[] { 0.2442, -0.6843, 3.403, 0.0632, -0.4762, 0.9162, 0.0914, -0.0489 },
                MassErrorStats = new[]
                {
                    new[] { 3.03, 4.38 }, new[] { 2.79, 4.12 }, new[] { 3.89, 4.25 }, new[] { 5.87, 3.55 },
                    new[] { 4.69, 4.17 }, new[] { -0.08, 3.43 }, new[] { 1.02, 3.63 },
                },
                DiffPeptideCounts = new[] { 142, 44, 30, 57 },
                UnpolishedProteins = 9,
                PolishedProteins = 11,
            });
        }

        [TestMethod, NoParallelTesting(TestExclusionReason.VENDOR_FILE_LOCKING)] // Bruker wants exclusive read access to raw data
        public void TestDiaPasefTutorialPortable()
        {
            RunTest(new InstrumentValues
            {
                TypeName = "PASEF",
                DataName = "DIA-PASEF-small",
                FileExtension = DataSourceUtil.EXT_AGILENT_BRUKER_D,
                SearchFile = Path.Combine("out", "interact.pep.xml"),
                IrtStandard = IrtStandard.AUTO,
                IrtStandardCount = 15,
                HasOxidation = false,
                HasIonMobility = true,
                DiaFiles = new[]
                {
                    "A210331_bcc_1180_lfqbA_17min_dia_200ng", "A210331_bcc_1181_lfqbB_17min_dia_200ng", "A210331_bcc_1182_lfqbA_17min_dia_200ng",
                    "A210331_bcc_1183_lfqbB_17min_dia_200ng", "A210331_bcc_1184_lfqbA_17min_dia_200ng", "A210331_bcc_1185_lfqbB_17min_dia_200ng",
                },
                IsolationSchemeName = "diaPASEF (24 fixed)",
                IsolationSchemeFile = "diaPASEF_24fix.csv",
                IsolationSchemeSeparator = TextUtil.SEPARATOR_TSV,
                FrozenProgress = new ImportProgressFreeze(20, "00:00:11", 1.8e5f, new Dictionary<string, int>
                {
                    { "A210331_bcc_1180", 44 }, { "A210331_bcc_1181", 44 }, { "A210331_bcc_1182", 42 },
                }),
                FullScanTime = 10.79,
                LibraryPeptideCount = 6028,
                IrtSlope = 8.765,
                IrtIntercept = -54.858,
                FinalTargetCounts = new[] { 12, 75, 83, 498 },
                ScoringModelCoefficients = new[] { -0.5426, -2.3112, 7.5216, 6.0391, -0.1598, 0.642, 0.8686, -0.3133 },
                MassErrorStats = new[]
                {
                    new[] { 3.9, 1.94 }, new[] { 3.76, 2.25 }, new[] { 3.8, 1.76 }, new[] { 3.62, 2.34 },
                    new[] { 4.05, 1.65 }, new[] { 4.44, 1.71 }, new[] { 3.74, 1.83 },
                },
                DiffPeptideCounts = new[] { 42, 7, 8, 12 },
                UnpolishedProteins = 9,
                PolishedProteins = 10,
            });
        }

        private void RunTest(InstrumentValues values)
        {
            _values = values;
            TutorialName = RootName;
            TestFilesZipPaths = new[] { string.Format(@"https://skyline.ms/tutorials/{0}.zip", DataName) };
            TestFilesPersistent = new[] { Path.Combine(DataName, "DDA_search"), Path.Combine(DataName, "DIA") };
            RunSkylineAppTest();
        }

        private string RootName => "DIA-" + _values.TypeName;

        private string DataName => _values.DataName ?? RootName;

        private IUiWindow MainWindow => App.MainWindow;

        /// <summary>
        /// The number of a screenshot of the QE and TTOF tutorials in this one: the PASEF tutorial also shows the choice
        /// of the number of standards, third, and the ion mobility heat map, after the full scan zoomed.
        /// </summary>
        private int Shot(int number)
        {
            if (_values.HasIonMobility && number > 22)
                number++;
            return _values.IrtStandard.IsAuto && number > 2 ? number + 1 : number;
        }

        private string GetTestPath(string relativePath) => TestFilesDirs[0].GetTestPath(Path.Combine(DataName, relativePath));

        private static string Format(IFormattable value) => value.ToString(null, CultureInfo.CurrentCulture);

        protected override void DoTest()
        {
            App.NewDocument();
            var saveSettings = Opened(App.ClickMainMenuItem("Settings > Default"), "MultiButtonMsgDlg");
            Completed(saveSettings.DismissWithButton("No"));
            Completed(App.ClickMainMenuItem("Settings > Integrate All"));
            Assert.IsTrue(App.Document.Settings.TransitionSettings.Integration.IsIntegrateAll);
            App.SaveDocument(TestFilesDirs[0].GetTestPath(RootName + "-tutorial.sky"));

            ImportPeptideSearch();
            ReviewScoringModel();
            AnnotateReplicates();
            ReviewPeaks();
            ReviewFullScan();
            ReviewMassErrors();
            ReviewRetentionTimes();
            CompareGroups();
        }

        private void ImportPeptideSearch()
        {
            var wizard = Opened(App.ClickMainMenuItem("File > Import > Peptide Search..."), WIZARD);
            TakeScreenshot(wizard, Shot(1));
            BuildLibrary(wizard);
            ChooseResultsFiles(wizard);

            WaitForCondition(() => IsOnPage(wizard, "Add Modifications", "Select / deselect all"), message: @"Expecting the modifications page");
            var modifications = wizard.GetOptions(MODIFICATIONS_LIST);
            Assert.AreEqual(_values.HasOxidation ? 1 : 0, modifications.Length, string.Join(@" | ", modifications));
            if (_values.HasOxidation)
                StringAssert.StartsWith(modifications[0], @"Oxidation (M) = ");
            Completed(wizard.ClickButton(NEXT));

            ChangeTransitionSettings(wizard);
            ChangeFullScanSettings(wizard);
            ImportFasta(wizard);
        }

        private void BuildLibrary(IUiWindow wizard)
        {
            var addFiles = Opened(wizard.ClickButton("Add Files..."), "Dialog");
            Completed(addFiles.SetValue("File name", GetTestPath(Path.Combine("DDA_search", _values.SearchFile))));
            Completed(addFiles.DismissWithAcceptButton());
            Completed(wizard.SetValue("iRT standard peptides", _values.IrtStandard.Name));
            Completed(wizard.ClickButton("DIA"));
            WaitForCondition(() => IsEnabled(wizard, NEXT), LOAD_WAIT_MILLIS, @"Expecting the score types to be read");
            Assert.AreEqual(0.95, double.Parse(Rows(wizard).Single()[2], CultureInfo.CurrentCulture));
            Assert.AreEqual(false.ToString(), wizard.GetValue("Include ambiguous matches"));
            TakeScreenshot(wizard, Shot(2));

            wizard.ClickButton(NEXT);
            if (_values.IrtStandard.IsAuto)
            {
                // How many of the peptides the runs share to use as standards
                WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith("AddIrtStandardsDlg:")), LOAD_WAIT_MILLIS,
                    @"Expecting the library to be built");
                var addIrtStandards = FindWindow("AddIrtStandardsDlg");
                Completed(addIrtStandards.SetValue("Peptide count", Format(_values.IrtStandardCount)));
                TakeScreenshot(addIrtStandards, 3);
                addIrtStandards.DismissWithAcceptButton();
            }
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith("AddIrtPeptidesDlg:")), LOAD_WAIT_MILLIS,
                @"Expecting the library to be built");
            var addIrtPeptides = FindWindow("AddIrtPeptidesDlg");
            var texts = addIrtPeptides.GetTexts();
            AssertTextShown(texts, _values.LibraryPeptideCount + @" new peptides will be added");
            AssertTextShown(texts, @"1 run was successfully converted");
            var run = Rows(addIrtPeptides, "dataGridView").Single();
            Assert.AreEqual(Format(_values.IrtStandardCount), run[1]);
            StringAssert.Contains(run[2], Format(_values.IrtSlope));
            StringAssert.Contains(run[2], Format(Math.Abs(_values.IrtIntercept)));
            Assert.AreEqual(Resources.AddIrtPeptidesDlg_AddIrtPeptidesDlg_Success, run.Last());
            TakeScreenshot(addIrtPeptides, Shot(3));
            var regression = Shown(() => addIrtPeptides.ClickCell("dataGridView", run.Length - 1, 0), "GraphRegression");
            TakeScreenshot(regression, Shot(4));
            Completed(regression.DismissWithCancelButton());
            var recalibrate = OpenedNext(addIrtPeptides.DismissWithAcceptButton(), "MultiButtonMsgDlg");
            var answered = recalibrate.DismissWithButton("No");
            if (_values.HasAmbiguousMatches)
                Completed(OpenedNext(answered, "MessageDlg").DismissWithAcceptButton());
            WaitForCondition(() => IsOnPage(wizard, "Extract Chromatograms", "Results files"), LOAD_WAIT_MILLIS, @"Expecting the chromatograms page");

            string libraryPath = BiblioSpecLiteSpec.GetLibraryFileName(App.DocumentFilePath);
            Assert.IsTrue(File.Exists(libraryPath));
            Assert.IsTrue(File.Exists(BiblioSpecLiteSpec.GetRedundantName(libraryPath)));
            Assert.IsTrue(App.Document.Settings.PeptideSettings.Libraries.HasDocumentLibrary);
        }

        private static void AssertTextShown(IList<string> texts, string expected)
        {
            Assert.IsTrue(texts.Any(text => text.Contains(expected)), @"Expecting '{0}' among {1}", expected, string.Join(@" | ", texts));
        }

        private void ChooseResultsFiles(IUiWindow wizard)
        {
            var openDataSource = Opened(wizard.ClickButton("Browse..."), "OpenDataSourceDialog");
            ChooseFiles(openDataSource, _values.DiaFiles);
            TakeScreenshot(openDataSource, Shot(5));
            Completed(openDataSource.ClickButton("Open"));
            WaitForCondition(() => IsEnabled(wizard, NEXT), message: @"Expecting the results files");
            TakeScreenshot(wizard, Shot(6));
            // The part of the names the files share
            var removePrefix = OpenedNext(wizard.ClickButton(NEXT), "ImportResultsNameDlg");
            Completed(removePrefix.DismissWithAcceptButton());
        }

        private void ChooseFiles(IUiWindow openDataSource, params string[] names)
        {
            Completed(openDataSource.SetValue("Source name", GetTestPath("DIA")));
            Completed(openDataSource.ClickButton("Open"));
            var files = openDataSource.GetOptions(LIST_BOX);
            Completed(openDataSource.SetValue(LIST_BOX, TextUtil.LineSeparate(names.Select(name =>
                files.Single(file => string.Equals(file, name + _values.FileExtension, StringComparison.OrdinalIgnoreCase))))));
        }

        private void ChangeTransitionSettings(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Configure Transition Settings", "Product ions from"), message: @"Expecting the transition settings page");
            Completed(wizard.SetValue("Use DIA precursor window for exclusion", true.ToString()));
            Completed(wizard.SetValue("Precursor charges", "2, 3, 4"));
            Completed(wizard.SetValue("Ion types", "y, b"));
            Assert.AreEqual(Format(50), wizard.GetValue("Min m/z"));
            Assert.AreEqual(Format(2000), wizard.GetValue("Max m/z"));
            Assert.AreEqual(TransitionFilter.StartFragmentFinder.ION_3.Label, wizard.GetValue("Product ions from"));
            Assert.AreEqual(TransitionFilter.EndFragmentFinder.LAST_ION.Label, wizard.GetValue("Product ions to"));
            Assert.AreEqual(Format(0.05), wizard.GetValue("Ion match tolerance"));
            Assert.AreEqual(Format(6), wizard.GetValue("Pick"));
            TakeScreenshot(wizard, Shot(7));
            Completed(wizard.ClickButton(NEXT));
        }

        private void ChangeFullScanSettings(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Configure Full-Scan Settings", "Isotope peaks included"), message: @"Expecting the full-scan settings page");
            Assert.AreEqual(FullScanPrecursorIsotopes.None.GetLocalizedString(), wizard.GetValue("Isotope peaks included"));
            Assert.AreEqual(TransitionFullScan.MassAnalyzerToString(FullScanMassAnalyzerType.centroided), wizard.GetValue("Product mass analyzer"));
            Completed(wizard.SetValue("Mass Accuracy", Format(20)));
            if (_values.HasIonMobility)
                Assert.AreEqual(Format(30), wizard.GetValue("Resolving power"));

            var isolationScheme = Opened(wizard.SetValue("Isolation scheme", "<Add...>"), "EditIsolationSchemeDlg");
            Completed(isolationScheme.SetValue("Name", _values.IsolationSchemeName));
            Completed(isolationScheme.ClickButton("Prespecified isolation windows"));
            var openDataSource = Opened(isolationScheme.ClickButton("Import..."), "OpenDataSourceDialog");
            ChooseFiles(openDataSource, _values.DiaFiles[0]);
            Completed(openDataSource.ClickButton("Open"));
            // The windows the file holds are those of the method it was acquired with, each its start, end and any margin
            var expectedWindows = File.ReadAllLines(GetTestPath(Path.Combine("DIA", _values.IsolationSchemeFile)))
                .Select(line => line.ParseDsvFields(_values.IsolationSchemeSeparator)
                    .Select(field => double.Parse(field, CultureInfo.InvariantCulture)).ToArray()).ToArray();
            WaitForCondition(() => Rows(isolationScheme).Length == expectedWindows.Length, message: @"Expecting the isolation windows of the file");
            Assert.AreEqual((expectedWindows[0].Length > 2).ToString(), isolationScheme.GetValue("Specify Margin"));
            var windows = Rows(isolationScheme);
            for (int row = 0; row < windows.Length; row++)
            {
                for (int column = 0; column < expectedWindows[row].Length; column++)
                    Assert.AreEqual(expectedWindows[row][column], double.Parse(windows[row][column], CultureInfo.CurrentCulture), 0.01, @"Row {0}", row);
            }
            TakeScreenshot(isolationScheme, Shot(8));
            var windowsGraph = Shown(() => isolationScheme.ClickButton("Graph..."), "DiaIsolationWindowsGraphForm");
            TakeScreenshot(windowsGraph, Shot(9));
            Completed(windowsGraph.DismissWithCancelButton());
            Completed(isolationScheme.DismissWithAcceptButton());
            Assert.AreEqual(_values.IsolationSchemeName, wizard.GetValue("Isolation scheme"));
            TakeScreenshot(wizard, Shot(10));
            Completed(wizard.ClickButton(NEXT));
        }

        private void ImportFasta(IUiWindow wizard)
        {
            WaitForCondition(() => IsOnPage(wizard, "Import FASTA (required)", "FASTA file"), message: @"Expecting the FASTA page");
            StringAssert.StartsWith(wizard.GetValue("Enzyme"), "Trypsin");
            Assert.AreEqual(Format(0), wizard.GetValue("Max missed cleavages"));
            var fastaDialog = Opened(wizard.ClickButton("Browse..."), "Dialog");
            Completed(fastaDialog.SetValue("File name", GetTestPath(Path.Combine("DIA", "target_protein_sequences.fasta"))));
            Completed(fastaDialog.DismissWithAcceptButton());
            Completed(wizard.SetValue("Decoy generation method", DecoyGeneration.SHUFFLE_SEQUENCE));
            Completed(wizard.SetValue("Automatically train mProphet model", true.ToString()));
            TakeScreenshot(wizard, Shot(11));

            wizard.ClickButton(FINISH);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(ASSOCIATE_PROTEINS + ":")), LOAD_WAIT_MILLIS,
                @"Expecting the Associate Proteins form");
            var associateProteins = FindWindow(ASSOCIATE_PROTEINS);
            WaitForCondition(() => IsEnabled(associateProteins, "OK"), LOAD_WAIT_MILLIS, @"Expecting the protein association");
            var texts = associateProteins.GetTexts();
            Assert.IsTrue(texts.Any(text => HasCounts(text, _values.FinalTargetCounts)), string.Join(@" | ", texts));
            TakeScreenshot(associateProteins, Shot(12));
            if (IsTakingScreenshots)
                App.FreezeImportProgress(_values.FrozenProgress);
            associateProteins.DismissWithAcceptButton();
            if (!IsTakingScreenshots)
                return;
            try
            {
                WaitForCondition(() => App.IsImportProgressFrozen, message: @"Expecting the import progress to hold still");
                TakeScreenshot(FindWindow(IMPORT_PROGRESS_WINDOW), Shot(13));
            }
            finally
            {
                App.ReleaseImportProgress();
            }
        }

        // The model trained once the runs are imported, which shows itself
        private void ReviewScoringModel()
        {
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(EDIT_MODEL + ":")), IMPORT_WAIT_MILLIS,
                @"Expecting the trained model");
            var editModel = FindWindow(EDIT_MODEL);
            var weights = Rows(editModel).Select(row => row[Array.IndexOf(Header(editModel), "Weight")]).Where(weight => weight.Length > 0)
                .Select(weight => double.Parse(weight, CultureInfo.CurrentCulture)).ToArray();
            Assert.AreEqual(string.Join(@"|", _values.ScoringModelCoefficients.Select(weight => weight.ToString(@"F04", CultureInfo.InvariantCulture))),
                string.Join(@"|", weights.Select(weight => weight.ToString(@"F04", CultureInfo.InvariantCulture))));
            TakeScreenshot(editModel, Shot(14));
            Completed(editModel.DismissWithAcceptButton());
            WaitForDocumentLoaded(IMPORT_WAIT_MILLIS);
            Assert.AreEqual(6, App.Document.Settings.TransitionSettings.Libraries.MinIonCount);

            // The replicates are named without what the names of all the files share
            var replicateNames = App.Document.Settings.MeasuredResults.Chromatograms.Select(chromatograms => chromatograms.Name).ToList();
            Assert.AreEqual(_values.DiaFiles.Length, replicateNames.Count);
            for (int i = 0; i < replicateNames.Count; i++)
                StringAssert.Contains(_values.DiaFiles[i], replicateNames[i]);
            Assert.AreEqual(_values.IrtStandardCount, App.Document.PeptideGroups.First().PeptideCount);
            Assert.AreEqual(_values.LibraryPeptideCount + _values.IrtStandardCount,
                App.Document.Settings.PeptideSettings.Libraries.Libraries[0].LibraryDetails.UniquePeptideCount);
            if (App.OpenWindows.Any(window => window.FormId.StartsWith(IMPORT_PROGRESS_WINDOW + ":")))
                Completed(FindWindow(IMPORT_PROGRESS_WINDOW).DismissWithCancelButton());
            App.SaveDocument(App.DocumentFilePath);
        }

        private void AnnotateReplicates()
        {
            var documentSettings = Opened(App.ClickMainMenuItem("Settings > Document Settings"), "DocumentSettingsDlg");
            Completed(documentSettings.ClickButton("Annotations"));
            foreach (var name in new[] { CONDITION, BIO_REPLICATE })
            {
                var defineAnnotation = Opened(documentSettings.ClickButton("Add..."), "DefineAnnotationDlg");
                Completed(defineAnnotation.SetValue("Name", name));
                if (name == CONDITION)
                {
                    Completed(defineAnnotation.SetValue("Type", ListPropertyType.GetAnnotationTypeName(AnnotationDef.AnnotationType.value_list)));
                    Completed(defineAnnotation.SetValue("Values", TextUtil.LineSeparate("A", "B")));
                }
                Completed(defineAnnotation.CheckItem("Applies to", AnnotationDef.AnnotationTargetPluralName(AnnotationDef.AnnotationTarget.replicate), true));
                if (name == CONDITION)
                    TakeScreenshot(defineAnnotation, Shot(15));
                Completed(defineAnnotation.DismissWithAcceptButton());
            }
            foreach (var name in new[] { CONDITION, BIO_REPLICATE })
                Completed(documentSettings.CheckItem(CHECKED_LIST, name, true));
            Completed(documentSettings.DismissWithAcceptButton());
            WaitForCondition(() => App.Document.Settings.DataSettings.AnnotationDefs.Count == 2, message: @"Expecting the annotations");

            Completed(App.ClickMainMenuItem("View > Live Reports > Document Grid"));
            Completed(DocumentGrid.ClickMenuItem("Reports", Resources.SkylineViewContext_GetDocumentGridRowSources_Replicates));
            Assert.AreEqual(_values.DiaFiles.Length, Rows(DocumentGrid).Length);
            Completed(DocumentGrid.SetCurrentCellAddress(null, Array.IndexOf(Header(DocumentGrid), CONDITION), 0));
            Completed(DocumentGrid.SetGridText(null, TextUtil.LineSeparate(Enumerable.Range(0, _values.DiaFiles.Length)
                .Select(i => TabSeparate(i % 2 == 0 ? "A" : "B", Format(i / 2 + 1))))));
            var chromatogramSets = App.Document.Settings.MeasuredResults.Chromatograms;
            for (int i = 0; i < chromatogramSets.Count; i++)
            {
                Assert.AreEqual(i % 2 == 0 ? "A" : "B", chromatogramSets[i].Annotations.GetAnnotation(CONDITION));
                Assert.AreEqual(Format(i / 2 + 1), chromatogramSets[i].Annotations.GetAnnotation(BIO_REPLICATE));
            }
            TakeScreenshot(DocumentGrid, Shot(16), 564, 312);
            Completed(DocumentGrid.DismissWithCancelButton());
        }

        // The chromatograms of each condition in a pane of their own, with the peak areas and retention times beside them
        private void ReviewPeaks()
        {
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            var arrangeGraphs = Opened(App.ClickMainMenuItem("View > Arrange Graphs > Grouped..."), "ArrangeGraphsGroupedDlg");
            Completed(arrangeGraphs.SetValue("Group panes", Format(2)));
            Completed(arrangeGraphs.SetValue("Distribute graphs among groups", true.ToString()));
            Completed(arrangeGraphs.SetValue("Display", "Tiled"));
            Completed(arrangeGraphs.SetValue("Sort order", "Document"));
            Completed(arrangeGraphs.DismissWithAcceptButton());
            App.SaveDocument(App.DocumentFilePath);

            FindTarget(EXAMPLE_PROTEIN);
            Assert.AreEqual(EXAMPLE_PROTEIN, ((PeptideGroupDocNode)App.Document.FindNode(App.SelectedPath)).Name);
            ShowPeakAreaReplicateComparison();
            Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
            TakeScreenshot(MainWindow, Shot(19), 1226, 900);
            FindTarget(EXAMPLE_PEPTIDE);
            AssertPeptideSelected(EXAMPLE_PEPTIDE);
            TakeScreenshot(MainWindow, Shot(20), 1226, 900);
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeCoverScreenshot();
        }

        private void ReviewFullScan()
        {
            App.SelectedResultsIndex = 0;
            string replicateName = App.Document.Settings.MeasuredResults.Chromatograms[0].Name;
            TakeScreenshot(App.OpenWindows.First(window => window.FormId == "GraphChromatogram:" + replicateName), Shot(21), 485, 322);
            App.ShowFullScan(_values.FullScanTime, null);
            var fullScan = FindWindow("GraphFullScan");
            SetPressed(fullScan, "Zoom to Selection", true);
            Assert.IsTrue(fullScan.GetGraphPanes().Any(pane => pane.Curves.Count > 0));
            TakeScreenshot(fullScan, Shot(22), 725, 454);
            if (_values.HasIonMobility)
            {
                // Only the heat map of m/z and ion mobility, without the spectrum above it
                Assert.IsTrue(App.Document.Settings.TransitionSettings.IonMobilityFiltering.UseSpectralLibraryIonMobilityValues);
                SetPressed(fullScan, "Show Summed Spectrum", false);
                TakeScreenshot(fullScan, Shot(22) + 1, 725, 454);
            }
            SetPressed(fullScan, "Zoom to Selection", false);
            TakeScreenshot(fullScan, Shot(23), 725, 454);
            Completed(fullScan.DismissWithCancelButton());
        }

        private void ReviewMassErrors()
        {
            Completed(App.ClickMainMenuItem("View > Mass Errors > Histogram"));
            IUiWindow MassErrors() => App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Mass Error"));
            if (_values.HasIonMobility)
                Completed(MassErrors().ClickMenuItem(null, "Points > Targets at 1% FDR")); // A poor scoring peak is an outlier
            VerifyMassErrors(MassErrors(), 0);
            TakeScreenshot(MassErrors(), Shot(24), 632, 456);
            Completed(MassErrors().ClickMenuItem(null, "Replicates > Single"));
            for (int i = 0; i < _values.DiaFiles.Length; i++)
            {
                App.SelectedResultsIndex = i;
                VerifyMassErrors(MassErrors(), i + 1);
            }
            Completed(MassErrors().ClickMenuItem(null, "Points > Decoys"));
            Completed(MassErrors().ClickMenuItem(null, "Points > Targets"));
            Completed(MassErrors().ClickMenuItem(null, "Replicates > All"));
            Completed(MassErrors().DismissWithCancelButton());
        }

        // The mean and standard deviation the histogram shows, to the one decimal place it shows them to
        private void VerifyMassErrors(IUiWindow massErrors, int index)
        {
            var stats = _values.MassErrorStats[index];
            bool IsExpected(string text)
            {
                var numbers = Regex.Matches(text, @"-?\d+[.,]\d+").Cast<Match>()
                    .Select(match => double.Parse(match.Value, CultureInfo.CurrentCulture)).ToArray();
                return numbers.Length == stats.Length && numbers.Zip(stats, (actual, expected) => Math.Abs(actual - expected)).All(difference => difference <= 0.101);
            }
            var labels = massErrors.GetGraphPanes().Single().Labels;
            Assert.IsTrue(labels.Any(IsExpected), @"Expecting {0} among {1}", string.Join(@", ", stats), string.Join(@" | ", labels));
        }

        private void ReviewRetentionTimes()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            IUiWindow Regression() => App.OpenWindows.Single(window => window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(@"Score To Run"));
            WaitForCondition(() => Regression().GetGraphPanes().Single().Curves.Any(curve => curve.X.Count >= _values.IrtStandardCount), LOAD_WAIT_MILLIS,
                @"Expecting the regression");
            TakeScreenshot(Regression(), Shot(25), 728, 527);
            Completed(Regression().ClickMenuItem(null, "Plot > Residuals"));
            TakeScreenshot(Regression(), Shot(26), 728, 527);
            Completed(Regression().ClickMenuItem(null, "Plot > Correlation"));
            Completed(Regression().DismissWithCancelButton());
        }

        private void CompareGroups()
        {
            var editGroupComparison = Opened(App.ClickMainMenuItem("View > Live Reports > Group Comparisons > Add..."), "EditGroupComparisonDlg");
            Completed(editGroupComparison.SetValue("Name", GROUP_COMPARISON_NAME));
            Completed(editGroupComparison.SetValue("Control group annotation", CONDITION));
            Completed(editGroupComparison.SetValue("Control group value", "A"));
            Completed(editGroupComparison.SetValue("Value to compare against", "B"));
            Completed(editGroupComparison.SetValue("Identity annotation (for technical replicates)", BIO_REPLICATE));
            Completed(editGroupComparison.ClickButton("Advanced >>"));
            // In WinForms only the title of its group box names the text box
            Completed(editGroupComparison.SetValue(UiName == UI_WINFORMS ? "TextBox[2]" : "tbxQValueCutoff", Format(0.01)));
            TakeScreenshot(editGroupComparison, Shot(27));
            Completed(editGroupComparison.DismissWithAcceptButton());

            Completed(App.ClickMainMenuItem(TreePath("View", "Live Reports", "Group Comparisons", GROUP_COMPARISON_NAME)));
            WaitForCondition(() => Rows(ComparisonGrid).Length > _values.IrtStandardCount, message: @"Expecting the fold changes");
            TakeScreenshot(ComparisonGrid, Shot(28), 520, 415);
            FormatVolcanoPlot();
            CompareProteins();
        }

        private IUiWindow ComparisonGrid => FindWindow("FoldChangeGrid");
        private IUiWindow VolcanoPlot => FindWindow("FoldChangeVolcanoPlot");
        private IUiWindow BarGraph => FindWindow("FoldChangeBarGraph");

        private void FormatVolcanoPlot()
        {
            Completed(ComparisonGrid.ClickButton("Volcano Plot"));
            WaitForPointCounts(_values.DiffPeptideCounts[0]);
            TakeScreenshot(VolcanoPlot, Shot(29), 584, 401);

            var formatting = Opened(VolcanoPlot.ClickMenuItem(null, "Formatting..."), "VolcanoPlotFormattingDlg");
            var organisms = new[] { ("ECOLI", Color.FromArgb(128, 0, 255)), ("YEAS", Color.FromArgb(255, 128, 0)), ("HUMAN", Color.FromArgb(0, 128, 0)) };
            for (int row = 0; row < organisms.Length; row++)
            {
                var (organism, color) = organisms[row];
                var createExpression = Opened(formatting.ClickCell(null, 1, row), "CreateMatchExpressionDlg");
                Completed(createExpression.SetValue("Match", ColumnCaptions.ProteinName));
                Completed(createExpression.SetValue("Regular expression", organism));
                if (row == 0)
                    TakeScreenshot(createExpression, Shot(30));
                Completed(createExpression.DismissWithAcceptButton());
                Completed(formatting.SetCurrentCellAddress(null, Array.IndexOf(Header(formatting), "RGB"), row));
                Completed(formatting.SetGridText(null, string.Join(@", ", color.R, color.G, color.B)));
            }
            TakeScreenshot(formatting, Shot(31));
            Completed(formatting.DismissWithButton("OK"));
            var organismCounts = _values.DiffPeptideCounts.Skip(1).ToArray();
            WaitForPointCounts(organismCounts);
            CollectionAssert.AreEqual(organisms.Select(organism => organism.Item2.ToArgb()).ToArray(),
                App.Document.Settings.DataSettings.GroupComparisonDefs.Single().ColorRows.Select(rule => rule.Color.ToArgb()).ToArray());
            TakeScreenshot(VolcanoPlot, Shot(32), 584, 401);

            // The standards belong to no organism
            int rowCount = Rows(ComparisonGrid).Length;
            var quickFilter = Opened(ComparisonGrid.ClickMenuItem(ColumnCaptions.Protein, "Filter..."), "QuickFilterForm");
            Completed(quickFilter.SetValue("Filter type", FilterOperations.OP_NOT_CONTAINS.DisplayName));
            Completed(quickFilter.SetValue("TextBox[0]", "standard"));
            Completed(quickFilter.DismissWithAcceptButton());
            WaitForCondition(() => Rows(ComparisonGrid).Length < rowCount, message: @"Expecting the standards to be left out");
            WaitForPointCounts(organismCounts);
        }

        // Sets of points of these sizes, whatever else the plot draws, as the peptide selected and the cutoffs
        private void WaitForPointCounts(params int[] counts)
        {
            int[] GetCounts() => VolcanoPlot.GetGraphPanes().SelectMany(pane => pane.Curves).Select(curve => curve.X.Count).ToArray();
            WaitForCondition(() => counts.All(GetCounts().Contains), message: string.Format(@"Expecting {0} points among {1}",
                string.Join(@", ", counts), string.Join(@", ", GetCounts())));
        }

        private void CompareProteins()
        {
            Completed(ComparisonGrid.ClickButton("Bar Graph"));
            WaitForBarCount(Rows(ComparisonGrid).Length);
            Completed(ComparisonGrid.ClickMenuItem(ColumnCaptions.FoldChangeResult, "Sort Ascending"));
            TakeScreenshot(BarGraph, Shot(33), 776, 497);

            var settings = Shown(() => ComparisonGrid.ClickButton("Settings"), "EditGroupComparisonDlg");
            Completed(settings.ClickButton("Protein"));
            // Those without enough measurements that pass the cutoff are left out
            WaitForBarCount(_values.UnpolishedProteins);
            Completed(settings.SetValue("Summary method", SummarizationMethod.MEDIANPOLISH.ToString()));
            WaitForBarCount(_values.PolishedProteins);
            TakeScreenshot(BarGraph, Shot(34), 776, 497);
            Completed(settings.DismissWithCancelButton());
            App.SaveDocument(App.DocumentFilePath);
        }

        private void WaitForBarCount(int count)
        {
            WaitForCondition(() => BarGraph.GetGraphPanes().SelectMany(pane => pane.Curves).FirstOrDefault()?.X.Count == count, message: @"Expecting " + count + @" bars");
        }
    }
}
