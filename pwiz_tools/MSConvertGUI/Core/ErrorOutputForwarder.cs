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

using System.Text;

namespace MSConvertGUI;

/// <summary>
/// Stands in for Console.Error so that what the readers and vendor SDKs write there reaches the
/// conversion log a whole line at a time: the library's --continueOnError skip messages, and the
/// problems Thermo and Bruker report. Writes still go to the original stream too.
/// </summary>
/// <remarks>
/// Each line names the job whose conversion wrote it, through <see cref="CurrentJob"/>, so with
/// files converting in parallel it is logged only for its own file. Partial lines are kept per
/// job, so pieces from parallel conversions are not spliced into each other's lines.
/// </remarks>
internal sealed class ErrorOutputForwarder : TextWriter
{
    private readonly TextWriter _original;
    private readonly Dictionary<object, StringBuilder> _lines = new();
    private readonly object _noJob = new();

    private ErrorOutputForwarder(TextWriter original)
    {
        _original = original;
    }

    /// <summary>
    /// The job whose conversion is running in this flow of execution. <see cref="MainLogic"/> sets
    /// it around each conversion, and it flows into the tasks the conversion starts. Threads the
    /// conversion did not start, such as a vendor SDK's own, do not carry it.
    /// </summary>
    public static readonly AsyncLocal<JobInfo?> CurrentJob = new();

    /// <summary>Raised for each line, with the job that wrote it, or null when no job is known to
    /// have written it.</summary>
    public static event Action<JobInfo?, string>? LineWritten;

    public static void Install()
    {
        if (Console.Error is not ErrorOutputForwarder)
            Console.SetError(new ErrorOutputForwarder(Console.Error));
    }

    public override Encoding Encoding => _original.Encoding;

    public override void Write(char value) => Write(value.ToString());

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    // The base class writes the text and the line end separately, and another thread's text could
    // land between them.
    public override void WriteLine(string? value) => Write(value + NewLine);

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        _original.Write(value);
        var job = CurrentJob.Value;
        var completed = new List<string>();
        lock (_lines)
        {
            object key = (object?)job ?? _noJob;
            if (!_lines.TryGetValue(key, out var line))
                _lines[key] = line = new StringBuilder();
            foreach (char c in value)
            {
                if (c == '\n')
                {
                    completed.Add(line.ToString().TrimEnd('\r'));
                    line.Clear();
                }
                else
                {
                    line.Append(c);
                }
            }
            if (line.Length == 0)
                _lines.Remove(key);
        }
        // The caller is often a writer mid-conversion; a log that cannot be shown must not abort it
        foreach (string text in completed)
        {
            try { LineWritten?.Invoke(job, text); }
            // ReSharper disable once EmptyGeneralCatchClause
            catch (Exception) { }
        }
    }
}
