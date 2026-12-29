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
using System.Text.RegularExpressions;

namespace Pwiz.Tools.BiblioSpec;

/// <summary>
/// The mass accuracies DIA-NN used, which it only writes to the log beside its report. They are
/// the ones given on its command line, or else the ones it chose for the first run, unless it was
/// told to choose them for each run.
/// </summary>
internal sealed class DiannLog
{
    private readonly Dictionary<string, double> _ms1ByRun = new();
    private readonly Dictionary<string, double> _ms2ByRun = new();
    private double? _ms1;
    private double? _ms2;
    private bool _isEachRun;

    /// <summary>Reads the log of a report, or returns null if there is none.</summary>
    public static DiannLog? ReadForReport(string reportPath)
    {
        string basePath = Path.ChangeExtension(reportPath, null);
        const string firstPass = "-first-pass";
        if (basePath.EndsWith(firstPass, StringComparison.OrdinalIgnoreCase))
            basePath = basePath[..^firstPass.Length];
        string logPath = basePath + ".log.txt";
        if (!File.Exists(logPath))
            return null;
        var log = new DiannLog();
        log.Read(File.ReadLines(logPath));
        return log;
    }

    /// <summary>In ppm, to each side of the m/z, or null if the log does not say.</summary>
    public double? GetMs1Accuracy(string runName)
    {
        return GetAccuracy(_ms1ByRun, _ms1, runName);
    }

    /// <summary>In ppm, to each side of the m/z, or null if the log does not say.</summary>
    public double? GetMs2Accuracy(string runName)
    {
        return GetAccuracy(_ms2ByRun, _ms2, runName);
    }

    private double? GetAccuracy(Dictionary<string, double> accuracyByRun, double? accuracy, string runName)
    {
        return _isEachRun && accuracyByRun.TryGetValue(runName, out double runAccuracy) ? runAccuracy : accuracy;
    }

    private void Read(IEnumerable<string> lines)
    {
        double? ms1Option = null;
        double? ms2Option = null;
        string runName = string.Empty;
        foreach (string line in lines)
        {
            // The command line DIA-NN was started with
            if (line.Contains(" --out ", StringComparison.Ordinal))
            {
                ms1Option ??= FindNumber(line, @" --mass-acc-ms1 +([0-9.]+)");
                ms2Option ??= FindNumber(line, @" --mass-acc +([0-9.]+)");
                _isEachRun |= line.Contains(" --individual-mass-acc", StringComparison.Ordinal);
                continue;
            }
            var match = Regex.Match(line, @"\] Loading run (.+)$");
            if (match.Success)
                runName = Path.GetFileNameWithoutExtension(match.Groups[1].Value.Trim());
            else if (FindNumber(line, @"Recommended MS1 mass accuracy setting: ([0-9.]+) ppm") is { } ms1)
                AddAccuracy(_ms1ByRun, ref _ms1, ms1);
            else if (FindNumber(line, @"Optimised mass accuracy: ([0-9.]+) ppm") is { } ms2)
                AddAccuracy(_ms2ByRun, ref _ms2, ms2);
        }
        if (ms1Option.HasValue)
        {
            _ms1 = ms1Option;
            _ms1ByRun.Clear();
        }
        if (ms2Option.HasValue)
        {
            _ms2 = ms2Option;
            _ms2ByRun.Clear();
        }

        void AddAccuracy(Dictionary<string, double> accuracyByRun, ref double? first, double accuracy)
        {
            first ??= accuracy;
            accuracyByRun.TryAdd(runName, accuracy);
        }
    }

    /// <summary>The number the pattern captures, or null if there is none or it is zero, which tells DIA-NN to choose.</summary>
    private static double? FindNumber(string line, string pattern)
    {
        var match = Regex.Match(line, pattern);
        return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value > 0
            ? value
            : null;
    }
}
