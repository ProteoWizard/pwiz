/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2009 University of Washington - Seattle, WA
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
using System.ComponentModel;
using System.Linq;
using System.Resources;
using System.Windows.Forms;
using pwiz.Common.Controls;
using pwiz.Skyline.UtilUI;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Controls
{
    public class DataGridViewEx : CommonDataGridView
    {
        private bool _columnWidthsScaled;

        /// <summary>
        /// Column widths and minimum widths set in the designer, or in code before the
        /// handle exists, are 96-DPI pixel values that auto-scaling never touches: only a
        /// column left at the default width gets the DPI-dependent default. True (the
        /// default) scales every other fixed-width column once, when the handle is created.
        /// A width the designer wrote to the resx is read back from there, so it is scaled
        /// even when it equals the scaled default (150 at 150%); a width set in code is
        /// told from the default by value. A grid that sizes its columns itself in device
        /// pixels sets this false (issue #4599).
        /// </summary>
        public bool ScaleDesignerColumnWidths { get; set; } = true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_columnWidthsScaled || !ScaleDesignerColumnWidths)
                return;
            _columnWidthsScaled = true;
            if (!DpiUtil.IsScaled(this))
                return;
            int defaultWidth = DpiUtil.Scale(this, 100);    // what an untouched column already has
            var resources = GetDesignerResources();
            foreach (DataGridViewColumn column in Columns)
            {
                // Read the width before the minimum is scaled: raising the minimum raises a
                // narrower width to meet it, and that bumped width would then be scaled too
                int width = column.Width;
                // A minimum width above WinForms' own default is a designer value
                int minimumWidth = GetDesignerValue(resources, column.Name + @".MinimumWidth") ?? column.MinimumWidth;
                if (minimumWidth > 5)
                    column.MinimumWidth = DpiUtil.Scale(this, minimumWidth);
                var autoSize = column.InheritedAutoSizeMode;
                if (autoSize != DataGridViewAutoSizeColumnMode.None && autoSize != DataGridViewAutoSizeColumnMode.NotSet)
                    continue;   // width follows the content or the grid, not the designer
                int? designerWidth = GetDesignerValue(resources, column.Name + @".Width");
                if (designerWidth.HasValue)
                    column.Width = DpiUtil.Scale(this, designerWidth.Value);
                else if (width != defaultWidth)
                    column.Width = DpiUtil.Scale(this, width);
            }
        }

        /// <summary>
        /// The component resources of the designer-built container this grid sits in, which
        /// hold the exact values the designer wrote for its columns. Null for a grid built
        /// in code, or one whose containers have no resx.
        /// </summary>
        private ComponentResourceManager GetDesignerResources()
        {
            for (var container = Parent; container != null; container = container.Parent)
            {
                var resources = new ComponentResourceManager(container.GetType());
                try
                {
                    // Any column of this grid proves the resx belongs to the right container
                    if (Columns.Cast<DataGridViewColumn>().Any(col => resources.GetObject(col.Name + @".HeaderText") != null))
                        return resources;
                }
                catch (MissingManifestResourceException)
                {
                    // This container has no resx; keep looking outward
                }
            }
            return null;
        }

        private static int? GetDesignerValue(ComponentResourceManager resources, string resourceName)
        {
            return resources?.GetObject(resourceName) as int?;
        }

        public string GetCopyText()
        {
            return GetCopyText(col => col.HeaderText);
        }

        /// <summary>
        /// Returns the grid as tab separated text, with a header line from the given function.
        /// </summary>
        public string GetCopyText(Func<DataGridViewColumn, string> getHeaderText)
        {
            return string.Join(TextUtil.SEPARATOR_TSV_STR, Columns.OfType<DataGridViewColumn>().Where(col => col.Visible).Select(getHeaderText))
                + Environment.NewLine + TextUtil.LineSeparate(Rows 
                       .OfType<DataGridViewRow>().Select(row =>
                           string.Join(TextUtil.SEPARATOR_TSV_STR,
                               row.Cells.OfType<DataGridViewCell>().Where(cell => cell.Visible).Select(cell =>
                                   cell.Value == null ? string.Empty : cell.Value.ToString()))));
        }

        protected override bool ProcessDataGridViewKey(KeyEventArgs e)
        {
            try
            {
                if (DataGridViewKey != null)
                {
                    DataGridViewKey.Invoke(this, e);
                    if (e.Handled)
                    {
                        return true;
                    }
                }

                return base.ProcessDataGridViewKey(e);
            }
            catch (Exception exception)
            {
                ExceptionUtilUI.HandleProcessKeyException(this, exception, e.KeyData);
                return true;
            }
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (DataGridViewKey != null)
            {
                var keyEventArgs = new KeyEventArgs(keyData);
                DataGridViewKey.Invoke(this, keyEventArgs);
                if (keyEventArgs.Handled)
                {
                    return true;
                }
            }
            return base.ProcessDialogKey(keyData);
        }

        /// <summary>
        /// DataGridViews somehow manage to get access to keystrokes such as cursor
        /// keys before the textbox with the focus gets them.  In order to allow
        /// other people to process these keys, the DataGridViewKey event is exposed
        /// in this class.
        /// </summary>
        public event EventHandler<KeyEventArgs> DataGridViewKey;

        /// <summary>
        /// If this control is a child of the SkylineWindow (not a popup), then returns the
        /// SkylineWindow.  Otherwise returns null.
        /// </summary>
        protected SkylineWindow FindParentSkylineWindow()
        {
            for (Control control = this; control != null; control = control.Parent)
            {
                var skylineWindow = control as SkylineWindow;
                if (skylineWindow != null)
                {
                    return skylineWindow;
                }
            }
            return null;
        }

        protected override void OnEnter(EventArgs e)
        {
            base.OnEnter(e);
            var skylineWindow = FindParentSkylineWindow();
            if (skylineWindow != null)
            {
                skylineWindow.ClipboardControlGotFocus(this);
            }
            // Fix for Issue 85(nicksh): For some reason ContainerControl.UpdateFocusedControl can
            // get into an infinite loop sometimes.
            // Setting ActiveControl to this prevents the hang from happening, and seems like a safe
            // thing to do here.
            var form = FindForm();
            if (form != null)
            {
                form.ActiveControl = this;
            }
        }

        protected override void OnLeave(EventArgs e)
        {
            base.OnLeave(e);
            var skylineWindow = FindParentSkylineWindow();
            if (skylineWindow != null)
            {
                skylineWindow.ClipboardControlLostFocus(this);
            }
        }

        /// <summary>
        /// Testing method: Sends Ctrl-V to this control.
        /// </summary>
        public void SendPaste()
        {
            OnKeyDown(new KeyEventArgs(Keys.V | Keys.Control));
        }

        public void ClickCurrentCell()
        {
            OnCellContentClick(new DataGridViewCellEventArgs(CurrentCell.ColumnIndex, CurrentCell.RowIndex));
        }
    }
}
