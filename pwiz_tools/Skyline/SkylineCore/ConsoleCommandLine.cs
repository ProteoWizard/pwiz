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

using System.IO;
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline
{
    /// <summary>
    /// Runs a command line in a process which exists to do that.
    /// </summary>
    public class ConsoleCommandLine : CommandLine
    {
        public ConsoleCommandLine(CommandStatusWriter output) : base(output)
        {
        }

        public ConsoleCommandLine() : this(new CommandStatusWriter(new StringWriter()))
        {
        }

        /// <summary>
        /// Applies --culture to every thread in the process while the command runs.
        /// </summary>
        protected override int ExecuteCommand(CommandArgs commandArgs)
        {
            var originalCulture = LocalizationHelper.CurrentCulture;
            var originalUICulture = LocalizationHelper.CurrentUICulture;
            try
            {
                if (commandArgs.Culture != null)
                    LocalizationHelper.CurrentCulture = LocalizationHelper.CurrentUICulture = commandArgs.Culture;
                return base.ExecuteCommand(commandArgs);
            }
            finally
            {
                LocalizationHelper.CurrentCulture = originalCulture;
                LocalizationHelper.CurrentUICulture = originalUICulture;
            }
        }

        protected override void ReportNothingWasDone(CommandArgs commandArgs)
        {
            commandArgs.Usage();
        }
    }
}
