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

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Pwiz.Gui.Dialogs;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results.Scoring;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Controls;
using pwiz.SkylineAvalonia.Tools;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// File > Export > mProphet Features, as Skyline's MProphetFeaturesDlg: writes the feature scores the
/// checked calculators give each peak to a CSV file, of the best peaks only or all of them, and of the
/// targets only or the decoys too. Closes with true once the file is written, or null when cancelled.
/// </summary>
internal sealed class MProphetFeaturesDlg : Window
{
    public const string EXT = ".csv";

    private readonly MainWindow _mainWindow;
    private readonly SrmDocument _document;
    private readonly string? _documentPath;
    private readonly IPeakFeatureCalculator[] _calculators = PeakFeatureCalculator.Calculators.ToArray();
    private readonly CheckedListBox _scores = new() { Height = 260, MinWidth = 300 };
    private readonly CheckBox _bestOnly = new() { Content = "Best scoring peaks only" };
    private readonly CheckBox _targetsOnly = new() { Content = "Target peptides only" };

    public MProphetFeaturesDlg(MainWindow mainWindow, SrmDocument document, string? documentPath)
    {
        _mainWindow = mainWindow;
        _document = document;
        _documentPath = documentPath;
        Title = "Export mProphet Features";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var names = _calculators.Select(calculator => calculator.Name).ToList();
        _scores.SetItems(names, names);

        var fields = new StackPanel { Spacing = 4 };
        fields.Children.Add(new TextBlock { Text = "Scores:" });
        fields.Children.Add(_scores);
        fields.Children.Add(_bestOnly);
        fields.Children.Add(_targetsOnly);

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

    /// <summary>As MProphetFeaturesDlg.OkDialog: asks for the file, then writes the features to it.</summary>
    private void OkDialog()
    {
        _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
        {
            Title = Title,
            DefaultExt = EXT,
            Filter = TextUtil.FileDialogFilterAll("mProphet Feature Files", EXT),
            FileName = _documentPath != null ? Path.GetFileNameWithoutExtension(_documentPath) + EXT : null,
        }).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && task.Result is { } path)
                WriteFeatures(path);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void WriteFeatures(string path)
    {
        var checkedNames = _scores.CheckedTexts.ToHashSet();
        var calculators = new FeatureCalculators(_calculators.Where(calculator => checkedNames.Contains(calculator.Name)));
        var scoringModel = _document.Settings.PeptideSettings.Integration.PeakScoringModel as MProphetPeakScoringModel;
        var resultsHandler = new MProphetResultsHandler(_document, scoringModel);
        try
        {
            using var fileSaver = new FileSaver(path);
            using (var writer = new StreamWriter(fileSaver.SafeName))
            {
                var progressMonitor = new SilentProgressMonitor();
                resultsHandler.ScoreFeatures(progressMonitor);
                resultsHandler.WriteScores(writer, CultureInfo.CurrentCulture, calculators, _bestOnly.IsChecked == true,
                    _targetsOnly.IsChecked != true, progressMonitor);
            }
            fileSaver.Commit();
        }
        catch (Exception x)
        {
            _ = MessageDialog.ShowAsync(this, string.Join(Environment.NewLine,
                string.Format(CultureInfo.CurrentCulture, "Failed attempting to save mProphet features to {0}.", path), x.Message), MainWindow.AppName);
            return;
        }
        Close(true);
    }
}
