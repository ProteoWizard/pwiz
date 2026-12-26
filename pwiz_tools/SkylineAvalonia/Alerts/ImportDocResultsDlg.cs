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
using pwiz.Skyline.Model.Results;

namespace pwiz.SkylineAvalonia.Alerts;

/// <summary>
/// Asks what to do with the results of the documents imported, as Skyline's ImportDocResultsDlg. Closes with the
/// choice, or null when cancelled.
/// </summary>
internal sealed class ImportDocResultsDlg : Window
{
    private readonly bool _canImportResults;
    private readonly RadioButton _remove = new() { Content = "Remove results information", GroupName = "Results", IsChecked = true };
    private readonly RadioButton _mergeByName = new() { Content = "Merge with existing results by replicate name", GroupName = "Results" };
    private readonly RadioButton _mergeByIndex = new() { Content = "Merge with existing results by replicate order", GroupName = "Results" };
    private readonly RadioButton _add = new() { Content = "Add new replicates", GroupName = "Results" };
    private readonly CheckBox _mergePeptides = new() { Content = "Merge matching peptides" };

    public ImportDocResultsDlg(bool canImportResults)
    {
        _canImportResults = canImportResults;
        Title = MainWindow.AppName;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var fields = new StackPanel { Spacing = 4, Width = 340 };
        fields.Children.Add(new TextBlock { Text = "How do you want to handle document results for this import?", TextWrapping = TextWrapping.Wrap });
        foreach (var choice in new Control[] { _remove, _mergeByName, _mergeByIndex, _add, _mergePeptides })
            fields.Children.Add(choice);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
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

    private MeasuredResults.MergeAction Action
    {
        get
        {
            if (_mergeByName.IsChecked == true)
                return MeasuredResults.MergeAction.merge_names;
            if (_mergeByIndex.IsChecked == true)
                return MeasuredResults.MergeAction.merge_indices;
            return _add.IsChecked == true ? MeasuredResults.MergeAction.add : MeasuredResults.MergeAction.remove;
        }
    }

    private void OkDialog()
    {
        if (!_canImportResults && Action != MeasuredResults.MergeAction.remove)
        {
            _ = MessageDialog.ShowAsync(this, "The document must be saved before results may be imported.", MainWindow.AppName);
            return;
        }
        Close(new ImportDocResultsChoice(Action, _mergePeptides.IsChecked == true));
    }
}

/// <summary>What to do with imported results, and whether peptides the document has already are merged.</summary>
internal sealed record ImportDocResultsChoice(MeasuredResults.MergeAction Action, bool IsMergePeptides);
