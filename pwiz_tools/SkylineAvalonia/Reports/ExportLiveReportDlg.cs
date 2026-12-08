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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Util;
using pwiz.Skyline.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// Exports one of the user's reports to a file, as Skyline's ExportLiveReportDlg (Export Report): the report,
/// the language its numbers and headers are written in, and, on Export, the file, whose extension chooses
/// its format (.csv, .tsv, .parquet...). The dialog closes once the file is written.
/// </summary>
internal sealed class ExportLiveReportDlg : Window
{
    private const string INVARIANT = "Invariant";
    private readonly MainWindow _mainWindow;
    private readonly TextTree _reports = new() { Height = 220, MinWidth = 300 };
    private readonly ComboBox _language = new() { MinWidth = 200 };

    public ExportLiveReportDlg(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        Title = "Export Report";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        // As the WinForms dialog's tree: the reports of each group under the group
        var groups = new List<TextTreeNode>();
        foreach (var group in new[] { PersistedViews.MainGroup, PersistedViews.ExternalToolsGroup })
        {
            var groupNode = new TextTreeNode(group.Label, group);
            var saved = Settings.Default.PersistedViews.GetViewSpecList(group.Id) ?? ViewSpecList.EMPTY;
            foreach (var viewSpec in saved.ViewSpecs)
                _ = new TextTreeNode(viewSpec.Name, group.Id.ViewName(viewSpec.Name), groupNode);
            groups.Add(groupNode);
        }
        _reports.Roots = groups;
        _language.Items.Add(CultureInfo.CurrentUICulture.DisplayName);
        _language.Items.Add(INVARIANT);
        _language.SelectedIndex = 0;

        var export = new Button { Content = "Export", IsDefault = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Stretch };
        export.Click += (_, _) => ChooseFileAndExport();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Stretch };
        cancel.Click += (_, _) => Close();

        var left = new StackPanel { Spacing = 4 };
        left.Children.Add(new TextBlock { Text = "Report:" });
        left.Children.Add(_reports);
        left.Children.Add(new TextBlock { Text = "Language:", Margin = new Thickness(0, 6, 0, 0) });
        left.Children.Add(_language);
        var buttons = new StackPanel { Spacing = 4, Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(export);
        buttons.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(left);
        Content = panel;
    }

    private ViewName? ReportName => _reports.SelectedNode?.Tag as ViewName?;

    private bool IsInvariant => Equals(_language.SelectedItem, INVARIANT);

    private void ChooseFileAndExport()
    {
        var reportName = ReportName;
        if (reportName == null)
        {
            _ = MessageDialog.ShowAsync(this, "Choose a report to export.", MainWindow.AppName);
            return;
        }
        var csv = new FilePickerFileType("CSV (Comma delimited)") { Patterns = new[] { "*" + TextUtil.EXT_CSV } };
        var tsv = new FilePickerFileType("TSV (Tab delimited)") { Patterns = new[] { "*" + TextUtil.EXT_TSV } };
        StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Report",
            SuggestedFileName = reportName.Value.Name + TextUtil.EXT_CSV,
            DefaultExtension = TextUtil.EXT_CSV,
            FileTypeChoices = new[] { csv, tsv },
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result?.TryGetLocalPath() is { } path)
                Export(reportName.Value, path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Writes the report to the file, in the format its extension names, and closes the dialog.</summary>
    public void Export(ViewName reportName, string path)
    {
        try
        {
            var document = _mainWindow.Document ?? throw new InvalidOperationException("There is no document to export a report from.");
            var localizer = IsInvariant ? DataSchemaLocalizer.INVARIANT : SkylineDataSchema.GetLocalizedSchemaLocalizer();
            var dataSchema = SkylineDataSchema.MemoryDataSchema(document, localizer, _mainWindow.DocumentWindow.ModeUI);
            var rowFactories = RowFactories.GetRowFactories(CancellationToken.None, dataSchema);
            var exporter = ReportExporters.ForFilenameExtension(localizer, Path.GetExtension(path), TextUtil.EXT_CSV);
            using (var saver = new FileSaver(path, true))
            {
                if (!saver.CanSave())
                    throw new IOException("Cannot write to " + path);
                IProgressStatus status = new ProgressStatus(string.Empty);
                rowFactories.ExportReport(saver.Stream, reportName, exporter,
                    new SilentProgressMonitor(), ref status);
                saver.Commit();
            }
        }
        catch (Exception e)
        {
            _ = MessageDialog.ShowAsync(this, "Failed to export the report " + reportName.Name + ": " + e.Message, MainWindow.AppName);
            return;
        }
        Close();
    }
}
