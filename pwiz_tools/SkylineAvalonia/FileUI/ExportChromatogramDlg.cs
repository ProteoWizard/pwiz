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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Export > Chromatograms, as Skyline's ExportChromatogramDlg: writes the chromatograms of the checked kinds
/// in the checked files to a text file. Closes with true once the file is written, or null when cancelled.
/// </summary>
internal sealed class ExportChromatogramDlg : Window
{
    public const string EXT = ".tsv";

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly CheckedListBox _files = new() { Height = 200, MinWidth = 300 };
    private readonly CheckBox _checkAll = new() { Content = "Select / deselect all" };
    private readonly CheckBox _precursors = new() { Content = "Precursors" };
    private readonly CheckBox _products = new() { Content = "Products" };
    private readonly CheckBox _tics = new() { Content = "TICs" };
    private readonly CheckBox _basePeaks = new() { Content = "Base Peaks" };

    public ExportChromatogramDlg(MainWindow mainWindow, SrmDocument document)
    {
        _mainWindow = mainWindow;
        _document = document;
        Title = "Export Chromatograms";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _files.SetItems(document.Settings.MeasuredResults.MSDataFilePaths.Select(path => path.GetFileName()), Array.Empty<string>());
        _checkAll.IsCheckedChanged += (_, _) => _files.SetCheckedTexts(_checkAll.IsChecked == true ? _files.Texts.ToHashSet() : new HashSet<string>());

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Files To Export:" });
        fields.Children.Add(_files);
        fields.Children.Add(_checkAll);
        fields.Children.Add(new TextBlock { Text = "Include:", Margin = new Thickness(0, 6, 0, 0) });
        foreach (var kind in new[] { _precursors, _products, _tics, _basePeaks })
            fields.Children.Add(kind);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => _ = OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
    }

    /// <summary>As ExportChromatogramDlg.OkDialog: asks for the file, then writes the chromatograms to it.</summary>
    private async Task OkDialog()
    {
        var extractors = new List<ChromExtractor>();
        if (_tics.IsChecked == true)
            extractors.Add(ChromExtractor.summed);
        if (_basePeaks.IsChecked == true)
            extractors.Add(ChromExtractor.base_peak);
        var sources = new List<ChromSource>();
        if (_precursors.IsChecked == true)
            sources.Add(ChromSource.ms1);
        if (_products.IsChecked == true)
            sources.Add(ChromSource.fragment);
        if (extractors.Count == 0 && sources.Count == 0)
        {
            await MessageDialog.ShowAsync(this, pwiz.Skyline.Properties.Resources.ExportChromatogramDlg_OkDialog_At_least_one_chromatogram_type_must_be_selected, MainWindow.AppName);
            return;
        }
        var files = _files.CheckedTexts.ToList();
        if (files.Count == 0)
        {
            await MessageDialog.ShowAsync(this, pwiz.Skyline.Properties.Resources.ExportChromatogramDlg_OkDialog_At_least_one_file_must_be_selected, MainWindow.AppName);
            return;
        }
        string? documentPath = _mainWindow.DocumentFilePath;
        string? path = await _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = "Export Chromatogram",
            DefaultExt = EXT,
            Filter = TextUtil.FileDialogFilterAll("Chromatogram Export Files", EXT),
            FileName = documentPath != null ? Path.GetFileNameWithoutExtension(documentPath) + EXT : null,
        });
        if (path == null)
            return;
        var culture = CultureInfo.CurrentCulture;
        try
        {
            bool finished = await LongWaitDlg.PerformWork(this, "Exporting Chromatograms", string.Empty, broker => new ProgressWaitBroker(monitor =>
            {
                using var saver = new FileSaver(path);
                using (var writer = new StreamWriter(saver.SafeName))
                {
                    new ChromatogramExporter(_document).Export(writer, monitor, files, culture, extractors, sources);
                }
                saver.Commit();
            }).PerformWork(broker));
            if (!finished)
                return;
        }
        catch (Exception x)
        {
            await MessageDialog.ShowAsync(this, TextUtil.LineSeparate(
                string.Format(CultureInfo.CurrentCulture, "Failed attempting to save chromatograms to {0}.", path), x.Message), MainWindow.AppName);
            return;
        }
        Close(true);
    }
}
