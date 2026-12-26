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

using pwiz.Skyline.Model;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// A tutorial walked through <see cref="ISkylineApp"/>: finding its windows, expecting a gesture to open
    /// one or to finish, and reading grids as a user copies them.
    /// </summary>
    public abstract class AbstractTutorialAppTest : AbstractSkylineAppTest
    {
        // The Avalonia project's folder beside the Skyline folder, whose Documentation folder mirrors Skyline's
        public const string AVALONIA_PROJECT_FOLDER = @"SkylineAvalonia";

        // The Document Grid's title names its report, so it is found again each time it is used
        protected IUiWindow DocumentGrid => FindWindow("DocumentGridForm");

        /// <summary>The tutorial's folder under Documentation\Tutorials, the CoverShotName of its WinForms test.</summary>
        protected string TutorialName { get; set; }

        /// <summary>
        /// True when <see cref="TakeScreenshot"/> saves screenshots: in Auto-Screenshot mode, for any user interface
        /// but WinForms, whose tutorial tests take their own.
        /// </summary>
        protected bool IsTakingScreenshots => IsAutoScreenshotMode && UiName != UI_WINFORMS;

        /// <summary>
        /// In Auto-Screenshot mode, saves <paramref name="window"/> as screenshot <paramref name="number"/> of the
        /// tutorial, in pwiz_tools\SkylineAvalonia\Documentation\Tutorials\{TutorialName}\{language}, laid out as
        /// pwiz_tools\Skyline\Documentation is. The number is the one the tutorial gives the same step, so the image
        /// can be compared with the WinForms one. A WinForms run saves nothing: the tutorial's own test takes those
        /// screenshots.
        /// </summary>
        protected void TakeScreenshot(IUiWindow window, int number)
        {
            TakeScreenshot(window, number, null);
        }

        /// <summary>
        /// As <see cref="TakeScreenshot(IUiWindow, int)"/>, with <paramref name="window"/> laid out at the size of the
        /// WinForms screenshot, whatever the size it is shown at, as a graph the WinForms test sizes with a layout it
        /// restores.
        /// </summary>
        protected void TakeScreenshot(IUiWindow window, int number, int width, int height)
        {
            TakeScreenshot(window, number, new Size(width, height));
        }

        /// <summary>
        /// As <see cref="TakeScreenshot(IUiWindow, int, int, int)"/> for windows WinForms Skyline shows side by side, as
        /// a graph for each replicate: each is laid out at its share of <paramref name="width"/>, and the screenshot
        /// shows them left to right. Each image is taken when <paramref name="showWindow"/> has shown its window.
        /// </summary>
        protected void TakeScreenshot<T>(IList<T> items, Func<T, IUiWindow> showWindow, int number, int width, int height)
        {
            if (!IsTakingScreenshots)
                return;
            int left = 0;
            var images = new List<byte[]>();
            for (int i = 0; i < items.Count; i++)
            {
                int right = width * (i + 1) / items.Count;
                images.Add(showWindow(items[i]).GetImage(right - left, height));
                left = right;
            }
            SaveScreenshot(number, PngComposer.SideBySide(images));
        }

        /// <summary>
        /// As <see cref="TakeScreenshot{T}(IList{T}, Func{T, IUiWindow}, int, int, int)"/> for windows WinForms Skyline
        /// tiles in <paramref name="rowCount"/> rows: the windows fill the rows in order, each row with its share
        /// of them and of <paramref name="height"/>.
        /// </summary>
        protected void TakeScreenshot<T>(IList<T> items, Func<T, IUiWindow> showWindow, int number, int width, int height, int rowCount)
        {
            if (!IsTakingScreenshots)
                return;
            int perRow = (items.Count + rowCount - 1) / rowCount;
            var rows = new List<byte[]>();
            for (int row = 0; row * perRow < items.Count; row++)
            {
                var rowItems = items.Skip(row * perRow).Take(perRow).ToList();
                int rowHeight = height * (row + 1) / rowCount - height * row / rowCount;
                int left = 0;
                var images = new List<byte[]>();
                for (int i = 0; i < rowItems.Count; i++)
                {
                    int right = width * (i + 1) / perRow;
                    images.Add(showWindow(rowItems[i]).GetImage(right - left, rowHeight));
                    left = right;
                }
                rows.Add(PngComposer.SideBySide(images));
            }
            SaveScreenshot(number, PngComposer.Stacked(rows));
        }

        /// <summary>
        /// As <see cref="TakeScreenshot(IUiWindow, int, int, int)"/>, with the drop-down menu of
        /// <paramref name="control"/> open over the window and the item at <paramref name="menuPath"/> under the
        /// mouse, as a tutorial shows a menu it tells the reader to open. A width of 0 leaves the window the size it
        /// shows at.
        /// </summary>
        protected void TakeMenuScreenshot(IUiWindow window, string control, string menuPath, int number, int width = 0, int height = 0)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, window.GetImageWithMenu(control, menuPath, width, height));
        }

        /// <summary>
        /// As <see cref="TakeMenuScreenshot"/> with the window the size it shows at, clipped to its top left
        /// corner, <paramref name="width"/> by <paramref name="height"/> pixels, as a WinForms screenshot of a
        /// list a tool bar button drops down.
        /// </summary>
        protected void TakeTopLeftMenuScreenshot(IUiWindow window, string control, string menuPath, int number, int width, int height)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, PngComposer.TopLeft(window.GetImageWithMenu(control, menuPath, 0, 0), width, height));
        }

        /// <summary>
        /// In Auto-Screenshot mode, saves one control of <paramref name="window"/> as screenshot
        /// <paramref name="number"/>, as a tutorial shows a button in the middle of its text.
        /// </summary>
        protected void TakeControlScreenshot(IUiWindow window, string controlId, int number)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, window.GetControlImage(controlId));
        }

        /// <summary>
        /// In Auto-Screenshot mode, saves the data tip of a target in the Targets tree as screenshot
        /// <paramref name="number"/>.
        /// </summary>
        protected void TakeTargetTipScreenshot(IdentityPath path, int number)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, App.OpenWindows.First(window => window.FormId.StartsWith(@"SequenceTreeForm")).GetTargetTipImage(path));
        }

        /// <summary>
        /// As <see cref="TakeScreenshot(IUiWindow, int)"/>, clipped to the window's bottom right corner,
        /// <paramref name="width"/> by <paramref name="height"/> pixels, as a WinForms screenshot of the status bar's counts.
        /// </summary>
        protected void TakeCornerScreenshot(IUiWindow window, int number, int width, int height)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, PngComposer.BottomRight(window.GetImage(), width, height));
        }

        /// <summary>
        /// As <see cref="TakeScreenshot(IUiWindow, int)"/>, clipped to the window's top left corner, as a WinForms
        /// screenshot of the first rows of the Targets tree.
        /// </summary>
        protected void TakeTopLeftScreenshot(IUiWindow window, int number, int width, int height)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, PngComposer.TopLeft(window.GetImage(), width, height));
        }

        /// <summary>
        /// As <see cref="TakeScreenshot(IUiWindow, int, int, int)"/>, clipped to the first <paramref name="stripHeight"/>
        /// pixels from the top, as a WinForms screenshot of a grid's tool bar alone.
        /// </summary>
        protected void TakeTopStripScreenshot(IUiWindow window, int number, int width, int height, int stripHeight)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, PngComposer.TopLeft(window.GetImage(width, height), width, stripHeight));
        }

        private void TakeScreenshot(IUiWindow window, int number, Size? size)
        {
            if (!IsTakingScreenshots)
                return;
            SaveScreenshot(number, size.HasValue ? window.GetImage(size.Value.Width, size.Value.Height) : window.GetImage());
        }

        private const int COVER_WIDTH = 1200, COVER_HEIGHT = 800;

        /// <summary>
        /// In Auto-Screenshot mode, saves the main window, laid out at the size of a tutorial's cover, as the
        /// tutorial's cover.png.
        /// </summary>
        protected void TakeCoverScreenshot()
        {
            if (!IsTakingScreenshots)
                return;
            var mainWindow = App.OpenWindows.First(window => window.FormId.StartsWith(@"SkylineWindow"));
            SaveImage(@"cover.png", mainWindow.GetImage(COVER_WIDTH, COVER_HEIGHT));
        }

        private void SaveScreenshot(int number, byte[] png)
        {
            SaveImage(@"s-" + number.ToString(@"D2", CultureInfo.InvariantCulture) + @".png", png);
        }

        private void SaveImage(string fileName, byte[] png)
        {
            Assert.IsNotNull(TutorialName, @"Set TutorialName to take screenshots");
            string folder = Path.GetFullPath(TestContext.GetProjectDirectory(Path.Combine(@"..", AVALONIA_PROJECT_FOLDER,
                @"Documentation", @"Tutorials", TutorialName, GetFolderNameForLanguage(CultureInfo.CurrentCulture))));
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, fileName), png);
        }

        protected IUiWindow FindWindow(string typeName)
        {
            var windows = App.OpenWindows.Where(window => window.FormId.StartsWith(typeName + ":")).ToList();
            Assert.AreEqual(1, windows.Count, @"Expecting one {0} among {1}", typeName,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            return windows[0];
        }

        protected IUiWindow Opened(ActionResult result, string typeName)
        {
            Assert.IsFalse(result.Completed, @"Expecting {0} to open: {1}", typeName, result.Message);
            Assert.IsTrue(result.FormId.StartsWith(typeName), result.FormId);
            return App.GetWindow(result.FormId);
        }

        /// <summary>
        /// The form a gesture leads to when it closes its own form: the gesture may be over before the next form shows.
        /// </summary>
        protected IUiWindow OpenedNext(ActionResult result, string typeName)
        {
            if (!result.Completed)
                return Opened(result, typeName);
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId.StartsWith(typeName + ":")),
                message: @"Expecting " + typeName + @" to open");
            return FindWindow(typeName);
        }

        /// <summary>
        /// The one window of type <paramref name="typeName"/> that <paramref name="gesture"/> shows, whether the
        /// gesture waits for it, as for a dialog, or shows it beside its owner and finishes. A docked panel
        /// may show in a floating window of its own, which is not the one looked for.
        /// </summary>
        protected IUiWindow Shown(Func<ActionResult> gesture, string typeName)
        {
            var before = App.OpenWindows.Select(window => window.FormId).ToList();
            var result = gesture();
            if (!result.Completed)
                return Opened(result, typeName);
            var shown = App.OpenWindows.Where(window => !before.Contains(window.FormId) &&
                                                        window.FormId.StartsWith(typeName + ":")).ToList();
            Assert.AreEqual(1, shown.Count, @"Expecting {0} to show among {1}", typeName,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            return shown[0];
        }

        protected static void Completed(ActionResult result)
        {
            Assert.IsTrue(result.Completed, @"{0} is in the way: {1}", result.FormId, result.Message);
        }

        /// <summary>
        /// Clicks a tool bar button that stays pressed, when it is not already as <paramref name="pressed"/> says.
        /// </summary>
        protected static void SetPressed(IUiWindow window, string button, bool pressed)
        {
            if (window.GetValue(button) != pressed.ToString())
                Completed(window.ClickButton(button));
        }

        private static string ControlText(ControlInfo control) =>
            // Without the access key marker, an ampersand in WinForms and an underscore in Avalonia
            (control.Path?.Text ?? string.Empty).Replace(@"&", string.Empty).Replace(@"_", string.Empty).TrimEnd(':');

        protected static bool HasControl(IUiWindow window, string text) =>
            window.GetControls().Any(control => ControlText(control) == text);

        protected static bool IsEnabled(IUiWindow window, string text) =>
            window.GetControls().Any(control => ControlText(control) == text && control.Enabled);

        /// <summary>
        /// Which page of a wizard shows: WinForms Skyline lists the page as one control named by the page's title, and
        /// Avalonia Skyline lists the page's own controls, so there a control only that page has shows it.
        /// </summary>
        protected bool IsOnPage(IUiWindow wizard, string title, string avaloniaControl) =>
            HasControl(wizard, UiName == UI_WINFORMS ? title : avaloniaControl);

        /// <summary>Whether the numbers in <paramref name="text"/> are these, in this order.</summary>
        protected static bool HasCounts(string text, params int[] counts)
        {
            var numbers = Regex.Matches(text, @"\d+").Cast<Match>().Select(match => match.Value).ToArray();
            return numbers.SequenceEqual(counts.Select(count => count.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>
        /// Selects a replicate and shows its chromatograms. WinForms shows a graph for each replicate once the
        /// document has results; Avalonia's View menu also brings forward the graph of the replicate chosen.
        /// </summary>
        protected IUiWindow ShowReplicateChromatogram(string replicateName)
        {
            App.SelectedResultsIndex = App.Document.Settings.MeasuredResults.Chromatograms.ToList()
                .FindIndex(chromatograms => chromatograms.Name == replicateName);
            if (UiName != UI_WINFORMS)
                Completed(App.ClickMainMenuItem("View > Chromatogram"));
            string formId = "GraphChromatogram:" + replicateName;
            WaitForCondition(() => App.OpenWindows.Any(window => window.FormId == formId), message: @"Expecting " + formId);
            return App.GetWindow(formId);
        }

        /// <summary>A path to a file of the tutorial's data that is kept from one run of the test to the next.</summary>
        protected string GetPersistentPath(string relativePath)
        {
            return Path.Combine(TestFilesDirs[0].PersistentFilesDir, relativePath);
        }

        protected static string TabSeparate(params string[] values)
        {
            return string.Join(TextUtil.SEPARATOR_TSV.ToString(), values);
        }

        protected static string TreePath(params string[] texts)
        {
            return string.Join(@" > ", texts);
        }

        // A grid's text as Copy All gives it: when replicates are pivoted, a band of lines above a blank one
        // names the replicate of each column, and the column captions follow the blank line
        protected static string[][] Lines(IUiWindow window, string gridId)
        {
            var lines = window.GetGridText(gridId).Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
                lines.RemoveAt(lines.Count - 1);
            int blankLine = lines.IndexOf(string.Empty);
            return lines.Skip(blankLine + 1).Select(line => line.Split('\t')).ToArray();
        }

        protected static string[] Header(IUiWindow window, string gridId = null)
        {
            return Lines(window, gridId)[0];
        }

        protected static string[][] Rows(IUiWindow window, string gridId = null)
        {
            return Lines(window, gridId).Skip(1).ToArray();
        }

        protected void AssertPeptideSelected(string expectedSequence)
        {
            var selectedPath = App.SelectedPath;
            Assert.IsInstanceOfType(selectedPath.Child, typeof(pwiz.Skyline.Model.Peptide), selectedPath.ToString());
            Assert.AreEqual(expectedSequence, ((pwiz.Skyline.Model.Peptide)selectedPath.Child).Sequence);
        }

        /// <summary>Selects the first target after the selected one whose text contains <paramref name="text"/>, with Edit > Find.</summary>
        protected void FindTarget(string text)
        {
            var find = Shown(() => App.ClickMainMenuItem("Edit > Find..."), "FindNodeDlg");
            Completed(find.SetValue("Find what", text));
            Completed(find.ClickButton("Find Next"));
            Completed(find.DismissWithButton("Close"));
        }

        /// <summary>
        /// The transition of the selected molecule, in MS1 or in MS/MS, with the highest peak in the chosen replicate:
        /// the one a click on the top of the peak in a pane of the split chromatogram graph finds.
        /// </summary>
        protected IdentityPath MostIntenseTransition(bool precursors)
        {
            var moleculePath = App.SelectedPath.GetPathTo((int)SrmDocument.Level.Molecules);
            var molecule = (PeptideDocNode)App.Document.FindNode(moleculePath);
            int replicateIndex = App.SelectedResultsIndex;
            return (from transitionGroup in molecule.TransitionGroups
                from transition in transitionGroup.Transitions
                where transition.IsMs1 == precursors
                let chromInfo = transition.Results[replicateIndex].FirstOrDefault()
                where chromInfo != null
                orderby chromInfo.Height descending
                select new IdentityPath(new IdentityPath(moleculePath, transitionGroup.Id), transition.Id)).First();
        }

        /// <summary>The Full Scan graph, showing the scan nearest a time on a transition's chromatogram, as its title says.</summary>
        protected IUiWindow ShowFullScan(double time, IdentityPath transitionPath)
        {
            App.ShowFullScan(time, transitionPath);
            var fullScan = FindWindow("GraphFullScan");
            string title = string.Join(Environment.NewLine, fullScan.GetGraphPanes().Select(pane => pane.Title).Concat(fullScan.GetTexts()));
            var scanTime = Regex.Match(title, @"\(([\d.,]+) min\)");
            Assert.IsTrue(scanTime.Success, title);
            // The instrument takes a scan every second or two
            Assert.AreEqual(time, double.Parse(scanTime.Groups[1].Value, CultureInfo.CurrentCulture), 0.05, title);
            return fullScan;
        }

        /// <summary>
        /// The Peak Areas graph View > Peak Areas > Replicate Comparison shows, or brings forward when a document's
        /// layout has already shown it. It is told from the other summary graphs by the menu's own text in its title.
        /// </summary>
        protected IUiWindow ShowPeakAreaReplicateComparison()
        {
            const string peakAreas = "Peak Areas";
            const string replicateComparison = "Replicate Comparison";
            Completed(App.ClickMainMenuItem(TreePath("View", peakAreas, replicateComparison)));
            // The Peptide Comparison graph may be open too
            var windows = App.OpenWindows.Where(window => window.FormId.StartsWith("GraphSummary:") &&
                                                          window.FormId.Contains(peakAreas) &&
                                                          window.FormId.Contains(replicateComparison)).ToList();
            Assert.AreEqual(1, windows.Count, @"Expecting one {0} graph among {1}", peakAreas,
                string.Join(@", ", App.OpenWindows.Select(window => window.FormId)));
            return windows[0];
        }
    }
}
