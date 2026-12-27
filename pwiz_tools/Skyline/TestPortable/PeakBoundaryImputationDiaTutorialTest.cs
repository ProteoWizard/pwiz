/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Properties;
using pwiz.SkylineTestPortable;
using pwiz.SkylineTestUtil;

// Not with the other portable tests: this imports as much data as TestPerf's tests, which are only run when
// perf tests are, which the namespace says
namespace TestPerf
{
    /// <summary>
    /// The Peak Boundary Imputation for DIA tutorial, as TestPerf's PeakBoundaryImputationDiaTutorial walks it, through
    /// <see cref="ISkylineApp"/> alone: the relative abundance of the proteins in an enriched and a total plasma sample,
    /// the group comparison with missing peaks left out and then counted as zero, the best scoring peak of a peptide
    /// shown in the other replicates, the regression which aligns the library's times to a replicate's, and the missing
    /// peaks given the boundaries of the best scoring one. The abundance comparison's box plot is left out.
    /// </summary>
    [TestClass]
    public class PeakBoundaryImputationDiaTutorialTest : AbstractTutorialAppTest
    {
        private const string GROUP_COMPARISON_NAME = "EV-Enrich";
        private const string PEPTIDE_WELL_IMPUTED = "FYNELTEILVR";
        private const string PEPTIDE_MISALIGNED = "KADLVNR";
        private const int REPLICATE_ENRICHED = 0;
        private const int REPLICATE_TOTAL = 3;
        private const int REPLICATE_MISALIGNED = 4;
        private const int WINDOW_WIDTH = 1666, WINDOW_HEIGHT = 1025;
        private const int LOAD_WAIT_MILLIS = 5 * 60 * 1000;

        [TestMethod, NoParallelTesting(TestExclusionReason.RESOURCE_INTENSIVE)] // As the original: exhausts memory alongside other workers
        public void TestPeakBoundaryImputationDiaTutorialPortable()
        {
            TutorialName = "PeakBoundaryImputation-DIA";
            TestFilesZipPaths = new[] { @"https://skyline.ms/tutorials/PeakBoundaryImputation-DIA.zip" };
            RunSkylineAppTest();
        }

        protected override void DoTest()
        {
            App.OpenDocument(FindDocument());
            WaitForDocumentLoaded(LOAD_WAIT_MILLIS);
            SelectPeptide(PEPTIDE_WELL_IMPUTED);
            CompareAbundances();
            CompareGroups();
            ShowExemplaryPeaks();
            ReviewAlignment();
            ImputeMissingPeaks();
        }

        private string FindDocument()
        {
            return Directory.GetFiles(TestFilesDirs[0].FullPath, "ExtracellularVesicalMagNet.sky", SearchOption.AllDirectories).Single();
        }

        private void SelectPeptide(string sequence)
        {
            App.SelectedPath = (from nodeGroup in App.Document.MoleculeGroups
                from nodeMolecule in nodeGroup.Molecules
                where nodeMolecule.Peptide.Sequence == sequence
                select new IdentityPath(nodeGroup.Id, nodeMolecule.Id)).First();
        }

        private string GetReplicateName(int index) => App.Document.Settings.MeasuredResults.Chromatograms[index].Name;

        private IUiWindow FindSummary(string title) => App.OpenWindows.Single(window =>
            window.FormId.StartsWith(@"GraphSummary:") && window.FormId.Contains(title));

        // Peak Areas Relative Abundance graph: many more proteins measured in a sample enriched for vesicles
        private void CompareAbundances()
        {
            Completed(App.ClickMainMenuItem("View > Peak Areas > Relative Abundance"));
            Completed(Abundance.ClickMenuItem(null, "Targets > Proteins"));
            Completed(Abundance.ClickMenuItem(null, "Replicates > Single"));
            Completed(App.ClickMainMenuItem("View > Transitions > Products"));
            if (IsTakingScreenshots)
            {
                ShowReplicateChromatogram(GetReplicateName(REPLICATE_TOTAL));
                Completed(App.ClickMainMenuItem("View > Arrange Graphs > Tiled"));
                Completed(Abundance.DockAtEdge("Right"));
                Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
                Completed(RetentionTimes.DockBeside(Abundance.FormId, "Bottom"));
            }
            App.SelectedResultsIndex = REPLICATE_TOTAL;
            TakeScreenshot(App.MainWindow, 1, WINDOW_WIDTH, WINDOW_HEIGHT);
            App.SelectedResultsIndex = REPLICATE_ENRICHED;
            WaitForCondition(() => AbundancePointCount > 4000, LOAD_WAIT_MILLIS, @"Expecting the proteins of the enriched sample");
            TakeScreenshot(Abundance, 2, 422, 441);
            App.SelectedResultsIndex = REPLICATE_TOTAL;
            WaitForCondition(() => AbundancePointCount < 2500, LOAD_WAIT_MILLIS, @"Expecting the proteins of the total sample");
            TakeScreenshot(Abundance, 3, 422, 441);
        }

        private IUiWindow Abundance => FindSummary("Relative Abundance");
        private IUiWindow RetentionTimes => FindSummary("Retention Times - Replicate Comparison");

        // WinForms plots a protein without an area at zero, where its logarithmic axis does not show it
        private int AbundancePointCount => Abundance.GetGraphPanes().SelectMany(pane => pane.Curves).Sum(curve => curve.Y.Count(y => y > 0));

        private IUiWindow ComparisonGrid => FindWindow("FoldChangeGrid");
        private IUiWindow VolcanoPlot => FindWindow("FoldChangeVolcanoPlot");

        private int VolcanoPointCount => VolcanoPlot.GetGraphPanes().SelectMany(pane => pane.Curves).Sum(curve => curve.X.Count);

        // Group comparison: of the few proteins with peaks in enough replicates, then of every protein once missing peaks
        // count as zero
        private void CompareGroups()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Live Reports", "Group Comparisons", GROUP_COMPARISON_NAME)));
            WaitForCondition(() => Rows(ComparisonGrid).Length > 0, LOAD_WAIT_MILLIS, @"Expecting the fold changes");
            int rowCount = Rows(ComparisonGrid).Length;
            Assert.IsTrue(rowCount < App.Document.PeptideGroupCount);
            TakeScreenshot(ComparisonGrid, 4, 817, 453);
            int columnCount = Header(ComparisonGrid).Length;
            Completed(ComparisonGrid.ClickMenuItem("Reports", "log2fold change"));
            WaitForCondition(() => Header(ComparisonGrid).Length > columnCount, LOAD_WAIT_MILLIS, @"Expecting the additional columns");
            TakeScreenshot(ComparisonGrid, 5, 817, 453);

            Completed(ComparisonGrid.ClickButton("Volcano Plot"));
            WaitForCondition(() => VolcanoPointCount > 0, LOAD_WAIT_MILLIS, @"Expecting the volcano plot");
            int pointCount = VolcanoPointCount;
            TakeScreenshot(VolcanoPlot, 6, 1008, 453);

            var settings = Shown(() => ComparisonGrid.ClickButton("Settings"), "EditGroupComparisonDlg");
            Completed(settings.ClickButton("Advanced >>"));
            Completed(settings.SetValue("Use zero for missing peaks", true.ToString()));
            WaitForCondition(() => VolcanoPointCount > 2 * pointCount, LOAD_WAIT_MILLIS, @"Expecting a point for each protein");
            TakeScreenshot(settings, 7);
            Completed(settings.DismissWithCancelButton());
            Assert.IsTrue(App.Document.Settings.DataSettings.GroupComparisonDefs.Single(def => def.Name == GROUP_COMPARISON_NAME).UseZeroForMissingPeaks);
            Assert.IsTrue(Rows(ComparisonGrid).Length > rowCount);
            TakeScreenshot(VolcanoPlot, 8, 1008, 453);

            Completed(VolcanoPlot.DismissWithCancelButton());
            Completed(ComparisonGrid.ClickButton("Volcano Plot"));
            WaitForCondition(() => VolcanoPointCount > 2 * pointCount, LOAD_WAIT_MILLIS, @"Expecting the volcano plot again");
            TakeScreenshot(VolcanoPlot, 9, 500, 403);
        }

        // Showing the Exemplary Peak: where the peak with the best score would be in each replicate
        private void ShowExemplaryPeaks()
        {
            AssertPeptideSelected(PEPTIDE_WELL_IMPUTED);
            Completed(App.ClickMainMenuItem("View > Retention Times > Replicate Comparison"));
            TakeScreenshot(RetentionTimes, 10, 422, 440);
            Completed(ShowReplicateChromatogram(GetReplicateName(REPLICATE_TOTAL)).ClickMenuItem(null, "Exemplary Peak"));
            Assert.AreEqual(true, Settings.Default.ShowExemplaryPeakBounds);
            if (UiName != UI_WINFORMS)
            {
                // The replicate whose identification has the best score says so
                var chromatogram = ShowReplicateChromatogram(GetReplicateName(REPLICATE_ENRICHED));
                WaitForCondition(() => chromatogram.GetGraphPanes().First().Title.Contains("Exemplary Replicate"), LOAD_WAIT_MILLIS,
                    @"Expecting the exemplary replicate");
            }
            App.SelectedResultsIndex = REPLICATE_TOTAL;
            TakeScreenshot(App.MainWindow, 11, WINDOW_WIDTH, WINDOW_HEIGHT);

            SelectPeptide(PEPTIDE_MISALIGNED);
            App.SelectedResultsIndex = REPLICATE_MISALIGNED;
            Completed(App.ClickMainMenuItem("View > Auto-Zoom > Best Peak"));
            TakeScreenshot(App.MainWindow, 12, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // The regression which aligns the library's times to the replicate's, and how far from it the peptide is
        private void ReviewAlignment()
        {
            Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            IUiWindow Regression() => FindSummary("Score To Run");
            ClickRegressionMenuItem("Calculator > Library ExtracellularVesicalMagNet");
            ClickRegressionMenuItem("Regression Method > Loess");
            WaitForCondition(() => Regression().GetGraphPanes().Single().Curves.Any(curve => curve.X.Count > 1000), LOAD_WAIT_MILLIS,
                @"Expecting the regression");
            TakeScreenshot(Regression(), 13, 777, 593);
            string correlationTitle = Regression().GetGraphPanes().Single().YAxisTitle;
            ClickRegressionMenuItem("Plot > Residuals");
            WaitForCondition(() => Regression().GetGraphPanes().Single().YAxisTitle != correlationTitle, LOAD_WAIT_MILLIS, @"Expecting the residuals");
            TakeScreenshot(Regression(), 14, 777, 593);
            App.SelectedResultsIndex = REPLICATE_ENRICHED;
            WaitForCondition(() => Regression().GetGraphPanes().Single().YAxisTitle.Contains(GetReplicateName(REPLICATE_ENRICHED)), LOAD_WAIT_MILLIS,
                @"Expecting the regression of the enriched sample");
            // The graph of the replicate chosen comes to the front
            if (IsTakingScreenshots)
                Completed(App.ClickMainMenuItem(TreePath("View", "Retention Times", "Regression", "Score To Run")));
            TakeScreenshot(Regression(), 15, 777, 593);
            Completed(Regression().DismissWithCancelButton());
            SelectPeptide(PEPTIDE_WELL_IMPUTED);
            TakeScreenshot(App.MainWindow, 16, WINDOW_WIDTH, WINDOW_HEIGHT);
        }

        // Nothing is clicked while the graph is still calculating, which can take longer than one click waits for it
        private void ClickRegressionMenuItem(string menuPath)
        {
            WaitForCondition(() =>
            {
                try
                {
                    Completed(FindSummary("Score To Run").ClickMenuItem(null, menuPath));
                    return true;
                }
                catch (TimeoutException)
                {
                    return false;
                }
            }, LOAD_WAIT_MILLIS, @"Expecting the regression to be calculated");
        }

        // Imputing boundaries for missing peaks: every replicate then has a peak for the peptide
        private void ImputeMissingPeaks()
        {
            Assert.IsTrue(PeptideMissingPeakCount > 0);
            var document = App.Document;
            var peptideSettings = Opened(App.ClickMainMenuItem("Settings > Peptide Settings..."), "PeptideSettingsUI");
            Completed(peptideSettings.ClickButton("Prediction"));
            Completed(peptideSettings.SetValue("Missing peaks", true.ToString()));
            TakeScreenshot(peptideSettings, 17);
            peptideSettings.ClickButton("OK");
            WaitForCondition(() => !ReferenceEquals(document, App.Document) && App.Document.Settings.PeptideSettings.Imputation.ImputeMissingPeaks,
                LOAD_WAIT_MILLIS, @"Expecting the imputation settings to change");
            WaitForDocumentLoaded(LOAD_WAIT_MILLIS);
            WaitForCondition(() => PeptideMissingPeakCount == 0, LOAD_WAIT_MILLIS, @"Expecting the missing peaks to be imputed");
            WaitForCondition(() => VolcanoPointCount > 0, LOAD_WAIT_MILLIS, @"Expecting the volcano plot of the imputed peaks");
            TakeScreenshot(App.MainWindow, 18, WINDOW_WIDTH, WINDOW_HEIGHT);
            TakeScreenshot(VolcanoPlot, 19, 500, 403);
            TakeCoverScreenshot();
        }

        // The replicates in which the selected peptide has no peak
        private int PeptideMissingPeakCount
        {
            get
            {
                var nodePep = (PeptideDocNode)App.Document.FindNode(App.SelectedPath.GetPathTo((int)SrmDocument.Level.Molecules));
                return nodePep.TransitionGroups.First().Results.Count(results => results.All(chromInfo => chromInfo?.RetentionTime == null));
            }
        }
    }
}
