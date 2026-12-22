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
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using pwiz.Common.Collections;
using pwiz.Common.Controls;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings;
using Peptide = pwiz.Skyline.Model.Databinding.Entities.Peptide;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.RetentionTimes;
using pwiz.Skyline.Model.RetentionTimes.PeakImputation;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;

namespace pwiz.Skyline.Controls.Databinding
{
    /// <summary>
    /// Shows what peak imputation did to the molecules in the selection or the whole document, and lets
    /// the user change it. Above the grid are the document's peak imputation settings, which can be
    /// changed in place, and counts of the peaks in each state. The grid has two built-in views: one
    /// row per replicate of each molecule, and one row per molecule. The buttons change the peaks of
    /// the selected rows.
    /// </summary>
    public class PeakImputationForm : DataboundGridForm
    {
        private readonly List<object> _replicateRows = new List<object>();
        private readonly BindingList<object> _replicateBindingList;
        private readonly List<object> _moleculeRows = new List<object>();
        private readonly BindingList<object> _moleculeBindingList;
        private readonly DocumentChangeListener _documentChangeListener;
        private readonly ToolTip _toolTip = new ToolTip();
        private readonly CheckBox _cbxImputeMissing;
        private readonly TextBox _tbxMaxRtShift;
        private readonly TextBox _tbxMaxPeakWidthVariation;
        private readonly ComboBox _comboAlignment;
        private readonly RadioButton _radioSelection;
        private readonly RadioButton _radioDocument;
        private readonly RadioButton _radioReplicates;
        private readonly RadioButton _radioMolecules;
        private readonly Label _lblCounts;
        private SequenceTree _sequenceTree;
        private bool _updatePending;
        private bool _inUpdateControls;
        private bool _applyingSettings;
        private SrmDocument _rowsDocument;
        private Type _rowsRowType;
        private CancellationTokenSource _rowsCancellation;
        private bool _rowsPending;

        public PeakImputationForm(SkylineWindow skylineWindow)
        {
            SkylineWindow = skylineWindow;
            Text = TabText = DatabindingResources.PeakImputationForm_Peak_Imputation;
            DataSchema = new SkylineWindowDataSchema(skylineWindow);
            _documentChangeListener = new DocumentChangeListener(this);
            BindingListSource.QueryLock = DataSchema.QueryLock;
            _replicateBindingList = new BindingList<object>(_replicateRows);
            _moleculeBindingList = new BindingList<object>(_moleculeRows);
            var rowSourceInfos = new[]
            {
                MakeRowSourceInfo(typeof(PeakImputationResult), _replicateBindingList, GetReplicatesViewSpec()),
                MakeRowSourceInfo(typeof(MoleculePeakImputation), _moleculeBindingList, GetMoleculesViewSpec())
            };
            BindingListSource.SetViewContext(new SkylineViewContext(DataSchema, rowSourceInfos));
            BindingListSource.ListChanged += BindingListSourceOnListChanged;

            // One panel which wraps when the window is narrow, with a line break after the settings
            // and after the counts
            var topPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true
            };

            _cbxImputeMissing = new CheckBox
            {
                Text = DatabindingResources.PeakImputationForm_Impute_missing_peaks,
                AutoSize = true,
                Margin = new Padding(3, 5, 9, 0)
            };
            _toolTip.SetToolTip(_cbxImputeMissing, DatabindingResources.PeakImputationForm_Impute_missing_peaks_ToolTip);
            _cbxImputeMissing.CheckedChanged += (sender, args) => ApplySettings();
            topPanel.Controls.Add(_cbxImputeMissing);
            _tbxMaxRtShift = AddTextBox(topPanel, DatabindingResources.PeakImputationForm_Max_RT_shift,
                DatabindingResources.PeakImputationForm_Max_RT_shift_ToolTip);
            _tbxMaxPeakWidthVariation = AddTextBox(topPanel,
                DatabindingResources.PeakImputationForm_Max_peak_width_variation,
                DatabindingResources.PeakImputationForm_Max_peak_width_variation_ToolTip);
            AddLabel(topPanel, DatabindingResources.PeakImputationForm_Run_to_run_alignment);
            _comboAlignment = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            _toolTip.SetToolTip(_comboAlignment, DatabindingResources.PeakImputationForm_Run_to_run_alignment_ToolTip);
            _comboAlignment.SelectedIndexChanged += (sender, args) => ApplySettings();
            topPanel.Controls.Add(_comboAlignment);
            topPanel.SetFlowBreak(_comboAlignment, true);

            // Each pair of radio buttons needs its own container so that they are a separate group
            var scopeChoices = AddRadioButtonGroup(topPanel);
            AddLabel(scopeChoices, DatabindingResources.PeakImputationForm_Scope);
            _radioSelection = AddRadioButton(scopeChoices, DatabindingResources.PeakImputationForm_Selection, true,
                QueueUpdateRows);
            _radioDocument = AddRadioButton(scopeChoices, DatabindingResources.PeakImputationForm_Document, false,
                QueueUpdateRows);
            var showChoices = AddRadioButtonGroup(topPanel);
            AddLabel(showChoices, DatabindingResources.PeakImputationForm_Show);
            _radioReplicates = AddRadioButton(showChoices, DatabindingResources.PeakImputationForm_Replicates, true,
                () => ChooseView(DatabindingResources.PeakImputationForm_Replicates));
            _radioMolecules = AddRadioButton(showChoices, DatabindingResources.PeakImputationForm_Molecules, false,
                () => ChooseView(DatabindingResources.PeakImputationForm_Molecules));
            _lblCounts = AddLabel(topPanel, string.Empty);
            topPanel.SetFlowBreak(_lblCounts, true);

            UsePickedPeaksButton = AddButton(topPanel, DatabindingResources.PeakImputationForm_Use_Picked_Peaks,
                DatabindingResources.PeakImputationForm_Use_Picked_Peaks_ToolTip,
                () => ChoosePeaks(PeakImputationChoice.picked));
            UseImputedPeaksButton = AddButton(topPanel, DatabindingResources.PeakImputationForm_Use_Imputed_Peaks,
                DatabindingResources.PeakImputationForm_Use_Imputed_Peaks_ToolTip,
                () => ChoosePeaks(PeakImputationChoice.imputed));
            UseAutomaticButton = AddButton(topPanel, DatabindingResources.PeakImputationForm_Automatic_Imputation,
                DatabindingResources.PeakImputationForm_Automatic_Imputation_ToolTip,
                () => ChoosePeaks(PeakImputationChoice.automatic));
            ImputeFromReplicateButton = AddButton(topPanel,
                DatabindingResources.PeakImputationForm_Impute_From_This_Replicate,
                DatabindingResources.PeakImputationForm_Impute_From_This_Replicate_ToolTip,
                ImputeFromCurrentRow);
            Controls.Add(topPanel);
        }

        public SkylineWindow SkylineWindow { get; }
        public Button UsePickedPeaksButton { get; }
        public Button UseImputedPeaksButton { get; }
        public Button UseAutomaticButton { get; }
        public Button ImputeFromReplicateButton { get; }

        /// <summary>
        /// True if the rows are the molecules in the whole document, false if they are the molecules
        /// selected in the Targets tree.
        /// </summary>
        public bool DocumentWide
        {
            get { return _radioDocument.Checked; }
            set
            {
                _radioDocument.Checked = value;
                _radioSelection.Checked = !value;
            }
        }

        /// <summary>
        /// True if the grid shows one row per replicate of each molecule, false if one row per molecule.
        /// </summary>
        public bool ShowReplicates
        {
            get { return _rowsRowType == typeof(PeakImputationResult); }
            set
            {
                if (value)
                    _radioReplicates.Checked = true;
                else
                    _radioMolecules.Checked = true;
            }
        }

        /// <summary>
        /// The peak counts above the grid: picked, imputed, user set, missing, outside tolerances.
        /// Null while they are being counted.
        /// </summary>
        public int[] PeakCounts { get; private set; }

        public double? MaxRtShift
        {
            get { return ParseOptionalDouble(_tbxMaxRtShift.Text); }
            set
            {
                _tbxMaxRtShift.Text = value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                ApplySettings();
            }
        }

        /// <summary>
        /// The maximum peak width variation as a percentage.
        /// </summary>
        public double? MaxPeakWidthVariation
        {
            get { return ParseOptionalDouble(_tbxMaxPeakWidthVariation.Text); }
            set
            {
                _tbxMaxPeakWidthVariation.Text = value?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                ApplySettings();
            }
        }

        public bool ImputeMissingPeaks
        {
            get { return _cbxImputeMissing.Checked; }
            set { _cbxImputeMissing.Checked = value; }
        }

        public AlignmentTargetSpec AlignmentTarget
        {
            get { return (_comboAlignment.SelectedItem as AlignmentOption)?.Spec; }
            set
            {
                var options = _comboAlignment.Items.OfType<AlignmentOption>().ToList();
                int index = options.FindIndex(option => Equals(option.Spec, value));
                if (index < 0)
                {
                    throw new ArgumentException();
                }
                _comboAlignment.SelectedIndex = index;
            }
        }

        public override bool IsComplete
        {
            get
            {
                return base.IsComplete && !_updatePending && !_rowsPending &&
                       ReferenceEquals(_rowsDocument, SkylineWindow.DocumentUI);
            }
        }

        /// <summary>
        /// Changes the peaks of the selected rows to the peaks that the choice names. A molecule row
        /// changes the peaks in every replicate of that molecule.
        /// </summary>
        public void ChoosePeaks(PeakImputationChoice choice)
        {
            if (ShowReplicates)
            {
                var selectedRows = GetSelectedRows<PeakImputationResult>();
                var selectedFiles = selectedRows.Select(row => GetFileKey(row.Peptide.IdentityPath,
                    row.GetReplicatePeakImputation())).ToHashSet();
                var peptidePaths = selectedRows.Select(row => row.Peptide.IdentityPath).Distinct().ToList();
                PeakImputationActions.ChoosePeaks(SkylineWindow, peptidePaths,
                    (peptidePath, replicatePeak) => selectedFiles.Contains(GetFileKey(peptidePath, replicatePeak)),
                    choice);
            }
            else
            {
                var peptidePaths = GetSelectedRows<MoleculePeakImputation>()
                    .Select(row => row.Peptide.IdentityPath).ToList();
                PeakImputationActions.ChoosePeaks(SkylineWindow, peptidePaths, (peptidePath, replicatePeak) => true,
                    choice);
            }
        }

        /// <summary>
        /// Uses the current peak in the row with the current cell as the exemplary peak, and imputes the
        /// peaks of every other replicate of that molecule from it.
        /// </summary>
        public void ImputeFromCurrentRow()
        {
            var rowIndex = DataGridView.CurrentCellAddress.Y;
            if (rowIndex < 0 || rowIndex >= BindingListSource.Count)
            {
                return;
            }

            var row = (BindingListSource[rowIndex] as RowItem)?.Value as PeakImputationResult;
            if (row == null)
            {
                return;
            }

            var replicatePeak = row.GetReplicatePeakImputation();
            PeakImputationActions.ImputeFromFile(SkylineWindow, new[] { row.Peptide.IdentityPath },
                replicatePeak.ReplicateIndex, replicatePeak.FilePath);
        }

        protected SkylineWindowDataSchema DataSchema { get; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetSequenceTree(SkylineWindow.SequenceTree);
            DataSchema.Listen(_documentChangeListener);
            QueueUpdateRows();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            DataSchema.Unlisten(_documentChangeListener);
            SetSequenceTree(null);
            _rowsCancellation?.Cancel();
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

        private void OnDocumentChanged()
        {
            SetSequenceTree(SkylineWindow.SequenceTree);
            QueueUpdateRows();
        }

        private void QueueUpdateRows()
        {
            if (_updatePending || !IsHandleCreated)
            {
                return;
            }
            _updatePending = true;
            BeginInvoke(new Action(UpdateRows));
        }

        /// <summary>
        /// Finds the molecules in scope on the UI thread, then does the work of imputing their peaks on a
        /// background thread. The rows and counts are shown when that is done, unless another update has
        /// started since.
        /// </summary>
        private void UpdateRows()
        {
            _updatePending = false;
            _rowsCancellation?.Cancel();
            _rowsCancellation = new CancellationTokenSource();
            var cancellationToken = _rowsCancellation.Token;
            var document = DataSchema.Document;
            var rowType = BindingListSource.ViewInfo?.ParentColumn.PropertyType;
            _rowsDocument = document;
            _rowsRowType = rowType;
            _rowsPending = true;
            UpdateSettingsControls(document);
            UpdateRadioButtons();
            ImputeFromReplicateButton.Enabled = ShowReplicates;
            _lblCounts.Text = string.Empty;
            PeakCounts = null;

            var molecules = GetMoleculesInScope(document).ToList();
            bool showReplicates = rowType == typeof(PeakImputationResult);
            ActionUtil.RunAsync(() =>
            {
                List<object> rows;
                int[] counts;
                try
                {
                    rows = showReplicates
                        ? molecules.SelectMany(molecule => GetReplicateRows(molecule, cancellationToken)).ToList()
                        : molecules.Cast<object>().ToList();
                    counts = GetPeakCounts(molecules, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (ExceptionUtil.IsProgrammingDefect(ex))
                    {
                        Program.ReportException(ex);
                    }
                    rows = new List<object>();
                    counts = null;
                }

                ControlUtil.SafeBeginInvoke(this, () =>
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    ShowRows(showReplicates, rows, counts);
                });
            });
        }

        private void ShowRows(bool showReplicates, IEnumerable<object> rows, int[] counts)
        {
            _rowsPending = false;
            _replicateRows.Clear();
            _moleculeRows.Clear();
            (showReplicates ? _replicateRows : _moleculeRows).AddRange(rows);
            PeakCounts = counts;
            _lblCounts.Text = counts == null
                ? string.Empty
                : string.Format(DatabindingResources.PeakImputationForm_Counts, counts.Cast<object>().ToArray());
            _replicateBindingList.ResetBindings();
            _moleculeBindingList.ResetBindings();
        }

        private IEnumerable<MoleculePeakImputation> GetMoleculesInScope(SrmDocument document)
        {
            if (!document.Settings.HasResults)
            {
                return Enumerable.Empty<MoleculePeakImputation>();
            }

            IEnumerable<IdentityPath> peptidePaths;
            if (DocumentWide)
            {
                peptidePaths = document.GetMoleculeGroupPairs().Select(pair =>
                    new IdentityPath(pair.NodeMoleculeGroup.PeptideGroup, pair.NodeMolecule.Peptide));
            }
            else
            {
                var selectedPaths = _sequenceTree?.SelectedPaths ?? Array.Empty<IdentityPath>();
                peptidePaths = PeakImputationActions.GetPeptidePaths(document, selectedPaths);
            }

            return peptidePaths
                .Where(path => (document.FindNode(path) as PeptideDocNode)?.HasResults == true)
                .Select(path => new MoleculePeakImputation(new Peptide(DataSchema, path)));
        }

        private static IEnumerable<object> GetReplicateRows(MoleculePeakImputation molecule,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return molecule.GetReplicatePeaks()
                .Select(replicatePeak => new PeakImputationResult(molecule.Peptide, replicatePeak));
        }

        private static int[] GetPeakCounts(IEnumerable<MoleculePeakImputation> molecules,
            CancellationToken cancellationToken)
        {
            var counts = new int[5];
            foreach (var molecule in molecules)
            {
                cancellationToken.ThrowIfCancellationRequested();
                counts[0] += molecule.PickedPeakCount;
                counts[1] += molecule.ImputedPeakCount;
                counts[2] += molecule.UserSetPeakCount;
                counts[3] += molecule.MissingPeakCount;
                counts[4] += molecule.UnacceptablePickedPeakCount;
            }
            return counts;
        }

        /// <summary>
        /// When the user chooses a view with a different row type, the rows have to be made again.
        /// </summary>
        private void BindingListSourceOnListChanged(object sender, ListChangedEventArgs e)
        {
            if (e.ListChangedType != ListChangedType.Reset || !IsHandleCreated)
            {
                return;
            }
            if (BindingListSource.ViewInfo?.ParentColumn.PropertyType != _rowsRowType)
            {
                QueueUpdateRows();
            }
        }

        private void UpdateRadioButtons()
        {
            _inUpdateControls = true;
            try
            {
                _radioReplicates.Checked = ShowReplicates;
                _radioMolecules.Checked = !ShowReplicates;
            }
            finally
            {
                _inUpdateControls = false;
            }
        }

        private void UpdateSettingsControls(SrmDocument document)
        {
            if (_applyingSettings)
            {
                return;
            }
            _inUpdateControls = true;
            try
            {
                var peptideSettings = document.Settings.PeptideSettings;
                var imputation = peptideSettings.Imputation;
                _cbxImputeMissing.Checked = imputation.ImputeMissingPeaks;
                _tbxMaxRtShift.Text = imputation.MaxRtShift?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                _tbxMaxPeakWidthVariation.Text =
                    imputation.MaxPeakWidthVariation.HasValue
                        ? Math.Round(imputation.MaxPeakWidthVariation.Value * 100, 6).ToString(CultureInfo.CurrentCulture)
                        : string.Empty;
                var current = imputation.AlignmentTarget ?? AlignmentTargetSpec.Default;
                var options = AlignmentTargetSpec.GetOptions(peptideSettings)
                    .Where(option => Equals(AlignmentTargetSpec.Default, option) || Equals(current, option) ||
                                     !option.IsSameAsDefault(peptideSettings))
                    .Select(option => new AlignmentOption(option, option.GetLabel(peptideSettings))).ToList();
                if (options.All(option => !Equals(option.Spec, current)))
                {
                    options.Insert(0, new AlignmentOption(current, current.GetLabel(peptideSettings)));
                }
                if (!options.SequenceEqual(_comboAlignment.Items.OfType<AlignmentOption>()))
                {
                    _comboAlignment.Items.Clear();
                    _comboAlignment.Items.AddRange(options.Cast<object>().ToArray());
                }
                _comboAlignment.SelectedIndex = options.FindIndex(option => Equals(option.Spec, current));
            }
            finally
            {
                _inUpdateControls = false;
            }
        }

        /// <summary>
        /// Changes the document's peak imputation settings to the values in the controls. Changing these
        /// settings imputes the peaks in the whole document again, as Peptide Settings does.
        /// </summary>
        private void ApplySettings()
        {
            if (_inUpdateControls || _applyingSettings)
            {
                return;
            }

            _applyingSettings = true;
            try
            {
                var helper = new MessageBoxHelper(this);
                double? maxRtShift = null;
                if (!string.IsNullOrWhiteSpace(_tbxMaxRtShift.Text))
                {
                    if (!helper.ValidateDecimalTextBox(_tbxMaxRtShift, 0, null, out var value))
                        return;
                    maxRtShift = value;
                }
                double? maxPeakWidthVariation = null;
                if (!string.IsNullOrWhiteSpace(_tbxMaxPeakWidthVariation.Text))
                {
                    if (!helper.ValidateDecimalTextBox(_tbxMaxPeakWidthVariation, 0, null, out var value))
                        return;
                    maxPeakWidthVariation = value / 100;
                }

                var current = SkylineWindow.DocumentUI.Settings.PeptideSettings.Imputation;
                var newImputation = current.ChangeImputeMissing(_cbxImputeMissing.Checked)
                    .ChangeMaxRtShift(maxRtShift)
                    .ChangeMaxPeakWidthVariation(maxPeakWidthVariation)
                    .ChangeAlignmentTarget(AlignmentTarget ?? current.AlignmentTarget ?? AlignmentTargetSpec.Default);
                if (Equals(newImputation, current))
                {
                    return;
                }

                SkylineWindow.ChangeSettingsMonitored(this,
                    DatabindingResources.PeakImputationForm_Change_peak_imputation_settings,
                    settings => settings.ChangePeptideSettings(settings.PeptideSettings.ChangeImputation(newImputation)));
            }
            finally
            {
                _applyingSettings = false;
            }
            // Shows the settings the document has, which are the old ones if the change was canceled
            UpdateSettingsControls(SkylineWindow.DocumentUI);
        }

        /// <summary>
        /// Returns the selected rows, or the row with the current cell if no whole rows are selected.
        /// </summary>
        private IList<T> GetSelectedRows<T>()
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

        private void SetSequenceTree(SequenceTree sequenceTree)
        {
            if (ReferenceEquals(_sequenceTree, sequenceTree))
            {
                return;
            }
            if (_sequenceTree != null)
            {
                _sequenceTree.AfterSelect -= SequenceTreeOnAfterSelect;
            }
            _sequenceTree = sequenceTree;
            if (_sequenceTree != null)
            {
                _sequenceTree.AfterSelect += SequenceTreeOnAfterSelect;
            }
        }

        private void SequenceTreeOnAfterSelect(object sender, TreeViewEventArgs e)
        {
            if (!DocumentWide)
            {
                QueueUpdateRows();
            }
        }

        private RowSourceInfo MakeRowSourceInfo(Type rowType, BindingList<object> rows, ViewSpec defaultViewSpec)
        {
            var rootColumn = ColumnDescriptor.RootColumn(DataSchema, rowType);
            return new RowSourceInfo(BindingListRowSource.Create(rows),
                new ViewInfo(rootColumn, defaultViewSpec.SetRowType(rowType)));
        }

        private FlowLayoutPanel AddRadioButtonGroup(Control parent)
        {
            var panel = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = new Padding(0)
            };
            parent.Controls.Add(panel);
            return panel;
        }

        private Label AddLabel(Control parent, string text)
        {
            var label = new Label { Text = text, AutoSize = true, Margin = new Padding(3, 6, 0, 0) };
            parent.Controls.Add(label);
            return label;
        }

        private TextBox AddTextBox(Control parent, string labelText, string toolTip)
        {
            AddLabel(parent, labelText);
            var textBox = new TextBox { Width = 50, Margin = new Padding(3, 3, 9, 3) };
            _toolTip.SetToolTip(textBox, toolTip);
            textBox.Leave += (sender, args) => ApplySettings();
            textBox.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    ApplySettings();
                }
            };
            parent.Controls.Add(textBox);
            return textBox;
        }

        private RadioButton AddRadioButton(Control parent, string text, bool isChecked, Action onChecked)
        {
            var radioButton = new RadioButton { Text = text, AutoSize = true, Checked = isChecked };
            radioButton.CheckedChanged += (sender, args) =>
            {
                if (radioButton.Checked && !_inUpdateControls)
                {
                    onChecked();
                }
            };
            parent.Controls.Add(radioButton);
            return radioButton;
        }

        private Button AddButton(Control parent, string text, string toolTip, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, UseVisualStyleBackColor = true };
            button.Click += (sender, args) => action();
            _toolTip.SetToolTip(button, toolTip);
            parent.Controls.Add(button);
            return button;
        }

        private static double? ParseOptionalDouble(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            return double.Parse(text, CultureInfo.CurrentCulture);
        }

        private static Tuple<IdentityPath, int, ReferenceValue<ChromFileInfoId>> GetFileKey(IdentityPath peptidePath,
            ReplicatePeakImputation replicatePeak)
        {
            return Tuple.Create(peptidePath, replicatePeak.ReplicateIndex,
                ReferenceValue.Of(replicatePeak.ChromFileInfo.FileId));
        }

        private static ViewSpec GetReplicatesViewSpec()
        {
            var root = PropertyPath.Root;
            var pickedPeak = root.Property(nameof(PeakImputationResult.PickedPeak));
            var imputedPeak = root.Property(nameof(PeakImputationResult.ImputedPeak));
            var currentPeak = root.Property(nameof(PeakImputationResult.CurrentPeak));
            return new ViewSpec().SetName(DatabindingResources.PeakImputationForm_Replicates)
                .SetColumns(new[]
                {
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.Peptide))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.Replicate))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.ImputationStatus))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.Exemplary))),
                    new ColumnSpec(pickedPeak.Property(nameof(ScoredPeakValue.StartTime))),
                    new ColumnSpec(pickedPeak.Property(nameof(ScoredPeakValue.EndTime))),
                    new ColumnSpec(pickedPeak.Property(nameof(ScoredPeakValue.Score))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.PickedPeakAcceptable))),
                    new ColumnSpec(imputedPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.StartTime))),
                    new ColumnSpec(imputedPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.EndTime))),
                    new ColumnSpec(currentPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.StartTime))),
                    new ColumnSpec(currentPeak.Property(nameof(PrecursorResult.ImputedPeakBounds.EndTime))),
                    new ColumnSpec(root.Property(nameof(PeakImputationResult.ImputationWarning))),
                });
        }

        private static ViewSpec GetMoleculesViewSpec()
        {
            var root = PropertyPath.Root;
            var exemplaryPeak = root.Property(nameof(MoleculePeakImputation.ExemplaryPeak));
            return new ViewSpec().SetName(DatabindingResources.PeakImputationForm_Molecules).SetColumns(new[]
            {
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.Peptide))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.ReplicateName))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.LibraryName))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.StartTime))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.EndTime))),
                new ColumnSpec(exemplaryPeak.Property(nameof(SourcedPeakValue.Score))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.PickedPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.ImputedPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.UserSetPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.MissingPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.UnacceptablePickedPeakCount))),
                new ColumnSpec(root.Property(nameof(MoleculePeakImputation.ImputationWarning))),
            });
        }

        /// <summary>
        /// An item in the run-to-run alignment dropdown.
        /// </summary>
        private class AlignmentOption
        {
            public AlignmentOption(AlignmentTargetSpec spec, string label)
            {
                Spec = spec;
                Label = label;
            }

            public AlignmentTargetSpec Spec { get; }
            public string Label { get; }

            public override bool Equals(object obj)
            {
                return obj is AlignmentOption other && Equals(Spec, other.Spec) && Label == other.Label;
            }

            public override int GetHashCode()
            {
                return Spec.GetHashCode();
            }

            public override string ToString()
            {
                return Label;
            }
        }

        private class DocumentChangeListener : IDocumentChangeListener
        {
            private readonly PeakImputationForm _form;

            public DocumentChangeListener(PeakImputationForm form)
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
