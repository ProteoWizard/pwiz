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

using pwiz.SkylineAvalonia.Tools;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.FileUI;

/// <summary>
/// Manage Results > Minimize, as Skyline's MinimizeResultsDlg: leaves out of the results cache the chromatograms the
/// document does not use, and the parts of the others far from their peaks, showing how much smaller that makes it.
/// Closes with true when it wrote the smaller cache.
/// </summary>
internal sealed class MinimizeResultsDlg : Window
{
    private readonly MainWindow _mainWindow;
    private readonly MinimizeResults _minimizeResults;
    private readonly CheckBox _discardUnused = new() { Content = "Discard unused chromatograms", IsChecked = true };
    private readonly CheckBox _limitNoise = new() { Content = "Limit noise to" };
    private readonly TextBox _noiseTimeRange = new() { Name = "Noise time range", Text = "1", Width = 60, IsEnabled = false };
    private readonly TextGrid _grid = new() { Height = 170 };
    private readonly TextBlock _currentSize = new();
    private readonly TextBlock _spaceSavings = new() { Text = "Computing space savings..." };
    private readonly Button _minimize = new() { Content = "Minimize in place", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _minimizeAs = new() { Content = "Minimize and save as...", HorizontalAlignment = HorizontalAlignment.Stretch };
    private ILongWaitBroker? _longWaitBroker;

    public MinimizeResultsDlg(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        _minimizeResults = new MinimizeResults(mainWindow.DocumentContainer!, OnProgress);
        _minimizeResults.Settings = _minimizeResults.Settings.ChangeDiscardUnmatchedChromatograms(true);
        Title = "Minimize Results";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var description = new TextBlock
        {
            Text = "To reduce the size of the Skyline cache file (.skyd), you can discard chromatograms that are not used by " +
                   "this document, as well as limit the length of chromatograms.",
            TextWrapping = TextWrapping.Wrap
        };
        var noise = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        noise.Children.Add(_limitNoise);
        noise.Children.Add(_noiseTimeRange);
        noise.Children.Add(new TextBlock
        {
            Text = "minutes before and after chromatogram peak.", VerticalAlignment = VerticalAlignment.Center
        });
        var fields = new StackPanel { Spacing = 8 };
        foreach (var control in new Control[] { description, _discardUnused, noise, _currentSize, _spaceSavings, _grid })
            fields.Children.Add(control);

        var cancel = new Button { Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        cancel.Click += (_, _) => Close(false);
        _minimize.Click += (_, _) => Minimize(false);
        _minimizeAs.Click += (_, _) => Minimize(true);
        var buttons = new StackPanel { Spacing = 6, Width = 170, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_minimize);
        buttons.Children.Add(_minimizeAs);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(fields);
        panel.Children.Add(buttons);
        Content = panel;

        _discardUnused.IsCheckedChanged += (_, _) => ChangeSettings(_minimizeResults.Settings
            .ChangeDiscardUnmatchedChromatograms(_discardUnused.IsChecked == true));
        _limitNoise.IsCheckedChanged += (_, _) =>
        {
            _noiseTimeRange.IsEnabled = _limitNoise.IsChecked == true;
            UpdateNoiseTimeRange(false);
        };
        _noiseTimeRange.TextChanged += (_, _) => UpdateNoiseTimeRange(false);
        _mainWindow.DocumentShown += OnDocumentChanged;
        Closed += (_, _) =>
        {
            _mainWindow.DocumentShown -= OnDocumentChanged;
            _minimizeResults.PauseStatisticsCollection();
        };
        UpdateMinimizeButtons();
        _minimizeResults.StartStatisticsCollection();
    }

    private void OnDocumentChanged(SrmDocument document)
    {
        if (_minimizeResults.BlockStatisticsCollection)
            return;
        _minimizeResults.SetDocument(document);
        UpdateMinimizeButtons();
    }

    private void UpdateMinimizeButtons()
    {
        bool isLoaded = _minimizeResults.ChromCacheMinimizer != null;
        _minimize.IsEnabled = _minimizeAs.IsEnabled = isLoaded;
        if (!isLoaded)
        {
            _currentSize.Text = "The cache file has not been loaded yet.";
            _spaceSavings.Text = string.Empty;
        }
    }

    private void ChangeSettings(ChromCacheMinimizer.Settings settings)
    {
        if (Equals(settings, _minimizeResults.Settings))
            return;
        _spaceSavings.Text = "Computing space savings...";
        _minimizeResults.Settings = settings;
    }

    // Takes the time range typed, once it is a number, or says what is wrong with it when asked to
    private bool UpdateNoiseTimeRange(bool showError)
    {
        if (_limitNoise.IsChecked != true)
        {
            ChangeSettings(_minimizeResults.Settings.ChangeNoiseTimeRange(null));
            return true;
        }
        bool isNumber = double.TryParse(_noiseTimeRange.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double noiseTime);
        if (isNumber && noiseTime >= 0)
        {
            ChangeSettings(_minimizeResults.Settings.ChangeNoiseTimeRange(noiseTime));
            return true;
        }
        if (showError)
        {
            _ = MessageDlg.Show(this, isNumber
                ? "The noise time limit must be a positive decimal number."
                : "The noise time limit must be a valid decimal number.");
            _noiseTimeRange.Focus();
            _noiseTimeRange.SelectAll();
        }
        return false;
    }

    private async void Minimize(bool asNewFile)
    {
        if (_mainWindow.Document is not { } document || !UpdateNoiseTimeRange(true))
            return;
        if (!document.Settings.MeasuredResults.IsLoaded)
        {
            await MessageDlg.Show(this, "All results must be completely imported before any can be minimized.");
            return;
        }
        var settings = _minimizeResults.Settings;
        if (!settings.DiscardUnmatchedChromatograms && !settings.NoiseTimeRange.HasValue &&
            !await MultiButtonMsgDlg.ShowOkCancel(this,
                "You have not chosen any options to minimize your cache file. Are you sure you want to continue?"))
        {
            return;
        }
        string? targetFile = _mainWindow.DocumentFilePath;
        if (asNewFile || string.IsNullOrEmpty(targetFile))
        {
            targetFile = await _mainWindow.FileDialogs.ShowSaveFileDialog(this, new FileDialogOptions
            {
                DefaultExt = SrmDocument.EXT,
                Filter = TextUtil.FileDialogFiltersAll(SrmDocument.FILTER_DOC),
                FileName = targetFile != null ? Path.GetFileName(targetFile) : null,
            });
            if (targetFile == null)
                return;
        }
        // The disk is left to the minimizing itself, and the statistics start again if it is not done
        _minimizeResults.PauseStatisticsCollection();
        if (await TryMinimizeToFile(targetFile))
            Close(true);
        else
            _minimizeResults.StartStatisticsCollection();
    }

    private async Task<bool> TryMinimizeToFile(string targetFile)
    {
        try
        {
            if (!await LongWaitDlg.PerformWork(this, Title!, "Saving new cache file", broker =>
                {
                    _longWaitBroker = broker;
                    _minimizeResults.MinimizeCacheFile(targetFile);
                }))
            {
                return false;
            }
            await Task.Run(() => _mainWindow.SaveDocument(targetFile));
            _minimizeResults.SetMeasuredResults(targetFile);
        }
        catch (Exception e)
        {
            await MessageDlg.Show(this, TextUtil.LineSeparate(
                string.Format(CultureInfo.CurrentCulture, "An unexpected error occurred while saving the data cache file {0}.", targetFile),
                e.Message));
            return false;
        }
        return true;
    }

    // Called on the thread doing the work
    private void OnProgress(ChromCacheMinimizer.MinStatistics statistics, MinimizeResults.BackgroundWorker worker)
    {
        if (worker.IsMinimizingFile)
        {
            _longWaitBroker!.ProgressValue = statistics.PercentComplete;
            if (_longWaitBroker.IsCanceled)
            {
                worker.Cancel();
                throw new ObjectDisposedException(GetType().FullName);
            }
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            // Statistics of settings changed since are of no interest
            if (ReferenceEquals(worker, _minimizeResults.StatisticsCollector))
                ShowStatistics(statistics);
        });
    }

    private void ShowStatistics(ChromCacheMinimizer.MinStatistics statistics)
    {
        _currentSize.Text = string.Format(FileSize.FormatProvider, "The current size of the cache file is {0:fs}", statistics.OriginalFileSize);
        _spaceSavings.Text = statistics.PercentComplete == 100
            ? string.Format(CultureInfo.CurrentCulture, "After minimizing, the cache file will be reduced to {0:0%} its current size",
                statistics.MinimizedRatio)
            : string.Format(CultureInfo.CurrentCulture, "Computing space savings ({0}% complete)", statistics.PercentComplete);
        _grid.SetRows(new[] { "Replicate", "Current Size", "Minimized Size" }, statistics.Replicates.Select(replicate => new[]
        {
            replicate.Name, new FileSize(replicate.OriginalFileSize).ToString(),
            replicate.MinimizedRatio?.ToString("0%", CultureInfo.CurrentCulture) ?? string.Empty
        }));
    }
}
