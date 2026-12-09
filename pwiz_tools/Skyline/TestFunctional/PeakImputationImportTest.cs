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
using pwiz.Common.PeakFinding;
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

            // Checking Exemplary chooses a peak the user adjusted as the exemplary peak, instead of the best scoring one
            sourceIndex = rows.FindIndex(row => !row.Exemplary && row.CurrentPeak != null);
            Assert.IsTrue(sourceIndex >= 0);
            var exemplarySource = rows[sourceIndex].GetReplicatePeakImputation();
            const double adjustment = 0.1;
            RunUI(() => SkylineWindow.ModifyDocument("Adjust peak", doc =>
            {
                var peptideDocNode = (PeptideDocNode)doc.FindNode(peptidePath);
                foreach (var transitionGroup in peptideDocNode.TransitionGroups)
                {
                    doc = doc.ChangePeak(new IdentityPath(peptidePath, transitionGroup.TransitionGroup),
                        exemplarySource.ChromatogramSet.Name, exemplarySource.FilePath, null,
                        exemplarySource.CurrentPeak.StartTime + adjustment, exemplarySource.CurrentPeak.EndTime + adjustment,
                        UserSet.TRUE, null, false);
                }
                return doc;
            }));
            rows = GetRows<PeakImputationResult>(form);
            var adjustedPeak = rows[sourceIndex].GetReplicatePeakImputation().CurrentPeak;
            Assert.AreEqual(PeakImputationStatus.user_set, rows[sourceIndex].GetReplicatePeakImputation().Status);
            Assert.IsFalse(rows[sourceIndex].Exemplary);

            SetExemplaryCell(form, sourceIndex, true);
            VerifyChosenExemplary(SkylineWindow.Document, peptidePath, exemplarySource, adjustedPeak);
            rows = GetRows<PeakImputationResult>(form);
            Assert.IsTrue(rows[sourceIndex].Exemplary);
            Assert.AreEqual(1, rows.Count(row => row.Exemplary));
            VerifyExemplarySaved(SkylineWindow.Document, peptidePath);

            // Automatic imputation keeps the chosen data file as the exemplary one
            document = SkylineWindow.Document;
            RunUI(() => form.DataGridView.SelectAll());
            RunUI(() => form.UseAutomaticButton.PerformClick());
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
            rows = GetRows<PeakImputationResult>(form);
            Assert.IsTrue(rows[sourceIndex].Exemplary);
            Assert.AreEqual(1, rows.Count(row => row.Exemplary));

            // Unchecking it goes back to the best scoring peak
            SetExemplaryCell(form, sourceIndex, false);
            rows = GetRows<PeakImputationResult>(form);
            Assert.IsFalse(rows[sourceIndex].Exemplary);
            Assert.IsFalse(((PeptideDocNode)SkylineWindow.Document.FindNode(peptidePath)).Results
                .SelectMany(chromInfos => chromInfos).Any(chromInfo => chromInfo.Exemplary));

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
        /// Verifies that the chosen exemplary data file is saved in the current format, and that it is
        /// left out when saving in the format of Skyline 26.1, which does not have it.
        /// </summary>
        private static void VerifyExemplarySaved(SrmDocument document, IdentityPath peptidePath)
        {
            // Identities are new in a copy that is read back, so find the molecule by its position
            int moleculeIndex = document.Molecules.ToList().FindIndex(molecule => ReferenceEquals(molecule.Id, peptidePath.Child));
            string expected = GetExemplaryFileIndexes(document, moleculeIndex);
            Assert.AreNotEqual(string.Empty, expected);
            string xml = null;
            var copy = AssertEx.RoundTrip(document, SkylineVersion.CURRENT, ref xml);
            AssertEx.ValidatesAgainstSchema(xml);
            Assert.AreEqual(expected, GetExemplaryFileIndexes(copy, moleculeIndex));

            string xmlOld = null;
            var copyOld = AssertEx.RoundTrip(document, SkylineVersion.V26_1, ref xmlOld);
            Assert.AreEqual(string.Empty, GetExemplaryFileIndexes(copyOld, moleculeIndex));
        }

        private static string GetExemplaryFileIndexes(SrmDocument document, int moleculeIndex)
        {
            var peptideDocNode = document.Molecules.ElementAt(moleculeIndex);
            return string.Join(@",", peptideDocNode.Results.SelectMany((chromInfos, replicateIndex) =>
                chromInfos.Where(chromInfo => chromInfo.Exemplary).Select(chromInfo => replicateIndex)));
        }

        /// <summary>
        /// Checks or unchecks the Exemplary cell of a row in the grid, and waits for the document to change.
        /// </summary>
        private void SetExemplaryCell(PeakImputationForm form, int rowIndex, bool exemplary)
        {
            var document = SkylineWindow.Document;
            RunUI(() =>
            {
                var colExemplary = form.DataboundGridControl.FindColumn(
                    PropertyPath.Root.Property(nameof(PeakImputationResult.Exemplary)));
                Assert.IsNotNull(colExemplary);
                form.DataGridView.CurrentCell = form.DataGridView.Rows[rowIndex].Cells[colExemplary.Index];
                var checkBoxCell = form.DataGridView.CurrentCell as DataGridViewCheckBoxCell;
                Assert.IsNotNull(checkBoxCell);
                form.DataGridView.BeginEdit(false);
                checkBoxCell.Value = exemplary;
                Assert.IsTrue(form.DataGridView.EndEdit());
            });
            WaitForCondition(() => !ReferenceEquals(document, SkylineWindow.Document));
        }

        /// <summary>
        /// Verifies that the user chose the source data file as exemplary, that its peak stays where the
        /// user put it, and that the other data files are imputed from that peak.
        /// </summary>
        private static void VerifyChosenExemplary(SrmDocument document, IdentityPath peptidePath,
            ReplicatePeakImputation source, PeakBounds sourcePeak)
        {
            var imputer = new PeakBoundaryImputer(document);
            var peptideDocNode = (PeptideDocNode)document.FindNode(peptidePath);
            var exemplaryFiles = peptideDocNode.Results.SelectMany(chromInfos => chromInfos)
                .Where(chromInfo => chromInfo.Exemplary).ToList();
            Assert.AreEqual(1, exemplaryFiles.Count);
            Assert.AreSame(source.ChromFileInfo.FileId, exemplaryFiles[0].FileId);
            var exemplaryPeak = imputer.GetExemplaryPeak(peptideDocNode);
            Assert.AreEqual(source.FilePath.ToString(), exemplaryPeak.Source.FilePath);
            Assert.AreEqual(sourcePeak.StartTime, exemplaryPeak.Peak.StartTime, 0.001);
            Assert.AreEqual(sourcePeak.EndTime, exemplaryPeak.Peak.EndTime, 0.001);
            foreach (var replicatePeak in ReplicatePeakImputation.GetReplicatePeakImputations(imputer, peptideDocNode))
            {
                if (replicatePeak.ReplicateIndex == source.ReplicateIndex && Equals(replicatePeak.FilePath, source.FilePath))
                {
                    Assert.IsTrue(replicatePeak.SetByUser);
                    Assert.IsTrue(ReplicatePeakImputation.SamePeakBounds(sourcePeak, replicatePeak.CurrentPeak));
                    continue;
                }

                var expected = imputer.AlignPeakBounds(sourcePeak, source.FilePath, replicatePeak.FilePath);
                Assert.IsTrue(ReplicatePeakImputation.SamePeakBounds(expected, replicatePeak.ImputedPeak?.PeakBounds));
                Assert.IsFalse(replicatePeak.SetByUser);
                // Integration moves peak boundaries to the nearest chromatogram time point
                const double timePointTolerance = 0.05;
                Assert.AreEqual(replicatePeak.AutomaticPeak.StartTime, replicatePeak.CurrentPeak.StartTime, timePointTolerance);
                Assert.AreEqual(replicatePeak.AutomaticPeak.EndTime, replicatePeak.CurrentPeak.EndTime, timePointTolerance);
            }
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
