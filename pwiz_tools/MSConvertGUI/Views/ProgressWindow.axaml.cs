/*
 * Original author: Jay Holman <jay.holman .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2011 Vanderbilt University - Nashville, TN 37232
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

using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MSConvertGUI.Views;

/// <summary>
/// Converts the files, a few at a time, showing each one's progress and log. Closing the
/// window cancels whatever has not finished.
/// </summary>
internal sealed partial class ProgressWindow : Window
{
    private readonly List<MainLogic> _tasks = new();
    private readonly object _cancelLock = new();
    private readonly IReadOnlyList<KeyValuePair<string, string>> _workItems;
    private readonly string _outputFolder;
    private readonly string _options;
    private readonly int _filesInParallel;
    private ConversionJob? _shownJob;
    private bool _closed;

    /// <summary>For the XAML previewer.</summary>
    public ProgressWindow() : this(Array.Empty<KeyValuePair<string, string>>(), string.Empty, string.Empty, 1)
    {
    }

    /// <param name="workItems">Display name and msconvert input of each file.</param>
    /// <param name="outputFolder">Where the output goes.</param>
    /// <param name="options">The '|'-delimited options and filters.</param>
    /// <param name="filesInParallel">How many files to convert at once.</param>
    public ProgressWindow(IReadOnlyList<KeyValuePair<string, string>> workItems, string outputFolder, string options, int filesInParallel)
    {
        _workItems = workItems;
        _outputFolder = outputFolder;
        _options = options;
        _filesInParallel = filesInParallel;
        DataContext = this;
        InitializeComponent();
        JobList.SelectionChanged += (_, _) => ShowJob(JobList.SelectedItem as ConversionJob);
        Opened += (_, _) => Start();
    }

    public ObservableCollection<ConversionJob> Jobs { get; } = new();

    private void Start()
    {
        var usedOutputFilenames = new Map<string, int>();
        var calculateSha1Lock = new object();
        ErrorOutputForwarder.LineWritten += OnErrorOutput;

        foreach (var (displayName, workItem) in _workItems)
        {
            var job = new ConversionJob(displayName);
            Jobs.Add(job);
            var logic = new MainLogic(job.Info, usedOutputFilenames, calculateSha1Lock)
            {
                PercentageUpdate = (value, maximum, _) => OnUiThread(job, () => job.SetProgress(value, maximum)),
                LogUpdate = (text, _) => OnUiThread(job, () => job.AppendLog(text)),
                StatusUpdate = (status, style, _) => OnUiThread(job, () => job.SetStatus(status, style)),
            };
            _tasks.Add(logic);

            try
            {
                var config = MainLogic.ParseCommandLine(_outputFolder, (workItem + "|" + _options).Trim('|'));
                config.WriteConfig.ContinueOnError = true;
                logic.QueueWork(config);
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException)
            {
                job.AppendLog("Failed - " + e.Message);
                job.SetStatus("Failed", ProgressStyle.Continuous);
                job.SetProgress(-1, 100);
            }
        }

        JobList.SelectedIndex = Jobs.Count > 0 ? 0 : -1;
        MainLogic.RunQueue(_filesInParallel);
    }

    /// <summary>Runs a progress callback from a worker thread on the UI thread, unless cancelled.</summary>
    private void OnUiThread(ConversionJob job, Action action)
    {
        lock (_cancelLock)
        {
            if (_closed)
                return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed)
                action();
        });
    }

    /// <summary>Adds a line written to stderr to the log of the job that wrote it, or to every
    /// running job's log when no job is known to have written it.</summary>
    private void OnErrorOutput(JobInfo? writer, string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed)
                return;
            foreach (var job in Jobs.Where(j => writer != null ? j.Info == writer : j.Info.Started && !j.Info.Finished))
                job.AppendLog(line);
        });
    }

    private void ShowJob(ConversionJob? job)
    {
        if (_shownJob != null)
            _shownJob.PropertyChanged -= ShownJob_PropertyChanged;
        _shownJob = job;
        if (job != null)
            job.PropertyChanged += ShownJob_PropertyChanged;
        UpdateLog();
    }

    private void ShownJob_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversionJob.Log))
            UpdateLog();
    }

    private void UpdateLog()
    {
        LogBox.Text = _shownJob?.Log ?? string.Empty;
        LogBox.CaretIndex = LogBox.Text.Length;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        lock (_cancelLock)
        {
            _closed = true;
            MainLogic.ClearQueue();
            foreach (var task in _tasks)
                task.ForceExit();
        }
        ErrorOutputForwarder.LineWritten -= OnErrorOutput;
    }
}
