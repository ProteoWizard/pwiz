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

using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SkylineNightly
{
    // ReSharper disable LocalizableElement
    /// <summary>
    /// What a nightly log says about a build that stopped before any test ran: whether another
    /// attempt is worth making, and what to post so the failure shows on the results page instead
    /// of the machine just appearing to be missing.
    /// </summary>
    public static class BuildFailure
    {
        /// <summary>
        /// The most build output a posted failure carries. The errors are at the end of it, and a
        /// results page shows a failure as one block of text.
        /// </summary>
        public const int MAX_DESCRIPTION_LINES = 30;

        // Written by SkylineTester's TabBuild around the build, and only reached in order: a build
        // that fails stops the command list before "# Build done." is logged
        private const string BUILD_START = "# Building Skyline...";
        private const string BUILD_DONE = "# Build done.";

        /// <summary>
        /// The banner lines scripts\Ensure-DotnetSdk.ps1 writes when the machine has no SDK that
        /// satisfies global.json, or no dotnet at all. Its other "BUILD STOPPED:" banners are about
        /// global.json, which a commit can fix, so they are not matched.
        /// </summary>
        private static readonly Regex SDK_MISSING = new Regex(
            @"^\s*(BUILD STOPPED: (?:\.NET \d+ SDK (?:STILL )?MISSING|dotnet IS NOT ON PATH).*?)\s*$",
            RegexOptions.Multiline);

        private static readonly Regex BANNER_RULE = new Regex(@"^\s*={10,}\s*$");

        // Terminal color and cursor codes, as in ESC[31;1m. XML 1.0 cannot carry their escape
        // character, so a description with one in it could not be posted.
        private static readonly Regex TERMINAL_CODE = new Regex(@"\x1B\[[0-9;?]*[A-Za-z]");

        // git log -1 --format=%ci, as in "2026-12-16 15:04:50 -0800"
        private static readonly Regex COMMIT_DATE = new Regex(@"^\s*(\d{4})-(\d{2})-(\d{2})\b");

        /// <summary>
        /// The log line that shows another attempt cannot succeed, or null when one might.
        /// <para>Almost every failure is worth another attempt. Each one clones afresh, so a commit
        /// pushed in the meantime can fix a compile error or global.json, and a network or file
        /// lock failure can pass on its own. A missing .NET SDK is the exception: build.bat stops
        /// at its SDK check before compiling anything, and an unattended machine never installs an
        /// SDK, so every attempt fails the same way until someone installs one by hand.</para>
        /// </summary>
        public static string FindUnretryableFailure(string log)
        {
            if (string.IsNullOrEmpty(log))
                return null;
            var match = SDK_MISSING.Match(log);
            return match.Success ? match.Groups[1].Value : null;
        }

        /// <summary>
        /// The text to post for a build that started and did not finish, or null when the log
        /// shows no such build. A missing SDK is described from the start of its banner, which says
        /// what to install; any other failure by the last <see cref="MAX_DESCRIPTION_LINES"/> lines
        /// of build output, where the errors are.
        /// </summary>
        public static string Describe(string log)
        {
            if (string.IsNullOrEmpty(log))
                return null;
            int buildStart = log.IndexOf(BUILD_START, StringComparison.Ordinal);
            if (buildStart < 0 || log.IndexOf(BUILD_DONE, buildStart, StringComparison.Ordinal) >= 0)
                return null;

            // The build's own output: not SkylineTester's comments ("# ..."), the commands it ran
            // ("> ..."), or blank lines
            var output = log.Substring(buildStart)
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(line => TERMINAL_CODE.Replace(line, string.Empty).TrimEnd())
                .Where(line => line.Length > 0 && line[0] != '#' && line[0] != '>')
                .ToList();

            int sdkLine = output.FindIndex(line => SDK_MISSING.IsMatch(line));
            if (sdkLine >= 0)
            {
                int bannerStart = output.FindLastIndex(sdkLine, line => BANNER_RULE.IsMatch(line));
                return string.Join(Environment.NewLine,
                    output.Skip(bannerStart < 0 ? sdkLine : bannerStart).Take(MAX_DESCRIPTION_LINES));
            }
            return string.Join(Environment.NewLine,
                output.Skip(Math.Max(0, output.Count - MAX_DESCRIPTION_LINES)));
        }

        /// <summary>
        /// The revision build\PwizVersion.targets builds into the version banner - two-digit year
        /// and three-digit day of year of the commit date - from git's %ci output, or null if it is
        /// not a date. A build that stops before printing the banner leaves SkylineNightly nothing
        /// else to post as the run's revision, and skyline.ms rejects a run without a numeric one.
        /// </summary>
        public static string RevisionFromCommitDate(string gitCommitDate)
        {
            if (string.IsNullOrEmpty(gitCommitDate))
                return null;
            var match = COMMIT_DATE.Match(gitCommitDate);
            if (!match.Success)
                return null;
            int year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            int day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (year < 2000 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                return null;
            int dayOfYear = new DateTime(year, month, day).DayOfYear;
            return (year - 2000).ToString(CultureInfo.InvariantCulture) +
                   dayOfYear.ToString(@"000", CultureInfo.InvariantCulture);
        }
    }
}
