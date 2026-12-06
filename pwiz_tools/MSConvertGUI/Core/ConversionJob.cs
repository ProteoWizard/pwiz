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
using System.Text;
using Pwiz.Gui;

namespace MSConvertGUI;

/// <summary>One row of the progress window: a file being converted, its progress and its log.
/// Changed on the UI thread only.</summary>
internal sealed class ConversionJob : ObservableObject
{
    private readonly StringBuilder _log = new();
    private int _value;
    private int _maximum = 100;
    private bool _isIndeterminate;
    private string _status = string.Empty;
    private bool _failed;

    public ConversionJob(string displayName)
    {
        DisplayName = displayName;
        _log.Append(displayName).Append('\n').Append('-', 30).Append('\n').Append("Starting...\n");
    }

    public string DisplayName { get; }

    public JobInfo Info { get; } = new();

    public int Value
    {
        get => _value;
        private set
        {
            if (SetProperty(ref _value, value))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    public int Maximum
    {
        get => _maximum;
        private set
        {
            if (SetProperty(ref _maximum, value))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => SetProperty(ref _isIndeterminate, value);
    }

    public bool Failed
    {
        get => _failed;
        private set => SetProperty(ref _failed, value);
    }

    /// <summary>The status over the progress bar, with the count placeholders filled in.</summary>
    public string StatusText => _status
        .Replace(StatusPlaceholder.CurrentValue, Value.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
        .Replace(StatusPlaceholder.Maximum, Maximum.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);

    public string Log => _log.ToString();

    /// <summary>A negative value marks the job failed.</summary>
    public void SetProgress(int value, int maximum)
    {
        if (value < 0)
        {
            Failed = true;
            return;
        }
        Maximum = Math.Max(1, maximum);
        Value = Math.Min(value, Maximum);
    }

    public void SetStatus(string status, ProgressStyle style)
    {
        _status = status;
        IsIndeterminate = style == ProgressStyle.Marquee;
        OnPropertyChanged(nameof(StatusText));
    }

    public void AppendLog(string text)
    {
        _log.Append(text);
        if (!text.EndsWith('\n'))
            _log.Append('\n');
        OnPropertyChanged(nameof(Log));
    }
}
