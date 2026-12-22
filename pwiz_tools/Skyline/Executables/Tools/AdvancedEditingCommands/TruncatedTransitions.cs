/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkylineTool;

namespace AdvancedEditingCommands
{
    /// <summary>
    /// Marks the transitions whose chromatograms are truncated non-quantitative. Talks to Skyline
    /// through RemoteClient, which every Skyline since 22.2.1 answers, so this is the command that
    /// the .properties files offer to Skylines too old to read tool.json. RemoteClient runs only on
    /// Windows, so tool.json lists this command for Windows only.
    /// </summary>
    public static class TruncatedTransitions
    {
        private const string REPORT_RESOURCE = "TruncatedTransitions.skyr";

        public static int MarkNonQuantitative(string skylineConnection)
        {
#if NET5_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("Error: This command runs only on Windows");
                return 1;
            }
#endif
            var client = new RemoteClient(skylineConnection);
            var version = (SkylineTool.Version) client.RemoteCallName(nameof(IToolService.GetVersion), Array.Empty<object>());
            if (version.Major < 22 || version.Major == 22 && version.Minor <= 2 && version.Build == 0)
            {
                Console.Error.WriteLine("Error: This command requires Skyline version 22.2.1 or greater");
                return 1;
            }

            Console.Error.WriteLine("Fetching list of quantifiable truncated transitions from Skyline");
            var report = (string) client.RemoteCallName(nameof(IToolService.GetReportFromDefinition),
                new object[] { ReadResource(REPORT_RESOURCE) });
            var locators = SplitLines(report).Skip(1).Distinct().ToList();
            if (locators.Count == 0)
            {
                Console.Error.WriteLine("No transitions to change");
                return 0;
            }

            Console.Error.WriteLine("Marking {0} transitions non-quantitative", locators.Count);
            var lines = new List<string> { "ElementLocator,property_Quantitative" };
            lines.AddRange(locators.Select(locator => locator + ",False"));
            client.RemoteCallName(nameof(IToolService.ImportProperties),
                new object[] { string.Join(Environment.NewLine, lines) });
            return 0;
        }

        private static string ReadResource(string resourceName)
        {
            using var stream = typeof(TruncatedTransitions).Assembly.GetManifestResourceStream(typeof(Program), resourceName);
            if (stream == null)
                throw new FileNotFoundException("Unable to find resource " + resourceName);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static IEnumerable<string> SplitLines(string value)
        {
            return value.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
