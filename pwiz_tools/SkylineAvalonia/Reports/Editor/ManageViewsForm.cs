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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.Reports.Editor;

/// <summary>
/// The user's saved reports, as Skyline's ManageViewsForm (Manage Reports) with its ChooseViewsControl: the
/// reports of the group chosen, any number of them selected, and buttons to add a report, edit one, copy
/// them into the report editor or another group, remove them, share them in a .skyr file and import the
/// reports of one. A report whose rows this document cannot show is grayed.
/// </summary>
internal sealed class ManageViewsForm : Window
{
    private readonly SkylineViewContext _viewContext;
    private readonly FileDialogs _fileDialogs;
    private readonly ComboBox _group = new() { MinWidth = 160 };
    private readonly ListBox _views = new() { SelectionMode = SelectionMode.Multiple, Height = 400, MinWidth = 260 };
    private readonly Button _add = new() { Content = "Add..." };
    private readonly Button _edit = new() { Content = "Edit..." };
    private readonly Button _copy = new() { Content = "Copy..." };
    private readonly Button _remove = new() { Content = "Remove..." };
    private readonly Button _share = new() { Content = "Share..." };
    private readonly Button _import = new() { Content = "Import..." };
    private readonly MenuItem _openViewEditor = new() { Header = "Open Report Editor..." };
    private readonly MenuItem _copyToGroup = new() { Header = "Copy to Group" };
    private readonly PersistedViews _persistedViews;
    private bool _repopulating;

    public ManageViewsForm(SkylineViewContext viewContext, FileDialogs fileDialogs)
    {
        _viewContext = viewContext;
        _fileDialogs = fileDialogs;
        Title = "Manage Reports";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        foreach (var group in SkylineViewContext.ViewGroups)
            _group.Items.Add(group);
        _group.SelectedItem = PersistedViews.MainGroup;
        _group.SelectionChanged += (_, _) =>
        {
            if (!_repopulating)
                Repopulate();
        };
        _views.SelectionChanged += (_, _) =>
        {
            if (!_repopulating)
                UpdateButtons();
        };

        _add.Click += (_, _) => AddView();
        _edit.Click += (_, _) => EditView();
        var copyMenu = new MenuFlyout();
        copyMenu.Items.Add(_openViewEditor);
        copyMenu.Items.Add(_copyToGroup);
        copyMenu.Opening += (_, _) => FillCopyMenu();
        _copy.Flyout = copyMenu;
        _openViewEditor.Click += (_, _) => CopyView();
        _remove.Click += (_, _) => Remove();
        _share.Click += (_, _) => ExportViews();
        _import.Click += (_, _) => ImportViews();
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => Close();

        var groupRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 6) };
        groupRow.Children.Add(new TextBlock { Text = "Group:", VerticalAlignment = VerticalAlignment.Center });
        groupRow.Children.Add(_group);
        var left = new DockPanel();
        DockPanel.SetDock(groupRow, PanelDock.Top);
        left.Children.Add(groupRow);
        left.Children.Add(_views);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(10, 31, 0, 0) };
        foreach (var button in new[] { _add, _edit, _copy, _remove, _share, _import })
        {
            button.MinWidth = 90;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(button);
        }
        var top = new DockPanel();
        DockPanel.SetDock(buttons, PanelDock.Right);
        top.Children.Add(buttons);
        top.Children.Add(left);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(ok, PanelDock.Bottom);
        ok.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(ok);
        panel.Children.Add(top);
        Content = panel;

        // The list shows the reports as they are saved, however they change
        _persistedViews = Settings.Default.PersistedViews;
        _persistedViews.Changed += Repopulate;
        Closed += (_, _) => _persistedViews.Changed -= Repopulate;
        Repopulate();
    }

    private ViewGroup SelectedGroup => _group.SelectedItem as ViewGroup ?? PersistedViews.MainGroup;

    private IReadOnlyList<ViewName> SelectedViews =>
        (_views.SelectedItems?.OfType<ListBoxItem>() ?? Enumerable.Empty<ListBoxItem>()).Select(item => (ViewName)item.Tag!).ToList();

    private ViewName? SelectedViewName => SelectedViews.Count == 1 ? SelectedViews[0] : null;

    /// <summary>The reports of the group chosen, keeping those selected that still are, as ChooseViewsControl.Repopulate.</summary>
    private void Repopulate()
    {
        _repopulating = true;
        try
        {
            var selectedNames = SelectedViews.Select(viewName => viewName.Name).ToHashSet();
            var group = SelectedGroup;
            var items = new List<ListBoxItem>();
            foreach (var viewSpec in _viewContext.GetViewSpecList(group.Id).ViewSpecs)
            {
                var item = new ListBoxItem { Content = viewSpec.Name, Tag = group.Id.ViewName(viewSpec.Name) };
                if (!_viewContext.TryGetRowSource(viewSpec, out _, out _) || !_viewContext.IsUiModeSupported(viewSpec))
                    item.Foreground = Brushes.Gray;
                items.Add(item);
            }
            _views.Items.Clear();
            foreach (var item in items)
                _views.Items.Add(item);
            foreach (var item in items.Where(item => selectedNames.Contains((string)item.Content!)))
                _views.SelectedItems!.Add(item);
        }
        finally
        {
            _repopulating = false;
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _copy.IsEnabled = _share.IsEnabled = _remove.IsEnabled = SelectedViews.Count > 0;
        _edit.IsEnabled = CanEdit(SelectedViewName);
    }

    private ViewSpec? GetViewSpec(ViewName? viewName)
    {
        return viewName == null ? null : _viewContext.GetViewSpecList(viewName.Value.GroupId).GetView(viewName.Value.Name);
    }

    private bool CanEdit(ViewName? viewName)
    {
        var viewSpec = GetViewSpec(viewName);
        return viewSpec != null && _viewContext.TryGetRowSource(viewSpec, out _, out _);
    }

    private void SelectView(string name)
    {
        var item = _views.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Content! == name);
        if (item == null)
            return;
        _views.SelectedItems!.Clear();
        _views.SelectedItems.Add(item);
    }

    /// <summary>As ManageViewsForm.AddView: a new report, made in the report editor, selected once saved.</summary>
    private void AddView()
    {
        _viewContext.CustomizeView(this, SkylineViewContext.GetBlankView(), SelectedGroup, viewSpec => SelectView(viewSpec.Name));
    }

    private void EditView()
    {
        if (GetViewSpec(SelectedViewName) is { } viewSpec)
            _viewContext.CustomizeView(this, viewSpec, SelectedGroup);
    }

    /// <summary>As ManageViewsForm.CopyView: the report in the report editor without its name, saved as a new one.</summary>
    private void CopyView()
    {
        if (GetViewSpec(SelectedViewName) is { } viewSpec)
            _viewContext.CustomizeView(this, viewSpec.SetName(null), SelectedGroup, saved => SelectView(saved.Name));
    }

    /// <summary>As ManageViewsForm.ShowCopyContextMenu: the report editor for one report, and the other groups to copy to.</summary>
    private void FillCopyMenu()
    {
        _openViewEditor.IsEnabled = CanEdit(SelectedViewName);
        _copyToGroup.Items.Clear();
        foreach (var group in SkylineViewContext.ViewGroups.Where(group => !Equals(group, SelectedGroup)))
        {
            var item = new MenuItem { Header = group.Label };
            var target = group;
            item.Click += (_, _) => CopyToGroup(target);
            _copyToGroup.Items.Add(item);
        }
    }

    private void CopyToGroup(ViewGroup group)
    {
        var selectedNames = SelectedViews.Select(viewName => viewName.Name).ToHashSet();
        var views = _viewContext.GetViewSpecList(SelectedGroup.Id).Filter(view => selectedNames.Contains(view.Name));
        _viewContext.CopyViewsToGroup(this, group, views);
    }

    /// <summary>As ManageViewsForm.Remove: asks, then deletes the reports selected.</summary>
    private void Remove()
    {
        var selected = SelectedViews;
        if (selected.Count == 0)
            return;
        string message = selected.Count == 1
            ? string.Format("Are you sure you want to delete the report '{0}'?", selected[0].Name)
            : string.Format("Are you sure you want to delete these {0} reports?", selected.Count);
        MessageDialog.ShowAsync(this, message, MainWindow.AppName, MessageButtons.OkCancel).ContinueWith(task =>
        {
            if (task.Result != MessageResult.Ok)
                return;
            foreach (var grouping in selected.ToLookup(viewName => viewName.GroupId, viewName => viewName.Name))
                _viewContext.DeleteViews(grouping.Key, grouping);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static string SkylineReportsFilter =>
        TextUtil.FileDialogFiltersAll(TextUtil.FileDialogFilter("Skyline Reports", ReportSpecList.EXT_REPORTS));

    /// <summary>As ManageViewsForm.ExportViews: the reports selected, written to the .skyr file chosen.</summary>
    private void ExportViews()
    {
        var selectedNames = SelectedViews.Select(viewName => viewName.Name).ToHashSet();
        var viewSpecList = _viewContext.GetViewSpecList(SelectedGroup.Id).Filter(view => selectedNames.Contains(view.Name));
        _fileDialogs.ShowSaveFileDialog(this, new FileDialogOptions { Filter = SkylineReportsFilter }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                SkylineViewContext.ExportViewsToFile(this, viewSpecList, path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>As SkylineViewContext.ImportViews: the reports of the .skyr file chosen, added to the group shown.</summary>
    private void ImportViews()
    {
        var group = SelectedGroup;
        _fileDialogs.ShowOpenFileDialog(this, new FileDialogOptions { Filter = SkylineReportsFilter }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                _viewContext.ImportViewsFromFile(this, group, path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
