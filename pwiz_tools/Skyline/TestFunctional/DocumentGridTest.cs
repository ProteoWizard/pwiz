/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2014 University of Washington - Seattle, WA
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

using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Controls.Editor;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.FileUI;
using pwiz.Skyline.Model;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Summary description for DocumentGridTest
    /// </summary>
    [TestClass]
    public class DocumentGridTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestDocumentGrid()
        {
            TestFilesZip = @"TestFunctional\DocumentGridTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            TestImportResults();
        }
        
        /// <summary>
        /// Tests that when importing results, the DocumentGrid and the LiveResults grid both update to show
        /// the correct number of rows.
        /// </summary>
        private void TestImportResults() 
        {
            RunUI(()=>SkylineWindow.OpenFile(TestFilesDir.GetTestPath("DocumentGridTest.sky")));
            var exportLiveReportDlg = ShowDialog<ExportLiveReportDlg>(SkylineWindow.ShowExportReportDialog);

            // Show a DocumentGridForm for the "PeptideReplicates" view.
            DocumentGridForm peptideReplicatesForm = null;
            var manageViewsForm = ShowDialog<ManageViewsForm>(exportLiveReportDlg.EditList);
            RunUI(() =>
            {
                manageViewsForm.ImportViews(TestFilesDir.GetTestPath("PeptideReplicates.skyr"));
            });
            OkDialog(manageViewsForm, manageViewsForm.Close);
            RunUI(() =>
            {
                exportLiveReportDlg.ReportName = "PeptideReplicates";
                Assert.IsNull(FindOpenForm<DocumentGridForm>());
                exportLiveReportDlg.ShowPreview();
                peptideReplicatesForm = FindOpenForm<DocumentGridForm>();
                Assert.IsNotNull(peptideReplicatesForm);
            });
            OkDialog(exportLiveReportDlg, exportLiveReportDlg.CancelClick);
            AssertRowCount(SkylineWindow.Document.MoleculeCount, peptideReplicatesForm);
            Assert.IsFalse(SkylineWindow.Document.Settings.HasResults);

            // Import one replicate
            using (new WaitDocumentChange())
            {
                var importResultsDlg = ShowDialog<ImportResultsDlg>(SkylineWindow.ImportResults);
                var openDataSourceDialog = ShowDialog<OpenDataSourceDialog>(importResultsDlg.OkDialog);
                RunUI(() => openDataSourceDialog.SelectFile(TestFilesDir.GetTestPath("Replicate1" + ExtensionTestContext.ExtMz5)));
                OkDialog(openDataSourceDialog, openDataSourceDialog.Open);
            }
            WaitForResultsImport();
            Assert.AreEqual(SkylineWindow.Document.MoleculeCount, peptideReplicatesForm.RowCount);

            // Now that we have one replicate in the document, we can show the Results Grid.  It should have one row
            var liveResultsGrid = ShowDialog<LiveResultsGrid>(() => SkylineWindow.ShowResultsGrid(true));
            WaitForConditionUI(() => liveResultsGrid.IsComplete);
            Assert.AreEqual(1, liveResultsGrid.RowCount);

            // Import a second replicate
            using (new WaitDocumentChange())
            {
                var importResultsDlg = ShowDialog<ImportResultsDlg>(SkylineWindow.ImportResults);
                var openDataSourceDialog = ShowDialog<OpenDataSourceDialog>(importResultsDlg.OkDialog);
                RunUI(() => openDataSourceDialog.SelectFile(TestFilesDir.GetTestPath("Replicate2" + ExtensionTestContext.ExtMz5)));
                OkDialog(openDataSourceDialog, openDataSourceDialog.Open);
            }
            WaitForResultsImport();
            Assert.AreEqual(2, SkylineWindow.Document.Settings.MeasuredResults.Chromatograms.Count);

            // The DocumentGrid which is showing "PeptideReplicates" should be showing the Cartesian product 
            // of peptides and replicates
            AssertRowCount(SkylineWindow.Document.PeptideCount * 2, peptideReplicatesForm);

            // The Results Grid should show the two replicates
            WaitForConditionUI(() => liveResultsGrid.IsComplete);
            Assert.AreEqual(2, liveResultsGrid.RowCount);

            VerifyRowSelection(peptideReplicatesForm);

            OkDialog(peptideReplicatesForm, peptideReplicatesForm.Close);
        }

        /// <summary>
        /// Verifies that the Actions menu uses the correct rows, and that opening it does not give the selected rows
        /// their own row objects, which is slow when there are many rows.
        /// </summary>
        private void VerifyRowSelection(DataboundGridForm databoundGridForm)
        {
            RunUI(() =>
            {
                var grid = databoundGridForm.DataGridView;
                var rowItems = databoundGridForm.BindingListSource.Cast<RowItem>().ToList();
                Assert.IsTrue(rowItems.Count > 3);

                grid.SelectAll();
                int unsharedRowCount = CountUnsharedRows(grid);
                Assert.IsTrue(unsharedRowCount < rowItems.Count);
                CollectionAssert.AreEqual(rowItems, grid.GetSelectedRowItems().ToList());
                using (var menu = new ContextMenuStrip())
                {
                    databoundGridForm.BindingListSource.ViewContext.RowActionsDropDownOpening(menu.Items);
                    Assert.IsTrue(menu.Items.OfType<ToolStripMenuItem>().Any(item => item.Enabled));
                }
                Assert.IsFalse(databoundGridForm.DataboundGridControl.IsEnableFillDown());
                Assert.AreEqual(unsharedRowCount, CountUnsharedRows(grid));

                // Rows are returned from top to bottom
                grid.ClearSelection();
                grid.Rows[2].Selected = true;
                grid.Rows[0].Selected = true;
                CollectionAssert.AreEqual(new[] { rowItems[0], rowItems[2] }, grid.GetSelectedRowItems().ToList());

                // When no rows are selected, the current row is used
                grid.ClearSelection();
                grid.CurrentCell = grid.Rows[1].Cells[grid.FirstDisplayedCell.ColumnIndex];
                CollectionAssert.AreEqual(new[] { rowItems[1] }, grid.GetSelectedRowItems().ToList());
            });
        }

        private static int CountUnsharedRows(DataGridView grid)
        {
            // The Index of a shared row is -1
            return Enumerable.Range(0, grid.RowCount).Count(i => grid.Rows.SharedRow(i).Index >= 0);
        }

        private void WaitForResultsImport()
        {
            WaitForConditionUI(() =>
            {
                SrmDocument document = SkylineWindow.DocumentUI;
                return document.Settings.HasResults && document.Settings.MeasuredResults.IsLoaded;
            });
        }

        private void AssertRowCount(int expectedRowCount, DataboundGridForm databoundGridForm)
        {
            if (!TryWaitForConditionUI(() =>databoundGridForm.IsComplete && (expectedRowCount == databoundGridForm.BindingListSource.Count)))
                Assert.AreEqual(expectedRowCount, databoundGridForm.BindingListSource.Count, "wrong row count in databoundGridForm");
        }
    }
}
