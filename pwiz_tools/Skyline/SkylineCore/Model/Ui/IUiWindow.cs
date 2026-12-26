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

using System.Collections.Generic;
using SkylineTool;

namespace pwiz.Skyline.Model.Ui
{
    /// <summary>
    /// A window or docked panel of a running Skyline, whichever user interface shows it, and what a user can
    /// do to it. A control is named by the text the user sees on it or beside it. An action that can leave a
    /// window open in the way, such as a click that shows a dialog, says so in the <see cref="ActionResult"/>
    /// it returns. Every member may be called from any thread.
    /// </summary>
    public interface IUiWindow
    {
        /// <summary>The id the JSON tool service knows the window by: its type, a colon and its title.</summary>
        string FormId { get; }

        /// <summary>What the JSON tool service tells of the window.</summary>
        FormInfo GetFormInfo();

        /// <summary>The controls the user can see and act on.</summary>
        ControlInfo[] GetControls();

        /// <summary>
        /// The window as the user sees it, as a PNG image, the way the JSON tool service's GetFormImage captures it.
        /// </summary>
        byte[] GetImage();

        /// <summary>
        /// The window as it shows at <paramref name="width"/> by <paramref name="height"/> pixels, as a PNG image, for a
        /// screenshot of a set size whatever the size it is shown at, which it keeps.
        /// </summary>
        byte[] GetImage(int width, int height);

        /// <summary>
        /// As <see cref="GetImage(int, int)"/>, with a menu of the window open over it, as it shows when the user has
        /// opened the drop-down menu of <paramref name="control"/> and points at the item at <paramref name="menuPath"/>:
        /// each submenu on the way to the item is open, and the item is highlighted. The image is as large as the
        /// window and its menus need, so it is larger than the window where a menu reaches past it. The menu is closed
        /// again, and nothing is clicked. A path that is the whole text of an item of the menu names that item, though
        /// the text has a '>' in it.
        /// </summary>
        byte[] GetImageWithMenu(string control, string menuPath, int width, int height);

        /// <summary>
        /// One control of the window alone, as a PNG image, as a tutorial shows a button it tells the reader to click.
        /// </summary>
        byte[] GetControlImage(string controlId);

        /// <summary>The data tip that shows when the mouse rests on a target, alone, as a PNG image. For the Targets tree.</summary>
        byte[] GetTargetTipImage(IdentityPath path);

        /// <summary>
        /// Drags a target of the Targets tree and drops it on another, which it then goes before, where the tree lets
        /// the user do so.
        /// </summary>
        ActionResult DragTarget(IdentityPath path, IdentityPath targetPath);

        /// <summary>
        /// Docks the panel along an edge of the main window, Left, Right, Top or Bottom, in a pane of its own, as
        /// a user does who drags the panel's caption to that edge.
        /// </summary>
        ActionResult DockAtEdge(string edge);

        /// <summary>
        /// Docks the panel in a pane of its own at a side, Left, Right, Top or Bottom, of the pane that shows another
        /// panel, sharing that pane's space with it, as a user does who drags the panel's caption onto that pane.
        /// </summary>
        ActionResult DockBeside(string otherFormId, string side);

        /// <summary>
        /// Zooms the window's graph to show retention times, or whatever its X axis shows, from <paramref name="xMin"/>
        /// to <paramref name="xMax"/>, as a user dragging across it does.
        /// </summary>
        ActionResult ZoomGraphX(double xMin, double xMax);

        /// <summary>
        /// Drags beneath the X axis of the window's graph from <paramref name="xMin"/> to <paramref name="xMax"/>, as
        /// a user does who integrates the peak between two retention times of a chromatogram graph.
        /// </summary>
        ActionResult DragGraphXAxis(double xMin, double xMax);

        /// <summary>
        /// Clicks the label of the peak nearest a retention time in the window's chromatogram graph, as a user does to
        /// integrate that peak in place of the one integrated now.
        /// </summary>
        ActionResult ClickPeakLabel(double time);

        /// <summary>
        /// The texts the window shows for the user to read rather than act on, such as its labels and the messages
        /// that give counts or status, in reading order: top to bottom, and left to right along a line.
        /// </summary>
        IList<string> GetTexts();

        /// <summary>
        /// What the window's graph shows, pane by pane, once it has computed what it draws: the titles, the curves
        /// with their legend labels and points, and the text on the plot.
        /// </summary>
        IList<GraphPaneInfo> GetGraphPanes();

        /// <summary>Clicks the button, check box, radio button or tab showing this text.</summary>
        ActionResult ClickButton(string button);

        /// <summary>Sets the value of a control, as a user would type or choose it.</summary>
        ActionResult SetValue(string controlId, string value);

        /// <summary>The value of a control, as text.</summary>
        string GetValue(string controlId);

        /// <summary>
        /// Presses one key on a control, named with its modifiers as "Enter", "Down" or "Ctrl+V", as the keyboard
        /// does while the control has the focus: Enter on a list's selected item opens it, as a double-click does.
        /// </summary>
        ActionResult SendKeyStroke(string controlId, string keyStroke);

        /// <summary>
        /// Types text on a control, as the keyboard does while the control has the focus: on the Targets tree, on its
        /// blank element at the end, a target to add, or on a protein or peptide list, its new name.
        /// </summary>
        ActionResult SendText(string controlId, string text);

        /// <summary>The choices a control offers.</summary>
        string[] GetOptions(string controlId);

        /// <summary>
        /// Checks or unchecks one item of a list or tree whose items have check boxes, as a click on the item's box
        /// does: an item of a checked list by its text, a node of a tree by the path of node texts from the top,
        /// as "Proteins > Peptides". The other items keep their checks.
        /// </summary>
        ActionResult CheckItem(string controlId, string item, bool isChecked);

        /// <summary>
        /// Clicks an item of a control's menu: the window's own menu, or its graph's, for an empty
        /// <paramref name="control"/>, else the drop-down or right-click menu of the control named.
        /// </summary>
        ActionResult ClickMenuItem(string control, string menuPath);

        /// <summary>The text of a grid, tab separated, the header row first.</summary>
        string GetGridText(string gridId);

        /// <summary>Makes a cell of a grid its current cell, where a paste starts.</summary>
        ActionResult SetCurrentCellAddress(string gridId, int column, int row);

        /// <summary>
        /// Clicks one of the images a cell of a grid shows beside its text, such as the image of an audit log
        /// message that opens its extra information. An image is numbered from 0 among the images its column
        /// can show, whether or not the cell shows the ones before it.
        /// </summary>
        ActionResult ClickCellImage(string gridId, int column, int row, int image);

        /// <summary>Clicks a cell of a dialog's grid that is a button, as "...", or a link.</summary>
        ActionResult ClickCell(string gridId, int column, int row);

        /// <summary>
        /// Selects these rows of a grid and no others, as clicking the first row's header and Ctrl+clicking the
        /// others' does, so that what acts on the selected rows, such as the Delete button, acts on them. A row
        /// is numbered as in <see cref="GetGridText"/>, from 0 for the first row after the headers.
        /// </summary>
        ActionResult SelectGridRows(string gridId, int[] rows);

        /// <summary>Pastes tab separated text into a grid at its current cell.</summary>
        ActionResult SetGridText(string gridId, string text);

        /// <summary>Closes a dialog with the button showing this text.</summary>
        ActionResult DismissWithButton(string button);

        /// <summary>Closes a dialog as its OK button does.</summary>
        ActionResult DismissWithAcceptButton();

        /// <summary>Closes a dialog as its Cancel button does.</summary>
        ActionResult DismissWithCancelButton();
    }
}
