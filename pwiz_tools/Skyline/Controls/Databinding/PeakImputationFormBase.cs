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

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Forms;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;

namespace pwiz.Skyline.Controls.Databinding
{
    /// <summary>
    /// A grid of rows about peak imputation, with buttons above it which change the peaks of the selected rows.
    /// The rows are rebuilt whenever the document changes.
    /// </summary>
    public abstract class PeakImputationFormBase : DataboundGridForm
    {
        private readonly List<object> _rows = new List<object>();
        private readonly BindingList<object> _bindingList;
        private readonly DocumentChangeListener _documentChangeListener;
        private readonly ToolTip _toolTip = new ToolTip();
        private bool _updatePending;
        private SrmDocument _rowsDocument;

        protected PeakImputationFormBase(SkylineWindow skylineWindow, Type rowType, ViewSpec defaultViewSpec)
        {
            SkylineWindow = skylineWindow;
            DataSchema = new SkylineWindowDataSchema(skylineWindow);
            _documentChangeListener = new DocumentChangeListener(this);
            BindingListSource.QueryLock = DataSchema.QueryLock;
            _bindingList = new BindingList<object>(_rows);
            var rootColumn = ColumnDescriptor.RootColumn(DataSchema, rowType);
            var rowSourceInfo = new RowSourceInfo(BindingListRowSource.Create(_bindingList),
                new ViewInfo(rootColumn, defaultViewSpec.SetRowType(rowType)));
            BindingListSource.SetViewContext(new SkylineViewContext(DataSchema, new[] { rowSourceInfo }));

            ButtonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true
            };
            UsePickedPeaksButton = AddButton(DatabindingResources.PeakImputationFormBase_Use_Picked_Peaks,
                DatabindingResources.PeakImputationFormBase_Use_Picked_Peaks_ToolTip,
                () => ChoosePeaks(PeakImputationChoice.picked));
            UseImputedPeaksButton = AddButton(DatabindingResources.PeakImputationFormBase_Use_Imputed_Peaks,
                DatabindingResources.PeakImputationFormBase_Use_Imputed_Peaks_ToolTip,
                () => ChoosePeaks(PeakImputationChoice.imputed));
            UseAutomaticButton = AddButton(DatabindingResources.PeakImputationFormBase_Automatic_Imputation,
                DatabindingResources.PeakImputationFormBase_Automatic_Imputation_ToolTip,
                () => ChoosePeaks(PeakImputationChoice.automatic));
            Controls.Add(ButtonPanel);
        }

        public SkylineWindow SkylineWindow { get; }
        protected SkylineWindowDataSchema DataSchema { get; }
        protected FlowLayoutPanel ButtonPanel { get; }
        public Button UsePickedPeaksButton { get; }
        public Button UseImputedPeaksButton { get; }
        public Button UseAutomaticButton { get; }

        /// <summary>
        /// Changes the peaks that the selected rows are about to the peaks that the choice names.
        /// </summary>
        public abstract void ChoosePeaks(PeakImputationChoice choice);

        public override bool IsComplete
        {
            get
            {
                return base.IsComplete && !_updatePending &&
                       ReferenceEquals(_rowsDocument, SkylineWindow.DocumentUI);
            }
        }

        /// <summary>
        /// Returns the rows to show for the current document.
        /// </summary>
        protected abstract IEnumerable<object> GetRows();

        protected Button AddButton(string text, string toolTip, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, UseVisualStyleBackColor = true };
            button.Click += (sender, args) => action();
            _toolTip.SetToolTip(button, toolTip);
            ButtonPanel.Controls.Add(button);
            return button;
        }

        /// <summary>
        /// Returns the selected rows, or the row with the current cell if no whole rows are selected.
        /// </summary>
        protected IList<T> GetSelectedRows<T>()
        {
            var rowIndexes = new HashSet<int>(DataGridView.SelectedCells.Cast<DataGridViewCell>()
                .Select(cell => cell.RowIndex));
            if (rowIndexes.Count == 0 && DataGridView.CurrentCellAddress.Y >= 0)
            {
                rowIndexes.Add(DataGridView.CurrentCellAddress.Y);
            }

            return rowIndexes.OrderBy(i => i)
                .Where(i => i >= 0 && i < BindingListSource.Count)
                .Select(i => (BindingListSource[i] as RowItem)?.Value)
                .OfType<T>().ToList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DataSchema.Listen(_documentChangeListener);
            QueueUpdateRows();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            DataSchema.Unlisten(_documentChangeListener);
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }

        protected virtual void OnDocumentChanged()
        {
            QueueUpdateRows();
        }

        protected void QueueUpdateRows()
        {
            if (_updatePending || !IsHandleCreated)
            {
                return;
            }
            _updatePending = true;
            BeginInvoke(new Action(UpdateRows));
        }

        private void UpdateRows()
        {
            _updatePending = false;
            _rowsDocument = DataSchema.Document;
            _rows.Clear();
            try
            {
                _rows.AddRange(GetRows());
            }
            catch (Exception ex)
            {
                if (ExceptionUtil.IsProgrammingDefect(ex))
                {
                    Program.ReportException(ex);
                }
            }
            _bindingList.ResetBindings();
        }

        private class DocumentChangeListener : IDocumentChangeListener
        {
            private readonly PeakImputationFormBase _form;

            public DocumentChangeListener(PeakImputationFormBase form)
            {
                _form = form;
            }

            public void DocumentOnChanged(object sender, DocumentChangedEventArgs args)
            {
                _form.OnDocumentChanged();
            }
        }
    }
}
