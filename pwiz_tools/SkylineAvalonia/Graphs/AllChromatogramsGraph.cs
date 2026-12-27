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

using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using pwiz.CommonMsData;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Ui;
using pwiz.Skyline.Model.Util;
using Pwiz.Graph;
using ScottPlot;
using Color = ScottPlot.Color;
using Orientation = Avalonia.Layout.Orientation;
using VerticalAlignment = Avalonia.Layout.VerticalAlignment;

namespace pwiz.SkylineAvalonia.Graphs;

/// <summary>
/// The progress of importing results, as Skyline's AllChromatogramsGraph: a numbered list of the files, each
/// with a progress bar while it loads, the chromatograms of the file chosen in the list drawn as they are
/// read, and the progress of the whole import below. Choosing a file in the list shows its graph; the graph
/// moves on to a file still loading when the one shown finishes, until the user chooses one. Hide keeps the
/// import going without the window, which closes by itself when the import finishes, unless the user's
/// settings keep it open. For a screenshot, it can be held still at progress given to it
/// (<see cref="SetFrozenProgress"/>) once the first file has loaded. UI thread only.
/// </summary>
internal sealed class AllChromatogramsGraph : Window
{
    private const string TITLE = "Importing Results...";
    private const int RENDER_INTERVAL_MILLIS = 200;
    // The color behind a file that is loading or has loaded, and behind the one chosen
    private static readonly IBrush LOADING_BACKGROUND = new SolidColorBrush(Avalonia.Media.Color.FromRgb(0xD5, 0xEE, 0xD5));
    private static readonly IBrush SELECTED_BORDER = Brushes.Black;

    private readonly ChromatogramManager _chromatogramManager;
    private readonly StackPanel _fileList = new() { Spacing = 2 };
    private readonly PlotView _graph = new() { ShowImageCommands = false };
    private readonly TextBlock _elapsed = new() { VerticalAlignment = VerticalAlignment.Center, Width = 60 };
    private readonly ProgressBar _progressTotal = new() { Minimum = 0, Maximum = 100, Height = 20, Width = 420, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cancel = new() { Content = "Cancel Import", MinWidth = 100 };
    private readonly Button _hide = new() { Content = "Hide", MinWidth = 90, IsCancel = true };
    // As panelError: the error of a file that failed, in place of its graph
    private readonly TextBox _errorText = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
    private readonly CheckBox _moreInfo = new() { Content = "More info" };
    private readonly DockPanel _errorPanel = new() { IsVisible = false, Margin = new Thickness(8) };
    private Border _graphBorder = null!;
    private readonly List<FileRow> _rows = new();
    private readonly Dictionary<MsDataFileUri, FileGraph> _graphs = new();
    private readonly Stopwatch _stopwatch = new();
    private readonly DispatcherTimer _timer;
    private int _selected = -1;
    private bool _selectionIsSticky;
    private bool _graphChanged;
    private ImportProgressFreeze? _freeze;
    private bool _frozen;
    private bool _drawnSinceFrozen;
    private DispatcherTimer? _retryTimer;
    private int _nextRetry;

    // As AllChromatogramsGraph: seconds after a failed import before the automatic retry is offered, and the
    // countdown that offer gives
    private const int RETRY_INTERVAL = 10;
    private const int RETRY_COUNTDOWN = 30;

    public AllChromatogramsGraph(ChromatogramManager chromatogramManager)
    {
        _chromatogramManager = chromatogramManager;
        Title = TITLE;
        Width = 740;
        Height = 420;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _cancel.Click += (_, _) => CancelImport();
        _hide.Click += (_, _) => Close();
        _graph.Plot.XLabel("Retention Time");
        _graph.Plot.YLabel("Intensity");
        _graph.ShowMessage(string.Empty);

        var files = new ScrollViewer
        {
            Content = _fileList, Width = 210, Margin = new Thickness(8, 8, 0, 0),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible,
        };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(12, 8) };
        bottom.Children.Add(_elapsed);
        bottom.Children.Add(_progressTotal);
        bottom.Children.Add(new Border { Width = 10 });
        bottom.Children.Add(_cancel);
        bottom.Children.Add(_hide);

        var panel = new DockPanel();
        DockPanel.SetDock(bottom, PanelDock.Bottom);
        DockPanel.SetDock(files, PanelDock.Left);
        panel.Children.Add(bottom);
        panel.Children.Add(files);
        _graphBorder = new Border { Child = _graph, Margin = new Thickness(8) };
        var copy = new Button { Content = "Copy Text", MinWidth = 90 };
        copy.Click += (_, _) => Clipboard?.SetTextAsync(_errorText.Text ?? string.Empty);
        _moreInfo.IsCheckedChanged += (_, _) => _graphChanged = true;
        var errorButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
        errorButtons.Children.Add(_moreInfo);
        errorButtons.Children.Add(copy);
        DockPanel.SetDock(errorButtons, PanelDock.Bottom);
        _errorPanel.Children.Add(errorButtons);
        _errorPanel.Children.Add(_errorText);
        panel.Children.Add(_errorPanel);
        panel.Children.Add(_graphBorder);
        Content = panel;

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(RENDER_INTERVAL_MILLIS), DispatcherPriority.Background, (_, _) => OnTimer());
        _timer.Start();
        _stopwatch.Start();
        ShowElapsed();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _retryTimer?.Stop();
        };
    }

    /// <summary>True once the import has finished, with every file loaded, failed or cancelled.</summary>
    public bool Finished { get; private set; }

    /// <summary>Whether a file failed to import, as AllChromatogramsGraph.HasErrors.</summary>
    public bool HasErrors => _rows.Any(row => row.Error != null);

    /// <summary>
    /// Shows a new state of the import, unless the window is held still for a screenshot, when it shows only
    /// the state that has the first file loaded.
    /// </summary>
    public void UpdateStatus(MultiProgressStatus status)
    {
        if (_frozen)
            return;
        if (_freeze != null && status.ProgressList.Count > 0 && status.ProgressList[0].PercentComplete >= 100)
            _frozen = true;

        foreach (var loadingStatus in status.ProgressList)
        {
            var row = Row(loadingStatus.FilePath);
            row.Status = loadingStatus;
            row.Progress = loadingStatus.IsFinal ? 100 : Math.Max(0, loadingStatus.PercentComplete);
            // As AllChromatogramsGraph.UpdateStatus: a file that fails is shown, with its error, unless the user
            // has chosen one to show
            if (loadingStatus.IsError && !row.IsError)
            {
                row.SetError(loadingStatus.ErrorException);
                if (!_selectionIsSticky)
                {
                    _selectionIsSticky = true;
                    _selected = _rows.IndexOf(row);
                }
            }
            row.IsError = loadingStatus.IsError || row.IsError;
            Graph(loadingStatus).Read(loadingStatus);
            _graphChanged = true;
        }
        if (_selected < 0 && _rows.Count > 0)
            Select(0, false);
        // When the file shown has loaded, show the next one still loading, as Skyline does
        else if (!_selectionIsSticky && !_frozen && _selected >= 0 && _rows[_selected].Progress >= 100)
        {
            int loading = _rows.FindIndex(_selected + 1, row => row.Progress > 0 && row.Progress < 100);
            if (loading >= 0)
                Select(loading, false);
        }
        if (status.PercentComplete >= 0)
            _progressTotal.Value = status.PercentComplete;
        ShowRows();
    }

    /// <summary>The import has finished: the buttons say so, and the elapsed time stops.</summary>
    public void Finish()
    {
        if (Finished)
            return;
        Finished = true;
        foreach (var row in _rows.Where(row => !row.IsError))
            row.Progress = 100;
        _stopwatch.Stop();
        if (!_frozen)
        {
            _cancel.IsVisible = false;
            _progressTotal.IsVisible = false;
            _hide.Content = "Close";
            ShowRows();
        }
        // The last of the graph, or the error of a file that failed, without waiting for the timer
        OnTimer();
        // As AllChromatogramsGraph.Finish: with automatic retry chosen, a failed file is offered again soon
        if (Settings.Default.ImportResultsDoAutoRetry && HasErrors)
        {
            _retryTimer = new DispatcherTimer(TimeSpan.FromSeconds(RETRY_INTERVAL), DispatcherPriority.Normal, (_, _) =>
            {
                _retryTimer?.Stop();
                _retryTimer = null;
                OfferRetry();
            });
            _retryTimer.Start();
        }
    }

    /// <summary>True while the automatic retry of a failed file waits to be offered.</summary>
    public bool IsRetryPending => _retryTimer != null;

    // As AllChromatogramsGraph.ElapsedTimer_Tick: a countdown, then a retry of the next failed file in turn
    private void OfferRetry()
    {
        if (!IsVisible || !HasErrors)
            return;
        new ImportResultsRetryCountdownDlg(RETRY_COUNTDOWN).ShowDialog<bool>(this).ContinueWith(task =>
        {
            if (!task.Result)
                return;
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[_nextRetry];
                _nextRetry = (_nextRetry + 1) % _rows.Count;
                if (row.Error != null)
                {
                    Retry(row);
                    break;
                }
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// As AllChromatogramsGraph.Retry: imports a failed file again, into each of its replicates, and shows its
    /// progress while it loads.
    /// </summary>
    public void RetryImport(int index) => Retry(_rows[index]);

    private void Retry(FileRow row)
    {
        if (row.Status == null || Owner is not MainWindow mainWindow)
            return;
        _retryTimer?.Stop();
        _retryTimer = null;
        _chromatogramManager.RemoveFile(row.FilePath);
        _graphs.Remove(row.FilePath);
        row.Reset();
        Finished = false;
        _cancel.IsVisible = true;
        _progressTotal.IsVisible = true;
        _hide.Content = "Hide";
        _stopwatch.Start();
        Select(_rows.IndexOf(row), false);
        mainWindow.RetryImport(row.FilePath, row.Status.ReplicateNames);
    }

    /// <summary>
    /// Holds the window still for a screenshot, from the time the first file has loaded, at the progress
    /// <paramref name="freeze"/> gives, with the graph of the first file, and keeps the import from finishing
    /// until <see cref="ReleaseFrozenProgress"/>.
    /// </summary>
    public void SetFrozenProgress(ImportProgressFreeze freeze)
    {
        _chromatogramManager.FreezeProgressForScreenshot();
        _freeze = freeze;
        _drawnSinceFrozen = false;
        if (_rows.Count > 0 && _rows[0].Progress >= 100)
            _frozen = true;
        if (_rows.Count > 0)
            Select(0, false);
    }

    /// <summary>True from <see cref="SetFrozenProgress"/> until <see cref="ReleaseFrozenProgress"/>.</summary>
    public bool IsFrozen => _freeze != null;

    /// <summary>True once the window is held still and shows the graph of the first file.</summary>
    public bool IsReadyForScreenshot => _frozen && _drawnSinceFrozen && _graph.HasPlot;

    /// <summary>Shows the import's progress again, and lets it finish.</summary>
    public void ReleaseFrozenProgress()
    {
        _freeze = null;
        _frozen = false;
        _chromatogramManager.ReleaseProgressFreeze();
        if (Finished)
        {
            _cancel.IsVisible = false;
            _progressTotal.IsVisible = false;
            _hide.Content = "Close";
        }
        ShowRows();
    }

    private FileRow Row(MsDataFileUri filePath)
    {
        var row = _rows.FirstOrDefault(r => Equals(r.FilePath, filePath));
        if (row != null)
            return row;
        row = new FileRow(filePath, _rows.Count + 1);
        int index = _rows.Count;
        row.Clicked += () => Select(index, true);
        var retryRow = row;
        row.RetryClicked += () => Retry(retryRow);
        _rows.Add(row);
        _fileList.Children.Add(row.Control);
        return row;
    }

    private FileGraph Graph(ChromatogramLoadingStatus loadingStatus)
    {
        if (!_graphs.TryGetValue(loadingStatus.FilePath, out var graph))
            _graphs.Add(loadingStatus.FilePath, graph = new FileGraph(loadingStatus.FilePath.GetFileNameWithoutExtension()));
        return graph;
    }

    private void Select(int index, bool byUser)
    {
        _selected = index;
        _selectionIsSticky |= byUser;
        _graphChanged = true;
        ShowRows();
    }

    private void ShowRows()
    {
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].Show(i == _selected, FrozenProgress(_rows[i]));
        if (_frozen && _freeze != null)
            _progressTotal.Value = _freeze.TotalProgress;
    }

    // While held still, the progress the freeze gives a file, or none for a file it does not name
    private int? FrozenProgress(FileRow row)
    {
        if (!_frozen || _freeze == null)
            return null;
        string fileName = row.FilePath.GetFileName();
        foreach (var fileProgress in _freeze.FileProgress)
        {
            if (fileName.Contains(fileProgress.Key))
                return fileProgress.Value;
        }
        return 0;
    }

    private void OnTimer()
    {
        ShowElapsed();
        if (!_graphChanged || _selected < 0)
            return;
        _graphChanged = false;
        var row = _rows[_selected];
        _errorPanel.IsVisible = row.Error != null;
        _graphBorder.IsVisible = row.Error == null;
        if (row.Error != null)
        {
            _errorText.Text = row.GetErrorLog(_moreInfo.IsChecked == true, _freeze);
            return;
        }
        DrawGraph(_graphs.GetValueOrDefault(row.FilePath));
        if (_frozen)
            _drawnSinceFrozen = true;
    }

    private void ShowElapsed()
    {
        _elapsed.Text = _frozen && _freeze != null
            ? _freeze.ElapsedTime
            : _stopwatch.Elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    }

    private void DrawGraph(FileGraph? fileGraph)
    {
        if (fileGraph == null || fileGraph.MaxIntensity <= 0)
        {
            _graph.ShowMessage(fileGraph?.Name ?? string.Empty);
            return;
        }
        var plot = _graph.Plot;
        plot.Clear();
        double maxIntensity = _frozen && _freeze?.GraphIntensityMax != null ? _freeze.GraphIntensityMax.Value : fileGraph.MaxIntensity * 1.1;
        // As ZedGraph labels a large scale: in a power of 10 that is a multiple of 3
        int exponent = maxIntensity >= 1000 ? (int)Math.Floor(Math.Log10(maxIntensity) / 3) * 3 : 0;
        double scale = Math.Pow(10, exponent);
        foreach (var curve in fileGraph.Curves)
        {
            var (times, intensities) = curve.Points();
            var color = new Color(curve.Color.R, curve.Color.G, curve.Color.B);
            var scatter = plot.Add.Scatter(times, intensities.Select(intensity => intensity / scale).ToArray(), color);
            scatter.MarkerSize = 0;
            scatter.LineWidth = 1;
            scatter.FillY = true;
            scatter.FillYColor = color.WithAlpha(0.4);
        }
        plot.Title(fileGraph.Name);
        plot.XLabel("Retention Time");
        plot.YLabel(exponent == 0 ? "Intensity" : string.Format(CultureInfo.InvariantCulture, "Intensity (10^{0})", exponent));
        _graph.FixedYRange = (0, maxIntensity / scale);
        _graph.FullXRangeProvider = () => (0, Math.Max(fileGraph.MaxTime, 1));
        _graph.ShowPlot();
    }

    // As AllChromatogramsGraph's Cancel Import: removes the files not yet loaded from the document
    private void CancelImport()
    {
        if (Owner is not MainWindow mainWindow)
            return;
        mainWindow.CancelImport();
    }

    /// <summary>A file in the list: its number and name, and its progress while it loads.</summary>
    private sealed class FileRow
    {
        private readonly Border _border;
        private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, Width = 60, Height = 14, MinWidth = 60 };
        private readonly TextBlock _percent = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _progress = new() { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(18, 0, 0, 0) };
        private readonly Button _retry = new() { Content = "Retry", IsVisible = false, FontSize = 11, Padding = new Thickness(6, 0), Margin = new Thickness(18, 0, 0, 0) };

        public FileRow(MsDataFileUri filePath, int number)
        {
            FilePath = filePath;
            _progress.Children.Add(_progressBar);
            _progress.Children.Add(_percent);
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock { Text = number.ToString(CultureInfo.CurrentCulture) + ". " + filePath.GetFileNameWithoutExtension() });
            content.Children.Add(_progress);
            content.Children.Add(_retry);
            _retry.Click += (_, _) => RetryClicked?.Invoke();
            _border = new Border
            {
                Child = content, Padding = new Thickness(6, 4), MinHeight = 38,
                BorderThickness = new Thickness(1), Background = Brushes.Transparent,
            };
            _border.PointerPressed += (_, _) => Clicked?.Invoke();
        }

        public event Action? Clicked;

        /// <summary>As FileProgressControl.Retry: the user asked to import the failed file again.</summary>
        public event Action? RetryClicked;

        /// <summary>The file's latest loading status, which names its replicates.</summary>
        public ChromatogramLoadingStatus? Status { get; set; }

        /// <summary>As FileProgressControl.Reset: the file starts loading again, with no error.</summary>
        public void Reset()
        {
            Progress = 0;
            IsError = false;
            Error = null;
            _exception = null;
        }

        public MsDataFileUri FilePath { get; }

        public Control Control => _border;

        public int Progress { get; set; }

        public bool IsError { get; set; }

        /// <summary>As FileProgressControl.Error: when the file failed and why, or null.</summary>
        public string? Error { get; private set; }

        private DateTime _errorTime;
        private Exception? _exception;

        public void SetError(Exception? exception)
        {
            _exception = exception;
            _errorTime = DateTime.Now;
            Error = FormatError(_errorTime);
        }

        /// <summary>As FileProgressControl.GetErrorLog: the error, and with more info, its exception.</summary>
        public string GetErrorLog(bool showExceptions, ImportProgressFreeze? freeze = null)
        {
            string error = FormatError(freeze?.ErrorTime ?? _errorTime);
            if (!string.IsNullOrEmpty(freeze?.ErrorFolder))
                error = error.Replace(freeze.ErrorFolder + Path.DirectorySeparatorChar, string.Empty);
            return error + (showExceptions && _exception != null ? Environment.NewLine + _exception : string.Empty);
        }

        private string FormatError(DateTime time) =>
            string.Format(CultureInfo.CurrentCulture, "At {0}:", time.ToShortTimeString()) + Environment.NewLine +
            (_exception != null ? ExceptionUtil.GetMessage(_exception) : "The file failed to import.");

        /// <summary>Shows the file chosen or not, at its progress, or at <paramref name="frozenProgress"/> while held still.</summary>
        public void Show(bool selected, int? frozenProgress)
        {
            int progress = frozenProgress ?? Progress;
            bool loading = progress > 0;
            _progress.IsVisible = loading && (progress < 100 || frozenProgress.HasValue);
            _progressBar.Value = progress;
            _percent.Text = progress.ToString(CultureInfo.CurrentCulture) + "%";
            _retry.IsVisible = Error != null;
            _border.Background = IsError ? Brushes.MistyRose : loading ? LOADING_BACKGROUND : Brushes.Transparent;
            _border.BorderBrush = selected ? SELECTED_BORDER : Brushes.Transparent;
        }
    }

    /// <summary>
    /// The chromatograms of one file as they are read: for each chromatogram group, the highest intensities
    /// the loader passes on, summed in bins of retention time, as AsyncChromatogramsGraph2 draws SRM data.
    /// </summary>
    private sealed class FileGraph
    {
        private readonly Dictionary<object, Curve> _curves = new();
        private readonly List<Curve> _curveOrder = new();
        // Stands in for a group with no id, which a dictionary cannot key on
        private static readonly object NO_GROUP = new();

        public FileGraph(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public IEnumerable<Curve> Curves => _curveOrder;

        public float MaxTime { get; private set; }

        public float MaxIntensity { get; private set; }

        /// <summary>Takes the peaks the loader has queued for the file since last time.</summary>
        public void Read(ChromatogramLoadingStatus loadingStatus)
        {
            var transitions = loadingStatus.Transitions;
            while (transitions.BinnedPeaks.TryDequeue(out var bin))
            {
                foreach (var peak in bin)
                {
                    object key = (object?)peak.ChromatogramGroupId ?? NO_GROUP;
                    if (!_curves.TryGetValue(key, out var curve))
                    {
                        _curves.Add(key, curve = new Curve(peak.Color));
                        _curveOrder.Add(curve);
                    }
                    float intensity = curve.Add(peak.BinIndex, peak.Intensity);
                    MaxIntensity = Math.Max(MaxIntensity, intensity);
                    MaxTime = Math.Max(MaxTime, (peak.BinIndex + 1) * ChromatogramLoadingStatus.TIME_RESOLUTION);
                }
            }
            if (transitions.Progressive)
                MaxTime = Math.Max(MaxTime, transitions.MaxRetentionTime);
            // The loader leaves out peaks too small to see beside the largest
            transitions.MaxIntensity = MaxIntensity;
        }
    }

    /// <summary>The intensities of one chromatogram group, by bin of retention time.</summary>
    private sealed class Curve
    {
        private readonly SortedDictionary<int, float> _bins = new();

        public Curve(System.Drawing.Color color)
        {
            Color = color;
        }

        public System.Drawing.Color Color { get; }

        /// <summary>Adds an intensity to a bin, and returns the bin's total.</summary>
        public float Add(int binIndex, float intensity)
        {
            _bins.TryGetValue(binIndex, out float total);
            _bins[binIndex] = total += intensity;
            return total;
        }

        /// <summary>The curve's points, down to zero on either side of each run of bins, as times and intensities.</summary>
        public (double[] Times, double[] Intensities) Points()
        {
            var times = new List<double>();
            var intensities = new List<double>();
            foreach (var bin in _bins)
            {
                if (!_bins.ContainsKey(bin.Key - 1))
                    AddPoint(bin.Key - 1, 0);
                AddPoint(bin.Key, bin.Value);
                if (!_bins.ContainsKey(bin.Key + 1))
                    AddPoint(bin.Key + 1, 0);
            }
            return (times.ToArray(), intensities.ToArray());

            void AddPoint(int binIndex, double intensity)
            {
                times.Add(Math.Max(0, binIndex * ChromatogramLoadingStatus.TIME_RESOLUTION));
                intensities.Add(intensity);
            }
        }
    }
}
