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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using pwiz.Skyline.Model.Results;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Edit > Manage Results, as Skyline's ManageResultsDlg with its Replicates tab: the document's replicates,
/// which are removed, renamed or put in another order. Closes with the replicates kept, in their new order and
/// with their new names, or null when cancelled. Re-importing, minimizing and the Library Runs tab are not here
/// yet.
/// </summary>
internal sealed class ManageResultsDlg : Window
{
    private readonly List<ChromatogramSet> _chromatograms;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, MinHeight = 220, MinWidth = 260 };
    private readonly Button _remove = new() { Content = "Remove" };
    private readonly Button _removeAll = new() { Content = "Remove All" };
    private readonly Button _rename = new() { Content = "Rename..." };
    private readonly Button _up = new() { Content = "Up" };
    private readonly Button _down = new() { Content = "Down" };
    private readonly Button _rescore = new() { Content = "Re-score...", IsVisible = false };
    private Func<Window, Task<bool>>? _showRescore;

    public ManageResultsDlg(IEnumerable<ChromatogramSet> chromatograms)
    {
        _chromatograms = chromatograms.ToList();
        Title = "Manage Results";
        Width = 420;
        Height = 340;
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
        _rescore.Click += (_, _) => Rescore();

        var ok = new Button { Content = "OK", IsDefault = true };
        ok.Click += (_, _) => Close(_chromatograms.ToList());
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel { Spacing = 4, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var button in new[] { ok, cancel, _up, _down, _remove, _removeAll, _rename, _rescore })
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(button);
        }
        _up.Margin = _remove.Margin = _rename.Margin = _rescore.Margin = new Thickness(0, 12, 0, 0);

        var replicates = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        replicates.Children.Add(buttons);
        replicates.Children.Add(_list);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Replicates", Content = replicates });
        Content = tabs;
        ShowItems(_chromatograms.Count > 0 ? new[] { 0 } : Array.Empty<int>());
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

    // A re-score changes the document itself, so Manage Results closes without changing it, as Skyline's does
    private void Rescore()
    {
        ShowRescore?.Invoke(this).ContinueWith(task =>
        {
            if (task.Result)
                Close(null);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void ShowItems(IEnumerable<int> selected)
    {
        _list.ItemsSource = _chromatograms.Select(chromatogram => chromatogram.Name).ToList();
        foreach (int index in selected)
            _list.Selection.Select(index);
        UpdateButtons();
    }

    private IReadOnlyList<int> SelectedIndices => _list.Selection.SelectedIndexes.OrderBy(index => index).ToList();

    private void UpdateButtons()
    {
        var selected = SelectedIndices;
        _remove.IsEnabled = _rename.IsEnabled = selected.Count > 0;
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
