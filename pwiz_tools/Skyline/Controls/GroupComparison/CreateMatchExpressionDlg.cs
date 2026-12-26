/*
 * Original author: Tobias Rohde <tobiasr .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2017 University of Washington - Seattle, WA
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

using pwiz.Skyline.Model.Util.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using pwiz.Skyline.Controls.Graphs;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.UtilUI;

namespace pwiz.Skyline.Controls.GroupComparison
{
    public partial class 
        CreateMatchExpressionDlg : ModeUIInvariantFormEx // Dialog has explicit logic for handling UI modes
    {
        private readonly bool _allowUpdateGrid;
        private readonly VolcanoPlotFormattingDlg _formattingDlg;
        private CancellationTokenSource _cancellationTokenSource;
        private IList<MatchedRow> _filteredRows;

        public CreateMatchExpressionDlg() // for designer
        {
            InitializeComponent();
        }

        public CreateMatchExpressionDlg(VolcanoPlotFormattingDlg formattingDlg, MatchRgbHexColor rgbHexColor)
        {
            InitializeComponent();

            _formattingDlg = formattingDlg;

            PopulateComboBoxes();

            // The grid gets updated when any selected index changes or the expression textbox text changes
            // Only update manually after all selected items have been set
            _allowUpdateGrid = false;
            SetSelectedItems(rgbHexColor);
            _allowUpdateGrid = true;

            // When creating match expressions for results without fold change values,
            // do not offer p value and fold change filtering options.
            if (!_formattingDlg.HasFoldChangeResults)
            {
                // Hide the filter options
                groupBox1.Hide();
                // Expand the data grid
                // 96-DPI literals scaled for high DPI (issue #4599).
                dataGridView1.Location = new Point(DpiUtil.Scale(this, 12), DpiUtil.Scale(this, 51));
                dataGridView1.Size = new Size(DpiUtil.Scale(this, 465), DpiUtil.Scale(this, 252));
            }
            FilterRows();
        }

        private void PopulateComboBoxes()
        {
            AddComboBoxItems(matchComboBox, _formattingDlg.ExpressionBuilder.GetNameOptions());
            AddComboBoxItems(foldChangeComboBox, MatchExpressionBuilder.GetFoldChangeOptions());
            AddComboBoxItems(pValueComboBox, MatchExpressionBuilder.GetPValueOptions());
        }

        private void AddComboBoxItems(ComboBox comboBox, IEnumerable<MatchOptionStringPair> items)
        {
            comboBox.ValueMember = @"MatchOption";
            comboBox.DisplayMember = @"DisplayString";
            comboBox.Items.AddRange(items.Cast<object>().ToArray());
        }

        private void SetSelectedItems(MatchRgbHexColor rgbHexColor)
        {
            var matchExpr = rgbHexColor.MatchExpression ?? _formattingDlg.GetDefaultMatchExpression(rgbHexColor.Expression);

            matchComboBox.SelectedItem = GetSelectedItem(matchComboBox, matchExpr.matchOptions);
            foldChangeComboBox.SelectedItem =
                GetSelectedItem(foldChangeComboBox, matchExpr.matchOptions);
            pValueComboBox.SelectedItem = GetSelectedItem(pValueComboBox, matchExpr.matchOptions);

            expressionTextBox.Text = matchExpr.RegExpr;
        }

        private static MatchOptionStringPair GetSelectedItem(ComboBox comboBox, IEnumerable<MatchOption> matchOptions)
        {
            return MatchOptionStringPair.Find(comboBox.Items.Cast<MatchOptionStringPair>().ToList(), matchOptions);
        }

        public void OkDialog()
        {
            DialogResult = DialogResult.OK;
        }

        public MatchExpression GetCurrentMatchExpression()
        {
            var regExpr = expressionTextBox.Text;
            var matchOptions = new List<MatchOption>();

            var selected = (MatchOptionStringPair)foldChangeComboBox.SelectedItem;
            if (selected.MatchOption.HasValue)
                matchOptions.Add(selected.MatchOption.Value);

            selected = (MatchOptionStringPair)pValueComboBox.SelectedItem;
            if (selected.MatchOption.HasValue)
                matchOptions.Add(selected.MatchOption.Value);

            selected = (MatchOptionStringPair)matchComboBox.SelectedItem;
            if (selected.MatchOption.HasValue)
                matchOptions.Add(selected.MatchOption.Value);

            return new MatchExpression(regExpr, matchOptions);
        }

        private void UpdateGrid(MatchExpression validForExpr)
        {
            if (!_allowUpdateGrid)
                return;
           
            var expr = GetCurrentMatchExpression();
            if (!Equals(expr, validForExpr))
                return;

            bindingSource1.DataSource = null;
            expressionTextBox.ForeColor = Color.Black;

            if (!expr.IsRegexValid())
            {
                expressionTextBox.ForeColor = Color.Red;
                return;
            }

            bindingSource1.DataSource = new BindingList<MatchedRow>(_filteredRows);
        }

        private void FilterRows()
        {
            if (!_allowUpdateGrid)
                return;

            if (_cancellationTokenSource != null)
                _cancellationTokenSource.Cancel();

            _cancellationTokenSource = new CancellationTokenSource();
            var expr = GetCurrentMatchExpression();
            if (expr.IsRegexValid())
            {
                Cursor = Cursors.WaitCursor;

                ActionUtil.RunAsync(() =>
                {
                    GetFilteredRows(_cancellationTokenSource.Token, expr);
                });
            }
            else
            {
                _filteredRows = new List<MatchedRow>();
                UpdateGrid(expr);
            }
        }

        private void expressionTextBox_TextChanged(object sender, EventArgs e)
        {
            FilterRows();
        }

        private void GetFilteredRows(CancellationToken cancellationToken, MatchExpression expr)
        {
            var filteredRows = _formattingDlg.ExpressionBuilder.GetMatchingRows(expr, FoldChangeVolcanoPlot.CutoffSettings, cancellationToken);
            if (filteredRows == null)
                return;

            try
            {
                _formattingDlg.BeginInvoke(() =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _filteredRows = filteredRows;
                        Cursor = Cursors.Default;
                        UpdateGrid(expr);
                    }
                });
            }
            catch (Exception)
            {
                // ignore
            }
        }

        public void SetRegexText(string expression)
        {
            expressionTextBox.Text = expression;
        }

        private void comboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            FilterRows();
        }

        private void linkRegex_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            WebHelpers.OpenRegexDocLink(this);
        }

        private void dataGridView1_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.ColumnIndex == nameColumn.Index && e.RowIndex >= 0)
            {
                _formattingDlg.Select(((MatchedRow) bindingSource1[e.RowIndex]).IdentityPath);
            }
        }
        private void enterListButton_Click(object sender, EventArgs e)
        {
            ClickEnterList();
        }

        public void ClickEnterList()
        {
            var dlg = new MatchExpressionListDlg(this);
            dlg.Show(this);
        }
        #region Function Test Support

        public string Expression
        {
            get { return expressionTextBox.Text; }
            set { expressionTextBox.Text = value; }
        }

        public MatchOptionStringPair PValueSelectedItem
        {
            get { return (MatchOptionStringPair) pValueComboBox.SelectedItem; }
            set { pValueComboBox.SelectedItem = value; }
        }

        public IEnumerable<MatchOptionStringPair> PValueItems
        {
            get { return pValueComboBox.Items.Cast<MatchOptionStringPair>(); }
        }

        public MatchOptionStringPair FoldChangeSelectedItem
        {
            get { return (MatchOptionStringPair)foldChangeComboBox.SelectedItem; }
            set { foldChangeComboBox.SelectedItem = value; }
        }

        public IEnumerable<MatchOptionStringPair> FoldChangeItems
        {
            get { return foldChangeComboBox.Items.Cast<MatchOptionStringPair>(); }
        }

        public MatchOptionStringPair MatchSelectedItem
        {
            get { return (MatchOptionStringPair)matchComboBox.SelectedItem; }
            set { matchComboBox.SelectedItem = value; }
        }

        public IEnumerable<MatchOptionStringPair> MatchItems
        {
            get { return matchComboBox.Items.Cast<MatchOptionStringPair>(); }
        }

        public IEnumerable<string> MatchingRows
        {
            get { return dataGridView1.Rows.OfType<DataGridViewRow>().Select(r => (string) r.Cells[0].Value); }
        }

        #endregion
    }
}
