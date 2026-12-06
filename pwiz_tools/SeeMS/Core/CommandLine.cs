/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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

namespace Pwiz.SeeMS;

/// <summary>
/// What SeeMS was started with: data sources to open, optionally a spectrum to show in each
/// (<c>--index</c> or <c>--id</c>) and an annotation to draw on it (<c>--annotation</c>);
/// <c>--test</c> exits once everything has opened.
/// </summary>
internal sealed class CommandLine
{
    public List<string> Files { get; } = new();
    public int? SpectrumIndex { get; private set; }
    public string? SpectrumId { get; private set; }
    public string? Annotation { get; private set; }
    public bool TestMode { get; private set; }

    public static CommandLine Parse(IEnumerable<string> args)
    {
        var result = new CommandLine();
        using var e = args.GetEnumerator();
        string Next(string option) => e.MoveNext() ? e.Current : throw new ArgumentException(option + " requires a value");
        while (e.MoveNext())
        {
            switch (e.Current)
            {
                case "--index":
                    result.SpectrumIndex = int.Parse(Next("--index"), CultureInfo.InvariantCulture);
                    break;
                case "--id":
                    result.SpectrumId = Next("--id");
                    break;
                case "--annotation":
                    result.Annotation = Next("--annotation");
                    break;
                case "--test":
                    result.TestMode = true;
                    break;
                default:
                    result.Files.Add(e.Current);
                    break;
            }
        }
        return result;
    }
}
