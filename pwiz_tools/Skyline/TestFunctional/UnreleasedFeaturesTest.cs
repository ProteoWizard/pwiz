/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.FileUI.PeptideSearch;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.DdaSearch;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.SettingsUI;
using pwiz.Skyline.ToolsUI;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// What a released build must not offer: Osprey Search, the Carafe source and Koina's FASTA
    /// option in Build Library, and Osprey as a search tool. Tests otherwise run with these
    /// showing, as a developer build does, so this one starts Skyline as a released build would.
    /// </summary>
    [TestClass]
    public class UnreleasedFeaturesTest : AbstractFunctionalTest
    {
        private const string OSPREY_SEARCH_MENU_ITEM = "ospreySearchMenuItem";

        [TestMethod]
        public void TestUnreleasedFeaturesHidden()
        {
            // Before Skyline starts: the main window removes the menu item as it is created
            Install.ShowUnreleasedFeaturesForTest = false;
            try
            {
                RunFunctionalTest();
            }
            finally
            {
                Install.ShowUnreleasedFeaturesForTest = null;
            }
        }

        protected override void DoTest()
        {
            RunUI(() =>
            {
                var menuItemNames = AllMenuItems(SkylineWindow.MainMenuStrip.Items).Select(item => item.Name).ToList();
                // The menus were read, so its absence means something
                Assert.IsTrue(menuItemNames.Contains(@"importPeptideSearchMenuItem"));
                Assert.IsFalse(menuItemNames.Contains(OSPREY_SEARCH_MENU_ITEM), @"Osprey Search is in the menus of a released build");
            });

            var peptideSettings = ShowDialog<PeptideSettingsUI>(SkylineWindow.ShowPeptideSettingsUI);
            var buildLibraryDlg = ShowDialog<BuildLibraryDlg>(peptideSettings.ShowBuildLibraryDlg);
            RunUI(() =>
            {
                Assert.IsFalse(buildLibraryDlg.IsCarafeSourceOffered);
                Assert.IsFalse(buildLibraryDlg.IsKoinaFastaOffered);
                // Koina itself stays, for the document's precursors
                Assert.IsTrue(buildLibraryDlg.PredictForDocument);
            });
            OkDialog(buildLibraryDlg, buildLibraryDlg.CancelDialog);
            OkDialog(peptideSettings, peptideSettings.CancelDialog);

            var editToolDlg = ShowDialog<EditSearchToolDlg>(() =>
            {
                using var dlg = new EditSearchToolDlg(new SearchTool[0]);
                dlg.ShowDialog(SkylineWindow);
            });
            RunUI(() =>
            {
                var toolNames = editToolDlg.ToolNames.ToList();
                Assert.IsTrue(toolNames.Contains(SearchToolType.Java.ToString()));
                Assert.IsFalse(toolNames.Contains(SearchToolType.Osprey.ToString()), @"Osprey is a search tool type in a released build");
            });
            OkDialog(editToolDlg, editToolDlg.CancelDialog);

            // Run Peptide Search offers its engines from this list
            var diaEngines = SearchSettingsControl.GetOfferedEngines(true);
            Assert.IsTrue(diaEngines.Contains(SearchEngine.DIANN));
            Assert.IsFalse(diaEngines.Contains(SearchEngine.Osprey), @"Osprey is a search engine of Run Peptide Search in a released build");
        }

        private static IEnumerable<ToolStripItem> AllMenuItems(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                yield return item;
                if (item is ToolStripMenuItem menuItem)
                {
                    foreach (var subItem in AllMenuItems(menuItem.DropDownItems))
                        yield return subItem;
                }
            }
        }
    }
}
