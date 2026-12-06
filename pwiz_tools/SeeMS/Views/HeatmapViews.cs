/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2017 Matt Chambers - Nashville, TN 37221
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
using Avalonia.Threading;
using Pwiz.SeeMS.Controls;

namespace Pwiz.SeeMS.Views;

/// <summary>
/// The ion mobility frames of a run, with the m/z against mobility heatmap of the frame
/// selected; it opens on the frame of the spectrum it was asked for.
/// </summary>
internal sealed class IonMobilityHeatmapView : UserControl, IDisposable, IHasSource
{
    private readonly ManagedDataSource _source;
    private readonly AppSettings _settings;
    private readonly HeatmapControl _heatmap = new();
    private readonly DataListView<IonMobilityFrame> _frames;
    private CancellationTokenSource? _loading;

    public IonMobilityHeatmapView(ManagedDataSource source, IReadOnlyList<SpectrumRow> rows, SpectrumRow? initial, AppSettings settings)
    {
        _source = source;
        Source = source;
        _settings = settings;
        Title = source.Name + " ion mobility";
        string decimals = "F" + settings.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        _frames = new DataListView<IonMobilityFrame>(new[]
        {
            new ListColumn<IonMobilityFrame>("MsLevel", "MS Level", f => f.MsLevel.ToString(CultureInfo.CurrentCulture), f => f.MsLevel, 60) { IsRightAligned = true },
            new ListColumn<IonMobilityFrame>("ScanTime", settings.TimeInMinutes ? "Time (min)" : "Time (sec)",
                f => f.ScanTimeIn(settings.TimeInMinutes).ToString(decimals, CultureInfo.CurrentCulture), f => f.ScanTime, 80) { IsRightAligned = true },
            new ListColumn<IonMobilityFrame>("Spectra", "Spectra", f => f.Rows.Count.ToString(CultureInfo.CurrentCulture), f => f.Rows.Count, 60) { IsRightAligned = true },
            new ListColumn<IonMobilityFrame>("TIC", "TIC", f => f.TotalIonCurrent.ToString("0.###e+0", CultureInfo.CurrentCulture), f => f.TotalIonCurrent, 90) { IsRightAligned = true },
        });
        var frames = Heatmaps.GroupFrames(rows);
        _frames.AddRows(frames);
        _frames.SelectionChanged += (_, _) =>
        {
            if (_frames.SelectedRow is { } frame)
                ShowFrame(frame);
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("320,4,*") };
        Grid.SetColumn(_frames, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(_heatmap, 2);
        grid.Children.Add(_frames);
        grid.Children.Add(splitter);
        grid.Children.Add(_heatmap);
        Content = grid;

        var first = initial == null ? frames.FirstOrDefault() : frames.FirstOrDefault(f => f.Rows.Contains(initial)) ?? frames.FirstOrDefault();
        if (first != null)
            _frames.Select(first);
        else
            _heatmap.Status = "No ion mobility spectra";
    }

    public string Title { get; }

    public ManagedDataSource Source { get; }

    private void ShowFrame(IonMobilityFrame frame)
    {
        _loading?.Cancel();
        _loading?.Dispose();
        var cancel = _loading = new CancellationTokenSource();
        _heatmap.Status = "Loading...";
        bool minutes = _settings.TimeInMinutes;
        Task.Run(() =>
        {
            try
            {
                var data = Heatmaps.ReadIonMobilityFrame(_source, frame, minutes, cancel.Token);
                Dispatcher.UIThread.Post(() =>
                {
                    if (cancel.IsCancellationRequested)
                        return;
                    _heatmap.Data = data;
                    _heatmap.Status = null;
                });
            }
            catch (OperationCanceledException)
            {
                // a later frame was chosen
            }
            catch (Exception e)
            {
                Program.Log("Error reading ion mobility frame: " + e);
                Dispatcher.UIThread.Post(() => _heatmap.Status = "Error: " + e.Message);
            }
        });
    }

    public void Dispose()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        _heatmap.Dispose();
    }
}

/// <summary>The MS1 peaks of a run as a retention time against m/z heatmap.</summary>
internal sealed class TimeMzHeatmapView : UserControl, IDisposable, IHasSource
{
    private readonly HeatmapControl _heatmap = new();
    private readonly CancellationTokenSource _cancel = new();

    public TimeMzHeatmapView(ManagedDataSource source, IReadOnlyList<SpectrumRow> rows, AppSettings settings)
    {
        Title = source.Name + " MS1 peaks";
        Source = source;
        Content = _heatmap;
        bool minutes = settings.TimeInMinutes;
        var token = _cancel.Token;
        Task.Run(() =>
        {
            try
            {
                var data = Heatmaps.ReadTimeMz(source, rows, minutes,
                    (done, total) => Dispatcher.UIThread.Post(() => _heatmap.Status = string.Format(CultureInfo.CurrentCulture, "Reading spectrum {0:N0} of {1:N0}...", done, total)),
                    token);
                Dispatcher.UIThread.Post(() =>
                {
                    _heatmap.Data = data;
                    _heatmap.Status = null;
                });
            }
            catch (OperationCanceledException)
            {
                // closed while reading
            }
            catch (Exception e)
            {
                Program.Log("Error reading MS1 heatmap: " + e);
                Dispatcher.UIThread.Post(() => _heatmap.Status = "Error: " + e.Message);
            }
        }, token);
    }

    public string Title { get; }

    public ManagedDataSource Source { get; }

    public void Dispose()
    {
        _cancel.Cancel();
        _cancel.Dispose();
        _heatmap.Dispose();
    }
}
