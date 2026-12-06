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
/// Stands in for Console.Error so that what the readers and vendor SDKs write there (Thermo and
/// Bruker report problems that way) reaches the conversion log, a whole line at a time. Writes
/// still go to the original stream too.
/// </summary>
internal sealed class ErrorOutputForwarder : TextWriter
{
    private readonly TextWriter _original;
    private readonly StringBuilder _line = new();
    private readonly object _lock = new();

    private ErrorOutputForwarder(TextWriter original)
    {
        _original = original;
    }

    public static event Action<string>? LineWritten;

    public static void Install()
    {
        if (Console.Error is not ErrorOutputForwarder)
            Console.SetError(new ErrorOutputForwarder(Console.Error));
    }

    public override Encoding Encoding => _original.Encoding;

    public override void Write(char value)
    {
        _original.Write(value);
        string? line = null;
        lock (_lock)
        {
            if (value == '\n')
            {
                line = _line.ToString().TrimEnd('\r');
                _line.Clear();
            }
            else
            {
                _line.Append(value);
            }
        }
        if (line != null)
            LineWritten?.Invoke(line);
    }

    public override void Write(string? value)
    {
        if (value == null)
            return;
        foreach (char c in value)
            Write(c);
    }
}
