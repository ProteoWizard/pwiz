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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.SettingsUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Tests the "Use extraction settings from library" checkbox on the Full-Scan tab of the
    /// Transition Settings dialog, which disables the settings that the library is used instead of.
    /// </summary>
    [TestClass]
    public class LibraryExtractionSettingsTest : AbstractFunctionalTest
    {
        private const double PRODUCT_RES = 12345;

        [TestMethod]
        public void TestLibraryExtractionSettings()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            RunDlg<TransitionSettingsUI>(SkylineWindow.ShowTransitionSettingsUI, transitionSettingsUI =>
            {
                transitionSettingsUI.SelectedTab = TransitionSettingsUI.TABS.FullScan;
                transitionSettingsUI.PrecursorIsotopesCurrent = FullScanPrecursorIsotopes.None;
                transitionSettingsUI.AcquisitionMethod = FullScanAcquisitionMethod.PRM;
                transitionSettingsUI.ProductMassAnalyzer = FullScanMassAnalyzerType.tof;
                transitionSettingsUI.ProductRes = PRODUCT_RES;
                transitionSettingsUI.UseSelectiveExtraction = true;
                Assert.IsFalse(transitionSettingsUI.UseLibraryExtractionParameters);
                VerifyEnabled(transitionSettingsUI, false, true);

                transitionSettingsUI.UseLibraryExtractionParameters = true;
                VerifyEnabled(transitionSettingsUI, false, false);

                // MS1 filtering can still be turned on, and adds precursors to the ion types as it always does
                Assert.IsFalse(HasPrecursorIonType(transitionSettingsUI));
                transitionSettingsUI.PrecursorIsotopesCurrent = FullScanPrecursorIsotopes.Count;
                VerifyEnabled(transitionSettingsUI, false, false);
                Assert.IsTrue(HasPrecursorIonType(transitionSettingsUI));
                Assert.AreEqual(FullScanMassAnalyzerType.tof, transitionSettingsUI.PrecursorMassAnalyzer);
                transitionSettingsUI.OkDialog();
            });
            var fullScan = SkylineWindow.Document.Settings.TransitionSettings.FullScan;
            Assert.IsTrue(fullScan.UseLibraryExtractionParameters);
            Assert.IsTrue(fullScan.UseSelectiveExtraction);
            Assert.AreEqual(PRODUCT_RES, fullScan.ProductRes);

            // Unchecking it brings back the settings that were there before
            RunDlg<TransitionSettingsUI>(SkylineWindow.ShowTransitionSettingsUI, transitionSettingsUI =>
            {
                transitionSettingsUI.SelectedTab = TransitionSettingsUI.TABS.FullScan;
                Assert.IsTrue(transitionSettingsUI.UseLibraryExtractionParameters);
                VerifyEnabled(transitionSettingsUI, false, false);
                transitionSettingsUI.UseLibraryExtractionParameters = false;
                VerifyEnabled(transitionSettingsUI, true, true);
                transitionSettingsUI.OkDialog();
            });
            Assert.AreEqual(fullScan.ChangeUseLibraryExtractionParameters(false),
                SkylineWindow.Document.Settings.TransitionSettings.FullScan);
        }

        private static bool HasPrecursorIonType(TransitionSettingsUI transitionSettingsUI)
        {
            return TransitionFilter.ParseTypes(transitionSettingsUI.FragmentTypes, new IonType[0]).Contains(IonType.precursor);
        }

        private static void VerifyEnabled(TransitionSettingsUI transitionSettingsUI, bool precursorAnalyzer, bool productAnalyzer)
        {
            Assert.AreEqual(precursorAnalyzer, transitionSettingsUI.ComboPrecursorAnalyzerType.Enabled);
            Assert.AreEqual(productAnalyzer, transitionSettingsUI.ComboProductAnalyzerType.Enabled);
            Assert.AreEqual(precursorAnalyzer || productAnalyzer, transitionSettingsUI.CbHighSelectivity.Enabled);
        }
    }
}
