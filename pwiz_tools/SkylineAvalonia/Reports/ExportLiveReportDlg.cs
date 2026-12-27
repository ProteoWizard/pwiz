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
using Pwiz.Gui.Dialogs;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Reports.Editor;
using pwiz.SkylineAvalonia.Tools;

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
    private readonly Button _export = new() { Content = "Export", IsDefault = true, MinWidth = 80 };
    private readonly Button _preview = new() { Content = "Preview...", MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly SkylineViewContext _viewContext;
    private readonly PersistedViews _persistedViews;

    public ExportLiveReportDlg(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        Title = "Export Report";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _viewContext = new SkylineViewContext(new WindowDataSchema(mainWindow.Document!, mainWindow.DocumentWindow)) { EnablePreview = true };
        // As the WinForms dialog's tree, whose groups cannot be selected
        _reports.CanSelect = node => node.Tag is ViewName;
        _reports.SelectedNodeChanged += (_, _) => UpdateButtons();
        _language.Items.Add(CultureInfo.CurrentUICulture.DisplayName);
        _language.Items.Add(INVARIANT);
        _language.SelectedIndex = 0;

        _export.Click += (_, _) => ChooseFileAndExport();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();
        _preview.Click += (_, _) => ShowPreview();
        var editList = new Button { Content = "Edit list...", MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Stretch };
        editList.Click += (_, _) => EditList();

        var left = new StackPanel { Spacing = 4 };
        left.Children.Add(new TextBlock { Text = "Report:" });
        left.Children.Add(_reports);
        left.Children.Add(new TextBlock { Text = "Language:", Margin = new Thickness(0, 6, 0, 0) });
        left.Children.Add(_language);
        var side = new StackPanel { Spacing = 4, Margin = new Thickness(10, 22, 0, 0) };
        side.Children.Add(_preview);
        side.Children.Add(editList);
        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        bottom.Children.Add(_export);
        bottom.Children.Add(cancel);
        var panel = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        DockPanel.SetDock(side, PanelDock.Right);
        panel.Children.Add(bottom);
        panel.Children.Add(side);
        panel.Children.Add(left);
        Content = panel;

        // The tree shows the reports as they are saved, however they change
        _persistedViews = Settings.Default.PersistedViews;
        _persistedViews.Changed += Repopulate;
        Closed += (_, _) => _persistedViews.Changed -= Repopulate;
        Repopulate();
    }

    /// <summary>As ExportLiveReportDlg.Repopulate: the reports this document can show, under their groups, none selected.</summary>
    private void Repopulate()
    {
        var groups = new List<TextTreeNode>();
        foreach (var group in SkylineViewContext.ViewGroups)
        {
            var groupNode = new TextTreeNode(group.Label, group);
            foreach (var viewSpec in _viewContext.GetViewSpecList(group.Id).ViewSpecs)
            {
                if (_viewContext.TryGetRowSource(viewSpec, out _, out _) && _viewContext.IsUiModeSupported(viewSpec))
                    _ = new TextTreeNode(viewSpec.Name, group.Id.ViewName(viewSpec.Name), groupNode);
            }
            groups.Add(groupNode);
        }
        _reports.Roots = groups;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _export.IsEnabled = _preview.IsEnabled = ReportName != null;
    }

    /// <summary>As ExportLiveReportDlg.ShowPreview: the report's rows in a window beside the dialog.</summary>
    private void ShowPreview()
    {
        if (ReportName is not { } reportName || SkylineViewContext.ViewGroups.FirstOrDefault(group => Equals(group.Id, reportName.GroupId)) is not { } group)
            return;
        if (_viewContext.GetViewSpecList(group.Id).GetView(reportName.Name) is not { } viewSpec ||
            _viewContext.GetViewInfo(group, viewSpec) is not { } viewInfo)
        {
            return;
        }
        _viewContext.Preview(_mainWindow, viewInfo, false);
    }

    /// <summary>As ExportLiveReportDlg.EditList: Manage Reports, whose report editor offers Preview....</summary>
    private void EditList()
    {
        _ = new ManageViewsForm(_viewContext, _mainWindow.FileDialogs).ShowDialog(this);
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
        _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            DefaultExt = TextUtil.EXT_CSV,
            Filter = TextUtil.FileDialogFiltersAll(TextUtil.FILTER_CSV, TextUtil.FILTER_TSV, TextUtil.FILTER_PARQUET),
            FileName = reportName.Value.Name,
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                _ = Export(reportName.Value, path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// Writes the report to the file, in the format its extension names, and closes the dialog. A long export shows its
    /// progress and can go on in the background, once the dialog has closed.
    /// </summary>
    private async Task Export(ViewName reportName, string path)
    {
        try
        {
            var document = _mainWindow.Document ?? throw new InvalidOperationException("There is no document to export a report from.");
            var localizer = IsInvariant ? DataSchemaLocalizer.INVARIANT : SkylineDataSchema.GetLocalizedSchemaLocalizer();
            var dataSchema = SkylineDataSchema.MemoryDataSchema(document, localizer, _mainWindow.DocumentWindow.ModeUI);
            var exporter = ReportExporters.ForFilenameExtension(localizer, Path.GetExtension(path), TextUtil.EXT_CSV);
            // The work disposes this, because it may still be running when this method returns
            var saver = new FileSaver(path, true);
            if (!saver.CanSave())
            {
                saver.Dispose();
                throw new IOException("Cannot write to " + path);
            }
            if (!await LongWaitDlg.StartJob(this, "Generating Report", "Building report...",
                    string.Format("Exporting report '{0}'", reportName.Name), monitor => WriteReport(saver, dataSchema, reportName, exporter, monitor)))
            {
                return;
            }
        }
        catch (Exception e)
        {
            await MessageDialog.ShowAsync(this, "Failed to export the report " + reportName.Name + ": " + e.Message, MainWindow.AppName);
            return;
        }
        Close();
    }

    private static void WriteReport(FileSaver saver, SkylineDataSchema dataSchema, ViewName reportName, IReportExporter exporter,
        IProgressMonitor progressMonitor)
    {
        using (saver)
        {
            IProgressStatus status = new ProgressStatus("Building report...");
            var cancellationToken = (progressMonitor as IProgressMonitorWithCancellationToken)?.CancellationToken ?? CancellationToken.None;
            var rowFactories = RowFactories.GetRowFactories(cancellationToken, dataSchema);
            rowFactories.ExportReport(saver.Stream, reportName, exporter, progressMonitor, ref status);
            // A canceled export stops part way through the file, so it must not be kept
            if (!progressMonitor.IsCanceled)
                saver.Commit();
        }
    }
}
