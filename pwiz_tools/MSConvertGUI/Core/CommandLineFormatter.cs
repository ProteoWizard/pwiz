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
/// The msconvert command line equivalent to the GUI's settings, quoted for the shell it will be
/// pasted into: cmd.exe on Windows, a POSIX shell elsewhere.
/// </summary>
internal static class CommandLineFormatter
{
    public static string Format(string msconvertPath, string pipeDelimitedArgs, IEnumerable<string> inputs, bool forWindows)
    {
        var args = pipeDelimitedArgs.Split('|').Where(a => a.Length > 0);
        var quote = forWindows ? (Func<string, string>) QuoteForCmd : QuoteForPosix;
        var parts = new List<string> { forWindows ? "\"" + msconvertPath + "\"" : QuoteForPosix(msconvertPath) };
        parts.AddRange(args.Select(quote));
        parts.AddRange(inputs.Select(input => forWindows ? "\"" + input + "\"" : QuoteForPosix(input)));
        return string.Join(" ", parts);
    }

    /// <summary>
    /// cmd.exe: when an argument has escaped quotes in it, redirection characters (&lt;&gt;&amp;) must
    /// be escaped with ^ outside a quoted string but not inside one, and """ escaped quotes behave
    /// as if ending/starting a quoted string. Arguments with spaces are wrapped in quotes.
    /// </summary>
    private static string QuoteForCmd(string arg)
    {
        var builder = new StringBuilder();
        bool inQuote = true;
        foreach (char c in arg)
        {
            if (c == '"')
            {
                inQuote = !inQuote;
                builder.Append('"', 3);
            }
            else if (!inQuote && c is '>' or '<' or '&')
                builder.Append('^').Append(c);
            else
                builder.Append(c);
        }

        var escaped = builder.ToString();
        return arg.Contains(' ', StringComparison.Ordinal) ? "\"" + escaped + "\"" : escaped;
    }

    /// <summary>POSIX shells: single quotes make everything literal, so only a single quote itself
    /// needs care; arguments made only of safe characters stay bare.</summary>
    private static string QuoteForPosix(string arg)
    {
        if (arg.Length > 0 && arg.All(c => char.IsLetterOrDigit(c) || "-_./=:,+@%".Contains(c, StringComparison.Ordinal)))
            return arg;
        return "'" + arg.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }
}
