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

using System.Diagnostics;
using System.Xml.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Documentation;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// Edits a report, as Skyline's ViewEditor (Customize Report): its name, its columns, its filters, and for
/// the Document Grid's reports whether replicates and isotope labels are pivoted into columns. Every
/// change can be undone. Closing with OK gives the edited report; Cancel gives null.
/// </summary>
internal sealed class ViewEditor : Window
{
    private readonly IViewTransformer? _transformer;
    private readonly ISet<string> _otherNames;
    private readonly string? _originalName;
    private readonly List<(ViewInfo ViewInfo, IReadOnlyList<int> Selection)> _undoStack = new();
    private int _undoIndex;
    private bool _showHiddenFields;
    private bool _alphabetical;
    private bool _updating;

    private readonly TextBox _name = new() { MinWidth = 260 };
    private readonly Button _undo = new() { Content = "Undo" };
    private readonly Button _redo = new() { Content = "Redo" };
    private readonly ToggleButton _hiddenFields = new() { Content = "Show Hidden Columns" };
    private readonly ToggleButton _alphabeticalButton = new() { Content = "Alphabetical" };
    private readonly ComboBox _uiMode = new() { MinWidth = 140 };
    private readonly TabControl _tabs = new();
    private readonly ColumnsTab _columnsTab;
    private readonly FilterTab _filterTab;
    private readonly TextBox _source = new() { IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,Menlo,monospace"), FontSize = 11 };
    private readonly CheckBox _pivotReplicate = new() { Content = "Pivot Replicate Name" };
    private readonly CheckBox _pivotIsotopeLabel = new() { Content = "Pivot Isotope Label", IsThreeState = true };
    private readonly Button _preview = new() { Content = "Preview...", IsVisible = false };
    private Action<Window, ViewInfo>? _showPreview;

    /// <param name="viewInfo">The report to edit, on the row type its grid shows.</param>
    /// <param name="transformer">How the Document Grid shows replicate columns, or null.</param>
    /// <param name="existingNames">The names of the saved reports, which a new name must not repeat.</param>
    public ViewEditor(ViewInfo viewInfo, IViewTransformer? transformer, IEnumerable<string> existingNames)
    {
        _transformer = transformer;
        _originalName = string.IsNullOrEmpty(viewInfo.Name) ? null : viewInfo.Name;
        _otherNames = new HashSet<string>(existingNames.Where(name => name != _originalName));
        _alphabetical = Settings.Default.AlphabeticalReportEditor;
        Title = "Customize Report";
        Width = 900;
        Height = 620;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _columnsTab = new ColumnsTab(this);
        _filterTab = new FilterTab(this);
        _name.Text = viewInfo.Name ?? string.Empty;

        _undo.Click += (_, _) => MoveInUndoStack(-1);
        _redo.Click += (_, _) => MoveInUndoStack(1);
        _hiddenFields.IsCheckedChanged += (_, _) => ShowHiddenFields = _hiddenFields.IsChecked == true;
        _alphabeticalButton.IsChecked = _alphabetical;
        _alphabeticalButton.IsCheckedChanged += (_, _) => Alphabetical = _alphabeticalButton.IsChecked == true;
        _uiMode.SelectionChanged += (_, _) =>
        {
            if (!_updating && _uiMode.SelectedItem is UiModeChoice choice)
                ChangeUiMode(choice.Name);
        };
        var find = new Button { Content = "Find Column" };
        find.Click += (_, _) => ShowFindDialog();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                ShowFindDialog();
                e.Handled = true;
            }
        };
        var documentation = new Button { Content = "?" };
        ToolTip.SetTip(documentation, "Show Column Documentation");
        documentation.Click += (_, _) => ShowDocumentation();
        _pivotReplicate.IsCheckedChanged += (_, _) =>
        {
            if (!_updating)
                SetPivotReplicate(_pivotReplicate.IsChecked == true);
        };
        _pivotIsotopeLabel.IsCheckedChanged += (_, _) =>
        {
            if (!_updating && _pivotIsotopeLabel.IsChecked.HasValue)
                SetPivotIsotopeLabel(_pivotIsotopeLabel.IsChecked.Value);
        };

        var nameRow = new DockPanel { Margin = new Thickness(8, 8, 8, 4) };
        _preview.Click += (_, _) => ShowPreview();
        DockPanel.SetDock(_preview, PanelDock.Right);
        nameRow.Children.Add(_preview);
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        name.Children.Add(new TextBlock { Text = "Report Name:", VerticalAlignment = VerticalAlignment.Center });
        name.Children.Add(_name);
        nameRow.Children.Add(name);

        var toolbar = new WrapPanel { Margin = new Thickness(8, 0, 8, 4) };
        foreach (var control in new Control[] { _undo, _redo, find, _alphabeticalButton, _hiddenFields, documentation, _uiMode })
        {
            control.Margin = new Thickness(0, 0, 6, 4);
            toolbar.Children.Add(control);
        }

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Columns", Content = _columnsTab },
            new TabItem { Header = "Filter", Content = _filterTab },
            new TabItem { Header = "Source", Content = new Border { Margin = new Thickness(6), Child = _source } },
        };
        // The tree of the tab shown selects the field the tree of the tab left had selected, as in Skyline
        FieldTree? lastFields = _columnsTab.Fields;
        _tabs.SelectionChanged += (_, e) =>
        {
            // The selection changes of the lists inside the tabs bubble up to here
            if (!ReferenceEquals(e.Source, _tabs) || _tabs.SelectedIndex > 1)
                return;
            var fields = ActiveFields;
            if (lastFields != null && !ReferenceEquals(lastFields, fields) && lastFields.SelectedNode is { } node)
                fields.SelectColumn(node.ValueColumn.PropertyPath);
            lastFields = fields;
        };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var bottom = new DockPanel { Margin = new Thickness(8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, PanelDock.Right);
        var pivots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, IsVisible = transformer != null };
        pivots.Children.Add(_pivotReplicate);
        pivots.Children.Add(_pivotIsotopeLabel);
        bottom.Children.Add(buttons);
        bottom.Children.Add(pivots);

        var panel = new DockPanel();
        DockPanel.SetDock(nameRow, PanelDock.Top);
        DockPanel.SetDock(toolbar, PanelDock.Top);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(nameRow);
        panel.Children.Add(toolbar);
        panel.Children.Add(bottom);
        panel.Children.Add(_tabs);
        Content = panel;

        ViewInfo = viewInfo;
        SetViewInfo(viewInfo);
    }

    /// <summary>
    /// Shows the rows of the report as edited so far, over the editor, as DocumentGridViewContext.Preview; null
    /// for an editor without Preview..., as when it is not opened from Export Report.
    /// </summary>
    public Action<Window, ViewInfo>? Preview
    {
        get => _showPreview;
        set
        {
            _showPreview = value;
            _preview.IsVisible = value != null;
        }
    }

    /// <summary>As ViewEditor.ShowPreview: the report as edited so far, with the name typed.</summary>
    private void ShowPreview()
    {
        var name = _name.Text?.Trim();
        _showPreview?.Invoke(this, new ViewInfo(ViewInfo.ParentColumn, ViewInfo.GetViewSpec().SetName(string.IsNullOrEmpty(name) ? null : name)));
    }

    /// <summary>The report as edited so far, as it is saved.</summary>
    public ViewInfo ViewInfo { get; private set; }

    /// <summary>
    /// The report as the Columns and Filter tabs show it: for the Document Grid, with the columns that
    /// follow a replicate as Skyline lists them.
    /// </summary>
    public ViewInfo TransformedViewInfo => _transformer == null ? ViewInfo : _transformer.TransformView(ViewInfo, Array.Empty<PropertyPath>()).Key;

    public bool ShowHiddenFields
    {
        get => _showHiddenFields;
        set
        {
            if (_showHiddenFields == value)
                return;
            _showHiddenFields = value;
            _hiddenFields.IsChecked = value;
            OnViewChange(null);
        }
    }

    public bool Alphabetical
    {
        get => _alphabetical;
        set
        {
            if (_alphabetical == value)
                return;
            _alphabetical = value;
            _alphabeticalButton.IsChecked = value;
            OnViewChange(null);
        }
    }

    /// <summary>Changes the report as the tabs show it, keeping the given columns selected.</summary>
    public void SetTransformedViewSpec(ViewSpec viewSpec, IReadOnlyList<int>? selection = null)
    {
        var viewInfo = new ViewInfo(TransformedViewInfo.ParentColumn, viewSpec);
        if (_transformer != null)
            viewInfo = _transformer.UntransformView(viewInfo, Array.Empty<PropertyPath>()).Key;
        SetViewInfo(viewInfo, selection);
    }

    private void SetViewInfo(ViewInfo viewInfo, IReadOnlyList<int>? selection = null)
    {
        _undoStack.RemoveRange(_undoIndex, _undoStack.Count - _undoIndex);
        _undoStack.Add((viewInfo, selection ?? Array.Empty<int>()));
        _undoIndex = _undoStack.Count;
        ViewInfo = viewInfo;
        OnViewChange(selection);
    }

    private void MoveInUndoStack(int direction)
    {
        int index = _undoIndex + direction;
        if (index < 1 || index > _undoStack.Count)
            return;
        _undoIndex = index;
        var (viewInfo, selection) = _undoStack[_undoIndex - 1];
        ViewInfo = viewInfo;
        OnViewChange(selection);
    }

    private void OnViewChange(IReadOnlyList<int>? selection)
    {
        if (_updating)
            return;
        _updating = true;
        try
        {
            _undo.IsEnabled = _undoIndex > 1;
            _redo.IsEnabled = _undoIndex < _undoStack.Count;
            _columnsTab.OnViewChange(selection);
            _filterTab.OnViewChange();
            _source.Text = SourceText(ViewInfo.ViewSpec);
            UpdateUiModes();
            UpdatePivots();
        }
        finally
        {
            _updating = false;
        }
    }

    private static string SourceText(ViewSpec viewSpec)
    {
        var writer = new StringWriter();
        new XmlSerializer(typeof(ViewSpecList)).Serialize(writer, new ViewSpecList(new[] { viewSpec }));
        return writer.ToString();
    }

    /// <summary>As PivotReplicateAndIsotopeLabelWidget.OnViewChange.</summary>
    private void UpdatePivots()
    {
        if (_transformer == null)
            return;
        var viewSpec = ViewInfo.ViewSpec;
        var pivoted = IsotopeLabelPivot.PivotIsotopeLabel(viewSpec, true);
        var unpivoted = IsotopeLabelPivot.PivotIsotopeLabel(viewSpec, false);
        if (pivoted.Equals(unpivoted))
        {
            _pivotIsotopeLabel.IsChecked = null;
            _pivotIsotopeLabel.IsEnabled = false;
        }
        else
        {
            _pivotIsotopeLabel.IsEnabled = true;
            _pivotIsotopeLabel.IsChecked = viewSpec.Equals(unpivoted) ? false : viewSpec.Equals(pivoted) ? true : null;
        }
        _pivotReplicate.IsChecked = !viewSpec.SublistId.StartsWith(SublistPaths.GetReplicateSublist(ViewInfo.ParentColumn.PropertyType));
    }

    private void SetPivotIsotopeLabel(bool pivot)
    {
        SetViewInfo(new ViewInfo(ViewInfo.ParentColumn, IsotopeLabelPivot.PivotIsotopeLabel(ViewInfo.GetViewSpec(), pivot)));
    }

    private void SetPivotReplicate(bool pivot)
    {
        var viewSpec = ViewInfo.GetViewSpec();
        viewSpec = viewSpec.SetSublistId(pivot ? PropertyPath.Root : SublistPaths.GetReplicateSublist(ViewInfo.ParentColumn.PropertyType));
        SetViewInfo(new ViewInfo(ViewInfo.ParentColumn, viewSpec));
    }

    /// <summary>
    /// The UI modes the report's captions can be in, as UiModeChoices.AvailableModes offers them for the
    /// document: a proteomic document's reports cannot be in small molecule terms, nor the reverse.
    /// </summary>
    private void UpdateUiModes()
    {
        var documentType = (ViewInfo.ParentColumn.DataSchema as SkylineDataSchema)?.Document.DocumentType;
        var choices = UiModeChoice.ALL.Where(choice =>
            documentType == SrmDocument.DOCUMENT_TYPE.proteomic ? choice.Name != UiModes.SMALL_MOLECULES
            : documentType == SrmDocument.DOCUMENT_TYPE.small_molecules ? choice.Name != UiModes.PROTEOMIC
            : true).ToList();
        _uiMode.ItemsSource = choices;
        _uiMode.SelectedItem = choices.FirstOrDefault(choice => choice.Name == ViewInfo.ParentColumn.UiMode);
        _uiMode.IsVisible = choices.Count > 1;
    }

    private void ChangeUiMode(string uiMode)
    {
        if (uiMode == ViewInfo.ParentColumn.UiMode)
            return;
        var parentColumn = ColumnDescriptor.RootColumn(ViewInfo.ParentColumn.DataSchema, ViewInfo.ParentColumn.PropertyType, uiMode);
        SetViewInfo(new ViewInfo(parentColumn, ViewInfo.GetViewSpec().SetUiMode(uiMode)));
    }

    private FieldTree ActiveFields => _tabs.SelectedIndex == 1 ? _filterTab.Fields : _columnsTab.Fields;

    /// <summary>As ViewEditor.ShowFindDialog: the Find Column window, opened once and kept beside the editor.</summary>
    private void ShowFindDialog()
    {
        var findColumnDlg = OwnedWindows.OfType<FindColumnDlg>().FirstOrDefault();
        if (findColumnDlg != null)
        {
            findColumnDlg.Activate();
            return;
        }
        new FindColumnDlg(this).Show(this);
    }

    /// <summary>
    /// Selects the next column, or the one before, in the order a breadth-first walk of the tree meets them,
    /// whose caption has the text in it, going round past the last. As FindColumnDlg, the walk stops after a
    /// limit, since the columns can go on forever. False when no column has the text.
    /// </summary>
    public bool FindColumn(string text, bool matchCase, bool forward)
    {
        const int MAX_COLUMNS_TO_SEARCH = 100000;
        var fields = ActiveFields;
        if (string.IsNullOrEmpty(text) || fields.RootColumn == null)
            return false;
        if (_tabs.SelectedIndex > 1)
            _tabs.SelectedIndex = 0;
        var comparison = matchCase ? StringComparison.CurrentCulture : StringComparison.CurrentCultureIgnoreCase;
        var selected = fields.SelectedNode?.TreeColumn.PropertyPath;
        var matches = new List<PropertyPath>();
        int selectedIndex = -1;
        var queue = new Queue<ColumnDescriptor>(fields.ListChildren(fields.RootColumn));
        for (int count = 0; queue.Count > 0 && count < MAX_COLUMNS_TO_SEARCH; count++)
        {
            var column = queue.Dequeue();
            if (Equals(column.PropertyPath, selected))
                selectedIndex = matches.Count;
            if (column.GetColumnCaption(ColumnCaptionType.localized).Contains(text, comparison))
                matches.Add(column.PropertyPath);
            // Searching forward needs only the first match past the selected column
            if (forward && (selected == null ? matches.Count > 0 : selectedIndex >= 0 && matches.Count > selectedIndex + 1))
                break;
            foreach (var child in fields.ListChildren(column))
                queue.Enqueue(child);
        }
        if (matches.Count == 0)
            return false;
        bool selectedMatches = selectedIndex >= 0 && selectedIndex < matches.Count && Equals(matches[selectedIndex], selected);
        int index;
        if (forward)
            index = selectedIndex < 0 ? 0 : selectedMatches ? selectedIndex + 1 : selectedIndex;
        else
            index = selectedIndex < 0 ? matches.Count - 1 : selectedIndex - 1;
        if (index >= matches.Count)
            index = 0;
        if (index < 0)
            index = matches.Count - 1;
        fields.SelectColumn(matches[index]);
        return true;
    }

    private void ShowDocumentation()
    {
        var generator = new DocumentationGenerator(TransformedViewInfo.ParentColumn) { IncludeHidden = ShowHiddenFields };
        var path = Path.Combine(Path.GetTempPath(), @"SkylineReportColumns.html");
        File.WriteAllText(path, generator.GetDocumentationHtmlPage());
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void OkDialog()
    {
        var name = _name.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
            ShowError("Report name cannot be blank.");
        else if (_otherNames.Contains(name))
            ShowError("There is already a report named '" + name + "'.");
        else
        {
            Settings.Default.AlphabeticalReportEditor = Alphabetical;
            Close(ViewInfo.GetViewSpec().SetName(name));
        }
    }

    private void ShowError(string message)
    {
        _name.Focus();
        _ = MessageDialog.ShowAsync(this, message, MainWindow.AppName);
    }

    private sealed record UiModeChoice(string Name, string Label)
    {
        public static readonly IReadOnlyList<UiModeChoice> ALL = new[]
        {
            new UiModeChoice(UiModes.PROTEOMIC, "Proteomics"),
            new UiModeChoice(UiModes.SMALL_MOLECULES, "Small Molecules"),
            new UiModeChoice(UiModes.MIXED, "Mixed"),
        };

        public override string ToString() => Label;
    }
}
