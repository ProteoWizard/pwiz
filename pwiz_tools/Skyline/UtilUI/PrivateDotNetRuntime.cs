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
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace pwiz.Skyline.UtilUI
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
            string exeFolder = Path.GetDirectoryName(typeof(Program).Assembly.Location);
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

        /// <summary>
        /// Lets a .NET program Skyline starts, such as an external tool like the AI Connector, run
        /// on this runtime, where it would otherwise look only for one installed on the machine.
        /// Only when the program needs nothing this runtime lacks, judged by its
        /// runtimeconfig.json: pointed at this folder, it looks nowhere else, so a tool built for
        /// another .NET version that runs on the machine's runtime today would stop running.
        /// </summary>
        public void ShareWith(ProcessStartInfo startInfo)
        {
            if (Folder == null || startInfo.UseShellExecute || !Path.IsPathRooted(startInfo.FileName))
                return;
            string runtimeConfigPath = Path.ChangeExtension(startInfo.FileName, @".runtimeconfig.json");
            if (!File.Exists(runtimeConfigPath))
                return;
            var frameworks = new List<JToken>();
            try
            {
                if (JObject.Parse(File.ReadAllText(runtimeConfigPath))[@"runtimeOptions"] is JObject options)
                {
                    if (options[@"framework"] is JObject framework)
                        frameworks.Add(framework);
                    if (options[@"frameworks"] is JArray frameworkArray)
                        frameworks.AddRange(frameworkArray);
                }
            }
            catch (Exception x) when (x is IOException || x is JsonException)
            {
                return;
            }
            if (frameworks.Count > 0 && frameworks.All(HasFramework))
                startInfo.Environment[DOTNET_ROOT] = Folder;
        }

        /// <summary>
        /// Whether a version of the framework is here that the program would run on by default:
        /// the same major version, and no older than the one it was built for.
        /// </summary>
        private bool HasFramework(JToken framework)
        {
            string name = (string) framework[@"name"];
            if (string.IsNullOrEmpty(name) || !Version.TryParse((string) framework[@"version"], out var required))
                return false;
            string frameworkFolder = Path.Combine(Folder, @"shared", name);
            if (!Directory.Exists(frameworkFolder))
                return false;
            return Directory.EnumerateDirectories(frameworkFolder).Any(versionFolder =>
                Version.TryParse(Path.GetFileName(versionFolder), out var version) &&
                version.Major == required.Major && version >= required);
        }
    }
}
