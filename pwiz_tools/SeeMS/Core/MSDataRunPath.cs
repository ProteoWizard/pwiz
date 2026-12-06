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
using System.Text.RegularExpressions;

namespace Pwiz.SeeMS;

/// <summary>
/// One run of a data source: a file or directory path and the index of the run inside it, written
/// "path:runIndex". Most files hold one run, index 0.
/// </summary>
internal sealed partial record MSDataRunPath(string Filepath, int RunIndex)
{
    [GeneratedRegex(@"^(.+):(\d+)$")]
    private static partial Regex RunIndexSuffix();

    /// <summary>Parses "path" or "path:runIndex". A drive letter's colon is not a run index.</summary>
    public static MSDataRunPath Parse(string text)
    {
        var match = RunIndexSuffix().Match(text);
        return match.Success
            ? new MSDataRunPath(match.Groups[1].Value, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
            : new MSDataRunPath(text, 0);
    }

    /// <summary>The file or directory name, with the run index when it is not the first run.</summary>
    public string DisplayName => RunIndex == 0 ? Path.GetFileName(Filepath) : Path.GetFileName(Filepath) + ":" + RunIndex;

    public override string ToString() => Filepath + ":" + RunIndex.ToString(CultureInfo.InvariantCulture);
}
