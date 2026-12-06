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

using CommandLine;

namespace AdvancedEditingCommands
{
    [Verb("markTruncatedNonQuantitative", HelpText = "Mark truncated transitions as non-quantitative.")]
    public class MarkTruncatedOptions
    {
        [Option("SkylineConnection", Required = true, HelpText = "The Skyline connection name.")]
        public string SkylineConnection { get; set; }
    }

    [Verb("sortProteins", HelpText = "Reorder the proteins in the document.")]
    public class SortProteinsOptions
    {
        [Option("SkylineConnection", Required = true, HelpText = "The Skyline connection name.")]
        public string SkylineConnection { get; set; }

        [Option("random", HelpText = "Randomize the order.")]
        public bool Random { get; set; }

        [Option("reverse", HelpText = "Reverse the order.")]
        public bool Reverse { get; set; }

        [Option("order_by", HelpText = "Protein column to order by.")]
        public string OrderBy { get; set; }
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            return Parser.Default.ParseArguments<MarkTruncatedOptions, SortProteinsOptions>(args)
                .MapResult(
                    (MarkTruncatedOptions options) => TruncatedTransitions.MarkNonQuantitative(options.SkylineConnection),
                    (SortProteinsOptions options) => ProteinSorter.Sort(options),
                    errors => 1);
        }
    }
}
