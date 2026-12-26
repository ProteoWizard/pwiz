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
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using pwiz.Common.Controls;
using pwiz.ProteomeDatabase.API;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Proteome;
using pwiz.Skyline.Properties;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Controls
{
    public class StatementCompletionTextBox
    {
        private readonly StatementCompletionQuery _query;
        private readonly IDocumentUIContainer _documentUiContainer;
        private readonly ImageList _imageList = new ImageList
        {
            TransparentColor = Color.Magenta,
            ColorDepth = ColorDepth.Depth16Bit
        };
        private bool _hideOnLoseFocus;

        public StatementCompletionTextBox(IDocumentUIContainer documentUiContainer, bool hideOnLoseFocus = true)
        {
            _query = new StatementCompletionQuery(BeginInvokeOnTextBox);
            _query.ItemsChanged += ShowItems;
            _documentUiContainer = documentUiContainer;
            // The 16x16 icons are a 96-DPI design, added at the pixel size for the DPI by
            // DpiUtil.GetIcon (issue #4599); no control exists yet, so the system DPI is used
            ImageListScaler.PrepareForDpi(null, _imageList);
            AddImage(nameof(ImageResources.Protein), ImageResources.Protein);   // 16bpp
            AddImage(nameof(ImageResources.Peptide), ImageResources.Peptide);   // 4bpp
            _hideOnLoseFocus = hideOnLoseFocus;
        }

        public void Attach(TextBox textBox)
        {
            Detach();
            TextBox = textBox;
            if (TextBox == null)
            {
                return;
            }                
            TextBox.KeyDown += TextBox_KeyDown;
            TextBox.TextChanged += TextBox_TextChanged;
            TextBox.GotFocus += TextBox_GotFocus;
            if (_hideOnLoseFocus)
                TextBox.LostFocus += TextBox_LostFocus;
            TextBox.LocationChanged += TextBox_LocationChanged;
        }

        public void Detach()
        {
            if (TextBox == null)
            {
                return;
            }
            HideStatementCompletionForm();
            _query.Dispose();
            TextBox.KeyDown -= TextBox_KeyDown;
            TextBox.TextChanged -= TextBox_TextChanged;
            TextBox.GotFocus -= TextBox_GotFocus;
            if (_hideOnLoseFocus)
                TextBox.LostFocus -= TextBox_LostFocus;
            TextBox.LocationChanged -= TextBox_LocationChanged;
            TextBox = null;
        }

        public TextBox TextBox { get; private set; }

        private void BeginInvokeOnTextBox(Action action)
        {
            var textBox = TextBox;
            if (textBox != null && !textBox.IsDisposed)
                textBox.BeginInvoke(action);
        }

        void HideStatementCompletionFormIfLostFocus()
        {
            if (TextBox == null || TextBox.Focused)
            {
                return;
            }
            if (StatementCompletionForm != null)
            {
                if (StatementCompletionForm.Focused || StatementCompletionForm.ListView.Focused)
                {
                    return;
                }
                StatementCompletionForm.Hide();
            }
            if (TextBoxLoseFocus != null)
            {
                TextBoxLoseFocus.Invoke();
            }
        }

        protected void TextBox_GotFocus(object sender, EventArgs e)
        {
            if (StatementCompletionForm != null && !StatementCompletionForm.Visible)
            {
                StatementCompletionForm.Show(FormEx.GetParentForm(TextBox));
                StatementCompletionForm.ResizeToIdealSize(ScreenRect);
            }
            else
            {
                DoStatementCompletion();   
            }
        }

        void TextBox_LostFocus(Object sender, EventArgs e)
        {
            TextBox.BeginInvoke(HideStatementCompletionFormIfLostFocus);
        }

        public StatementCompletionForm StatementCompletionForm { get; private set; }
        void TextBox_LocationChanged(object sender, EventArgs e)
        {
            if (StatementCompletionForm != null)
            {
                StatementCompletionForm.ResizeToIdealSize(ScreenRect);
            }
        }

        void TextBox_KeyDown(Object sender, KeyEventArgs e)
        {
            if (e.Handled)
            {
                return;
            }
            switch (e.KeyCode)
            {
                case Keys.Tab:
                case Keys.Enter:
                    if (StatementCompletionForm != null)
                    {
                        var currentItem = StatementCompletionForm.ListView.FocusedItem;
                        if (currentItem != null)
                        {
                            if (e.KeyCode == Keys.Enter)
                            {
                                e.Handled = true;
                                e.SuppressKeyPress = true;
                            }
                            OnSelectionMade((StatementCompletionItem) currentItem.Tag);
                        }
                    }
                    break;
                case Keys.Down:
                    if (StatementCompletionForm != null)
                    {
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        StatementCompletionForm.SelectNextItem(true);
                    }
                    break;
                case Keys.Up:
                    if (StatementCompletionForm != null)
                    {
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        StatementCompletionForm.SelectNextItem(false);
                    }
                    break;
                case Keys.Escape:
                    if (StatementCompletionForm != null)
                    {
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        HideStatementCompletionForm();
                    }
                    break;
                case Keys.V:
                    if (e.Control)
                    {
                        TextBox.Paste();
                        e.Handled = e.SuppressKeyPress = true;
                    }
                    break;
                case Keys.C:
                    if (e.Control)
                    {
                        TextBox.Copy();
                        e.Handled = e.SuppressKeyPress = true;
                    }
                    break;
                case Keys.X:
                    if (e.Control)
                    {
                        TextBox.Cut();
                        e.Handled = e.SuppressKeyPress = true;
                    }
                    break;
                case Keys.Z:
                    if (e.Control)
                    {
                        TextBox.Undo();
                        e.Handled = e.SuppressKeyPress = true;
                    }
                    break;
            }
        }

        public void OnKeyPreview(object sender, KeyEventArgs keyEventArgs)
        {
            if (TextBox != null && TextBox.Focused 
                || StatementCompletionForm != null && StatementCompletionForm.Focused)
            {
                TextBox_KeyDown(sender, keyEventArgs);
            }
        }

        void TextBox_TextChanged(Object sender, EventArgs e)
        {
            DoStatementCompletion();
            if (AutoSizeWidth)
            {
                AutoResize();
            }
        }

        public int MinimumWidth { get; set; }
        public int MaximumWidth { get; set; }

        public void AutoResize()
        {
            // MeasureText's proposedSize is (width, height); the arguments were transposed,
            // a latent bug even at 96 DPI (issue #4599).
            int dx = TextRenderer.MeasureText(TextBox.Text, TextBox.Font, new Size(MaximumWidth, TextBox.Height)).Width + DpiUtil.Scale(TextBox, 8);
            dx = Math.Max(dx, MinimumWidth);
            dx = Math.Min(dx, MaximumWidth);
            TextBox.Width = dx;
        }

        public Rectangle ScreenRect
        {
            get
            {
                return TextBox.Parent.RectangleToScreen(TextBox.Bounds);
            }
        }

        public ProteinMatchTypes MatchTypes
        {
            get { return _query.MatchTypes; }
            set { _query.MatchTypes = value; }
        }
        public bool AutoSizeWidth { get; set; }
        public bool DisableCompletion { get; set; }

        public void HideStatementCompletionForm()
        {
            if (StatementCompletionForm != null)
            {
                StatementCompletionForm.Close();
                StatementCompletionForm = null;
            }
        }
        /// <summary>
        /// Show the statement completion popup with the list of items.
        /// </summary>
        public void ShowStatementCompletionForm(IList<ListViewItem> items)
        {
            if (items.Count == 0)
            {
                HideStatementCompletionForm();
                return;
            }
            bool show = false;
            if (StatementCompletionForm == null)
            {
                StatementCompletionForm = new StatementCompletionForm { TextBox = TextBox };
                StatementCompletionForm.ListView.MouseDown += ListView_MouseDown;
                StatementCompletionForm.ListView.SmallImageList = _imageList;
                show = true;
            }
            StatementCompletionForm.SetListItems(items);
            StatementCompletionForm.ResizeToIdealSize(ScreenRect);
            if (show)
            {
                StatementCompletionForm.Show(TextBox);
                // Resize again in case the form was resized while being shown
                StatementCompletionForm.ResizeToIdealSize(ScreenRect);
            }
        }

        public void ListView_MouseDown(object sender, MouseEventArgs e)
        {
            // The list view doesn't believe items extend all across the ListView, so we use
            // 17 as the x-coordinate, since Windows XP doesn't count the icon as part of
            // the item either.
            var item = StatementCompletionForm.ListView.GetItemAt(17, e.Location.Y);
            if (item == null)
            {
                return;
            }
            OnSelectionMade((StatementCompletionItem) item.Tag);
        }

        private void DoStatementCompletion()
        {
            if (!DisableCompletion)
                _query.Search(_documentUiContainer.DocumentUI, TextBox.Text);
        }

        private void ShowItems(IList<StatementCompletionItem> items)
        {
            if (TextBox != null && !TextBox.IsDisposed && (TextBox.Parent != null || items.Count == 0))
                ShowStatementCompletionForm(items.Select(CreateListViewItem).ToList());
        }

        private static ListViewItem CreateListViewItem(StatementCompletionItem item)
        {
            var listItem = new ListViewItem
            {
                Text = item.Text,
                Tag = item,
                ImageIndex = (int) (item.Peptide == null ? ImageId.protein : ImageId.peptide),
                ToolTipText = item.ToolTipText
            };
            StatementCompletionForm.AddDescription(listItem, item.Description, item.DescriptionHighlight);
            return listItem;
        }

        private enum ImageId
        {
            protein,
            peptide,
        }

        public void OnSelectionMade(StatementCompletionItem statementCompletionItem)
        {
            if (SelectionMade != null)
            {
                SelectionMade.Invoke(statementCompletionItem);
            }
        }

        public void SelectWithoutChoosing(int index)
        {
            StatementCompletionForm.ListView.FocusedItem =
                StatementCompletionForm.ListView.Items[index];
        }

        public event Action<StatementCompletionItem> SelectionMade;
        public event Action TextBoxLoseFocus;

        private void AddImage(string name, Image image)
        {
            _imageList.Images.Add(DpiUtil.GetIcon(null, name, image, Color.Magenta));
        }
    }
}
