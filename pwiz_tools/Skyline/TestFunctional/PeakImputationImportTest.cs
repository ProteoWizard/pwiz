/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2025 University of Washington - Seattle, WA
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
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Common.DataBinding;
using pwiz.CommonMsData;
using pwiz.Skyline.Controls.Databinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.SettingsUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    [TestClass]
    public class PeakImputationImportTest : AbstractFunctionalTest
    {
        [TestMethod]
        public void TestPeakImputationImport()
        {
            TestFilesZip = @"TestFunctional\PeakImputationImportTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            RunUI(()=>SkylineWindow.OpenFile(TestFilesDir.GetTestPath("PeakImputationImportTest.sky")));
            RunDlg<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI, peptideSettingsUi =>
            {
                peptideSettingsUi.SelectedTab = PeptideSettingsUI.TABS.Prediction;
                peptideSettingsUi.AlignmentTarget = AlignmentTargetSpec.None;
                peptideSettingsUi.MaxRtShift = 0.1;
                peptideSettingsUi.OkDialog();
            });
            ImportResultsFiles(GetDataFilePaths());
            AssertOriginalPeaks(SkylineWindow.Document.MoleculeTransitionGroups.First(), true, true, false);
            RunDlg<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI, peptideSettingsUi =>
            {
                peptideSettingsUi.SelectedTab = PeptideSettingsUI.TABS.Prediction;
                peptideSettingsUi.AlignmentTarget = AlignmentTargetSpec.None;
                peptideSettingsUi.MaxPeakWidthVariation = 0.1;
                peptideSettingsUi.OkDialog();
            });
            AssertOriginalPeaks(SkylineWindow.Document.MoleculeTransitionGroups.First(), false, true, false);
            RunDlg<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI, peptideSettingsUi =>
            {
                peptideSettingsUi.SelectedTab = PeptideSettingsUI.TABS.Prediction;
                peptideSettingsUi.AlignmentTarget = AlignmentTargetSpec.None;
                peptideSettingsUi.MaxRtShift = null;
                peptideSettingsUi.MaxPeakWidthVariation = null;
                peptideSettingsUi.OkDialog();
            });
            AssertOriginalPeaks(SkylineWindow.Document.MoleculeTransitionGroups.First(), true, true, true);

            // Impute again so that the Peak Imputation forms have imputed peaks to show
            RunDlg<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI, peptideSettingsUi =>
            {
                peptideSettingsUi.SelectedTab = PeptideSettingsUI.TABS.Prediction;
                peptideSettingsUi.AlignmentTarget = AlignmentTargetSpec.None;
                peptideSettingsUi.MaxRtShift = 0.1;
                peptideSettingsUi.OkDialog();
            });
            AssertOriginalPeaks(SkylineWindow.Document.MoleculeTransitionGroups.First(), true, true, false);
            RunUI(SkylineWindow.ShowPeakImputationForm);
            var form = WaitForOpenForm<PeakImputationForm>();
            VerifyMoleculeRows(form);
            VerifyReplicateRows(form);
            VerifySettingsInForm(form);
            OkDialog(form, form.Close);
        }

        /// <summary>
        /// Uses the buttons on the Peak Imputation form, showing one row per molecule in the whole document,
        /// to switch a molecule between its picked peaks and automatic imputation.
        /// </summary>
        private void VerifyMoleculeRows(PeakImputationForm form)
        {
            RunUI(() =>
            {
                form.DocumentWide = true;
                form.ShowReplicates = false;
            });
            var rows = GetRows<MoleculePeakImputation>(form);
            var document = SkylineWindow.Document;
            Assert.AreEqual(document.Molecules.Count(molecule => molecule.HasResults), rows.Count);
            int fileCount = document.MeasuredResults.Chromatograms.Sum(chromSet => chromSet.MSDataFileInfos.Count);
            foreach (var row in rows)
            {
                Assert.AreEqual(fileCount, row.PickedPeakCount + row.ImputedPeakCount + row.UserSetPeakCount + row.MissingPeakCount);
            }
            var peakCounts = CallUI(() => form.PeakCounts);
            Assert.AreEqual(rows.Sum(row => row.PickedPeakCount), peakCounts[0]);
            Assert.AreEqual(rows.Sum(row => row.ImputedPeakCount), peakCounts[1]);
            Assert.AreEqual(rows.Sum(row => row.UnacceptablePickedPeakCount), peakCounts[4]);

            // A maximum retention time shift imputes some of the peaks
            int rowIndex = rows.FindIndex(row => row.ImputedPeakCount > 0);
            Assert.IsTrue(rowIndex >= 0);
            var peptidePath = rows[rowIndex].Peptide.IdentityPath;
            var imputedRow = rows[rowIndex];
            int imputedCount = imputedRow.ImputedPeakCount;
            Assert.AreEqual(imputedCount, imputedRow.UnacceptablePickedPeakCount);

            SelectRow(form, rowIndex);
            RunUI(() => form.UsePickedPeaksButton.PerformClick());
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            var pickedRow = GetRow(form, peptidePath);
            Assert.AreEqual(0, pickedRow.ImputedPeakCount);
            Assert.AreEqual(imputedRow.PickedPeakCount + imputedCount, pickedRow.PickedPeakCount);
            Assert.AreEqual(imputedCount, pickedRow.UnacceptablePickedPeakCount);

            // Automatic imputation puts back the imputed peaks
            document = SkylineWindow.Document;
            SelectRow(form, GetRows<MoleculePeakImputation>(form).FindIndex(row => Equals(row.Peptide.IdentityPath, peptidePath)));
            RunUI(() => form.UseAutomaticButton.PerformClick());
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            Assert.AreEqual(imputedCount, GetRow(form, peptidePath).ImputedPeakCount);

            RunUI(SkylineWindow.Undo);
            Assert.AreEqual(0, GetRow(form, peptidePath).ImputedPeakCount);
            RunUI(SkylineWindow.Redo);
            Assert.AreEqual(imputedCount, GetRow(form, peptidePath).ImputedPeakCount);
        }

        /// <summary>
        /// Uses the Peak Imputation form, showing one row per replicate of the molecule selected in the
        /// Targets tree, the Exemplary column, and Edit > Integration > Impute Peak to All, to impute the
        /// peaks of a molecule from a replicate chosen by the user.
        /// </summary>
        private void VerifyReplicateRows(PeakImputationForm form)
        {
            var document = SkylineWindow.Document;
            var peptidePath = document.GetPathTo((int)SrmDocument.Level.Molecules,
                document.Molecules.ToList().FindIndex(molecule => molecule.HasResults));
            RunUI(() =>
            {
                SkylineWindow.SelectedPath = peptidePath;
                form.DocumentWide = false;
                form.ShowReplicates = true;
            });
            var rows = GetRows<PeakImputationResult>(form);
            int fileCount = document.MeasuredResults.Chromatograms.Sum(chromSet => chromSet.MSDataFileInfos.Count);
            Assert.AreEqual(fileCount, rows.Count);

            // Impute every other replicate from a replicate which is not the exemplary one
            int sourceIndex = rows.FindIndex(row => !row.Exemplary && row.CurrentPeak != null);
            Assert.IsTrue(sourceIndex >= 0);
            var sourcePeak = rows[sourceIndex].CurrentPeak;
            SelectRow(form, sourceIndex);
            RunUI(form.ImputeFromCurrentRow);
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            VerifyImputedFromFile(SkylineWindow.Document, peptidePath, rows[sourceIndex].GetReplicatePeakImputation());
            rows = GetRows<PeakImputationResult>(form);
            Assert.AreEqual(sourcePeak.StartTime, rows[sourceIndex].CurrentPeak.StartTime);
            Assert.AreEqual(sourcePeak.EndTime, rows[sourceIndex].CurrentPeak.EndTime);
            Assert.IsFalse(rows.Any(row => row.GetReplicatePeakImputation().Status == PeakImputationStatus.imputed));

            // Going back to automatic imputation for the selected replicates
            document = SkylineWindow.Document;
            RunUI(() => form.DataGridView.SelectAll());
            RunUI(() => form.UseAutomaticButton.PerformClick());
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            rows = GetRows<PeakImputationResult>(form);
            Assert.IsFalse(rows.Any(row => row.GetReplicatePeakImputation().Status == PeakImputationStatus.user_set));

            // Checking Exemplary in the grid does the same thing as Impute From This Replicate
            sourceIndex = rows.FindIndex(row => !row.Exemplary && row.CurrentPeak != null);
            Assert.IsTrue(sourceIndex >= 0);
            var exemplarySource = rows[sourceIndex].GetReplicatePeakImputation();
            document = SkylineWindow.Document;
            RunUI(() =>
            {
                var colExemplary = form.DataboundGridControl.FindColumn(
                    PropertyPath.Root.Property(nameof(PeakImputationResult.Exemplary)));
                Assert.IsNotNull(colExemplary);
                form.DataGridView.CurrentCell = form.DataGridView.Rows[sourceIndex].Cells[colExemplary.Index];
                var checkBoxCell = form.DataGridView.CurrentCell as DataGridViewCheckBoxCell;
                Assert.IsNotNull(checkBoxCell);
                form.DataGridView.BeginEdit(false);
                checkBoxCell.Value = true;
                Assert.IsTrue(form.DataGridView.EndEdit());
            });
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            VerifyImputedFromFile(SkylineWindow.Document, peptidePath, exemplarySource);
            rows = GetRows<PeakImputationResult>(form);
            Assert.IsTrue(rows[sourceIndex].Exemplary);

            // Edit > Integration > Impute Peak to All does the same thing from the selected replicate
            document = SkylineWindow.Document;
            RunUI(() => form.DataGridView.SelectAll());
            RunUI(() => form.UseAutomaticButton.PerformClick());
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            rows = GetRows<PeakImputationResult>(form);
            document = SkylineWindow.Document;
            var sourceFile = rows[sourceIndex].GetReplicatePeakImputation();
            RunUI(() => SkylineWindow.SelectedResultsIndex = sourceFile.ReplicateIndex);
            WaitForGraphs();
            RunUI(SkylineWindow.EditMenu.ImputePeakBoundaries);
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            VerifyImputedFromFile(SkylineWindow.Document, peptidePath, sourceFile);
        }

        /// <summary>
        /// Changes the peak imputation settings from the Peak Imputation form, which imputes the
        /// document again just as changing them in Peptide Settings does.
        /// </summary>
        private void VerifySettingsInForm(PeakImputationForm form)
        {
            RunUI(() => form.ShowReplicates = false);
            GetRows<MoleculePeakImputation>(form);
            Assert.AreEqual(0.1, CallUI(() => form.MaxRtShift));
            RunUI(() => form.MaxRtShift = null);
            Assert.IsNull(SkylineWindow.Document.Settings.PeptideSettings.Imputation.MaxRtShift);
            var rows = GetRows<MoleculePeakImputation>(form);
            Assert.IsTrue(rows.All(row => row.UnacceptablePickedPeakCount == 0));

            RunUI(() => form.MaxRtShift = 0.1);
            Assert.AreEqual(0.1, SkylineWindow.Document.Settings.PeptideSettings.Imputation.MaxRtShift);
            rows = GetRows<MoleculePeakImputation>(form);
            Assert.IsTrue(rows.Any(row => row.UnacceptablePickedPeakCount > 0));
            Assert.AreEqual(AlignmentTargetSpec.None, CallUI(() => form.AlignmentTarget));
        }

        /// <summary>
        /// Verifies that the peaks in every data file other than the source are the source peak aligned
        /// to that data file, and set by the user.
        /// </summary>
        private static void VerifyImputedFromFile(SrmDocument document, IdentityPath peptidePath,
            ReplicatePeakImputation source)
        {
            var imputer = new PeakBoundaryImputer(document);
            var peptideDocNode = (PeptideDocNode)document.FindNode(peptidePath);
            foreach (var replicatePeak in ReplicatePeakImputation.GetReplicatePeakImputations(imputer, peptideDocNode))
            {
                if (replicatePeak.ReplicateIndex == source.ReplicateIndex && Equals(replicatePeak.FilePath, source.FilePath))
                {
                    continue;
                }

                var expected = imputer.AlignPeakBounds(source.CurrentPeak, source.FilePath, replicatePeak.FilePath);
                Assert.IsNotNull(expected);
                Assert.IsNotNull(replicatePeak.CurrentPeak);
                // Integration moves peak boundaries to the nearest chromatogram time point
                const double timePointTolerance = 0.05;
                Assert.AreEqual(expected.StartTime, replicatePeak.CurrentPeak.StartTime, timePointTolerance);
                Assert.AreEqual(expected.EndTime, replicatePeak.CurrentPeak.EndTime, timePointTolerance);
                foreach (var transitionGroup in peptideDocNode.TransitionGroups)
                {
                    foreach (var chromInfo in transitionGroup.GetSafeChromInfo(replicatePeak.ReplicateIndex)
                                 .Where(chromInfo => ReferenceEquals(chromInfo.FileId, replicatePeak.ChromFileInfo.FileId)))
                    {
                        Assert.AreEqual(UserSet.TRUE, chromInfo.UserSet);
                    }
                }
            }
        }

        private List<T> GetRows<T>(DataboundGridForm form)
        {
            WaitForConditionUI(() => form.IsComplete);
            return CallUI(() => form.BindingListSource.OfType<RowItem>().Select(rowItem => rowItem.Value).OfType<T>().ToList());
        }

        private MoleculePeakImputation GetRow(PeakImputationForm form, IdentityPath peptidePath)
        {
            return GetRows<MoleculePeakImputation>(form).Single(row => Equals(row.Peptide.IdentityPath, peptidePath));
        }

        private void SelectRow(DataboundGridForm form, int rowIndex)
        {
            RunUI(() =>
            {
                form.DataGridView.ClearSelection();
                form.DataGridView.CurrentCell = form.DataGridView.Rows[rowIndex].Cells[0];
            });
        }

        private IEnumerable<MsDataFileUri> GetDataFilePaths()
        {
            return new[]
            {
                "004_Phase2b_MSP-P01_TRX-TE-MSP-3001_A03.mzML",
                "045_Phase2b_MSP-P01_TRX-TE-MSP-3026_D05.mzML",
                "047_Phase2b_MSP-P01_TRX-TE-MSP-3028_D07.mzML"
            }.Select(fileName => new MsDataFilePath(TestFilesDir.GetTestPath(fileName)));
        }

        private void AssertOriginalPeaks(TransitionGroupDocNode transitionGroupDocNode, params bool[] expectedValues)
        {
            for (int i = 0; i < expectedValues.Length; i++)
            {
                var chromInfo = transitionGroupDocNode.Results[i][0];
                Assert.AreEqual(expectedValues[i], IsOriginalPeakBounds(chromInfo));
            }
        }

        private bool IsOriginalPeakBounds(TransitionGroupChromInfo transitionGroupChromInfo)
        {
            return Equals(transitionGroupChromInfo.StartRetentionTime,
                transitionGroupChromInfo.OriginalPeak?.StartTime) && Equals(transitionGroupChromInfo.EndRetentionTime,
                transitionGroupChromInfo.OriginalPeak?.EndTime);
        }
    }
}
