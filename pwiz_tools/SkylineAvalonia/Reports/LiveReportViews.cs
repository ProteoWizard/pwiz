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

using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.AuditLog.Databinding;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.Databinding.Collections;
using pwiz.Skyline.Model.Databinding.Entities;
using pwiz.Skyline.Model.ElementLocators;
using pwiz.Skyline.Model.GroupComparison;
using pwiz.Skyline.Model.Lists;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.SkylineAvalonia.Controls.AuditLog;
using pwiz.SkylineAvalonia.Controls.GroupComparison;
using Peptide = pwiz.Skyline.Model.Databinding.Entities.Peptide;
using Transition = pwiz.Skyline.Model.Databinding.Entities.Transition;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// A grid of the View > Live Reports menu. Each subclass decides, as its WinForms form does,
/// which reports it offers for the current document and selection; the base class shows them
/// and runs them again only when that offer changes.
/// </summary>
internal abstract class LiveReportView : ReportGridView, ILiveReport
{
    private object? _offerKey;
    private SkylineDataSchema? _offerSchema;
    private LiveReportState? _state;

    public virtual void Update(LiveReportState state)
    {
        _state = state;
        // Rerun only when something the offer depends on changed, or the document is a new one: a document
        // equal to the last can still be a different one, and an edit in the grid must go through its schema.
        var key = OfferKey(state);
        if (Equals(key, _offerKey) && ReferenceEquals(state.DataSchema, _offerSchema))
            return;
        _offerKey = key;
        _offerSchema = state.DataSchema;
        Offer(state);
    }

    protected override void ReportsChanged(string? reportName)
    {
        if (_state == null)
            return;
        PreferReport(reportName);
        Offer(_state);
    }

    /// <summary>What the reports depend on: by default the document alone, not the selection.</summary>
    protected virtual object OfferKey(LiveReportState state) => state.Document;

    protected abstract void Offer(LiveReportState state);
}

/// <summary>View > Live Reports > Document Grid: the document's targets and replicates, as DocumentGridForm.</summary>
internal sealed class DocumentGridView : LiveReportView
{
    protected override IViewTransformer ViewTransformer { get; } = new DocumentViewTransformer();

    /// <summary>As DocumentGridViewContext.DeleteEnabled: the rows of a report of targets can be deleted.</summary>
    protected override bool CanDeleteRows => ReportRowType is { } rowType && typeof(SkylineDocNode).IsAssignableFrom(rowType);

    protected override void Offer(LiveReportState state)
    {
        var ds = state.DataSchema;
        bool proteomic = ds.DefaultUiMode == UiModes.PROTEOMIC;
        var reports = new List<ReportChoice>
        {
            ReportViews.BuiltIn(ds, typeof(Protein), proteomic ? "Proteins" : "Molecule Lists", new Proteins(ds)),
            ReportViews.BuiltIn(ds, typeof(Peptide), proteomic ? "Peptides" : "Molecules", new Peptides(ds)),
            ReportViews.BuiltIn(ds, typeof(Precursor), "Precursors", new Precursors(ds)),
            ReportViews.BuiltIn(ds, typeof(Transition), "Transitions", new Transitions(ds)),
            ReportViews.BuiltIn(ds, typeof(Replicate), "Replicates", new ReplicateList(ds)),
        };
        // The saved reports of each of those row types, and of the results beneath them.
        var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, ds);
        foreach (var rowType in new[] { typeof(Protein), typeof(Peptide), typeof(Precursor), typeof(Transition), typeof(Replicate),
                                        typeof(PeptideResult), typeof(PrecursorResult), typeof(TransitionResult) })
        {
            if (rowFactories.TryGetRowSource(ViewSpec.GetRowSourceName(rowType), out var rowSource, out _))
                reports.AddRange(ReportViews.Saved(ds, rowType, rowSource));
        }
        SetReports(reports, reports[0].Name);
    }
}

/// <summary>
/// View > Live Reports > Results Grid: the results of the selected target in each replicate,
/// as LiveResultsGrid.UpdateViewContext chooses them.
/// </summary>
internal sealed class ResultsGridView : LiveReportView
{
    private string? _rowSourceName;
    private int _replicateIndex = -1;
    // True while the grid selects the row of the replicate chosen elsewhere
    private bool _followingReplicate;

    public ResultsGridView()
    {
        // As LiveResultsGrid: the row selected is the selected replicate's, each following the other
        SelectedRowChanged += (_, _) =>
        {
            if (Settings.Default.ResultsGridSynchSelection && !_followingReplicate && ReplicateIndexOf(SelectedRowValue) is { } replicateIndex && replicateIndex != _replicateIndex)
                ReplicateChosen?.Invoke(replicateIndex);
        };
        RowsShown += SelectReplicateRow;
    }

    protected override void FillContextMenu(ContextMenu menu)
    {
        base.FillContextMenu(menu);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Choose Columns...", ReportName != null, EditReport);
        var synchronize = AddMenuItem(menu, "Synchronize Selection", true,
            () => Settings.Default.ResultsGridSynchSelection = !Settings.Default.ResultsGridSynchSelection);
        synchronize.ToggleType = MenuItemToggleType.CheckBox;
        synchronize.IsChecked = Settings.Default.ResultsGridSynchSelection;
    }

    /// <summary>Raised with the index of its replicate when the user selects a row of another replicate's results.</summary>
    public event Action<int>? ReplicateChosen;

    private static int? ReplicateIndexOf(object? rowValue)
    {
        return rowValue switch
        {
            Result result => result.GetResultFile().Replicate.ReplicateIndex,
            Replicate replicate => replicate.ReplicateIndex,
            _ => null,
        };
    }

    private void SelectReplicateRow()
    {
        _followingReplicate = true;
        try
        {
            SelectRowWhere(value => ReplicateIndexOf(value) == _replicateIndex);
        }
        finally
        {
            _followingReplicate = false;
        }
    }

    public override void Update(LiveReportState state)
    {
        base.Update(state);
        if (_replicateIndex == state.ReplicateIndex)
            return;
        _replicateIndex = state.ReplicateIndex;
        if (!IsRunning)
            SelectReplicateRow();
    }

    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join("|", state.Selection.Select(p => p.ToString())));

    protected override void Offer(LiveReportState state)
    {
        RememberActiveReport();
        var ds = state.DataSchema;
        var selection = state.Selection;
        IRowSource? rowSource = null;
        Type? rowType = null;
        string? name = null;
        if (selection.Count == 1)
        {
            var path = selection[0];
            switch (path.Length)
            {
                case 2:
                    (rowSource, rowType, name) = (new PeptideResultList(new Peptide(ds, path)), typeof(PeptideResult), "Peptide Results");
                    break;
                case 3:
                    (rowSource, rowType, name) = (new PrecursorResultList(new Precursor(ds, path)), typeof(PrecursorResult), "Precursor Results");
                    break;
                case 4:
                    (rowSource, rowType, name) = (new TransitionResultList(new Transition(ds, path)), typeof(TransitionResult), "Transition Results");
                    break;
            }
        }
        else if (selection.Count > 1)
        {
            var lengths = selection.Select(p => p.Length).Distinct().ToList();
            if (lengths.Count == 1 && lengths[0] == 3)
                (rowSource, rowType, name) = (new MultiPrecursorResultList(ds, selection.Select(p => new Precursor(ds, p))), typeof(MultiPrecursorResult), "Multiple Precursor Results");
            else if (lengths.Count == 1 && lengths[0] == 4)
                (rowSource, rowType, name) = (new MultiTransitionResultList(ds, selection.Select(p => new Transition(ds, p))), typeof(MultiTransitionResult), "Multiple Transition Results");
        }
        if (rowSource == null)
            (rowSource, rowType, name) = (new ReplicateList(ds), typeof(Replicate), "Replicates");

        var reports = new List<ReportChoice> { ReportViews.BuiltIn(ds, rowType!, name!, rowSource) };
        reports.AddRange(ReportViews.Saved(ds, rowType!, rowSource));
        // As LiveResultsGrid.UpdateViewContext: rows of another type show the report last shown for that type
        string rowSourceName = ViewSpec.GetRowSourceName(rowType!);
        if (rowSourceName != _rowSourceName)
        {
            _rowSourceName = rowSourceName;
            if (Settings.Default.ResultsGridActiveViews.TryGetValue(rowSourceName, out var activeView))
                PreferReport(ViewName.Parse(activeView)?.Name);
        }
        SetReports(reports, name);
    }

    /// <summary>As LiveResultsGrid.RememberActiveView: the report shown, for the next time rows of its type show.</summary>
    private void RememberActiveReport()
    {
        if (_rowSourceName == null || ReportName is not { } reportName)
            return;
        var groupId = IsSavedReport ? PersistedViews.MainGroup.Id : ViewGroup.BUILT_IN.Id;
        var activeViews = Settings.Default.ResultsGridActiveViews;
        activeViews[_rowSourceName] = new ViewName(groupId, reportName).ToString();
        Settings.Default.ResultsGridActiveViews = activeViews;
    }
}

/// <summary>
/// View > Live Reports > Audit Log: the document's audit log, with AuditLogForm's three views, and its
/// Enable audit logging check box, which turns the log on and off as a change of the document.
/// </summary>
internal sealed class AuditLogView : LiveReportView
{
    private static readonly Lazy<Avalonia.Media.IImage?> EXTRA_INFO_ICON = new(() =>
    {
        var uri = new Uri("avares://SkylineAvalonia/Resources/magnifier_zoom_in.ico");
        if (!Avalonia.Platform.AssetLoader.Exists(uri))
            return null;
        using var stream = Avalonia.Platform.AssetLoader.Open(uri);
        return new Avalonia.Media.Imaging.Bitmap(stream);
    });

    private readonly CheckBox _enableAuditLogging = new() { Content = "Enable audit logging", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    private SkylineDataSchema? _dataSchema;
    private bool _showingAuditLogging;

    public AuditLogView()
    {
        _enableAuditLogging.IsCheckedChanged += (_, _) =>
        {
            if (_showingAuditLogging)
                return;
            // As AuditLogForm's, whose check box does not check itself: it shows the document's setting
            bool enable = _enableAuditLogging.IsChecked == true;
            ShowAuditLogging(!enable);
            EnableAuditLogging(enable);
        };
        AddToolbarItem(_enableAuditLogging);
    }

    /// <summary>
    /// As AuditLogForm.EnableAuditLogging: turning the log off asks first when there is a log to lose, and
    /// turning it on gives the document a new GUID.
    /// </summary>
    public void EnableAuditLogging(bool enable)
    {
        var dataSchema = _dataSchema;
        if (dataSchema == null)
            return;
        if (!enable && !dataSchema.Document.AuditLog.AuditLogEntries.IsRoot && OwnerWindow is { } owner)
        {
            MessageDialog.ShowAsync(owner,
                "This will clear the audit log and delete it permanently once the document gets saved. Do you want to proceed?",
                MainWindow.AppName, MessageButtons.YesNo).ContinueWith(task =>
            {
                if (task.Result == MessageResult.Yes)
                    ChangeAuditLogging(dataSchema, false);
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        ChangeAuditLogging(dataSchema, enable);
    }

    private static void ChangeAuditLogging(SkylineDataSchema dataSchema, bool enable)
    {
        dataSchema.SkylineWindow.ModifyDocument(enable ? "Enable audit logging" : "Disable audit logging", doc =>
        {
            var dataSettings = doc.Settings.DataSettings.ChangeAuditLogging(enable);
            if (enable)
                dataSettings = dataSettings.ChangeDocumentGuid();
            return doc.ChangeSettings(doc.Settings.ChangeDataSettings(dataSettings));
        }, AuditLogEntry.SettingsLogFunction);
    }

    private void ShowAuditLogging(bool enabled)
    {
        _showingAuditLogging = true;
        try
        {
            _enableAuditLogging.IsChecked = enabled;
        }
        finally
        {
            _showingAuditLogging = false;
        }
    }

    protected override void Offer(LiveReportState state)
    {
        var ds = state.DataSchema;
        _dataSchema = ds;
        ShowAuditLogging(ds.Document.Settings.DataSettings.AuditLogging);
        var rows = new StaticRowSource(ds.Document.AuditLog.AuditLogEntries.Enumerate()
                                         .Select((entry, i) => new AuditLogRow(ds, entry, i + 1)).ToList());
        var reports = new List<ReportChoice>
        {
            View(ds, "Undo Redo", rows, "Time", "UndoRedoMessage", "Reason"),
            View(ds, "Summary", rows, "Time", "SummaryMessage", "Reason"),
            View(ds, "All Info", rows, "Time", "Details!*.AllInfoMessage", "Reason"),
        };
        reports.AddRange(ReportViews.Saved(ds, typeof(AuditLogRow), rows));
        SetReports(reports, "All Info");
        if (ds.Document.AuditLog.AuditLogEntries.Count == 0)
            ShowMessage("This document has no audit log. Skyline keeps one when Enable audit logging is checked.");
    }

    /// <summary>
    /// As AuditLogColumn: a message shows an image that opens its extra information, when it has some, and
    /// one that takes back its change and every change since, drawn as several arrows when that is more
    /// than one change.
    /// </summary>
    protected override IReadOnlyList<CellImage?> CellImages(object? value)
    {
        if (value is not AuditLogRow.AuditLogRowText text)
            return base.CellImages(value);
        Action? undo = text.UndoAction;
        return new[]
        {
            string.IsNullOrEmpty(text.ExtraInfo)
                ? null
                : new CellImage(EXTRA_INFO_ICON.Value, "...", "Extra information", () => ShowExtraInfo(text)),
            undo != null && !text.IsMultipleUndo ? new CellImage(NodeIcons.Get("Edit_Undo"), "Undo", "Undo", undo) : null,
            undo != null && text.IsMultipleUndo ? new CellImage(NodeIcons.Get("Edit_Undo_Multiple"), "Undo", "Undo to here", undo) : null,
        };
    }

    private void ShowExtraInfo(AuditLogRow.AuditLogRowText text)
    {
        if (OwnerWindow is { } owner)
            new AuditLogExtraInfoForm(text.Text, text.ExtraInfo).ShowDialog(owner);
    }

    /// <summary>As AuditLogForm.CreateAuditLogViewInfo.</summary>
    private static ReportChoice View(SkylineDataSchema ds, string name, IRowSource rows, params string[] columns)
    {
        var root = ColumnDescriptor.RootColumn(ds, typeof(AuditLogRow));
        var viewSpec = new ViewSpec().SetName(name).SetRowType(typeof(AuditLogRow))
                                     .SetSublistId(PropertyPath.Root.Property("Details").LookupAllItems())
                                     .SetColumns(columns.Select(c => new ColumnSpec(PropertyPath.Parse(c))));
        return new ReportChoice(name, new ViewInfo(root, viewSpec).ChangeViewGroup(ViewGroup.BUILT_IN), null, rows);
    }
}

/// <summary>View > Live Reports > Lists > (name): the rows of one of the document's lists, as ListViewContext.</summary>
internal sealed class ListGridView : LiveReportView
{
    private readonly string _listName;

    public ListGridView(string listName)
    {
        _listName = listName;
    }

    protected override bool CanAddRows => true;

    protected override RowItem NewRow() => new(ListItem.NewRecord(ListItemTypes.INSTANCE.GetListItemType(_listName)));

    /// <summary>As ListViewContext.CommitAddNew: a new row with any value becomes an item of the list.</summary>
    protected override void CommitNewRow(SkylineDataSchema dataSchema, RowItem rowItem)
    {
        var values = ((ListItem.NewRecordData)((ListItem)rowItem.Value).GetRecord()).UncommittedValues;
        if (values.Count == 0)
            return;
        dataSchema.ModifyDocument(EditDescription.Message(ListRef.PROTOTYPE.ChangeName(_listName), @"Add new item to list " + _listName), doc =>
        {
            var listData = doc.Settings.DataSettings.FindList(_listName).AddRow(values, out _);
            return doc.ChangeSettings(doc.Settings.ChangeDataSettings(doc.Settings.DataSettings.ReplaceList(listData)));
        });
    }

    protected override void Offer(LiveReportState state)
    {
        var ds = state.DataSchema;
        if (!state.Document.Settings.DataSettings.Lists.Any(list => list.ListName == _listName))
        {
            ShowMessage("The document has no list named " + _listName + ".");
            return;
        }
        var itemType = ListItemTypes.INSTANCE.GetListItemType(_listName);
        var rowSource = (IRowSource)typeof(ListRowSource<>).MakeGenericType(itemType)
                                                           .GetConstructor(new[] { typeof(SkylineDataSchema) })!
                                                           .Invoke(new object[] { ds });
        var root = ColumnDescriptor.RootColumn(ds, itemType);
        var reports = new List<ReportChoice> { new(_listName, ReportViews.DefaultViewInfo(root), null, rowSource) };
        reports.AddRange(ReportViews.Saved(ds, itemType, rowSource, "pwiz.Skyline.Model.Lists.list_" + _listName));
        SetReports(reports, _listName);
    }
}

/// <summary>
/// View > Live Reports > Group Comparisons > (name): the fold changes of one group comparison,
/// computed as a report export computes them (FoldChangeRowFactory), with FoldChangeBindingSource's views.
/// </summary>
internal sealed class GroupComparisonView : LiveReportView
{
    private readonly string _name;
    private LiveReportState? _state;
    private EditGroupComparisonDlg? _settingsDlg;
    // Computed once, on the query's thread, the first time a view needs the rows
    private Lazy<IList<FoldChangeRow>>? _allRows;
    private object? _rowFilterKey;
    private Func<FoldChangeRow, bool>? _rowFilter;

    public GroupComparisonView(string name)
    {
        _name = name;
        DataGridTitle = new DataGridId(DataGridType.GROUP_COMPARISON, name).ToString();
        // FoldChangeGrid's tool strip buttons: Settings, which edits the group comparison, Bar Graph, which
        // shows the FoldChangeBarGraph, and Volcano Plot, which shows the FoldChangeVolcanoPlot
        var changeSettings = new Button { Content = "Settings", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        changeSettings.Click += (_, _) => ShowChangeSettings();
        AddToolbarItem(changeSettings);
        var showGraph = new Button { Content = "Bar Graph", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        showGraph.Click += (_, _) => ShowGraph();
        AddToolbarItem(showGraph);
        var showVolcanoPlot = new Button { Content = "Volcano Plot", Margin = new Avalonia.Thickness(0, 0, 8, 0) };
        showVolcanoPlot.Click += (_, _) => ShowVolcanoPlot();
        AddToolbarItem(showVolcanoPlot);
    }

    /// <summary>The name of the group comparison the grid shows.</summary>
    public string GroupComparisonName => _name;

    /// <summary>As FoldChangeGrid.DeleteEnabled: deleting rows deletes their peptides, or their proteins.</summary>
    protected override bool CanDeleteRows => true;

    /// <summary>As GroupComparisonViewContext.Delete: a row stands for its peptide, or its protein when it has none.</summary>
    protected override IEnumerable<SkylineDocNode> DocNodesOf(IEnumerable<object?> rowValues) =>
        rowValues.OfType<FoldChangeRow>().Select(row => (SkylineDocNode?)row.Peptide ?? row.Protein);

    /// <summary>
    /// As FoldChangeForm.ShowChangeSettings: the dialog that edits the group comparison in place, beside the
    /// grid, activated if it is already showing.
    /// </summary>
    public void ShowChangeSettings()
    {
        if (_settingsDlg != null)
        {
            _settingsDlg.Activate();
            return;
        }
        if (_state is not { } state || state.DataSchema.SkylineWindow is not { } documentWindow || OwnerWindow is not { } owner)
            return;
        var dlg = new EditGroupComparisonDlg(documentWindow, state.Document, _name);
        dlg.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsDlg, dlg))
                _settingsDlg = null;
        };
        _settingsDlg = dlg;
        dlg.Show(owner);
    }

    /// <summary>Raised by Bar Graph, for the window to show the bar graph of the grid's rows.</summary>
    public event Action<GroupComparisonView>? ShowGraphRequested;

    /// <summary>As FoldChangeGrid.ShowGraph: shows the bar graph of the fold changes the grid shows.</summary>
    public void ShowGraph() => ShowGraphRequested?.Invoke(this);

    /// <summary>Raised when the user asks for the volcano plot of the fold changes the grid shows.</summary>
    public event Action<GroupComparisonView>? ShowVolcanoPlotRequested;

    /// <summary>As FoldChangeGrid.ShowVolcanoPlot: shows the volcano plot of the fold changes the grid shows.</summary>
    public void ShowVolcanoPlot() => ShowVolcanoPlotRequested?.Invoke(this);

    /// <summary>The fold changes in the order the grid shows them, as FoldChangeForm.GetFoldChangeRows.</summary>
    public IReadOnlyList<FoldChangeRow> FoldChangeRows =>
        RowValues.OfType<AbstractFoldChangeRow>().SelectMany(row => row.GetFoldChangeRows()).ToList();

    /// <summary>The fold changes the grid would show without the filter of the volcano plot.</summary>
    public IReadOnlyList<FoldChangeRow> UnfilteredFoldChangeRows =>
        _rowFilter != null && _allRows is { IsValueCreated: true } rows ? rows.Value.ToList() : FoldChangeRows;

    /// <summary>
    /// Shows only the fold changes <paramref name="rowFilter"/> accepts, or all of them when it is null. The rows are
    /// chosen again only when <paramref name="key"/>, which stands for the filter, is another than last time.
    /// </summary>
    public void FilterRows(object? key, Func<FoldChangeRow, bool>? rowFilter)
    {
        if (Equals(key, _rowFilterKey))
            return;
        _rowFilterKey = key;
        _rowFilter = rowFilter;
        if (_state != null && _allRows != null)
            OfferRows(_state, _allRows);
    }

    protected override void Offer(LiveReportState state)
    {
        _state = state;
        _allRows = null;
        _settingsDlg?.ShowDocument(state.Document);
        var ds = state.DataSchema;
        var def = state.Document.Settings.DataSettings.GroupComparisonDefs.FirstOrDefault(d => d.Name == _name);
        if (def == null)
        {
            ShowMessage("The document has no group comparison named " + _name + ".");
            return;
        }
        _allRows = new Lazy<IList<FoldChangeRow>>(() =>
        {
            var factory = new FoldChangeRowFactory(CancellationToken.None, ds);
            return factory.GetFoldChangeRows(def, factory.GetResults(def).ToList()).ToList();
        });
        OfferRows(state, _allRows);
    }

    private void OfferRows(LiveReportState state, Lazy<IList<FoldChangeRow>> allRows)
    {
        var ds = state.DataSchema;
        var def = state.Document.Settings.DataSettings.GroupComparisonDefs.First(d => d.Name == _name);
        var rowFilter = _rowFilter;
        IList<FoldChangeRow> GetRows() => rowFilter == null ? allRows.Value : allRows.Value.Where(rowFilter).ToList();
        var foldChanges = new LazyRowSource(GetRows);
        var details = new LazyRowSource(() => new FoldChangeRowFactory(CancellationToken.None, ds).GetFoldChangeDetailRows(GetRows()).ToList());

        var defaultView = DefaultViewSpec(def, ds);
        var reports = new List<ReportChoice>
        {
            new("default", new ViewInfo(ColumnDescriptor.RootColumn(ds, typeof(FoldChangeRow)), defaultView).ChangeViewGroup(ViewGroup.BUILT_IN), null, foldChanges),
            new("Clustered", new ViewInfo(ColumnDescriptor.RootColumn(ds, typeof(FoldChangeDetailRow)), ClusteredViewSpec(def, defaultView)).ChangeViewGroup(ViewGroup.BUILT_IN), null, details),
        };
        reports.AddRange(ReportViews.Saved(ds, typeof(FoldChangeRow), foldChanges));
        SetReports(reports, "default");
    }

    /// <summary>
    /// As FoldChangeBindingSource.GetDefaultViewSpec, which adds the peptide, MS level, label type
    /// and group columns only when they vary; that needs the rows, so here it goes by the definition.
    /// </summary>
    private static ViewSpec DefaultViewSpec(GroupComparisonDef def, SkylineDataSchema ds)
    {
        var columns = new List<PropertyPath> { PropertyPath.Root.Property("Protein") };
        if (!def.PerProtein)
            columns.Add(PropertyPath.Root.Property("Peptide"));
        columns.Add(PropertyPath.Root.Property("FoldChangeResult"));
        columns.Add(PropertyPath.Root.Property("FoldChangeResult").Property("AdjustedPValue"));
        return new ViewSpec().SetName("default").SetRowType(typeof(FoldChangeRow)).SetUiMode(ds.DefaultUiMode)
                             .SetColumns(columns.Select(c => new ColumnSpec(c)));
    }

    /// <summary>As FoldChangeBindingSource.GetClusteredViewSpec.</summary>
    private static ViewSpec ClusteredViewSpec(GroupComparisonDef def, ViewSpec defaultView)
    {
        var abundance = PropertyPath.Root.Property(nameof(FoldChangeDetailRow.ReplicateAbundances)).DictionaryValues();
        var foldChange = PropertyPath.Root.Property(nameof(FoldChangeDetailRow.FoldChangeResults)).DictionaryValues();
        var removed = new[] { PropertyPath.Root.Property(nameof(FoldChangeRow.FoldChangeResult)), PropertyPath.Root.Property(nameof(FoldChangeRow.Group)) };
        var added = new List<PropertyPath> { foldChange, foldChange.Property(nameof(FoldChangeResult.AdjustedPValue)) };
        if (!string.IsNullOrEmpty(def.IdentityAnnotation))
            added.Add(abundance.Property(nameof(ReplicateRow.ReplicateSampleIdentity)));
        added.Add(abundance.Property(nameof(ReplicateRow.ReplicateGroup)));
        added.Add(abundance.Property(nameof(ReplicateRow.Abundance)));
        return defaultView.SetName("Clustered").SetRowType(typeof(FoldChangeDetailRow))
                          .SetColumns(defaultView.Columns.Where(c => !removed.Any(p => c.PropertyPath.StartsWith(p)))
                                                 .Concat(added.Select(c => new ColumnSpec(c))));
    }
}

/// <summary>
/// View > Live Reports > Candidate Peaks: the peaks Skyline considered for the selected precursor
/// in the chosen replicate, with their scores, as CandidatePeakForm finds them.
/// </summary>
internal sealed class CandidatePeaksView : LiveReportView
{
    protected override object OfferKey(LiveReportState state) =>
        (state.Document, string.Join("|", state.Selection.Select(p => p.ToString())), state.ReplicateIndex);

    protected override void Offer(LiveReportState state)
    {
        var ds = state.DataSchema;
        var document = state.Document;
        if (!document.Settings.HasResults)
        {
            ShowMessage("The document has no results.");
            return;
        }
        var precursorPath = PrecursorPath(document, state.Selection);
        if (precursorPath == null)
        {
            ShowMessage("Select a precursor, or a peptide or protein with one, in the Targets tree.");
            return;
        }
        int replicateIndex = state.ReplicateIndex;
        var chromatograms = document.Settings.MeasuredResults.Chromatograms;
        if (replicateIndex < 0 || replicateIndex >= chromatograms.Count)
            replicateIndex = 0;
        var peptidePath = precursorPath.Parent;
        var peptide = (PeptideDocNode)document.FindNode(peptidePath);
        var fileId = ChromFileInfoId(peptide, replicateIndex, chromatograms[replicateIndex]);

        var rows = new LazyRowSource(() => CandidatePeakGroups(ds, document, precursorPath, replicateIndex, fileId));
        var viewSpec = new ViewSpec().SetName("Candidate Peaks").SetRowType(typeof(CandidatePeakGroup)).SetColumns(new[]
        {
            new ColumnSpec(PropertyPath.Root),
            new ColumnSpec(PropertyPath.Root.Property(nameof(CandidatePeakGroup.PeakGroupRetentionTime))),
            new ColumnSpec(PropertyPath.Root.Property(nameof(CandidatePeakGroup.Chosen))),
            new ColumnSpec(PropertyPath.Root.Property(nameof(CandidatePeakGroup.PeakScores)).Property(nameof(PeakGroupScore.ModelScore))),
            new ColumnSpec(PropertyPath.Root.Property(nameof(CandidatePeakGroup.PeakScores)).Property(nameof(PeakGroupScore.PeakQValue))),
            new ColumnSpec(PropertyPath.Root.Property(nameof(CandidatePeakGroup.PeakScores)).Property(nameof(PeakGroupScore.WeightedFeatures)).DictionaryValues()),
        });
        var reports = new List<ReportChoice>
        {
            new("Candidate Peaks", new ViewInfo(ColumnDescriptor.RootColumn(ds, typeof(CandidatePeakGroup)), viewSpec).ChangeViewGroup(ViewGroup.BUILT_IN), null, rows),
        };
        reports.AddRange(ReportViews.Saved(ds, typeof(CandidatePeakGroup), rows));
        SetReports(reports, "Candidate Peaks");
    }

    /// <summary>As CandidatePeakForm.GetPrecursorIdentityPath: a selected precursor, or the first of a selected peptide or one-peptide protein.</summary>
    private static IdentityPath? PrecursorPath(SrmDocument document, IReadOnlyList<IdentityPath> selection)
    {
        foreach (var path in selection.OrderByDescending(p => p.Length))
        {
            if (path.Length >= 3)
                return path.GetPathTo(2);
            if (path.Length < 1 || document.FindNode(path.GetIdentity(0)) is not PeptideGroupDocNode group)
                continue;
            PeptideDocNode? peptide;
            if (path.Length >= 2)
                peptide = group.FindNode(path.GetIdentity(1)) as PeptideDocNode;
            else if (group.Children.Count > 1)
                continue;
            else
                peptide = group.Molecules.FirstOrDefault();
            var precursor = peptide?.TransitionGroups.FirstOrDefault();
            if (peptide != null && precursor != null)
                return new IdentityPath(group.PeptideGroup, peptide.Peptide, precursor.TransitionGroup);
        }
        return null;
    }

    /// <summary>As CandidatePeakForm.GetChromFileInfoId, without the chromatogram graph to break a tie between files.</summary>
    private static ChromFileInfoId ChromFileInfoId(PeptideDocNode peptide, int replicateIndex, ChromatogramSet chromatogramSet)
    {
        if (chromatogramSet.MSDataFileInfos.Count == 1)
            return chromatogramSet.MSDataFileInfos[0].FileId;
        var fileIds = peptide.Results != null
            ? peptide.GetSafeChromInfo(replicateIndex).Select(info => info.FileId).ToList()
            : new List<ChromFileInfoId>();
        if (fileIds.Count == 0)
            fileIds = chromatogramSet.MSDataFileInfos.Select(file => file.FileId).ToList();
        return fileIds.First();
    }

    /// <summary>As CandidatePeakForm.GetCandidatePeakGroups.</summary>
    private static List<CandidatePeakGroup> CandidatePeakGroups(SkylineDataSchema ds, SrmDocument document, IdentityPath precursorPath,
                                                                int replicateIndex, ChromFileInfoId fileId)
    {
        var rows = new List<CandidatePeakGroup>();
        var calculator = OnDemandFeatureCalculator.GetFeatureCalculator(document, precursorPath.Parent, replicateIndex, fileId);
        if (calculator == null)
            return rows;
        var precursor = new Precursor(ds, precursorPath);
        var precursorResult = new PrecursorResult(precursor, new ResultFile(new Replicate(ds, replicateIndex), fileId, 0));
        var transitionGroup = (TransitionGroup)precursorPath.Child;
        rows.AddRange(calculator.GetCandidatePeakGroups(transitionGroup).Select(peak => new CandidatePeakGroup(precursorResult, peak)));
        if (!rows.Any(peak => peak.Chosen) && calculator.GetChosenPeakGroupData(transitionGroup) is { } chosen)
            rows.Add(new CandidatePeakGroup(precursorResult, chosen));
        return rows.OrderBy(peak => Tuple.Create(peak.PeakGroupStartTime, peak.PeakGroupEndTime)).ToList();
    }
}

/// <summary>Rows made when the query first asks for them, on its thread rather than the UI's.</summary>
internal sealed class LazyRowSource : IRowSource
{
    private readonly Func<System.Collections.IEnumerable> _items;

    public LazyRowSource(Func<System.Collections.IEnumerable> items)
    {
        _items = items;
    }

    public System.Collections.IEnumerable GetItems() => _items();

    public event Action RowSourceChanged { add { } remove { } }
}
