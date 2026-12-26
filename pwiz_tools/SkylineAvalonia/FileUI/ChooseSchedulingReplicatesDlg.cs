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
using Avalonia.Layout;
using pwiz.Skyline.Model;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Choose RT Prediction Replicates, as Skyline's ChooseSchedulingReplicatesDlg: the replicates whose measured
/// retention times chromatograms are extracted around. Closes with their names, or null when cancelled.
/// </summary>
internal sealed class ChooseSchedulingReplicatesDlg : Window
{
    private readonly bool _canChooseNone;
    private readonly CheckedListBox _replicates = new() { Width = 340, Height = 200 };
    private readonly CheckBox _selectAll = new() { Content = "Select / deselect _all", IsThreeState = false };
    private bool _updating;

    public ChooseSchedulingReplicatesDlg(SrmDocument document)
    {
        var predictor = document.Settings.PeptideSettings.Prediction.RetentionTime;
        _canChooseNone = predictor is { IsUsable: true };
        Title = "Choose RT Prediction Replicates";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var chromatograms = document.Settings.MeasuredResults.Chromatograms;
        _replicates.SetItems(chromatograms.Select(set => set.Name),
            chromatograms.Where(set => set.UseForRetentionTimeFilter).Select(set => set.Name).ToList());
        _replicates.ItemCheckChanged += (_, _) => UpdateSelectAll();
        _selectAll.IsCheckedChanged += (_, _) =>
        {
            if (!_updating && _selectAll.IsChecked is { } select)
                _replicates.SetCheckedTexts(select ? _replicates.Texts.ToList() : Array.Empty<string>());
        };

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) => OkDialog();
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var fields = new StackPanel { Spacing = 6 };
        fields.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture,
                "Choose which replicates to use for retention time prediction.\nChromatograms will be extracted within {0} minutes of the predicted times.",
                document.Settings.TransitionSettings.FullScan.RetentionTimeFilterLength),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 340
        });
        fields.Children.Add(_replicates);
        fields.Children.Add(_selectAll);
        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, PanelDock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(fields);
        Content = panel;
        UpdateSelectAll();
    }

    private void UpdateSelectAll()
    {
        _updating = true;
        int checkedCount = _replicates.CheckedTexts.Count;
        _selectAll.IsChecked = checkedCount == 0 ? false : checkedCount == _replicates.Texts.Count ? true : null;
        _updating = false;
    }

    private void OkDialog()
    {
        var names = _replicates.CheckedTexts.ToList();
        if (names.Count == 0 && !_canChooseNone)
        {
            _ = MessageDlg.Show(this, "You must choose at least one replicate.");
            return;
        }
        Close(names);
    }
}
