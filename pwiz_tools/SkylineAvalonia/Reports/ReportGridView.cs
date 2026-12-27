/*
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

using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Attributes;
using pwiz.Common.DataBinding.Internal;
using pwiz.Common.DataBinding.Layout;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.DocSettings.AbsoluteQuantification;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Hibernate;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Reports.Editor;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// An image a grid cell shows at its right, beside its text, which a click acts on. The icon is drawn
/// when there is one, else the text.
/// </summary>
internal sealed record CellImage(IImage? Icon, string Text, string ToolTip, Action Click);

/// <summary>A report the grid can show: its view, the layout saved with it, and where its rows come from.</summary>
internal sealed record ReportChoice(string Name, ViewInfo ViewInfo, ViewLayout? Layout, IRowSource RowSource)
{
    public override string ToString() => Name;
}

/// <summary>
/// A Skyline live report, as Skyline's DataboundGridControl: a tool bar like its NavBar, with the Reports
/// drop-down, the Group/Total button that pivots the rows, and Find; then the rows of the chosen report. The
/// report is run by pwiz.Common's query, as a grid's BindingListSource runs it, with the grid's transforms -
/// the pivots of the Pivot Editor, and the sorts and filters of the column headers' menu - on top of what
/// the report itself filters, sorts and pivots, and the cells are formatted as an export formats them, with
/// the number formats chosen for the columns. Clicking a column header shows its menu, as in Skyline, and
/// clicking a link in a cell, as a target's name, selects that target.
/// When the replicates are pivoted into columns, the columns that are the same in every row, as the
/// replicate's own, are shown in a grid of their own above the rows, as Skyline shows them.
/// </summary>
internal class ReportGridView : UserControl, IScrollToCurrent, IRealizeAllRows, IContextMenuHost
{
    /// <summary>The name the AI Connector knows the grid of rows by, its name in Skyline.</summary>
    public const string MAIN_GRID_NAME = "boundDataGridView";
    /// <summary>The name the AI Connector knows the grid of replicate columns by, its name in Skyline.</summary>
    public const string REPLICATE_GRID_NAME = "replicatePivotDataGridView";
    private const int MAX_PIVOT_COLUMN_COUNT = 2000;

    private readonly Button _reportsButton = new() { Content = "Reports", Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock _reportName = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 8, 0) };
    private readonly SplitButton _groupButton = new() { Content = "⊞", Margin = new Thickness(0, 0, 8, 0) };
    private readonly SplitButton _clusterButton = new() { Content = "▦", Margin = new Thickness(0, 0, 8, 0) };
    // As the NavBar's Delete button, shown when the rows are of targets
    private readonly Button _copyButton = new() { Content = "Copy", Margin = new Thickness(0, 0, 8, 0) };
    private static readonly Avalonia.Input.KeyModifiers COMMAND_KEY =
        OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control;
    private readonly Button _deleteButton = new() { Content = "Delete", IsVisible = false, Margin = new Thickness(0, 0, 8, 0) };
    private const double MIN_FIND_WIDTH = 60, MAX_FIND_WIDTH = 200;
    // The most rows that are all made for an image taller than the window shows, which takes longer the more
    // there are; a grid with more is drawn with the rows the window shows
    private const int MAX_ALL_ROWS = 200;
    private readonly TextBox _find = new() { Width = MAX_FIND_WIDTH, MinWidth = MIN_FIND_WIDTH };
    private readonly TextBlock _records = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), Foreground = Brushes.DimGray };
    private readonly TextBlock _note = new() { Margin = new Thickness(6, 0, 6, 4), Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _message = new()
    {
        Margin = new Thickness(24), Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
    };
    private readonly TextGrid _replicateGrid = new() { Name = REPLICATE_GRID_NAME, MaxHeight = 160, IsVisible = false, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TableView _table;
    private readonly AvaloniaList<ReportRow> _shown = new();
    private readonly DsvWriter _formatter = new(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture, '\t');
    private readonly Grid _toolbar = new() { Margin = new Thickness(4) };
    private readonly StackPanel _toolbarItems = new() { Orientation = Orientation.Horizontal };
    private IReadOnlyList<ReportChoice> _reports = Array.Empty<ReportChoice>();
    private ReportChoice? _current;
    private TransformStack _transformStack = TransformStack.EMPTY;
    private ColumnFormats _columnFormats = new();
    private TransformResults? _transformResults;
    private ItemProperties _columns = ItemProperties.EMPTY;
    // The columns the grid of rows shows, as indexes into _columns: all but the replicates' own columns
    // when those have a grid of their own
    private IReadOnlyList<int> _shownColumns = Array.Empty<int>();
    private object?[][] _replicateValues = Array.Empty<object?[]>();
    private CancellationTokenSource? _running;
    private string? _preferredReport;
    private bool _settingFind;

    public ReportGridView()
    {
        _reportsButton.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        ((MenuFlyout)_reportsButton.Flyout).Opening += (_, _) => FillReportsMenu();
        ((MenuFlyout)_reportsButton.Flyout).Opened += (_, _) => ShowFilledItems((MenuFlyout)_reportsButton.Flyout);
        ToolTip.SetTip(_groupButton, "Group/Total");
        _groupButton.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        ((MenuFlyout)_groupButton.Flyout).Opening += (_, _) => FillGroupTotalMenu();
        ((MenuFlyout)_groupButton.Flyout).Opened += (_, _) => ShowFilledItems((MenuFlyout)_groupButton.Flyout);
        _groupButton.Click += (_, _) => ShowPivotEditor(false);
        // As DataboundGridControl adds to its NavBar's ClusterSplitButton
        ToolTip.SetTip(_clusterButton, "Cluster");
        var clusterMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var showHeatMap = new MenuItem { Header = "Show Heat Map" };
        showHeatMap.Click += (_, _) => ShowHeatMap();
        clusterMenu.Items.Add(showHeatMap);
        var showPcaPlot = new MenuItem { Header = "Show PCA Plot" };
        showPcaPlot.Click += (_, _) => ShowPcaPlot();
        clusterMenu.Items.Add(showPcaPlot);
        _clusterButton.Flyout = clusterMenu;
        _clusterButton.Click += (_, _) => _clusterButton.Flyout.ShowAt(_clusterButton);
        _table =new TableView { ItemsSource = _shown, SelectionMode = SelectionMode.Multiple, CanUserResizeColumns = true, Name = MAIN_GRID_NAME };
        _table.SelectionChanged += (_, _) => SelectedRowChanged?.Invoke(this, EventArgs.Empty);
        _table.SelectionChanged += (_, _) => ShowRecordPosition();
        _deleteButton.Click += (_, _) => DeleteSelectedRows();
        // As BoundDataGridView, whose Delete key deletes the selected rows' targets, and clears cells in other grids
        _table.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Delete && e.KeyModifiers == Avalonia.Input.KeyModifiers.None && (CanDeleteRows || CanClearCells))
            {
                if (CanDeleteRows)
                    DeleteSelectedRows();
                else
                    ChangeSelectedCells(ClearCells);
                e.Handled = true;
            }
        };
        var contextMenu = new ContextMenu();
        contextMenu.Opening += (_, _) => FillContextMenu(contextMenu);
        FillContextMenu(contextMenu); // A menu without items does not open
        _table.ContextMenu = contextMenu;
        // As BoundDataGridView: Ctrl+C copies the selected rows, and Ctrl+V pastes at the current cell. A box
        // being typed in keeps its own copy and paste.
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != COMMAND_KEY || e.Source is TextBox)
                return;
            if (e.Key == Avalonia.Input.Key.C)
                CopySelectedRows();
            else if (e.Key == Avalonia.Input.Key.V)
                PasteFromClipboard();
            else
                return;
            e.Handled = true;
        };
        _copyButton.Click += (_, _) => SetClipboardText(GetText());
        ToolTip.SetTip(_copyButton, "Copy all rows, with the column headers");
        _find.TextChanged += (_, _) =>
        {
            if (!_settingFind)
                SetRowFilter(TopRowFilter.SetText(_find.Text, false));
        };
        _replicateGrid.CellTapped += (column, row) => ClickReplicateCell(column, row);

        // The buttons and the record count keep their widths, and the Find box at the right end takes what is
        // left, down to its least width
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_reportsButton);
        left.Children.Add(_reportName);
        left.Children.Add(_groupButton);
        left.Children.Add(_clusterButton);
        left.Children.Add(_deleteButton);
        left.Children.Add(_copyButton);
        // The label first, so it names the box
        var findLabel = new TextBlock { Text = "Find:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        var find = new StackPanel { Orientation = Orientation.Horizontal };
        find.Children.Add(findLabel);
        find.Children.Add(_find);
        var toolbar = _toolbar;
        toolbar.ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto");
        Grid.SetColumn(_records, 1);
        Grid.SetColumn(_toolbarItems, 3);
        Grid.SetColumn(find, 4);
        toolbar.Children.Add(left);
        toolbar.Children.Add(_records);
        toolbar.Children.Add(_toolbarItems);
        toolbar.Children.Add(find);
        toolbar.LayoutUpdated += (_, _) =>
        {
            double others = left.DesiredSize.Width + _records.DesiredSize.Width + _toolbarItems.DesiredSize.Width + findLabel.DesiredSize.Width;
            double width = Math.Clamp(Math.Floor(toolbar.Bounds.Width - others), MIN_FIND_WIDTH, MAX_FIND_WIDTH);
            if (toolbar.Bounds.Width > 0 && Math.Abs(width - _find.Width) >= 1)
                _find.Width = width;
        };

        var panel = new DockPanel();
        DockPanel.SetDock(toolbar, PanelDock.Top);
        DockPanel.SetDock(_note, PanelDock.Top);
        DockPanel.SetDock(_replicateGrid, PanelDock.Top);
        panel.Children.Add(toolbar);
        panel.Children.Add(_note);
        panel.Children.Add(_replicateGrid);
        // A message, when there is one, stands in the middle of the empty grid.
        var tableArea = new Panel { Background = Brushes.Transparent, Children = { _table, _message } };
        // A grid with no rows still takes the keyboard when clicked, so that a paste reaches it
        tableArea.PointerPressed += (_, _) =>
        {
            if (_shown.Count == 0)
                _table.Focus();
        };
        panel.Children.Add(tableArea);
        Content = panel;
    }

    /// <summary>
    /// Adds a control at the right end of the tool bar, left of Find, as a form of Skyline's adds one to
    /// its grid's navigation bar.
    /// </summary>
    protected void AddToolbarItem(Control control)
    {
        // Apart from Find, which follows it
        control.Margin = new Thickness(control.Margin.Left, control.Margin.Top, Math.Max(control.Margin.Right, 12), control.Margin.Bottom);
        // Each new one to the left of the ones before it
        _toolbarItems.Children.Insert(0, control);
    }

    /// <summary>The row selected in the grid, as the report's row object (a Peptide, an AuditLogRow...).</summary>
    public object? SelectedRowValue => (_table.SelectedItem as ReportRow)?.Item.Value;

    /// <summary>The row objects of the rows selected, in the order the grid shows them.</summary>
    protected IEnumerable<object?> SelectedRowValues => SelectedRowsInOrder().Select(row => row.Item.Value);

    public event EventHandler? SelectedRowChanged;

    /// <summary>
    /// Raised when the grid shows the rows of a report, as after it ran again, was sorted or filtered, for
    /// the graphs drawn from the rows, as WinForms' BindingListSource.ListChanged.
    /// </summary>
    public event Action? RowsShown;

    /// <summary>Raised when the grid shows another report, with its name, or null when it shows none.</summary>
    public event Action<string?>? ReportNameChanged;

    /// <summary>Raised by the Cluster button's Show Heat Map, for the window to show the heat map of the rows.</summary>
    public event Action<ReportGridView>? HeatMapRequested;

    /// <summary>Raised by the Cluster button's Show PCA Plot, for the window to show the PCA plot of the rows.</summary>
    public event Action<ReportGridView>? PcaPlotRequested;

    /// <summary>The report's row objects (a FoldChangeRow, a Peptide...) in the order the grid shows them.</summary>
    public IReadOnlyList<object?> RowValues => _allRows.Select(row => row.Item.Value).ToList();

    /// <summary>The rows the grid shows with their columns, as BindingListSource.ReportResults, or null before a report ran.</summary>
    public ReportResults? Results => _current == null ? null : _transformResults?.PivotedRows;

    /// <summary>The name of the report shown, or null.</summary>
    public string? ReportName => _current?.Name;

    /// <summary>True when the report shown is one the user saved, not one the grid has built in.</summary>
    public bool IsSavedReport => _current != null && IsSaved(_current);

    /// <summary>The data schema of the report shown, or null.</summary>
    public DataSchema? ReportDataSchema => DataSchema;

    /// <summary>
    /// What the grid is, as WinForms' DataGridId names it in the title of a heat map of it, such as
    /// "Document Grid" or "Group Comparison (name)".
    /// </summary>
    public string DataGridTitle { get; set; } = string.Empty;

    /// <summary>
    /// The window the grid's dialogs belong to when the grid is not shown in one, as when another panel's
    /// tab is in front of it.
    /// </summary>
    public Window? DefaultOwner { get; set; }

    /// <summary>
    /// False for a grid that shows only the report it was given, as a preview of a report does, without the
    /// Reports drop-down.
    /// </summary>
    public bool ShowReportsMenu
    {
        get => _reportsButton.IsVisible;
        set => _reportsButton.IsVisible = value;
    }

    /// <summary>The window the grid's dialogs belong to: the one showing it, else <see cref="DefaultOwner"/>.</summary>
    protected Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window ?? DefaultOwner;

    /// <summary>As DataboundGridControl.ShowHeatMap: asks the window to show the heat map of the rows shown.</summary>
    public void ShowHeatMap()
    {
        if (Results != null && !IsRunning)
            HeatMapRequested?.Invoke(this);
    }

    /// <summary>As DataboundGridControl.ShowPcaPlot: asks the window to show the PCA plot of the rows shown.</summary>
    public void ShowPcaPlot()
    {
        if (Results != null && !IsRunning)
            PcaPlotRequested?.Invoke(this);
    }

    /// <summary>
    /// Offers these reports, keeping the one shown if it is still among them (by name), else
    /// showing <paramref name="defaultName"/> or the first.
    /// </summary>
    public void SetReports(IReadOnlyList<ReportChoice> reports, string? defaultName = null)
    {
        var current = _preferredReport ?? _current?.Name;
        _preferredReport = null;
        _reports = reports;
        var choice = reports.FirstOrDefault(r => r.Name == current)
                     ?? reports.FirstOrDefault(r => r.Name == defaultName)
                     ?? reports.FirstOrDefault();
        if (choice != null)
            Run(choice);
        else
            ShowEmpty();
    }

    /// <summary>Shows a message in place of rows, for a grid that has nothing to show yet.</summary>
    public void ShowMessage(string message)
    {
        _running?.Cancel();
        _reports = Array.Empty<ReportChoice>();
        ShowEmpty();
        _records.Text = string.Empty;
        _message.Text = message;
        _message.IsVisible = true;
    }

    /// <summary>A note above the rows, kept until the next report runs.</summary>
    public void ShowStatus(string text)
    {
        _note.Text = text;
        _note.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>
    /// How the report editor shows this grid's columns: the Document Grid's lists the columns that follow
    /// a replicate as Skyline does, and offers to pivot replicates and isotope labels.
    /// </summary>
    protected virtual IViewTransformer? ViewTransformer => null;

    /// <summary>
    /// The user's saved reports changed: offer the reports again, showing <paramref name="reportName"/>.
    /// A grid that offers no saved reports does nothing.
    /// </summary>
    protected virtual void ReportsChanged(string? reportName)
    {
    }

    /// <summary>Asks the next <see cref="SetReports"/> to show this report.</summary>
    protected void PreferReport(string? reportName)
    {
        _preferredReport = reportName;
    }

    private static bool IsSaved(ReportChoice choice) => Equals(choice.ViewInfo.ViewGroup, PersistedViews.MainGroup);

    private DataSchema? DataSchema => _current?.ViewInfo.DataSchema;

    // ===== The Reports drop-down, as NavBar.NavBarButtonViewsOnDropDownOpening =====

    private void FillReportsMenu()
    {
        var menu = (MenuFlyout)_reportsButton.Flyout!;
        menu.Items.Clear();
        var builtIn = _reports.Where(choice => !IsSaved(choice)).ToList();
        var saved = _reports.Where(IsSaved).ToList();
        foreach (var group in new[] { builtIn, saved }.Where(group => group.Count > 0))
        {
            foreach (var choice in group)
            {
                var item = new MenuItem
                {
                    Header = choice.Name, ToggleType = MenuItemToggleType.CheckBox, IsChecked = ReferenceEquals(choice, _current),
                    FontStyle = IsSaved(choice) ? FontStyle.Italic : FontStyle.Normal,
                };
                var chosen = choice;
                item.Click += (_, _) => Run(chosen);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
        }
        if (_current == null)
            return;
        bool isSaved = IsSaved(_current);
        var edit = new MenuItem { Header = isSaved ? "Edit Report..." : "Customize Report..." };
        edit.Click += (_, _) => EditReport();
        menu.Items.Add(edit);
        if (isSaved)
        {
            var delete = new MenuItem { Header = "Delete Report" };
            delete.Click += (_, _) => DeleteReport();
            menu.Items.Add(delete);
        }
        if (DataSchema is SkylineDataSchema && DefaultOwner is MainWindow)
        {
            var manage = new MenuItem { Header = "Manage Reports..." };
            manage.Click += (_, _) => ManageReports();
            menu.Items.Add(manage);
        }
    }

    /// <summary>
    /// Makes an open flyout's menu show the items its Opening handler gave it. The menu is made before that
    /// handler runs and does not show the items it then adds, so it is given the flyout's items again.
    /// </summary>
    private static void ShowFilledItems(MenuFlyout flyout)
    {
        if (flyout.Popup.Child is ItemsControl menu && menu.ItemCount != flyout.Items.Count)
        {
            menu.ItemsSource = null;
            menu.ItemsSource = flyout.Items;
        }
    }

    /// <summary>As NavBar.ManageViews: the user's saved reports, offered again once the dialog closes.</summary>
    private void ManageReports()
    {
        if (DataSchema is not SkylineDataSchema dataSchema || DefaultOwner is not MainWindow mainWindow || OwnerWindow is not { } owner)
            return;
        string? reportName = _current?.Name;
        new ManageViewsForm(new SkylineViewContext(dataSchema), mainWindow.FileDialogs).ShowDialog(owner).ContinueWith(
            _ => ReportsChanged(_current?.Name ?? reportName), TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Edits the report shown, as NavBar.CustomizeView: a built-in report is edited as a new report without a
    /// name, and is saved among the user's reports (the Main group).
    /// </summary>
    protected void EditReport()
    {
        var current = _current;
        if (current == null || OwnerWindow is not { } owner)
            return;
        bool saved = IsSaved(current);
        var viewSpec = current.ViewInfo.GetViewSpec();
        if (!saved)
            viewSpec = viewSpec.SetName(string.Empty);
        var viewInfo = new ViewInfo(current.ViewInfo.ParentColumn, viewSpec);
        var savedReports = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;
        var editor = new ViewEditor(viewInfo, ViewTransformer, savedReports.ViewSpecs.Select(spec => spec.Name));
        string? originalName = saved ? current.Name : null;
        editor.ShowDialog<ViewSpec?>(owner).ContinueWith(task =>
        {
            var newViewSpec = task.Result;
            if (newViewSpec == null)
                return;
            var list = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;
            list = list.ReplaceView(originalName, new ViewSpecLayout(newViewSpec, list.GetViewLayouts(newViewSpec.Name)));
            SaveReports(list);
            ReportsChanged(newViewSpec.Name);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void DeleteReport()
    {
        var current = _current;
        if (current == null || !IsSaved(current))
            return;
        var list = Settings.Default.PersistedViews.GetViewSpecList(PersistedViews.MainGroup.Id) ?? ViewSpecList.EMPTY;
        SaveReports(list.ReplaceView(current.Name, null));
        ReportsChanged(null);
    }

    private static void SaveReports(ViewSpecList list)
    {
        SkylineViewContext.SaveViewSpecList(PersistedViews.MainGroup.Id, list);
    }

    // ===== The Group/Total button, as NavBar.UpdateGroupTotalDropdown and PivotEditor.ShowPivotEditor =====

    private void FillGroupTotalMenu()
    {
        var menu = (MenuFlyout)_groupButton.Flyout!;
        menu.Items.Clear();
        var dataSchema = DataSchema;
        if (!_transformStack.IsEmpty && dataSchema != null)
        {
            var transforms = new MenuItem { Header = "Transforms" };
            for (int i = 0; i <= _transformStack.RowTransforms.Count; i++)
            {
                var stack = _transformStack.ChangeStackIndex(i);
                var transform = stack.CurrentTransform;
                var item = new MenuItem
                {
                    Header = transform == null ? "No Transforms" : transform.Summary,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = i == _transformStack.StackIndex,
                };
                if (transform != null)
                    ToolTip.SetTip(item, transform.GetDescription(dataSchema));
                item.Click += (_, _) => SetTransformStack(stack);
                transforms.Items.Add(item);
            }
            menu.Items.Add(transforms);
        }
        var newPivot = new MenuItem { Header = "New Pivot..." };
        newPivot.Click += (_, _) => ShowPivotEditor(true);
        menu.Items.Add(newPivot);
        if (_transformStack.CurrentTransform is PivotSpec)
        {
            var modifyPivot = new MenuItem { Header = "Modify Current Pivot..." };
            modifyPivot.Click += (_, _) => ShowPivotEditor(false);
            menu.Items.Add(modifyPivot);
        }
    }

    /// <summary>
    /// Shows the Pivot Editor, as PivotEditor.ShowPivotEditor: it changes the pivot on top of the grid's
    /// transforms, or, when there is none or <paramref name="alwaysAddNewLevel"/>, adds one on top.
    /// </summary>
    private void ShowPivotEditor(bool alwaysAddNewLevel)
    {
        var transformResults = _transformResults;
        var dataSchema = DataSchema;
        if (transformResults == null || dataSchema == null || IsRunning || OwnerWindow is not { } owner)
            return;
        var currentPivotSpec = alwaysAddNewLevel ? null : transformResults.RowTransform as PivotSpec;
        var allProperties = currentPivotSpec == null
            ? transformResults.PivotedRows.ItemProperties
            : transformResults.Parent.PivotedRows.ItemProperties;
        if (allProperties.Count > MAX_PIVOT_COLUMN_COUNT)
        {
            _ = MessageDialog.ShowAsync(owner, string.Format(CultureInfo.CurrentCulture,
                "The Pivot Editor cannot be shown because there are more than {0} columns.", MAX_PIVOT_COLUMN_COUNT), MainWindow.AppName);
            return;
        }
        var stackBefore = _transformStack;
        var editor = new PivotEditor(dataSchema, allProperties, currentPivotSpec ?? PivotSpec.EMPTY);
        editor.ShowDialog<PivotSpec?>(owner).ContinueWith(task =>
        {
            var pivotSpec = task.Result;
            if (pivotSpec == null)
                return;
            SetTransformStack(currentPivotSpec == null
                ? stackBefore.PushTransform(pivotSpec)
                : stackBefore.Predecessor.PushTransform(pivotSpec));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ===== The grid's transforms =====

    /// <summary>The filter on top of the grid's transforms, as BindingListView.RowFilter: Find's text, and the column headers' sorts and filters.</summary>
    private RowFilter TopRowFilter => _transformStack.CurrentTransform as RowFilter ?? RowFilter.Empty;

    /// <summary>Changes the filter on top of the grid's transforms, or adds one there, as BindingListView.RowFilter.</summary>
    private void SetRowFilter(RowFilter rowFilter)
    {
        if (Equals(TopRowFilter, rowFilter))
            return;
        if (_transformStack.CurrentTransform is RowFilter)
        {
            SetTransformStack(rowFilter.IsEmpty
                ? _transformStack.Predecessor.TrimTop()
                : _transformStack.Predecessor.PushTransform(rowFilter));
        }
        else
        {
            SetTransformStack(_transformStack.PushTransform(rowFilter));
        }
    }

    private void SetTransformStack(TransformStack transformStack)
    {
        _transformStack = transformStack;
        ShowFindText();
        Requery();
    }

    private void ShowFindText()
    {
        _settingFind = true;
        try
        {
            _find.Text = TopRowFilter.Text ?? string.Empty;
        }
        finally
        {
            _settingFind = false;
        }
    }

    /// <summary>Sorts by a column first, keeping the other sorts after it, as DataboundGridControl.SetSortDirection.</summary>
    private void SetSortDirection(DataPropertyDescriptor propertyDescriptor, ListSortDirection direction)
    {
        var sorts = new List<ListSortDescription> { new(propertyDescriptor, direction) };
        sorts.AddRange(TopRowFilter.GetListSortDescriptionCollection(_columns).OfType<ListSortDescription>()
            .Where(sort => sort.PropertyDescriptor?.Name != propertyDescriptor.Name));
        SetRowFilter(TopRowFilter.ChangeListSortDescriptionCollection(new ListSortDescriptionCollection(sorts.ToArray())));
    }

    // ===== A column's menu, as DataboundGridControl's contextMenuStrip =====

    /// <summary>The captions of the columns the grid of rows shows, in order.</summary>
    public IReadOnlyList<string> ColumnCaptions => _shownColumns.Select(i => _columns[i].DisplayName).ToList();

    /// <summary>The menu of the shown column with this caption, as clicking its header shows it, or null when no column has it.</summary>
    public MenuFlyout? ColumnMenu(string caption)
    {
        int index = _shownColumns.FirstOrDefault(i => string.Equals(_columns[i].DisplayName, caption, StringComparison.CurrentCultureIgnoreCase), -1);
        return index < 0 ? null : BuildColumnMenu(index);
    }

    /// <summary>As DataboundGridControl.UpdateContextMenuItems, for one of <see cref="_columns"/>.</summary>
    private MenuFlyout BuildColumnMenu(int column)
    {
        var propertyDescriptor = _columns[column];
        var rowFilter = TopRowFilter;
        bool sortable = !propertyDescriptor.Attributes.OfType<ExpensiveAttribute>().Any();
        var columnId = ColumnId.GetColumnId(propertyDescriptor);
        var firstSort = rowFilter.ColumnSorts.FirstOrDefault();
        ListSortDirection? sortDirection = Equals(firstSort?.ColumnId, columnId) ? firstSort!.ListSortDirection : null;
        var menu = new MenuFlyout();
        MenuItem Add(string header, bool enabled, Action action, bool? isChecked = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (isChecked.HasValue)
            {
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = isChecked.Value;
            }
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        Add("Sort Ascending", sortable, () => SetSortDirection(propertyDescriptor, ListSortDirection.Ascending), sortDirection == ListSortDirection.Ascending);
        Add("Sort Descending", sortable, () => SetSortDirection(propertyDescriptor, ListSortDirection.Descending), sortDirection == ListSortDirection.Descending);
        Add("Clear Sort", sortable && rowFilter.ColumnSorts.Count > 0,
            () => SetRowFilter(TopRowFilter.ChangeListSortDescriptionCollection(new ListSortDescriptionCollection())));
        menu.Items.Add(new Separator());
        Add("Filter...", sortable, () => ShowQuickFilter(propertyDescriptor));
        Add("Clear Filter", sortable && rowFilter.ColumnFilters.Any(filter => Equals(filter.ColumnId, columnId)),
            () => SetRowFilter(TopRowFilter.SetColumnFilters(TopRowFilter.ColumnFilters.Where(filter => !Equals(filter.ColumnId, columnId)))));
        Add("Clear All Filters", !rowFilter.IsEmptyFilter, () => SetRowFilter(RowFilter.Empty.SetColumnFilters(Array.Empty<RowFilter.ColumnFilter>())
            .ChangeListSortDescriptionCollection(TopRowFilter.GetListSortDescriptionCollection(_columns))));
        menu.Items.Add(new Separator());
        Add("Number Format...", IsFormattable(propertyDescriptor), () => ShowFormatDialog(propertyDescriptor));
        return menu;
    }

    private bool IsFormattable(PropertyDescriptor propertyDescriptor)
    {
        var dataSchema = DataSchema;
        return dataSchema != null && typeof(IFormattable).IsAssignableFrom(dataSchema.GetWrappedValueType(propertyDescriptor.PropertyType));
    }

    /// <summary>As DataboundGridControl's Filter...: the Quick Filter for the column, which changes the grid's filter on OK.</summary>
    private void ShowQuickFilter(DataPropertyDescriptor propertyDescriptor)
    {
        if (OwnerWindow is not { } owner)
            return;
        var form = new QuickFilterForm(propertyDescriptor, TopRowFilter);
        form.ShowDialog<RowFilter?>(owner).ContinueWith(task =>
        {
            if (task.Result != null)
                SetRowFilter(task.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As DataboundGridControl's Number Format...: chooses the format the column's numbers are shown in.</summary>
    private void ShowFormatDialog(DataPropertyDescriptor propertyDescriptor)
    {
        if (OwnerWindow is not { } owner)
            return;
        var columnId = ColumnId.GetColumnId(propertyDescriptor);
        var columnFormat = _columnFormats.GetFormat(columnId);
        var dlg = new ChooseFormatDlg(columnFormat.Format);
        dlg.ShowDialog<bool>(owner).ContinueWith(task =>
        {
            if (!task.Result)
                return;
            _columnFormats.SetFormat(columnId, columnFormat.ChangeFormat(string.IsNullOrEmpty(dlg.FormatText) ? null : dlg.FormatText));
            ShowRows();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ===== The grid as the AI Connector drives it =====

    /// <summary>Whether a report is still running, so the rows shown are not yet its rows.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>The message shown in place of rows, as when a document has no audit log, or null.</summary>
    public string? Message => _message.IsVisible ? _message.Text : null;

    /// <summary>The cell a paste starts at, as a column index and an index into the rows shown.</summary>
    public (int Column, int Row) CurrentCell { get; private set; }

    /// <summary>
    /// True when <paramref name="gridId"/> names the grid of the replicates' own columns, which throws when
    /// the grid shows none; false for the grid of rows.
    /// </summary>
    public bool IsReplicateGrid(string? gridId)
    {
        if (!string.Equals(gridId, REPLICATE_GRID_NAME, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!_replicateGrid.IsVisible)
            throw new InvalidOperationException(@"The grid shows no " + REPLICATE_GRID_NAME + @": it shows one when replicates are pivoted into columns.");
        return true;
    }

    /// <summary>
    /// The grid as Skyline's Copy All copies it, tab-separated, each line ending in a newline: the column headers
    /// and the rows, after, when the replicates' own columns have a grid of their own, a band of those columns
    /// lined up over each replicate's columns and an empty line. For <see cref="REPLICATE_GRID_NAME"/>, the column
    /// headers and rows of the grid of the replicates' own columns.
    /// </summary>
    public string GetText(string? gridId = null)
    {
        if (IsReplicateGrid(gridId))
            return _replicateGrid.GetText();
        var localizer = DataSchema?.DataSchemaLocalizer ?? DataSchemaLocalizer.INVARIANT;
        // As SkylineViewContext.CreateDsvReportExporter
        var dsvWriter = new DsvWriter(localizer.FormatProvider, localizer.Language, '\t');
        if (ReferenceEquals(localizer, DataSchemaLocalizer.INVARIANT))
            dsvWriter.NumberFormatOverride = Formats.RoundTrip;
        var rows = new RowItemList(_transformResults?.PivotedRows.RowItems ?? ReportResults.EMPTY.RowItems)
        {
            ItemProperties = _columns,
            ColumnFormats = _columnFormats,
        };
        var writer = new StringWriter();
        new ReplicatePivotDsvReportExporter(dsvWriter).ExportToTextWriter(writer, rows);
        return writer.ToString();
    }

    /// <summary>
    /// Makes a cell the current one, selecting its row and scrolling to it, and clicks it, as a user's click
    /// does: a cell showing a link, as a target's name, selects that target. A column index counts the columns
    /// the grid shows. For <see cref="REPLICATE_GRID_NAME"/>, clicks a cell of the replicates' grid, whose
    /// Replicate row selects the replicate.
    /// </summary>
    public void SetCurrentCell(string? gridId, int column, int row)
    {
        if (IsReplicateGrid(gridId))
        {
            CheckCell(column, row, _replicateValues.Length == 0 ? 0 : _replicateValues[0].Length, _replicateValues.Length);
            ClickReplicateCell(column, row);
            return;
        }
        // A grid the user adds rows to has a new row after the rows, where a paste adds them
        CheckCell(column, row, _shownColumns.Count, _shown.Count + (CanAddRows ? 1 : 0));
        CurrentCell = (column, row);
        // A click on another cell ends a change under way in one, without making it
        if (_editHost != null)
            EndEdit(_editHost);
        if (row == _shown.Count)
            return;
        _table.SelectedIndex = row;
        ScrollToCurrent();
        ClickCell(_shown[row], _shownColumns[column]);
        // A click on a cell that offers a list of values shows the list
        _shown[row].DropDowns[_shownColumns[column]]?.Invoke();
    }

    /// <summary>
    /// Clicks the image at place <paramref name="image"/> of a cell of the grid of rows, as a user's click on
    /// it does. A column index counts the columns the grid shows. Throws an <see cref="ArgumentException"/>
    /// when the cell shows no image there.
    /// </summary>
    public void ClickCellImage(int column, int row, int image)
    {
        CheckCell(column, row, _shownColumns.Count, _shown.Count);
        var images = CellImages(Value(_shown[row], _shownColumns[column]));
        if (image < 0 || image >= images.Count || images[image] is not { } cellImage)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture,
                @"The cell at column {0}, row {1} shows no image {2}.", column, row, image));
        }
        cellImage.Click();
    }

    /// <summary>Scrolls the grid of rows no further than it takes to show the current cell.</summary>
    public void ScrollToCurrent()
    {
        var (column, row) = CurrentCell;
        if (row >= _shown.Count || column >= _table.Columns.Count)
            return;
        _table.ScrollIntoView(row);
        if (_table.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scrollViewer)
            return;
        double left = _table.Columns.Take(column).Sum(tableColumn => tableColumn.Width.Value);
        double right = left + _table.Columns[column].Width.Value;
        double x = Math.Max(scrollViewer.Offset.X, right - scrollViewer.Viewport.Width);
        scrollViewer.Offset = new Vector(Math.Min(x, left), scrollViewer.Offset.Y);
    }

    /// <summary>
    /// Lays the rows in a panel that makes them all, when there are few enough of them to draw at once, until
    /// the result is disposed.
    /// </summary>
    public IDisposable RealizeAllRows()
    {
        return new ItemsPanelChange(_shown.Count <= MAX_ALL_ROWS ? _table : null,
            new FuncTemplate<Panel?>(() => new StackPanel()));
    }

    /// <summary>
    /// Selects these rows, numbered as the rows shown, and no others, as clicking the first one and Ctrl+clicking
    /// the others does; the first one's first cell becomes the current cell.
    /// </summary>
    public void SelectRows(IReadOnlyList<int> rows)
    {
        foreach (int row in rows)
            CheckCell(0, row, Math.Max(1, _shownColumns.Count), _shown.Count);
        var selectedItems = _table.SelectedItems ?? throw new InvalidOperationException(@"The grid cannot select rows.");
        selectedItems.Clear();
        foreach (int row in rows)
            selectedItems.Add(_shown[row]);
        if (rows.Count > 0)
        {
            CurrentCell = (Math.Min(CurrentCell.Column, Math.Max(0, _shownColumns.Count - 1)), rows[0]);
            _table.ScrollIntoView(rows[0]);
        }
    }

    /// <summary>
    /// True when the Delete button and the Delete key delete the targets of the selected rows, as a view
    /// context's DeleteEnabled.
    /// </summary>
    protected virtual bool CanDeleteRows => false;

    /// <summary>
    /// Copies the selected rows to the clipboard, tab-separated, a line for each row, in the order the grid shows
    /// them; all the rows selected are copied with the column headers, as Copy All copies them.
    /// </summary>
    public void CopySelectedRows()
    {
        var selected = (_table.SelectedItems?.OfType<ReportRow>() ?? Enumerable.Empty<ReportRow>()).ToHashSet();
        if (selected.Count == 0)
            return;
        if (selected.Count == _shown.Count)
        {
            SetClipboardText(GetText());
            return;
        }
        var lines = _shown.Where(selected.Contains)
            .Select(row => string.Join("\t", _shownColumns.Select(column => Text(row, column))));
        SetClipboardText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
    }

    /// <summary>The right-click menu of the rows. Its cell commands are for the current cell's column in the rows selected.</summary>
    public ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        FillContextMenu(menu);
        return menu;
    }

    protected virtual void FillContextMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        AddMenuItem(menu, "Copy", _table.SelectedItems?.Count > 0, CopySelectedRows);
        AddMenuItem(menu, "Paste", _current != null, PasteFromClipboard);
        AddMenuItem(menu, "Fill Down", CanFillDown, () => ChangeSelectedCells(FillDown));
        AddMenuItem(menu, "Clear Cells", CanClearCells, () => ChangeSelectedCells(ClearCells));
    }

    protected static MenuItem AddMenuItem(ContextMenu menu, string header, bool isEnabled, Action action)
    {
        var item = new MenuItem { Header = header, IsEnabled = isEnabled };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    private DataPropertyDescriptor? CurrentColumn =>
        CurrentCell.Column < _shownColumns.Count ? _columns[_shownColumns[CurrentCell.Column]] : null;

    /// <summary>The rows selected, in the order the grid shows them.</summary>
    private IList<ReportRow> SelectedRowsInOrder()
    {
        var selected = (_table.SelectedItems?.OfType<ReportRow>() ?? Enumerable.Empty<ReportRow>()).ToHashSet();
        return _shown.Where(selected.Contains).ToList();
    }

    private bool CanClearCells => !IsRunning && DataSchema is SkylineDataSchema && CurrentColumn is { IsReadOnly: false } && _table.SelectedItems?.Count > 0;

    private bool CanFillDown => CanClearCells && _table.SelectedItems?.Count > 1;

    /// <summary>
    /// As DataboundGridControl.FillDown: gives the current column of each row selected the value it has in the first
    /// of them, as one change of the document. Returns how many cells were set.
    /// </summary>
    public int FillDown()
    {
        if (!CanFillDown)
            return 0;
        var column = CurrentColumn!;
        var rows = SelectedRowsInOrder();
        var value = column.GetValue(rows[0].Item);
        return ModifyCells(@"Fill Down", new BatchModifyInfo(BatchModifyAction.FillDown, ReportName, TopRowFilter), () =>
        {
            foreach (var row in rows.Skip(1))
                column.SetValue(row.Item, value);
            return rows.Count - 1;
        });
    }

    /// <summary>
    /// As the Delete key of WinForms' grid: empties the current column of the rows selected, as one change of the
    /// document. Returns how many cells were set.
    /// </summary>
    public int ClearCells()
    {
        if (!CanClearCells)
            return 0;
        var column = CurrentColumn!;
        var rows = SelectedRowsInOrder();
        return ModifyCells(@"Clear cells", new BatchModifyInfo(BatchModifyAction.Clear, ReportName, TopRowFilter), () =>
        {
            foreach (var row in rows)
                column.SetValue(row.Item, ConvertValue(string.Empty, column));
            return rows.Count;
        });
    }

    // Shows the user why cells could not be changed
    private void ChangeSelectedCells(Func<int> change)
    {
        try
        {
            change();
        }
        catch (Exception e)
        {
            if (OwnerWindow is { } owner)
                _ = MessageDialog.ShowAsync(owner, e.Message, @"Skyline");
        }
    }

    /// <summary>
    /// Changes cells as one change of the document, or none of them when one cannot be set or
    /// <paramref name="setCells"/> gives zero as the number it set.
    /// </summary>
    private int ModifyCells(string description, BatchModifyInfo batchModifyInfo, Func<int> setCells)
    {
        var dataSchema = (SkylineDataSchema)DataSchema!;
        dataSchema.BeginBatchModifyDocument();
        try
        {
            int cellCount = setCells();
            if (cellCount == 0)
                dataSchema.RollbackBatchModifyDocument();
            else
                dataSchema.CommitBatchModifyDocument(description, batchModifyInfo);
            return cellCount;
        }
        catch (Exception)
        {
            dataSchema.RollbackBatchModifyDocument();
            throw;
        }
    }

    private void SetClipboardText(string text)
    {
        TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
    }

    /// <summary>
    /// Pastes the text on the clipboard at the current cell, as <see cref="Paste"/>; in a grid the user adds rows
    /// to, with no row selected, after the last row.
    /// </summary>
    public void PasteFromClipboard()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || IsRunning || _current == null)
            return;
        clipboard.TryGetTextAsync().ContinueWith(task =>
        {
            if (task.IsFaulted || string.IsNullOrEmpty(task.Result))
                return;
            try
            {
                if (_table.SelectedIndex < 0)
                    CurrentCell = (0, CanAddRows ? _shown.Count : 0);
                Paste(task.Result);
            }
            catch (Exception e)
            {
                if (OwnerWindow is { } owner)
                    _ = MessageDialog.ShowAsync(owner, e.Message, @"Skyline");
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Selects the first row whose value <paramref name="isRow"/> accepts, if it is not selected already, and
    /// scrolls to it; the current cell keeps its column.
    /// </summary>
    protected void SelectRowWhere(Func<object?, bool> isRow)
    {
        if (isRow(SelectedRowValue))
            return;
        int index = _shown.ToList().FindIndex(row => isRow(row.Item.Value));
        if (index < 0)
            return;
        _table.SelectedIndex = index;
        _table.ScrollIntoView(index);
        CurrentCell = (Math.Min(CurrentCell.Column, Math.Max(0, _shownColumns.Count - 1)), index);
    }

    /// <summary>The type of the rows of the report shown, as a Peptide, or null.</summary>
    protected Type? ReportRowType => _current?.ViewInfo.ParentColumn.PropertyType;

    /// <summary>The targets that rows of the report stand for, which deleting the rows deletes.</summary>
    protected virtual IEnumerable<SkylineDocNode> DocNodesOf(IEnumerable<object?> rowValues) => rowValues.OfType<SkylineDocNode>();

    /// <summary>
    /// As a view context's Delete: asks, as DeleteNodesAction.DeleteSkylineDocNodes does, whether to delete the
    /// targets of the selected rows, or of the current row when none is selected, then deletes them from the
    /// document as one change.
    /// </summary>
    public void DeleteSelectedRows()
    {
        if (!CanDeleteRows || IsRunning || DataSchema is not SkylineDataSchema { SkylineWindow: { } documentWindow } || OwnerWindow is not { } owner)
            return;
        var rows = (_table.SelectedItems?.OfType<ReportRow>() ?? Enumerable.Empty<ReportRow>()).ToList();
        if (rows.Count == 0 && CurrentCell.Row < _shown.Count)
            rows.Add(_shown[CurrentCell.Row]);
        var deleter = new DocNodeDeleter(DocNodesOf(rows.Select(row => row.Item.Value)));
        if (deleter.DocNodes.Count == 0)
            return;
        MultiButtonMsgDlg.ShowOkCancel(owner, deleter.ConfirmationMessage).ContinueWith(task =>
        {
            if (task.Result)
                deleter.Delete(documentWindow, @"Delete items");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// The images a cell with this value shows beside its text, each at the place its column gives it:
    /// null at the place of an image the cell does not show.
    /// </summary>
    protected virtual IReadOnlyList<CellImage?> CellImages(object? value) => Array.Empty<CellImage?>();

    /// <summary>True for a grid the user adds rows to, as a list's: a paste past its rows adds rows.</summary>
    protected virtual bool CanAddRows => false;

    /// <summary>A new row, whose values a paste sets before <see cref="CommitNewRow"/> adds it.</summary>
    protected virtual RowItem NewRow() => throw new InvalidOperationException(@"The grid has no new row.");

    /// <summary>Adds a new row the paste set values of, as a change of the document through its schema.</summary>
    protected virtual void CommitNewRow(SkylineDataSchema dataSchema, RowItem rowItem)
    {
    }

    private static void CheckCell(int column, int row, int columnCount, int rowCount)
    {
        if (column < 0 || column >= columnCount)
        {
            throw new ArgumentOutOfRangeException(nameof(column), string.Format(CultureInfo.InvariantCulture,
                @"The grid has {0} columns, numbered from 0.", columnCount));
        }
        if (row < 0 || row >= rowCount)
        {
            throw new ArgumentOutOfRangeException(nameof(row), string.Format(CultureInfo.InvariantCulture,
                @"The grid shows {0} rows, numbered from 0.", rowCount));
        }
    }

    /// <summary>A click on a cell: one showing a link, as BoundDataGridView.OnCellContentClick, follows it.</summary>
    private void ClickCell(ReportRow row, int column)
    {
        if (Value(row, column) is ILinkValue link)
            link.ClickEventHandler?.Invoke(this, EventArgs.Empty);
    }

    private void ClickReplicateCell(int column, int row)
    {
        if (row >= 0 && row < _replicateValues.Length && column >= 0 && column < _replicateValues[row].Length &&
            _replicateValues[row][column] is ILinkValue link)
        {
            link.ClickEventHandler?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Pastes tab-separated text at the current cell, filling down and to the right as Skyline's grid does:
    /// read-only columns are skipped, and text past the last column is left out, as is text past the last row
    /// unless the grid adds rows for it. The cells change together, as one change of the document. Returns how
    /// many cells were set.
    /// </summary>
    public int Paste(string text)
    {
        var report = _current ?? throw new InvalidOperationException(@"The grid shows no report.");
        if (IsRunning)
            throw new InvalidOperationException(@"The report is still running. Try again when it shows its rows.");
        if (report.ViewInfo.DataSchema is not SkylineDataSchema dataSchema)
            throw new InvalidOperationException(@"The report " + report.Name + @" cannot be changed.");
        var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var (firstColumn, firstRow) = CurrentCell;
        return ModifyCells(@"Paste", new BatchModifyInfo(BatchModifyAction.Paste, report.Name, RowFilter.Empty, text), () =>
        {
            int cellCount = 0;
            for (int i = 0; i < lines.Length && (CanAddRows || firstRow + i < _shown.Count); i++)
            {
                bool isNewRow = firstRow + i >= _shown.Count;
                var item = isNewRow ? NewRow() : _shown[firstRow + i].Item;
                var values = lines[i].Split('\t');
                for (int j = 0; j < values.Length && firstColumn + j < _shownColumns.Count; j++)
                {
                    var descriptor = _columns[_shownColumns[firstColumn + j]];
                    if (descriptor.IsReadOnly)
                        continue;
                    descriptor.SetValue(item, ConvertValue(values[j], descriptor));
                    cellCount++;
                }
                if (isNewRow)
                    CommitNewRow(dataSchema, item);
            }
            return cellCount;
        });
    }

    /// <summary>
    /// A cell's text as its column's value. A column Skyline imports text into, like Standard Type, reads it
    /// as an import of properties does; otherwise empty is no value, and the type's converter reads the rest.
    /// </summary>
    private object? ConvertValue(string text, PropertyDescriptor descriptor)
    {
        var type = Nullable.GetUnderlyingType(descriptor.PropertyType) ?? descriptor.PropertyType;
        try
        {
            // A normalization method is read as its drop-down list shows it, as Skyline's grid reads a paste into it
            if (type == typeof(NormalizationMethod) && DataSchema is SkylineDataSchema skylineSchema)
            {
                if (text.Length == 0)
                    return null;
                return NormalizationMethod.ListMoleculeNormalizationMethods(skylineSchema.Document)
                           .FirstOrDefault(method => string.Equals(method.ToString(), text, StringComparison.CurrentCulture))
                       ?? throw new FormatException(@"Not a normalization method of this document");
            }
            // A sample type is read as the cell shows it, as "Standard", or by its name, as an import of properties does
            if (type == typeof(SampleType))
            {
                return SampleType.ListSampleTypes().FirstOrDefault(sampleType => string.Equals(sampleType.ToString(), text, StringComparison.CurrentCultureIgnoreCase))
                       ?? SampleType.FromName(text)
                       ?? throw new FormatException(@"Not a sample type");
            }
            if (descriptor is ColumnPropertyDescriptor { DisplayColumn.ColumnDescriptor: { } column } &&
                new TextColumnWrapper(column).Formatter is { } formatter)
            {
                return formatter.ParseValue(CultureInfo.CurrentCulture, text);
            }
            if (type == typeof(string))
                return text;
            if (text.Length == 0)
                return null;
            var converter = descriptor.Converter;
            if (converter != null && converter.CanConvertFrom(typeof(string)))
                return converter.ConvertFromString(null, CultureInfo.CurrentCulture, text);
            return Convert.ChangeType(text, type, CultureInfo.CurrentCulture);
        }
        catch (Exception e)
        {
            throw new FormatException(string.Format(CultureInfo.InvariantCulture,
                @"{0} is not a value of the column {1}: {2}", text, descriptor.DisplayName, e.Message), e);
        }
    }

    // ===== Running the report =====

    /// <summary>
    /// Shows a report. Another report than the one shown starts with the transforms and formats of its saved
    /// layout; the one shown runs again, as after a change of the document, with the grid's.
    /// </summary>
    private void Run(ReportChoice choice)
    {
        if (choice.Name != _current?.Name)
        {
            _transformStack = new TransformStack(choice.Layout?.RowTransforms ?? Enumerable.Empty<IRowTransform>(), 0);
            _columnFormats = new ColumnFormats();
            choice.Layout?.ApplyFormats(_columnFormats);
            CurrentCell = (0, 0);
            ShowFindText();
        }
        _current = choice;
        _deleteButton.IsVisible = CanDeleteRows;
        _reportName.Text = choice.Name;
        ReportNameChanged?.Invoke(choice.Name);
        Requery();
    }

    private void Requery()
    {
        var choice = _current;
        if (choice == null)
            return;
        _running?.Cancel();
        IsRunning = true;
        var cancellation = _running = new CancellationTokenSource();
        var transformStack = _transformStack;
        _records.Text = "Running " + choice.Name + "...";
        ShowStatus(string.Empty);
        _message.IsVisible = false;
        var token = cancellation.Token;
        Task.Run(() =>
        {
            try
            {
                var results = new GridQuery().Run(token, choice.ViewInfo, transformStack, choice.RowSource);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                        Show(results);
                });
            }
            catch (OperationCanceledException)
            {
                // a newer report or document replaced this one
            }
            catch (Exception e)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        ShowEmpty();
                        _message.Text = "Error: " + e.Message;
                        _message.IsVisible = true;
                    }
                });
            }
        }, token);
    }

    private void ShowEmpty()
    {
        _current = null;
        _deleteButton.IsVisible = false;
        _reportName.Text = string.Empty;
        ReportNameChanged?.Invoke(null);
        Show(new TransformResults(null, null, ReportResults.EMPTY));
    }

    private void Show(TransformResults results)
    {
        IsRunning = false;
        _transformResults = results;
        _columns = results.PivotedRows.ItemProperties;
        var rows = results.PivotedRows.RowItems;
        _formatter.ColumnFormats = _columnFormats;
        var replicateColumns = ReplicatePivotColumns.FromItemProperties(_columns);
        var hidden = replicateColumns != null && replicateColumns.HasConstantAndVariableColumns()
            ? replicateColumns.GetReplicateColumnGroups().SelectMany(group => group.Where(replicateColumns.IsConstantColumn)).ToHashSet()
            : new HashSet<ColumnPropertyDescriptor>();
        _shownColumns = Enumerable.Range(0, _columns.Count).Where(i => !(_columns[i] is ColumnPropertyDescriptor column && hidden.Contains(column))).ToList();
        _allRows = rows.Select(item => new ReportRow(item, _columns.Count)).ToList();
        ShowReplicateGrid(hidden.Count == 0 ? null : replicateColumns);
        ShowRows();
        if (CurrentCell.Row >= _shown.Count || CurrentCell.Column >= _shownColumns.Count)
            CurrentCell = (0, 0);
        _filteredFrom = results.RowTransform is RowFilter && results.Parent != null &&
                        results.Parent.PivotedRows.RowCount != results.PivotedRows.RowCount
            ? results.Parent.PivotedRows.RowCount
            : null;
        ShowRecordPosition();
        RowsShown?.Invoke();
    }

    private List<ReportRow> _allRows = new();
    // The number of rows the report had before the grid's own filter left some out, or null when it left none out
    private long? _filteredFrom;

    /// <summary>
    /// Shows which row is the current one and how many there are, as the record navigator of Skyline's grid:
    /// the selected row, or the row of the current cell when none is selected.
    /// </summary>
    private void ShowRecordPosition()
    {
        if (IsRunning)
            return;
        if (_current == null)
        {
            _records.Text = string.Empty;
            return;
        }
        int row = _table.SelectedIndex >= 0 ? _table.SelectedIndex : CurrentCell.Row;
        string text = string.Format(CultureInfo.CurrentCulture, "Record {0:N0} of {1:N0}", _shown.Count == 0 ? 0 : Math.Min(row, _shown.Count - 1) + 1, _shown.Count);
        if (_filteredFrom.HasValue)
            text += string.Format(CultureInfo.CurrentCulture, " (Filtered from {0:N0})", _filteredFrom.Value);
        _records.Text = text;
    }
    /// <summary>Shows the rows again, as after their columns' formats changed.</summary>
    private void ShowRows()
    {
        foreach (var row in _allRows)
            Array.Clear(row.Cells);
        RebuildColumns();
        _shown.Clear();
        _shown.AddRange(_allRows);
        // Clearing the rows ended the selection while there were none to count
        ShowRecordPosition();
    }

    /// <summary>
    /// As DataboundGridControl.PopulateReplicateDataGridView: a column for each replicate, after one naming the
    /// replicates' columns, and a row for each of those columns.
    /// </summary>
    private void ShowReplicateGrid(ReplicatePivotColumns? replicateColumns)
    {
        if (replicateColumns == null)
        {
            _replicateGrid.IsVisible = false;
            _replicateValues = Array.Empty<object?[]>();
            _replicateGrid.SetRows(Array.Empty<string>(), Array.Empty<IReadOnlyList<string>>());
            return;
        }
        var groups = replicateColumns.GetReplicateColumnGroups().ToList();
        var rowPaths = new List<PropertyPath>();
        var rowCaptions = new List<string>();
        foreach (var column in groups.SelectMany(group => group).Where(replicateColumns.IsConstantColumn))
        {
            var propertyPath = column.DisplayColumn.PropertyPath;
            if (rowPaths.Contains(propertyPath))
                continue;
            rowPaths.Add(propertyPath);
            rowCaptions.Add(column.DisplayColumn.ColumnDescriptor?.GetColumnCaption(ColumnCaptionType.localized) ?? propertyPath.ToString());
        }
        var values = new object?[rowPaths.Count][];
        var texts = new List<IReadOnlyList<string>>();
        for (int row = 0; row < rowPaths.Count; row++)
        {
            values[row] = new object?[groups.Count + 1];
            values[row][0] = rowCaptions[row];
            for (int i = 0; i < groups.Count; i++)
            {
                var column = groups[i].FirstOrDefault(pd => Equals(pd.DisplayColumn.PropertyPath, rowPaths[row]) && replicateColumns.IsConstantColumn(pd));
                if (column == null)
                    continue;
                try
                {
                    values[row][i + 1] = replicateColumns.GetConstantColumnValue(column);
                }
                catch (Exception)
                {
                    values[row][i + 1] = null;
                }
            }
            texts.Add(values[row].Select(value => value?.ToString() ?? string.Empty).ToList());
        }
        _replicateValues = values;
        _replicateGrid.SetRows(new[] { string.Empty }.Concat(groups.Select(group => group.Key.ToString())).ToList(), texts);
        _replicateGrid.IsVisible = true;
    }

    private void RebuildColumns()
    {
        _table.Columns.Clear();
        var firstSort = TopRowFilter.ColumnSorts.FirstOrDefault();
        foreach (int i in _shownColumns)
        {
            int column = i;
            var descriptor = _columns[i];
            bool numeric = IsNumeric(descriptor.PropertyType);
            bool isBool = (Nullable.GetUnderlyingType(descriptor.PropertyType) ?? descriptor.PropertyType) == typeof(bool);
            int shownColumn = _table.Columns.Count;
            string sortMark = Equals(firstSort?.ColumnId, ColumnId.GetColumnId(descriptor))
                ? (firstSort!.ListSortDirection == ListSortDirection.Descending ? " ▼" : " ▲")
                : string.Empty;
            // The header is text, and its template makes a control for each presenter that shows it:
            // the table can show a header in a new presenter, and a control can have only one parent.
            _table.Columns.Add(new TableViewColumn
            {
                Header = descriptor.DisplayName + sortMark,
                HeaderTemplate = new FuncDataTemplate<string>((text, _) =>
                {
                    var header = new TextBlock
                    {
                        Text = text,
                        Background = Brushes.Transparent,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    ToolTip.SetTip(header, descriptor.DisplayName);
                    // A click on a header shows the column's menu, as in Skyline
                    header.Tapped += (_, _) => BuildColumnMenu(column).ShowAt(header);
                    return header;
                }),
                Width = new GridLength(ColumnWidth(descriptor.DisplayName + sortMark, column)),
                MinWidth = 30,
                CanUserResize = true,
                CellTemplate = new FuncDataTemplate<ReportRow>((row, _) =>
                {
                    if (isBool && row != null)
                        return CheckBoxCell(row, column, shownColumn, descriptor.IsReadOnly);
                    var cell = new TextBlock
                    {
                        Text = row == null ? string.Empty : Text(row, column),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                        Margin = new Thickness(3, 0),
                    };
                    if (row != null && Value(row, column) is ILinkValue)
                    {
                        cell.Foreground = Brushes.Blue;
                        cell.TextDecorations = TextDecorations.Underline;
                        cell.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
                        cell.Tapped += (_, _) => ClickCell(row, column);
                    }
                    if (row == null)
                        return cell;
                    // The cell pressed is the current one, where a paste starts
                    var host = new Panel { Background = Brushes.Transparent, Children = { WithImages(cell, Value(row, column)) } };
                    host.PointerPressed += (_, _) =>
                    {
                        int rowIndex = _shown.IndexOf(row);
                        if (rowIndex >= 0)
                            CurrentCell = (shownColumn, rowIndex);
                    };
                    if (descriptor.IsReadOnly)
                        return host;
                    // A cell the user can change: a click on one that offers a list of values shows the list, and
                    // a double click on any other lets the user type
                    var values = DropDownValues(descriptor);
                    if (values != null)
                    {
                        row.DropDowns[column] = () => BeginEdit(row, shownColumn, host, values);
                        host.Tapped += (_, _) => BeginEdit(row, shownColumn, host, values);
                    }
                    else
                    {
                        host.DoubleTapped += (_, _) => BeginEdit(row, shownColumn, host, null);
                    }
                    return host;
                }),
            });
        }
    }

    /// <summary>
    /// The cell's text with the images its value shows at the cell's right, the first of them leftmost, or
    /// the text alone when it shows none.
    /// </summary>
    private Control WithImages(TextBlock cell, object? value)
    {
        var images = CellImages(value).Where(image => image != null).Select(image => image!).ToList();
        if (images.Count == 0)
            return cell;
        var panel = new DockPanel();
        // Docked from the right edge inwards, so the last image is added first
        foreach (var image in Enumerable.Reverse(images))
        {
            var button = new Button
            {
                Content = image.Icon != null ? new Image { Source = image.Icon, Stretch = Stretch.None } : image.Text,
                Padding = new Thickness(1, 0),
                Margin = new Thickness(4, 0, 0, 0),
                MinWidth = 0,
                MinHeight = 0,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Focusable = false,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            ToolTip.SetTip(button, image.ToolTip);
            button.Click += (_, _) => image.Click();
            DockPanel.SetDock(button, PanelDock.Right);
            panel.Children.Add(button);
        }
        panel.Children.Add(cell);
        return panel;
    }

    /// <summary>
    /// A true/false cell as Skyline's grid shows it, a check box, which a click changes, as an edit of the
    /// cell's text would, unless the column is read-only.
    /// </summary>
    private Control CheckBoxCell(ReportRow row, int column, int shownColumn, bool isReadOnly)
    {
        var checkBox = new CheckBox
        {
            IsChecked = Value(row, column) as bool?,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            IsHitTestVisible = !isReadOnly,
            Focusable = false,
        };
        checkBox.Click += (_, _) =>
        {
            int rowIndex = _shown.IndexOf(row);
            if (rowIndex < 0)
                return;
            try
            {
                SetCurrentCell(null, shownColumn, rowIndex);
                Paste((checkBox.IsChecked == true).ToString());
            }
            catch (Exception e)
            {
                checkBox.IsChecked = Value(row, column) as bool?;
                if (TopLevel.GetTopLevel(this) is Window owner)
                    _ = MessageDialog.ShowAsync(owner, e.Message, @"Skyline");
            }
        };
        // Fluent's 20 pixel box scaled to the 16 pixels of a Windows grid's
        return new LayoutTransformControl
        {
            LayoutTransform = new ScaleTransform(0.8, 0.8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(3, 0),
            Child = checkBox,
        };
    }

    /// <summary>
    /// The values a cell of a column offers in a drop-down list, as Skyline's grid offers the sample types, and
    /// the values of an annotation that has a list of them, after an empty one; null for a column whose cells
    /// the user types into.
    /// </summary>
    private IReadOnlyList<string>? DropDownValues(PropertyDescriptor descriptor)
    {
        var reflected = (descriptor as ColumnPropertyDescriptor)?.DisplayColumn.ColumnDescriptor?.ReflectedPropertyDescriptor;
        if (descriptor.PropertyType == typeof(SampleType))
            return SampleType.ListSampleTypes().Select(sampleType => sampleType.ToString()).ToList();
        // As NormalizationMethodDataGridViewColumn: no method, then each the molecule can have
        if (descriptor.PropertyType == typeof(NormalizationMethod) && DataSchema is SkylineDataSchema skylineSchema)
        {
            return new[] { string.Empty }.Concat(NormalizationMethod.ListMoleculeNormalizationMethods(skylineSchema.Document)
                .Select(method => method.ToString())).ToList();
        }
        var annotationDef = (reflected as AnnotationPropertyDescriptor)?.AnnotationDef ?? (reflected as ListColumnPropertyDescriptor)?.AnnotationDef;
        if (annotationDef == null || annotationDef.Type != pwiz.Skyline.Model.DocSettings.AnnotationDef.AnnotationType.value_list)
            return null;
        // The values the document gives the annotation now
        annotationDef = (DataSchema as SkylineDataSchema)?.Document.Settings.DataSettings.AnnotationDefs
                        .FirstOrDefault(def => def.Name == annotationDef.Name) ?? annotationDef;
        return new[] { string.Empty }.Concat(annotationDef.Items).ToList();
    }

    /// <summary>
    /// Lets the user change a cell where it shows: with a drop-down list of <paramref name="values"/>, open, or,
    /// when there are none, a box to type in, which Enter or leaving the box commits and Escape abandons. The new
    /// value changes the document as a paste into the cell does.
    /// </summary>
    private void BeginEdit(ReportRow row, int shownColumn, Panel host, IReadOnlyList<string>? values)
    {
        int rowIndex = _shown.IndexOf(row);
        if (IsRunning || rowIndex < 0 || host.Children.Count > 1)
            return;
        if (_editHost != null)
            EndEdit(_editHost);
        _editHost = host;
        string text = Text(row, _shownColumns[shownColumn]);
        void Commit(string? newText)
        {
            EndEdit(host);
            if (newText == null || newText == text)
                return;
            try
            {
                CurrentCell = (shownColumn, rowIndex);
                Paste(newText);
            }
            catch (Exception e)
            {
                if (OwnerWindow is { } owner)
                    _ = MessageDialog.ShowAsync(owner, e.Message, @"Skyline");
            }
        }
        if (values != null)
        {
            var comboBox = new ComboBox
            {
                ItemsSource = values,
                SelectedItem = values.Contains(text) ? text : null,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinHeight = 0,
                Padding = new Thickness(3, 0),
            };
            // After the list has closed, so the box is not taken away while it handles the choice
            comboBox.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(() => Commit(comboBox.SelectedItem as string));
            comboBox.DropDownClosed += (_, _) => Dispatcher.UIThread.Post(() => EndEdit(host));
            host.Children.Add(comboBox);
            Dispatcher.UIThread.Post(() => comboBox.IsDropDownOpen = host.Children.Contains(comboBox));
        }
        else
        {
            var textBox = new TextBox { Text = text, MinHeight = 0, Padding = new Thickness(2, 0) };
            textBox.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter)
                {
                    Commit(textBox.Text ?? string.Empty);
                    e.Handled = true;
                }
                else if (e.Key == Avalonia.Input.Key.Escape)
                {
                    EndEdit(host);
                    e.Handled = true;
                }
            };
            textBox.LostFocus += (_, _) =>
            {
                if (host.Children.Contains(textBox))
                    Commit(textBox.Text ?? string.Empty);
            };
            host.Children.Add(textBox);
            textBox.Focus();
            textBox.SelectAll();
        }
    }

    private void EndEdit(Panel host)
    {
        while (host.Children.Count > 1)
            host.Children.RemoveAt(host.Children.Count - 1);
        if (ReferenceEquals(host, _editHost))
            _editHost = null;
    }

    // The cell being changed, if one is
    private Panel? _editHost;

    // The most rows whose text a column is sized to, and the widest a column is made
    private const int SIZING_ROWS = 50;
    private const double MAX_COLUMN_WIDTH = 500;

    /// <summary>
    /// As Skyline's grid sizes its columns to what they show: wide enough for the header and the text of the
    /// first rows, within limits, with room for the cell margins.
    /// </summary>
    private double ColumnWidth(string header, int column)
    {
        double width = TextWidth(header) + 24;
        foreach (var row in _allRows.Take(SIZING_ROWS))
            width = Math.Max(width, TextWidth(Text(row, column)) + 12);
        return Math.Clamp(Math.Ceiling(width), 40, MAX_COLUMN_WIDTH);
    }

    private double TextWidth(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, FontSize, null).Width;
    }

    private object? Value(ReportRow row, int column)
    {
        try
        {
            return _columns[column].GetValue(row.Item);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string Text(ReportRow row, int column)
    {
        var cells = row.Cells;
        if (cells[column] == null)
        {
            try
            {
                cells[column] = _formatter.GetFormattedValue(row.Item, _columns[column]);
            }
            catch (Exception e)
            {
                cells[column] = "#" + e.GetType().Name;
            }
        }
        return cells[column]!;
    }

    private static bool IsNumeric(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(double) || type == typeof(float) || type == typeof(int) || type == typeof(long) || type == typeof(decimal);
    }

    /// <summary>A row of the report, with its cells' text made as they are first shown.</summary>
    private sealed class ReportRow
    {
        public ReportRow(RowItem item, int columnCount)
        {
            Item = item;
            Cells = new string?[columnCount];
            DropDowns = new Action?[columnCount];
        }

        public RowItem Item { get; }
        public string?[] Cells { get; }
        /// <summary>For each column whose cell offers a list of values, once the cell shows, what opens the list.</summary>
        public Action?[] DropDowns { get; }
    }

    /// <summary>A report's query with the grid's transforms, as a grid's BindingListSource runs it, on the calling thread.</summary>
    private sealed class GridQuery : AbstractQuery
    {
        public TransformResults Run(CancellationToken cancellationToken, ViewInfo viewInfo, TransformStack transformStack, IRowSource rowSource)
        {
            var parameters = QueryParameters.Empty.ChangeViewInfo(viewInfo).ChangeTransformStack(transformStack);
            var queryResults = QueryResults.Empty
                .SetParameters(parameters)
                .SetSourceRows(new RowSourceWrapper(rowSource).ListRowItems());
            return RunAll(cancellationToken, queryResults).TransformResults;
        }
    }

    /// <summary>
    /// Another panel for the items of a control, until disposed, when its own comes back. With no control,
    /// nothing changes.
    /// </summary>
    private sealed class ItemsPanelChange : IDisposable
    {
        private readonly ItemsControl? _itemsControl;
        private readonly ITemplate<Panel?>? _itemsPanel;

        public ItemsPanelChange(ItemsControl? itemsControl, ITemplate<Panel?> itemsPanel)
        {
            _itemsControl = itemsControl;
            if (itemsControl == null)
                return;
            _itemsPanel = itemsControl.ItemsPanel;
            itemsControl.ItemsPanel = itemsPanel;
        }

        public void Dispose()
        {
            if (_itemsControl != null)
                _itemsControl.ItemsPanel = _itemsPanel!;
        }
    }
}
