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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.DataBinding.Filtering;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Model.Results.Spectra;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.EditUI;

/// <summary>
/// Edit > Edit Spectrum Filter, as Skyline's EditSpectrumFilterDlg: the criteria the spectra must satisfy to be
/// extracted into the chromatograms of the selected precursors, as a grid of property, operation and value rows
/// for each alternative, one tab per alternative (MS1 and MS2 for a precursor with both kinds of transitions),
/// and a last "+ Add Alternative" tab that adds one. OK closes the dialog with the filter pages; Cancel gives
/// null. A precursor given a filter it does not yet have becomes a new precursor with that filter when
/// "Create copy" is checked, else takes the filter in place. Not ported: the auto-complete of the values the
/// document's spectra have, and the error text shown in a value cell that does not parse before OK.
/// </summary>
internal sealed class EditSpectrumFilterDlg : Window
{
    private const int COLUMN_PROPERTY = 0;
    private const int COLUMN_OPERATION = 1;
    private const int COLUMN_VALUE = 2;

    /// <summary>
    /// As EditMenu.EditSpectrumFilter: the filter of the selected precursors edited in the dialog, then set on
    /// them in the document. Precursors with different filters start blank, and always get a copy.
    /// </summary>
    public static void EditSpectrumFilter(MainWindow mainWindow)
    {
        if (mainWindow.Document is not { } document)
            return;
        var transitionGroupPaths = mainWindow.SelectedPaths.Where(path => document.FindNode(path) != null)
            .SelectMany(path => document.EnumeratePathsAtLevel(path, SrmDocument.Level.TransitionGroups)).ToHashSet();
        if (transitionGroupPaths.Count == 0)
            return;
        var transitionGroupDocNodes = transitionGroupPaths.Select(path => (TransitionGroupDocNode)document.FindNode(path)).ToList();
        var filterPagesSet = transitionGroupDocNodes.Select(SpectrumClassFilter.GetFilterPages).ToHashSet();
        var filterPages = filterPagesSet.Count == 1
            ? filterPagesSet.First()
            : SpectrumClassFilter.GetBlankFilterPages(transitionGroupDocNodes);
        var dataSchema = SkylineDataSchema.MemoryDataSchema(document, SkylineDataSchema.GetLocalizedSchemaLocalizer());
        var dlg = new EditSpectrumFilterDlg(ColumnDescriptor.RootColumn(dataSchema, typeof(SpectrumClass)), filterPages);
        if (filterPagesSet.Count != 1)
        {
            dlg.CreateCopy = true;
            dlg._createCopy.IsEnabled = false;
        }
        dlg.Description = GetEditSpectrumFilterDescription(document, transitionGroupPaths, filterPagesSet.Count == 1);
        // A blank filter with two pages starts on the MS2 page
        if (filterPages.Pages.Count == 2 && filterPages.Clauses[0].IsEmpty)
            dlg.SelectPage(1);
        dlg.ShowDialog<FilterPages?>(mainWindow).ContinueWith(task =>
        {
            if (task.Result is not { } newFilterPages)
                return;
            var spectrumClassFilter = SpectrumClassFilter.FromFilterPages(newFilterPages);
            bool copy = dlg.CreateCopy;
            mainWindow.DocumentWindow.ModifyDocument("Change spectrum filter",
                doc => ChangeSpectrumFilter(doc, transitionGroupPaths, spectrumClassFilter, copy, out _),
                docPair => AuditLogEntry.CreateSimpleEntry(MessageType.added_spectrum_filter, docPair.NewDocumentType));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As EditMenu.ChangeSpectrumFilter: each precursor (label type and adduct) of the paths given the filter,
    /// unless one of the peptide's precursors of that kind already has it. With <paramref name="copy"/>, a new
    /// precursor with the filter is added beside the others; else the selected one takes the filter.
    /// <paramref name="changeCount"/> is the number of precursors added or changed.
    /// </summary>
    public static SrmDocument ChangeSpectrumFilter(SrmDocument document, IEnumerable<IdentityPath> precursorIdentityPaths,
        SpectrumClassFilter spectrumClassFilter, bool copy, out int changeCount)
    {
        changeCount = 0;
        var originalDocument = document;
        foreach (var peptidePathGroup in precursorIdentityPaths.GroupBy(path => path.Parent))
        {
            if (document.FindNode(peptidePathGroup.Key) is not PeptideDocNode peptideDocNode)
                continue;
            bool changed = false;
            var idPathSet = peptidePathGroup.ToHashSet();
            var precursorGroups = peptideDocNode.TransitionGroups.GroupBy(tg => Tuple.Create(tg.LabelType, tg.PrecursorAdduct)).ToList();
            var newTransitionGroups = new List<DocNode>();
            foreach (var precursorGroup in precursorGroups)
            {
                if (!precursorGroup.Any(tg => idPathSet.Contains(new IdentityPath(peptidePathGroup.Key, tg.TransitionGroup)))
                    || precursorGroup.Any(tg => Equals(tg.SpectrumClassFilter, spectrumClassFilter)))
                {
                    newTransitionGroups.AddRange(precursorGroup);
                    continue;
                }
                TransitionGroupDocNode? transitionGroupToAdd = null;
                if (copy)
                {
                    newTransitionGroups.AddRange(precursorGroup);
                }
                else
                {
                    foreach (var transitionGroup in precursorGroup)
                    {
                        if (idPathSet.Contains(new IdentityPath(peptidePathGroup.Key, transitionGroup.TransitionGroup)))
                            transitionGroupToAdd = transitionGroup;
                        else
                            newTransitionGroups.Add(transitionGroup);
                    }
                }
                transitionGroupToAdd ??= precursorGroup.First().CloneTransitionGroupId();
                transitionGroupToAdd = transitionGroupToAdd.ChangeSpectrumClassFilter(spectrumClassFilter);
                transitionGroupToAdd = transitionGroupToAdd.ChangeSettings(document.Settings, peptideDocNode,
                    peptideDocNode.ExplicitMods, SrmSettingsDiff.ALL);
                newTransitionGroups.Add(transitionGroupToAdd);
                changed = true;
                changeCount++;
            }
            if (!changed)
                continue;
            newTransitionGroups.Sort(Peptide.CompareGroups);
            peptideDocNode = (PeptideDocNode)peptideDocNode.ChangeChildren(newTransitionGroups);
            if (!document.DeferSettingsChanges)
                document = document.BeginDeferSettingsChanges();
            document = (SrmDocument)document.ReplaceChild(peptidePathGroup.Key.Parent, peptideDocNode);
        }
        if (document.DeferSettingsChanges)
            document = document.EndDeferSettingsChanges(originalDocument, null);
        return document;
    }

    private readonly ColumnDescriptor _rootColumn;
    private readonly FilterPages _originalFilterPages;
    private readonly Dictionary<string, ColumnDescriptor> _propertyColumns = new();
    private readonly List<string> _propertyNames = new();
    private readonly TabControl _tabClauses = new() { Name = "tabClauses" };
    private readonly EditableGrid _grid;
    private readonly TextBlock _description = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
    private readonly CheckBox _createCopy = new() { Content = "Create copy", Name = "cbCreateCopy" };
    private FilterPages _filterPages;
    private bool _updating;

    public EditSpectrumFilterDlg(ColumnDescriptor rootColumn, FilterPages filterPages)
    {
        _rootColumn = rootColumn;
        _filterPages = filterPages;
        Title = "Edit Spectrum Filter";
        Width = 560;
        Height = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _grid = new EditableGrid(new[]
        {
            new EditableGridColumn("Property", "2*", RowChoices: _ => _propertyNames),
            new EditableGridColumn("Operation", "1.5*", FilterOperations.ListOperations().Select(op => op.DisplayName).ToList()),
            new EditableGridColumn("Value", "2*"),
        }) { Name = "dataGridViewEx1" };
        _tabClauses.SelectionChanged += (_, _) => OnTabSelectionChanged();

        var delete = new Button { Content = "Delete", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) };
        delete.Click += (_, _) => _grid.DeleteCurrentRow();
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var reset = new Button { Content = "Reset", MinWidth = 80 };
        reset.Click += (_, _) => Reset();
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(reset);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, PanelDock.Right);
        bottom.Children.Add(buttons);
        _createCopy.VerticalAlignment = VerticalAlignment.Center;
        bottom.Children.Add(_createCopy);

        var panel = new DockPanel { Margin = new Thickness(12) };
        _description.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_description, PanelDock.Top);
        panel.Children.Add(_description);
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        panel.Children.Add(bottom);
        DockPanel.SetDock(_tabClauses, PanelDock.Top);
        panel.Children.Add(_tabClauses);
        DockPanel.SetDock(delete, PanelDock.Top);
        panel.Children.Add(delete);
        panel.Children.Add(_grid);
        Content = panel;

        _originalFilterPages = filterPages;
        FilterPages = filterPages;
        // As Skyline's: the first page with criteria is shown first
        CurrentPageIndex = Math.Max(0, filterPages.Clauses.ToList().FindIndex(clause => !clause.IsEmpty));
        DisplayCurrentPage();
    }

    /// <summary>The criteria of each page, as last remembered from the grid.</summary>
    public FilterPages FilterPages
    {
        get { return _filterPages; }
        private set
        {
            _updating = true;
            try
            {
                _filterPages = value;
                _tabClauses.ItemsSource = GetFilterTabNames(value).Select(name => new TabItem { Header = name }).ToList();
                _tabClauses.SelectedIndex = CurrentPageIndex;
            }
            finally
            {
                _updating = false;
            }
        }
    }

    /// <summary>The page shown in the grid, which is the count of pages for the "+ Add Alternative" tab.</summary>
    public int CurrentPageIndex { get; private set; }

    public string Description
    {
        get { return _description.Text ?? string.Empty; }
        set
        {
            _description.Text = value;
            _description.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    public bool CreateCopy
    {
        get { return _createCopy.IsChecked == true; }
        set { _createCopy.IsChecked = value; }
    }

    /// <summary>As EditSpectrumFilterDlg.OkDialog: closes with the filter pages once the grid's rows parse.</summary>
    public void OkDialog()
    {
        if (RememberFilterForCurrentPage())
            Close(FilterPages);
    }

    /// <summary>Shows the criteria the dialog started with.</summary>
    public void Reset()
    {
        FilterPages = _originalFilterPages;
        DisplayCurrentPage();
    }

    /// <summary>Shows another page, once the current page's rows parse.</summary>
    public bool SelectPage(int pageIndex)
    {
        if (!RememberFilterForCurrentPage())
            return false;
        CurrentPageIndex = pageIndex;
        DisplayCurrentPage();
        return true;
    }

    private void OnTabSelectionChanged()
    {
        if (_updating)
            return;
        int newIndex = _tabClauses.SelectedIndex;
        if (newIndex == CurrentPageIndex)
            return;
        if (newIndex < 0 || newIndex > FilterPages.Pages.Count || !SelectPage(newIndex))
        {
            _updating = true;
            _tabClauses.SelectedIndex = CurrentPageIndex;
            _updating = false;
        }
    }

    private static IList<string> GetFilterTabNames(FilterPages filterPages)
    {
        if (filterPages.Pages.Count == 0)
            return new[] { "Criteria" };
        bool lastPageEmpty = filterPages.Pages[filterPages.Pages.Count - 1].Discriminant.IsEmpty &&
                             filterPages.Clauses[filterPages.Clauses.Count - 1].FilterSpecs
                                 .All(spec => spec.Operation == FilterOperations.OP_HAS_ANY_VALUE);
        var tabNames = new List<string>();
        int unnamedTabCount = 0;
        foreach (var page in filterPages.Pages)
        {
            var caption = page.Caption;
            if (string.IsNullOrEmpty(caption))
            {
                unnamedTabCount++;
                caption = filterPages.Pages.Count == 1
                    ? "Criteria"
                    : string.Format(CultureInfo.CurrentCulture, "Criteria {0}", unnamedTabCount);
            }
            tabNames.Add(caption);
        }
        if (!lastPageEmpty)
            tabNames.Add("+ Add Alternative");
        return tabNames;
    }

    private void DisplayCurrentPage()
    {
        var currentPage = FilterPages.Pages.ElementAtOrDefault(CurrentPageIndex) ?? SpectrumClassFilter.GenericFilterPage;
        _propertyColumns.Clear();
        _propertyNames.Clear();
        foreach (var column in currentPage.AvailableColumns)
        {
            var columnDescriptor = GetColumnDescriptor(column);
            var caption = columnDescriptor.GetColumnCaption(ColumnCaptionType.localized);
            if (_propertyColumns.ContainsKey(caption))
                continue;
            _propertyColumns.Add(caption, columnDescriptor);
            _propertyNames.Add(caption);
        }
        if (_tabClauses.SelectedIndex != CurrentPageIndex)
        {
            _updating = true;
            _tabClauses.SelectedIndex = CurrentPageIndex;
            _updating = false;
        }
        _grid.SetRows(GetRows(FilterPages.Clauses.ElementAtOrDefault(CurrentPageIndex) ?? FilterClause.EMPTY));
    }

    private IEnumerable<IReadOnlyList<string>> GetRows(FilterClause clause)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var filterSpec in clause.FilterSpecs)
        {
            var entry = _propertyColumns.FirstOrDefault(kvp => Equals(kvp.Value.PropertyPath, filterSpec.ColumnId));
            if (entry.Value == null)
                continue;
            rows.Add(new[]
            {
                entry.Key, filterSpec.Operation.DisplayName,
                filterSpec.Predicate.GetOperandDisplayText(_rootColumn.DataSchema, entry.Value.PropertyType),
            });
        }
        return rows;
    }

    private bool RememberFilterForCurrentPage()
    {
        var currentFilter = GetFilterForCurrentPage();
        if (currentFilter == null)
            return false;
        if (CurrentPageIndex == FilterPages.Pages.Count)
        {
            if (currentFilter.FilterSpecs.Any(spec => spec.Operation != FilterOperations.OP_HAS_ANY_VALUE))
            {
                FilterPages = new FilterPages(FilterPages.Pages.Append(SpectrumClassFilter.GenericFilterPage),
                    FilterPages.Clauses.Append(currentFilter));
            }
        }
        else
        {
            FilterPages = FilterPages.ReplaceClause(CurrentPageIndex, currentFilter);
        }
        return true;
    }

    // As EditSpectrumFilterDlg.GetFilterForCurrentPage: null, after a message, when a value does not parse
    private FilterClause? GetFilterForCurrentPage()
    {
        var filterSpecs = new List<FilterSpec>();
        var rows = _grid.Rows;
        for (int iRow = 0; iRow < rows.Count; iRow++)
        {
            var row = rows[iRow];
            var filterOperation = FilterOperations.ListOperations().FirstOrDefault(op => op.DisplayName == row[COLUMN_OPERATION]);
            if (filterOperation == null || filterOperation == FilterOperations.OP_HAS_ANY_VALUE)
                continue;
            if (!_propertyColumns.TryGetValue(row[COLUMN_PROPERTY], out var propertyColumnDescriptor))
                continue;
            FilterPredicate filterPredicate;
            try
            {
                filterPredicate = FilterPredicate.Parse(_rootColumn.DataSchema, propertyColumnDescriptor.PropertyType,
                    filterOperation, row[COLUMN_VALUE]);
            }
            catch (Exception ex)
            {
                _grid.SetCurrentCell(COLUMN_VALUE, iRow);
                _ = MessageDialog.ShowAsync(this, ex.Message, MainWindow.AppName);
                return null;
            }
            filterSpecs.Add(new FilterSpec(propertyColumnDescriptor.PropertyPath, filterPredicate));
        }
        return new FilterClause(filterSpecs);
    }

    private ColumnDescriptor GetColumnDescriptor(PropertyPath propertyPath)
    {
        if (propertyPath.IsRoot)
            return _rootColumn;
        var parent = GetColumnDescriptor(propertyPath.Parent);
        if (propertyPath.IsProperty)
            return parent.ResolveChild(propertyPath.Name);
        throw new ArgumentException(@"Invalid property path " + propertyPath);
    }

    // As EditMenu.GetEditSpectrumFilterDescription
    private static string GetEditSpectrumFilterDescription(SrmDocument document,
        ICollection<IdentityPath> transitionGroupIdentityPaths, bool editing)
    {
        int precursorCount = 0;
        foreach (var peptideGroup in transitionGroupIdentityPaths.GroupBy(path => path.Parent))
        {
            var peptideDocNode = (PeptideDocNode)document.FindNode(peptideGroup.Key);
            precursorCount += peptideGroup.Select(path =>
                ((TransitionGroupDocNode)peptideDocNode.FindNode(path.Child)).PrecursorKey
                .ChangeSpectrumClassFilter(default)).Distinct().Count();
        }
        if (precursorCount == 1)
        {
            var transitionGroupDocNode = (TransitionGroupDocNode)document.FindNode(transitionGroupIdentityPaths.First());
            var precursorDescription = transitionGroupDocNode.TransitionGroup.GetLabel(transitionGroupDocNode.PrecursorMz, string.Empty);
            return string.Format(CultureInfo.CurrentCulture,
                editing ? "Editing spectrum filter on {0}" : "Adding spectrum filter to {0}", precursorDescription);
        }
        return string.Format(CultureInfo.CurrentCulture,
            editing ? "Editing spectrum filter on {0} precursors" : "Adding spectrum filter to {0} precursors", precursorCount);
    }
}
