/*
 * Original author: Brian Pratt <bspratt .at. proteinms.net>,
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

using System.Text.RegularExpressions;

namespace SkylineNightly
{
    /// <summary>
    /// Decides whether a nightly attempt that ran no tests is worth starting again.
    /// <para>Almost every failure is. Each attempt clones afresh, so a commit pushed in the
    /// meantime can fix a compile error or global.json, and a network or file lock failure can
    /// pass on its own. A missing .NET SDK is the exception: build.bat stops at its SDK check
    /// before compiling anything, and an unattended machine never installs an SDK, so every
    /// attempt fails the same way until someone installs one by hand.</para>
    /// </summary>
    public static class BuildRetry
    {
        /// <summary>
        /// The banner lines scripts\Ensure-DotnetSdk.ps1 writes when the machine has no SDK that
        /// satisfies global.json, or no dotnet at all. Its other "BUILD STOPPED:" banners are about
        /// global.json, which a commit can fix, so they are not matched.
        /// </summary>
        private static readonly Regex SDK_MISSING = new Regex(
            @"^\s*(BUILD STOPPED: (?:\.NET \d+ SDK (?:STILL )?MISSING|dotnet IS NOT ON PATH).*?)\s*$",
            RegexOptions.Multiline);

        /// <summary>
        /// The log line that shows a retry cannot succeed, or null when retrying might.
        /// </summary>
        public static string FindUnretryableFailure(string log)
        {
            if (string.IsNullOrEmpty(log))
                return null;
            var match = SDK_MISSING.Match(log);
            return match.Success ? match.Groups[1].Value : null;
        }
    }
}
