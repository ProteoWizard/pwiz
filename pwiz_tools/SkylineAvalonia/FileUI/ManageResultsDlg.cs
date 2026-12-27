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

using pwiz.SkylineAvalonia.Alerts;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.Skyline.Model;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Results;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Edit > Manage Results, as Skyline's ManageResultsDlg: the document's replicates, which are removed, renamed, put
/// in another order, or marked, with a star, to be imported again, and the runs in the libraries which belong to the
/// document, which are removed. Closes with the replicates kept, in their new order and with their new names, or null
/// when cancelled.
/// </summary>
internal sealed class ManageResultsDlg : Window
{
    private readonly SrmDocument _document;
    private readonly string? _documentFilePath;
    private readonly List<ChromatogramSet> _chromatograms;
    // The ids of the replicates to import again, which a new name does not change
    private readonly HashSet<int> _reimportIds = new();
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, MinHeight = 220, MinWidth = 260 };
    private readonly Button _remove = new() { Content = "Remove" };
    private readonly Button _removeAll = new() { Content = "Remove All" };
    private readonly Button _rename = new() { Content = "Rename..." };
    private readonly Button _up = new() { Content = "Up" };
    private readonly Button _down = new() { Content = "Down" };
    private readonly Button _reimport = new() { Content = "Re-import" };
    private readonly Button _rescore = new() { Content = "Re-score...", IsVisible = false };
    private readonly Button _minimize = new() { Content = "Minimize...", IsVisible = false };
    private readonly CheckBox _removeCorrespondingRuns = new() { Content = "Remove corresponding library runs", Margin = new Thickness(0, 6, 0, 0) };
    private readonly List<string> _runs;
    private readonly List<string> _removedRuns = new();
    private readonly ListBox _runList = new() { Name = "listLibraries", SelectionMode = SelectionMode.Multiple, MinHeight = 220, MinWidth = 260 };
    private readonly Button _removeRun = new() { Name = "btnRemoveLibRun", Content = "Remove" };
    private readonly Button _removeAllRuns = new() { Name = "btnRemoveAllLibs", Content = "Remove All" };
    private readonly CheckBox _removeCorrespondingReplicates = new() { Content = "Remove corresponding replicates", Margin = new Thickness(0, 6, 0, 0) };
    private Func<Window, Task<bool>>? _showRescore;
    private Func<Window, Task<bool>>? _showMinimize;

    public ManageResultsDlg(SrmDocument document, string? documentFilePath, LibraryManager libraryManager)
    {
        _document = document;
        _documentFilePath = documentFilePath;
        _chromatograms = (document.Settings.MeasuredResults?.Chromatograms ?? Enumerable.Empty<ChromatogramSet>()).ToList();
        _runs = DocumentLibraryRuns.GetRuns(DocumentLibraryRuns.GetDocumentLibrarySpecs(document.Settings), libraryManager).ToList();
        Title = "Manage Results";
        Width = 420;
        Height = 420;
        MinWidth = 340;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _list.SelectionChanged += (_, _) => UpdateButtons();
        _remove.Click += (_, _) => RemoveReplicates();
        _removeAll.Click += (_, _) => RemoveAllReplicates();
        _rename.Click += (_, _) => RenameResult();
        _list.DoubleTapped += (_, _) => RenameResult();
        _up.Click += (_, _) => Move(-1);
        _down.Click += (_, _) => Move(1);
        _reimport.Click += (_, _) => ReimportResults();
        _rescore.Click += (_, _) => CloseIfDone(ShowRescore);
        _minimize.Click += (_, _) => CloseIfDone(ShowMinimize);

        var ok = new Button { Content = "OK", IsDefault = true };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel { Spacing = 4, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in new[] { ok, cancel, _up, _down, _remove, _removeAll, _rename, _reimport, _rescore, _minimize })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(button);
        }
        _up.Margin = _remove.Margin = _rename.Margin = _reimport.Margin = new Thickness(0, 12, 0, 0);

        var replicates = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        replicates.Children.Add(buttons);
        DockPanel.SetDock(_removeCorrespondingRuns, PanelDock.Bottom);
        _removeCorrespondingRuns.IsVisible = _runs.Count > 0;
        replicates.Children.Add(_removeCorrespondingRuns);
        replicates.Children.Add(_list);
        var tabs = new TabControl();
        // Only the tabs with something in them; without either the replicates, which there are none of
        if (_chromatograms.Count > 0 || _runs.Count == 0)
            tabs.Items.Add(new TabItem { Header = "Replicates", Content = replicates });
        if (_runs.Count > 0)
            tabs.Items.Add(new TabItem { Header = "Library Runs", Content = CreateRunsPage(_chromatograms.Count == 0 ? new[] { ok, cancel } : null) });
        Content = tabs;
        ShowItems(_chromatograms.Count > 0 ? new[] { 0 } : Array.Empty<int>());
    }

    /// <param name="closeButtons">The buttons that close the dialog, when they are on no other page</param>
    private Control CreateRunsPage(Button[]? closeButtons)
    {
        if (closeButtons == null)
        {
            var ok = new Button { Content = "OK" };
            ok.Click += (_, _) => OkDialog();
            var cancel = new Button { Content = "Cancel" };
            cancel.Click += (_, _) => Close(null);
            closeButtons = new[] { ok, cancel };
        }
        var buttons = new StackPanel { Spacing = 4, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in closeButtons.Concat(new[] { _removeRun, _removeAllRuns }))
        {
            (button.Parent as Panel)?.Children.Remove(button);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(button);
        }
        _removeRun.Margin = new Thickness(0, 12, 0, 0);
        _removeRun.Click += (_, _) => RemoveRuns(_runList.Selection.SelectedIndexes.OrderBy(index => index).ToList());
        _removeAllRuns.Click += (_, _) => RemoveRuns(Enumerable.Range(0, _runs.Count).ToList());
        _runList.SelectionChanged += (_, _) => UpdateRunButtons();
        _removeCorrespondingReplicates.IsVisible = _chromatograms.Count > 0;

        var page = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        page.Children.Add(buttons);
        DockPanel.SetDock(_removeCorrespondingReplicates, PanelDock.Bottom);
        page.Children.Add(_removeCorrespondingReplicates);
        page.Children.Add(_runList);
        ShowRuns(0);
        return page;
    }

    private void ShowRuns(int selected)
    {
        _runList.ItemsSource = _runs.ToList();
        _runList.SelectedIndex = Math.Min(selected, _runs.Count - 1);
        UpdateRunButtons();
    }

    private void UpdateRunButtons()
    {
        _removeRun.IsEnabled = _runList.Selection.SelectedIndexes.Count > 0;
        _removeAllRuns.IsEnabled = _runs.Count > 0;
    }

    private void RemoveRuns(IReadOnlyList<int> indices)
    {
        if (indices.Count == 0)
            return;
        _removedRuns.AddRange(indices.Select(index => _runs[index]));
        foreach (int index in indices.Reverse())
            _runs.RemoveAt(index);
        ShowRuns(indices[0]);
    }

    /// <summary>The runs to remove from the libraries which belong to the document.</summary>
    public IReadOnlyList<string> RemovedRuns => _removedRuns;

    public bool IsRemoveAllRuns => _runs.Count == 0 && _removedRuns.Count > 0;

    /// <summary>What the audit log says of the changes chosen.</summary>
    public ManageResultsSettings FormSettings
    {
        get
        {
            var original = _document.Settings.MeasuredResults?.Chromatograms ?? Enumerable.Empty<ChromatogramSet>();
            var renamed = new List<RenamedReplicate>();
            var removed = new List<string>();
            foreach (var chromatograms in original)
            {
                var kept = _chromatograms.FirstOrDefault(other => ReferenceEquals(other.Id, chromatograms.Id));
                if (kept == null)
                    removed.Add(chromatograms.Name);
                else if (kept.Name != chromatograms.Name)
                    renamed.Add(new RenamedReplicate(chromatograms.Name, kept.Name));
            }
            return new ManageResultsSettings(renamed, removed, _removedRuns, _chromatograms.Count == 0 && removed.Count > 0, IsRemoveAllRuns,
                _removeCorrespondingReplicates.IsChecked == true, _removeCorrespondingRuns.IsChecked == true);
        }
    }

    /// <summary>As ManageResultsDlg.OkDialog: runs go with their replicates, and replicates with their runs, when asked.</summary>
    private void OkDialog()
    {
        var results = _document.Settings.MeasuredResults;
        if (_removeCorrespondingRuns.IsChecked == true && results != null)
        {
            var removed = results.Chromatograms.Where(set => !_chromatograms.Any(kept => ReferenceEquals(kept.Id, set.Id)));
            foreach (var run in DocumentLibraryRuns.FindRunsOfReplicates(_runs, removed))
            {
                _runs.Remove(run);
                _removedRuns.Add(run);
            }
        }
        if (_removeCorrespondingReplicates.IsChecked == true)
        {
            var removed = DocumentLibraryRuns.FindReplicatesOfRuns(results, _removedRuns);
            _chromatograms.RemoveAll(set => removed.Any(other => ReferenceEquals(other.Id, set.Id)));
        }
        Close(_chromatograms.ToList());
    }

    /// <summary>
    /// Shows Re-score Results for the document, and returns true when it re-scored them, as the Re-score
    /// button of Skyline's ManageResultsDlg; null leaves the button out.
    /// </summary>
    public Func<Window, Task<bool>>? ShowRescore
    {
        get => _showRescore;
        set
        {
            _showRescore = value;
            _rescore.IsVisible = value != null;
        }
    }

    /// <summary>
    /// Shows Minimize Results for the document, and returns true when it minimized them, as the Minimize button of
    /// Skyline's ManageResultsDlg; null leaves the button out.
    /// </summary>
    public Func<Window, Task<bool>>? ShowMinimize
    {
        get => _showMinimize;
        set
        {
            _showMinimize = value;
            _minimize.IsVisible = value != null;
        }
    }

    // The form shown changes the document itself, so Manage Results closes without changing it, as Skyline's does
    private void CloseIfDone(Func<Window, Task<bool>>? showForm)
    {
        showForm?.Invoke(this).ContinueWith(task =>
        {
            if (task.Result)
                Close(null);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The replicates of the document that are to be imported again.</summary>
    public IReadOnlyList<ChromatogramSet> ReimportChromatograms =>
        (_document.Settings.MeasuredResults?.Chromatograms ?? Enumerable.Empty<ChromatogramSet>())
            .Where(set => _chromatograms.Any(kept => ReferenceEquals(kept.Id, set.Id)) && _reimportIds.Contains(set.Id.GlobalIndex)).ToList();

    /// <summary>As ManageResultsDlg.ReimportResults: marks the selected replicates to be imported again on OK.</summary>
    private void ReimportResults()
    {
        if (!_document.Settings.MeasuredResults.IsLoaded)
        {
            _ = MessageDlg.Show(this, "All results must be completely imported before any can be re-imported.");
            return;
        }
        var selected = SelectedIndices;
        var missingFiles = ResultsImport.FindMissingFiles(_documentFilePath!, selected.Select(index => _chromatograms[index]));
        if (missingFiles.Length > 0)
        {
            _ = MessageDlg.Show(this, TextUtil.LineSeparate(new[]
            {
                "Unable to find the following files, either in their original locations or in the folder of the current document:",
                string.Empty
            }.Concat(missingFiles)));
            return;
        }
        foreach (int index in selected)
            _reimportIds.Add(_chromatograms[index].Id.GlobalIndex);
        ShowItems(selected);
    }

    private void ShowItems(IEnumerable<int> selected)
    {
        _list.ItemsSource = _chromatograms
            .Select(chromatogram => (_reimportIds.Contains(chromatogram.Id.GlobalIndex) ? "*" : string.Empty) + chromatogram.Name).ToList();
        foreach (int index in selected)
            _list.Selection.Select(index);
        UpdateButtons();
    }

    private IReadOnlyList<int> SelectedIndices => _list.Selection.SelectedIndexes.OrderBy(index => index).ToList();

    private void UpdateButtons()
    {
        var selected = SelectedIndices;
        _remove.IsEnabled = _rename.IsEnabled = _reimport.IsEnabled = selected.Count > 0;
        _removeAll.IsEnabled = _chromatograms.Count > 0;
        _up.IsEnabled = selected.Count > 0 && selected[0] > 0;
        _down.IsEnabled = selected.Count > 0 && selected[^1] < _chromatograms.Count - 1;
    }

    /// <summary>As ManageResultsDlg.RemoveReplicates: the selected replicates go, and the one after them is selected.</summary>
    private void RemoveReplicates()
    {
        var selected = SelectedIndices;
        if (selected.Count == 0)
            return;
        for (int i = selected.Count - 1; i >= 0; i--)
            _chromatograms.RemoveAt(selected[i]);
        int next = Math.Min(selected[0], _chromatograms.Count - 1);
        ShowItems(next >= 0 ? new[] { next } : Array.Empty<int>());
    }

    private void RemoveAllReplicates()
    {
        _chromatograms.Clear();
        ShowItems(Array.Empty<int>());
    }

    /// <summary>
    /// As ManageResultsDlg.RenameResult: the first of the selected replicates, which is left the only one
    /// selected, gets a name no other replicate has.
    /// </summary>
    private void RenameResult()
    {
        var selected = SelectedIndices;
        if (selected.Count == 0)
            return;
        int first = selected[0];
        ShowItems(new[] { first });
        var chromatograms = _chromatograms[first];
        var existingNames = _chromatograms.Where(other => !ReferenceEquals(other, chromatograms)).Select(other => other.Name);
        new RenameResultDlg(chromatograms.Name, existingNames).ShowDialog<string?>(this).ContinueWith(task =>
        {
            if (task.Result is not { } name)
                return;
            int index = _chromatograms.IndexOf(chromatograms);
            if (index < 0)
                return;
            _chromatograms[index] = (ChromatogramSet)chromatograms.ChangeName(name);
            ShowItems(new[] { index });
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void Move(int step)
    {
        var selected = SelectedIndices;
        if (selected.Count == 0)
            return;
        var moved = selected.Select(index => index + step).ToList();
        if (moved[0] < 0 || moved[^1] >= _chromatograms.Count)
            return;
        var items = selected.Select(index => _chromatograms[index]).ToList();
        foreach (int index in selected.Reverse())
            _chromatograms.RemoveAt(index);
        for (int i = 0; i < items.Count; i++)
            _chromatograms.Insert(moved[i], items[i]);
        ShowItems(moved);
    }
}
