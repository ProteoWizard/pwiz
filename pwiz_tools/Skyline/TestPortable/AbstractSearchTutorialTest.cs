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

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.Ui;
using pwiz.SkylineTestPortable;

namespace TestPerf
{
    /// <summary>
    /// The steps through the Run Peptide Search wizard that the tutorials which search spectra share.
    /// </summary>
    public abstract class AbstractSearchTutorialTest : AbstractTutorialAppTest
    {
        protected const string WIZARD = "RunPeptideSearchDlg";
        protected const string NEXT = "Next >";
        protected const string RUN = "Run";
        protected const string FINISH = "Finish";
        protected const string LIST_BOX = "ListBox";
        protected const string MODIFICATIONS_LIST = "CheckedListBox";
        protected const string EDIT_MODIFICATIONS = "Edit modifications";
        protected const string OXIDATION_M = "Oxidation (M)";
        protected const string SUMMARY_END = "Click Finish to close this wizard.";
        protected const int LOAD_WAIT_MILLIS = 2 * 60 * 1000;
        protected const int SEARCH_WAIT_MILLIS = 60 * 60 * 1000;

        protected IUiWindow EditModifications(IUiWindow wizard, string menuItem)
        {
            // WinForms drops the button's menu down when the button is clicked
            if (UiName == UI_WINFORMS)
                Completed(wizard.ClickButton(EDIT_MODIFICATIONS));
            return Opened(wizard.ClickMenuItem(EDIT_MODIFICATIONS, menuItem), "EditListDlg");
        }

        protected void AddModification(IUiWindow editList, string name, int? screenshot)
        {
            var editMod = Opened(editList.ClickButton("Add..."), "EditStaticModDlg");
            // The name is that of a Unimod modification, which fills in the rest
            Completed(editMod.SetValue("Name", name));
            if (screenshot.HasValue)
                TakeScreenshot(editMod, screenshot.Value);
            Completed(editMod.DismissWithAcceptButton());
        }

        protected static string ToleranceUnit(IUiWindow wizard, int msLevel)
        {
            if (UiName != UI_WINFORMS)
                return string.Format("MS{0} tolerance unit", msLevel);
            return ListsOffering(wizard, "Da", "ppm").ElementAt(msLevel - 1);
        }

        // The wizard's drop-down lists with all of these options, for WinForms lists no label names
        protected static IEnumerable<string> ListsOffering(IUiWindow wizard, params string[] options)
        {
            return Enumerable.Range(0, wizard.GetControls().Count()).Select(i => string.Format("ComboBox[{0}]", i))
                .Where(comboBox => !options.Except(wizard.GetOptions(comboBox)).Any());
        }

        /// <summary>
        /// Clicks Next on the search settings page, to the page <see cref="AbstractTutorialAppTest.IsOnPage"/> tells by
        /// <paramref name="nextTitle"/> and <paramref name="nextControl"/>. The search engine is downloaded the first time a
        /// computer uses it.
        /// </summary>
        protected void LeaveSearchSettings(IUiWindow wizard, string nextTitle, string nextControl)
        {
            wizard.ClickButton(NEXT);
            WaitForCondition(() => IsOnPage(wizard, nextTitle, nextControl) || App.OpenWindows.Any(window => window.FormId.StartsWith(@"MultiButtonMsgDlg:")),
                message: @"Expecting " + nextTitle + @", or to be asked to download the search engine");
            if (!IsOnPage(wizard, nextTitle, nextControl))
                FindWindow("MultiButtonMsgDlg").DismissWithButton("Yes");
            WaitForCondition(() => IsOnPage(wizard, nextTitle, nextControl), LOAD_WAIT_MILLIS, @"Expecting " + nextTitle);
        }

        /// <summary>
        /// Runs the search the wizard is ready for, until the wizard closes as the import of the results starts. The
        /// first screenshot is of the run once its log contains <paramref name="progressText"/>, and the next of its summary.
        /// </summary>
        protected void RunSearch(IUiWindow wizard, string progressText, int screenshot)
        {
            wizard.ClickButton(RUN);
            // Back is available on the last page of settings, and then not until the run stops
            WaitForCondition(() => !IsEnabled(wizard, "< Back"), LOAD_WAIT_MILLIS, @"Expecting the run to start");
            if (IsTakingScreenshots)
            {
                WaitForCondition(() => GetLog(wizard).Contains(progressText), SEARCH_WAIT_MILLIS, @"Expecting the search to start");
                TakeScreenshot(wizard, screenshot);
            }
            WaitForCondition(() => IsEnabled(wizard, FINISH) || App.OpenWindows.Any(window => window.FormId.StartsWith(@"MessageDlg:")) ||
                                   IsEnabled(wizard, "< Back"),
                SEARCH_WAIT_MILLIS, @"Expecting the run to finish");
            string log = GetLog(wizard);
            Assert.IsTrue(IsEnabled(wizard, FINISH), log);
            StringAssert.Contains(log, SUMMARY_END);
            TakeScreenshot(wizard, screenshot + 1);
            // The import's progress window may be over it
            wizard.ClickButton(FINISH);
            WaitForCondition(() => App.OpenWindows.All(window => !window.FormId.StartsWith(WIZARD + ":")), message: @"Expecting the wizard to close");
        }

        protected static string GetLog(IUiWindow wizard) => wizard.GetValue(UiName == UI_WINFORMS ? "AutoScrollTextBox" : "txtSearchProgress") ?? string.Empty;
    }
}
