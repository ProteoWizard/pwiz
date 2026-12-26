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
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Edit > Manage Results > Re-score, as Skyline's RescoreResultsDlg: has the peaks of the results found and
/// scored again from the chromatograms the document already has, in place or after saving the document to
/// another file. Closes with the file the document is saved to before it is re-scored, or null when cancelled.
/// </summary>
internal sealed class RescoreResultsDlg : Window
{
    private readonly MainWindow _mainWindow;

    public RescoreResultsDlg(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        Title = "Re-score Results";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var rescore = new Button { Content = "Re-score in place", IsDefault = true };
        rescore.Click += (_, _) => Rescore(false);
        var rescoreAs = new Button { Content = "Re-score and save as..." };
        rescoreAs.Click += (_, _) => Rescore(true);
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(rescore);
        buttons.Children.Add(rescoreAs);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(12), MaxWidth = 420 };
        panel.Children.Add(new TextBlock
        {
            Text = "In certain cases, you may want to have Skyline re-calculate peaks and re-score them based on the existing chromatogram data. Chromatograms will not be re-imported from raw data files, but peak integration information may change.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(buttons);
        Content = panel;
    }

    /// <summary>As RescoreResultsDlg.Rescore: the document's own file, unless another is asked for or it has none.</summary>
    private void Rescore(bool asNewFile)
    {
        var document = _mainWindow.Document;
        if (document == null || !document.Settings.HasResults)
        {
            _ = MessageDialog.ShowAsync(this, "There are not results in this document", MainWindow.AppName);
            return;
        }
        if (!document.Settings.MeasuredResults.IsLoaded)
        {
            _ = MessageDialog.ShowAsync(this, "All results must be completely imported before they can be re-scored.", MainWindow.AppName);
            return;
        }
        string? targetFile = _mainWindow.DocumentFilePath;
        if (!asNewFile && !string.IsNullOrEmpty(targetFile))
        {
            Close(targetFile);
            return;
        }
        _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            DefaultExt = SrmDocument.EXT,
            Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC),
            FileName = targetFile != null ? Path.GetFileName(targetFile) : null,
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                Close(path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
