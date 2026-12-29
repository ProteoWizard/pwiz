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
using System.IO;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// The .NET runtime in the dotnet folder beside Skyline, which the installer with a private
    /// runtime puts there and writes Skyline's executables to look in. <see cref="Folder"/> is
    /// null when Skyline runs on a runtime installed on the machine instead.
    /// </summary>
    public class PrivateDotNetRuntime
    {
        public const string DOTNET_ROOT = "DOTNET_ROOT";

        public PrivateDotNetRuntime()
        {
            // The runtime this process runs on, rather than whether a dotnet folder exists: only
            // the installer with a private runtime makes Skyline run on the one beside it.
            string exeFolder = Path.GetDirectoryName(typeof(PrivateDotNetRuntime).Assembly.Location);
            string runtimeFolder = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (exeFolder == null || runtimeFolder == null)
                return;
            string folder = Path.Combine(exeFolder, @"dotnet");
            if (runtimeFolder.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                Folder = folder;
        }

        /// <summary>
        /// The dotnet folder Skyline runs on, or null when it runs on the machine's runtime.
        /// </summary>
        public string Folder { get; set; }
    }
}
