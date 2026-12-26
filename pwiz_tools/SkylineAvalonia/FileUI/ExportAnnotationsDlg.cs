/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using Avalonia.Media;
using Pwiz.Gui.Dialogs;
using pwiz.Common.Collections;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Model.ElementLocators.ExportAnnotations;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Export > Annotations, as Skyline's ExportAnnotationsDlg: writes the chosen annotations and properties of the
/// chosen kinds of objects to a CSV file that File > Import > Annotations reads. Closes with true once the file is
/// written, or null when cancelled.
/// </summary>
internal sealed class ExportAnnotationsDlg : Window
{
    private readonly MainWindow _mainWindow;
    private readonly SkylineDataSchema _dataSchema;
    private readonly ImmutableList<ElementHandler> _handlers;
    private readonly ListBox _elementTypes = MultipleList("listBoxElementTypes");
    private readonly ListBox _annotations = MultipleList("listBoxAnnotations");
    private readonly ListBox _properties = MultipleList("listBoxProperties");
    private readonly CheckBox _removeBlankRows = new() { Content = "Remove blank rows" };
    private readonly Button _export = new() { Content = "Export...", IsDefault = true, MinWidth = 80 };
    private bool _inUpdate;

    public ExportAnnotationsDlg(MainWindow mainWindow, SkylineDataSchema dataSchema)
    {
        _mainWindow = mainWindow;
        _dataSchema = dataSchema;
        _handlers = ImmutableList.ValueOf(ElementHandler.GetElementHandlers(dataSchema));
        Title = "Export Annotations and Properties";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _elementTypes.ItemsSource = _handlers.Select(handler => handler.Name).ToList();
        _elementTypes.SelectAll();
        UpdateLists();
        _annotations.SelectAll();
        _properties.SelectAll();
        UpdateButtons();
        _elementTypes.SelectionChanged += (_, _) => UpdateLists();
        _annotations.SelectionChanged += (_, _) => UpdateButtons();
        _properties.SelectionChanged += (_, _) => UpdateButtons();

        var fields = new StackPanel { Spacing = 4, Width = 380 };
        fields.Children.Add(new TextBlock
        {
            Text = "Choose which annotations and properties that you would like to export to a text file.", TextWrapping = TextWrapping.Wrap,
        });
        AddList(fields, "Export these types of objects:", _elementTypes);
        AddList(fields, "Export these annotations:", _annotations);
        AddList(fields, "Export these other properties:", _properties);
        fields.Children.Add(_removeBlankRows);

        _export.Click += (_, _) => _ = Export();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(_export);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    private static ListBox MultipleList(string name)
    {
        return new ListBox { Name = name, SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle, Height = 120 };
    }

    private static void AddList(StackPanel fields, string label, ListBox list)
    {
        fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
        fields.Children.Add(list);
    }

    private List<ElementHandler> SelectedHandlers
    {
        get
        {
            var names = SelectedTexts(_elementTypes);
            return _handlers.Where(handler => names.Contains(handler.Name)).ToList();
        }
    }

    private static HashSet<string> SelectedTexts(ListBox list) => (list.SelectedItems?.OfType<string>() ?? Array.Empty<string>()).ToHashSet();

    /// <summary>As ExportAnnotationsDlg.UpdateUi: the annotations and properties of the object types chosen.</summary>
    private void UpdateLists()
    {
        _inUpdate = true;
        try
        {
            var handlers = SelectedHandlers;
            ChangeItems(_annotations, ExportAnnotationSettings.GetAllAnnotationNames(
                _dataSchema.Document.Settings.DataSettings.AnnotationDefs, handlers).ToList());
            ChangeItems(_properties, handlers.SelectMany(handler => handler.Properties.Select(property => property.Name)).Distinct()
                .OrderBy(name => name).ToList());
        }
        finally
        {
            _inUpdate = false;
        }
        UpdateButtons();
    }

    // The items that stay in a list stay as they were, chosen or not
    private static void ChangeItems(ListBox list, IReadOnlyList<string> items)
    {
        if (list.ItemsSource is IEnumerable<string> before && items.SequenceEqual(before))
            return;
        var selected = SelectedTexts(list);
        list.ItemsSource = items;
        list.SelectedItems?.Clear();
        foreach (var item in items.Where(selected.Contains))
            list.SelectedItems?.Add(item);
    }

    private void UpdateButtons()
    {
        if (!_inUpdate)
            _export.IsEnabled = SelectedTexts(_annotations).Count > 0 || SelectedTexts(_properties).Count > 0;
    }

    private async Task Export()
    {
        string? path = await _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            DefaultExt = TextUtil.EXT_CSV,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FILTER_CSV),
            FileName = Path.GetFileNameWithoutExtension(_mainWindow.DocumentFilePath) + @"Annotations.csv",
        });
        if (path == null)
            return;
        var settings = ExportAnnotationSettings.GetExportAnnotationSettings(SelectedHandlers, SelectedTexts(_annotations),
            SelectedTexts(_properties), _removeBlankRows.IsChecked == true);
        var documentAnnotations = new DocumentAnnotations(_dataSchema.Document);
        try
        {
            bool finished = await LongWaitDlg.PerformWork(this, Title!, string.Empty, broker =>
            {
                using var fileSaver = new FileSaver(path);
                documentAnnotations.WriteAnnotationsToFile(broker.CancellationToken, settings, fileSaver.SafeName);
                fileSaver.Commit();
            });
            if (!finished)
                return;
        }
        catch (Exception x)
        {
            await MessageDialog.ShowAsync(this, x.Message, MainWindow.AppName);
            return;
        }
        Close(true);
    }
}
