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
using Avalonia.Controls;
using pwiz.BiblioSpec;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util.Extensions;
using pwiz.SkylineAvalonia.Alerts;
using pwiz.SkylineAvalonia.Controls;

namespace pwiz.SkylineAvalonia.SettingsUI;

/// <summary>
/// The search results a library is built from, as Skyline's BuildLibraryGridView: each file with its score type, once
/// BlibBuild has read it, and the threshold for its scores.
/// </summary>
internal sealed class BuildLibraryGridView : UserControl
{
    private const string LOADING_TEXT = "...";
    private const int COLUMN_THRESHOLD = 2;

    private readonly EditableGrid _grid;
    private readonly List<InputFile> _files = new();
    private CancellationTokenSource? _detection;
    private bool _showingFiles;

    public BuildLibraryGridView()
    {
        _grid = new EditableGrid(new[]
        {
            new EditableGridColumn("File", "2*", IsReadOnly: true),
            new EditableGridColumn("Score Type", "*", IsReadOnly: true),
            new EditableGridColumn("Score Threshold", "120",
                RowReadOnly: row => row >= _files.Count || _files[row].ScoreType is not { CanSet: true }),
        }, false);
        _grid.CellsChanged += (_, _) => ThresholdsChanged();
        Content = _grid;
    }

    /// <summary>The files, their score types or their thresholds changed.</summary>
    public event EventHandler? FilesChanged;

    public IReadOnlyList<string> FilePaths => _files.Select(file => file.FilePath).Distinct().ToList();

    /// <summary>True when there are files and each has its score type and a threshold.</summary>
    public bool IsReady => _files.Count > 0 && _files.All(file => file.ScoreType != null && file.ScoreThreshold != null);

    /// <summary>Adds the files not already listed.</summary>
    public async Task AddFiles(IEnumerable<string> paths)
    {
        var added = paths.Except(FilePaths).ToList();
        if (added.Count == 0)
            return;
        _files.AddRange(added.Select(path => new InputFile(path)));
        ShowFiles();
        await DetectScoreTypes();
    }

    /// <summary>Stops reading score types, as when the form closes.</summary>
    public void Cancel()
    {
        _detection?.Cancel();
    }

    /// <summary>Removes the file of the current row.</summary>
    public void RemoveFile()
    {
        int row = _grid.CurrentCell.Row;
        if (row >= _files.Count)
            return;
        // A file with several score types has a row for each
        string path = _files[row].FilePath;
        _files.RemoveAll(file => file.FilePath == path);
        ShowFiles();
    }

    /// <summary>
    /// As Skyline's score type detection: BlibBuild reads the score types of every file still without one,
    /// apart from the window. Files added meanwhile start it over.
    /// </summary>
    private async Task DetectScoreTypes()
    {
        _detection?.Cancel();
        var detection = _detection = new CancellationTokenSource();
        var paths = _files.Where(file => file.ScoreType == null && file.Error == null).Select(file => file.FilePath).ToHashSet();
        Dictionary<string, ScoreTypesResult>? results = null;
        string? error = null;
        try
        {
            results = await Task.Run(() => LibraryInputFiles.GetScoreTypes(paths, detection.Token));
        }
        catch (Exception x)
        {
            error = x.Message;
        }
        if (detection.IsCancellationRequested)
            return;
        // The threshold already chosen for a score type is for the files added later too
        var thresholds = new Dictionary<string, double?>();
        foreach (var file in _files.Where(file => file.ScoreType != null))
            thresholds[file.ScoreType!.NameInvariant] = file.ScoreThreshold;
        foreach (var file in _files.Where(file => file.ScoreType == null && file.Error == null).ToList())
        {
            if (error != null)
                file.Error = error;
            else if (results == null || !results.TryGetValue(file.FilePath, out var result))
                file.Error = "Score type not found.";
            else if (result.HasError)
                file.Error = TextUtil.LineSeparate(result.Errors);
            else
            {
                for (int i = 0; i < result.NumScoreTypes; i++)
                {
                    var scoreType = result.ScoreTypes[i];
                    var row = i == 0 ? file : new InputFile(file.FilePath);
                    row.ScoreType = scoreType;
                    if (!scoreType.CanSet)
                        row.ScoreThreshold = scoreType.DefaultValue;
                    else if (thresholds.TryGetValue(scoreType.NameInvariant, out var threshold))
                        row.ScoreThreshold = threshold;
                    else
                        row.ScoreThreshold = BiblioSpecLiteBuilder.GetDefaultScoreThreshold(scoreType.NameInvariant, scoreType.DefaultValue);
                    if (i > 0)
                        _files.Add(row);
                }
            }
        }
        ShowFiles();
    }

    private void ShowFiles()
    {
        _files.Sort((a, b) => string.Compare(a.FilePath, b.FilePath, StringComparison.CurrentCulture));
        string root = PathEx.GetCommonRoot(_files.Select(file => file.FilePath));
        _showingFiles = true;
        try
        {
            _grid.SetRows(_files.Select(file => new[]
            {
                PathEx.RemovePrefix(file.FilePath, root),
                file.Error ?? file.ScoreType?.ToString() ?? LOADING_TEXT,
                file.Error != null ? string.Empty : file.ScoreType == null ? LOADING_TEXT : FormatThreshold(file.ScoreThreshold),
            }));
            _grid.UpdateReadOnly();
        }
        finally
        {
            _showingFiles = false;
        }
        FilesChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string FormatThreshold(double? threshold) => threshold?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>As BuildLibraryGridView.OnCellValueChanged: files with the same score type have the same threshold.</summary>
    private void ThresholdsChanged()
    {
        if (_showingFiles)
            return;
        var rows = _grid.Rows;
        for (int row = 0; row < _files.Count; row++)
        {
            string text = rows[row][COLUMN_THRESHOLD];
            if (_files[row].ScoreType is not { CanSet: true } scoreType || text == FormatThreshold(_files[row].ScoreThreshold))
                continue;
            double? threshold = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ? value : null;
            // The text of the cell being typed in is left as it is
            _files[row].ScoreThreshold = threshold;
            if (threshold == null)
                continue;
            for (int other = 0; other < _files.Count; other++)
            {
                if (other == row || _files[other].ScoreType?.NameInvariant != scoreType.NameInvariant)
                    continue;
                _files[other].ScoreThreshold = threshold;
                _grid.SetValue(COLUMN_THRESHOLD, other, FormatThreshold(threshold));
            }
        }
        FilesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// As BuildLibraryGridView.Validate: the threshold of each file, which become the ones to start with next time, or
    /// null after saying what is wrong, or when the user does not want what a threshold would let in.
    /// </summary>
    public async Task<Dictionary<string, double>?> GetThresholds(Window owner)
    {
        var thresholdsByFile = new Dictionary<string, double>();
        var thresholdsByScoreType = new Dictionary<ScoreType, double>();
        var errors = new List<string>();
        foreach (var file in _files)
        {
            var scoreType = file.ScoreType!;
            double threshold = file.ScoreThreshold.GetValueOrDefault();
            if (threshold < scoreType.ValidRange.Min || threshold > scoreType.ValidRange.Max)
            {
                errors.Add(string.Format(CultureInfo.CurrentCulture,
                    "{0}: Score threshold '{1}' is invalid (must be a decimal value between {2} and {3}).",
                    Path.GetFileName(file.FilePath), threshold, scoreType.ValidRange.Min, scoreType.ValidRange.Max));
            }
            thresholdsByFile[file.FilePath] = threshold;
            thresholdsByScoreType[scoreType] = threshold;
        }
        if (errors.Count > 0)
        {
            await MessageDlg.Show(owner, TextUtil.LineSeparate(errors));
            return null;
        }
        var warnings = thresholdsByScoreType.Select(pair => GetWarning(pair.Key, pair.Value)).OfType<string>().ToList();
        if (warnings.Count > 0)
        {
            warnings.Add(string.Empty);
            warnings.Add("Are you sure you want to continue?");
            if (!await MultiButtonMsgDlg.ShowOkCancel(owner, TextUtil.LineSeparate(warnings)))
                return null;
        }
        foreach (var pair in thresholdsByScoreType)
            BiblioSpecLiteBuilder.SetDefaultScoreThreshold(pair.Key.NameInvariant, pair.Value);
        return thresholdsByFile;
    }

    private static string? GetWarning(ScoreType scoreType, double threshold)
    {
        string? format = LibraryInputFiles.CheckScoreThreshold(scoreType, threshold) switch
        {
            LibraryInputFiles.ScoreThresholdCheck.only_perfect_scores =>
                "Score threshold {0} for {1} will only include identifications with perfect scores.",
            LibraryInputFiles.ScoreThresholdCheck.all_identifications =>
                "Score threshold {0} for {1} will include all identifications.",
            LibraryInputFiles.ScoreThresholdCheck.unusually_permissive =>
                "Score threshold {0} for {1} is unusually permissive.",
            _ => null,
        };
        if (format == null)
            return null;
        string warning = string.Format(CultureInfo.CurrentCulture, format, threshold, scoreType);
        return scoreType.ProbabilityType switch
        {
            ScoreType.EnumProbabilityType.probability_correct => TextUtil.SpaceSeparate(warning, string.Format(CultureInfo.CurrentCulture,
                "{0} scores indicate the probability that an identification is correct.", scoreType)),
            ScoreType.EnumProbabilityType.probability_incorrect => TextUtil.SpaceSeparate(warning, string.Format(CultureInfo.CurrentCulture,
                "{0} scores indicate the probability that an identification is incorrect.", scoreType)),
            _ => warning,
        };
    }

    private sealed class InputFile
    {
        public InputFile(string filePath)
        {
            FilePath = filePath;
        }

        public string FilePath { get; }
        public ScoreType? ScoreType { get; set; }
        public double? ScoreThreshold { get; set; }
        public string? Error { get; set; }
    }
}
