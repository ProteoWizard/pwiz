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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// The shared frameworks a framework-dependent .NET program needs, from the
    /// runtimeconfig.json beside it, and which versions of them it will run on.
    /// </summary>
    public class DotNetRuntimeConfig
    {
        public const string FRAMEWORK_NETCORE = "Microsoft.NETCore.App";
        public const string FRAMEWORK_WINDOWS_DESKTOP = "Microsoft.WindowsDesktop.App";
        public const string FRAMEWORK_ASPNETCORE = "Microsoft.AspNetCore.App";

        public const string ROLL_FORWARD_DISABLE = "Disable";
        public const string ROLL_FORWARD_LATEST_PATCH = "LatestPatch";
        public const string ROLL_FORWARD_MAJOR = "Major";
        public const string ROLL_FORWARD_LATEST_MAJOR = "LatestMajor";

        private static readonly string HOST_FXR = Path.Combine(@"host", @"fxr");
        private const string SHARED = @"shared";

        public DotNetRuntimeConfig(IEnumerable<DotNetFramework> frameworks, string rollForward = null)
        {
            Frameworks = frameworks.ToList();
            RollForward = rollForward;
        }

        /// <summary>
        /// The frameworks the runtimeconfig.json names.
        /// </summary>
        public IList<DotNetFramework> Frameworks { get; }

        /// <summary>
        /// The runtimeconfig.json's rollForward, for a framework that names none of its own, or null
        /// for the default, which runs a program on a newer minor version of the major version it was
        /// built for, but not on a newer major one.
        /// </summary>
        public string RollForward { get; }

        /// <summary>
        /// The frameworks the program cannot start without: those it names, and Microsoft.NETCore.App,
        /// which every other framework runs on, as Microsoft.WindowsDesktop.App does for a program that
        /// names only that, at the version of the first one it names.
        /// </summary>
        public IList<DotNetFramework> RequiredFrameworks
        {
            get
            {
                if (Frameworks.Any(f => f.Name == FRAMEWORK_NETCORE))
                    return Frameworks;
                return Frameworks.Prepend(new DotNetFramework(FRAMEWORK_NETCORE, Frameworks[0].Version, RollForward)).ToList();
            }
        }

        /// <summary>
        /// What the program at <paramref name="programPath"/> needs, or null when it needs no
        /// shared framework: it has no runtimeconfig.json, so it is not a framework-dependent .NET
        /// program, or it is a self-contained one, or its runtimeconfig.json cannot be read.
        /// </summary>
        public static DotNetRuntimeConfig ForProgram(string programPath)
        {
            if (string.IsNullOrEmpty(programPath) || !Path.IsPathRooted(programPath))
                return null;
            string runtimeConfigPath = GetRuntimeConfigPath(programPath);
            if (!File.Exists(runtimeConfigPath))
                return null;
            try
            {
                if (!(JObject.Parse(File.ReadAllText(runtimeConfigPath))[@"runtimeOptions"] is JObject options))
                    return null;
                var frameworkTokens = new List<JToken>();
                if (options[@"framework"] is JObject framework)
                    frameworkTokens.Add(framework);
                if (options[@"frameworks"] is JArray frameworkArray)
                    frameworkTokens.AddRange(frameworkArray);
                string rollForward = (string) options[@"rollForward"];
                var frameworks = new List<DotNetFramework>();
                foreach (var token in frameworkTokens)
                {
                    string name = (string) token[@"name"];
                    if (string.IsNullOrEmpty(name) || !Version.TryParse((string) token[@"version"], out var version))
                        return null;
                    // A framework's own rollForward is the one the host uses for it
                    frameworks.Add(new DotNetFramework(name, version, (string) token[@"rollForward"] ?? rollForward));
                }
                // A self-contained program lists "includedFrameworks" instead, and carries them
                if (frameworks.Count == 0)
                    return null;
                return new DotNetRuntimeConfig(frameworks, rollForward);
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException || x is JsonException ||
                                      x is InvalidCastException || x is ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// The runtimeconfig.json beside a program: MyTool.runtimeconfig.json for MyTool.exe or
        /// MyTool.dll, and for an apphost on macOS or Linux, which has no extension, its whole name
        /// with the suffix added, since the name itself may have dots in it, as My.Tool does.
        /// </summary>
        private static string GetRuntimeConfigPath(string programPath)
        {
            string extension = Path.GetExtension(programPath);
            if (string.Equals(extension, @".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, @".dll", StringComparison.OrdinalIgnoreCase))
            {
                programPath = programPath.Substring(0, programPath.Length - extension.Length);
            }
            return programPath + @".runtimeconfig.json";
        }

        /// <summary>
        /// Whether the program runs on the dotnet folder <paramref name="dotNetRoot"/>: it has a
        /// host, and a version of every framework the program needs that it accepts.
        /// </summary>
        public bool IsSatisfiedBy(string dotNetRoot)
        {
            if (string.IsNullOrEmpty(dotNetRoot) || GetVersionFolders(Path.Combine(dotNetRoot, HOST_FXR)).Count == 0)
                return false;
            return RequiredFrameworks.All(framework => GetBestVersion(dotNetRoot, framework) != null);
        }

        /// <summary>
        /// The version of <paramref name="framework"/> in <paramref name="dotNetRoot"/> the program
        /// would run on, or null if there is none it accepts.
        /// </summary>
        public Version GetBestVersion(string dotNetRoot, DotNetFramework framework)
        {
            var accepted = GetVersionFolders(GetFrameworkFolder(dotNetRoot, framework.Name)).Keys
                .Where(version => Accepts(framework, version)).ToList();
            if (accepted.Count == 0)
                return null;
            // As the host chooses: the lowest acceptable major and minor, at its latest patch, unless
            // the policy asks for the latest of all
            if (framework.RollForward == ROLL_FORWARD_LATEST_MAJOR)
                return accepted.Max();
            var lowest = accepted.Min();
            return accepted.Where(v => v.Major == lowest.Major && v.Minor == lowest.Minor).Max();
        }

        /// <summary>
        /// Whether a program that needs <paramref name="framework"/> runs on version
        /// <paramref name="available"/> of it, under the framework's roll forward policy. It never
        /// runs on an older version.
        /// </summary>
        public static bool Accepts(DotNetFramework framework, Version available)
        {
            var required = framework.Version;
            if (available < required)
                return false;
            switch (framework.RollForward)
            {
                case ROLL_FORWARD_DISABLE:
                    return available == required;
                case ROLL_FORWARD_LATEST_PATCH:
                    return available.Major == required.Major && available.Minor == required.Minor;
                case ROLL_FORWARD_MAJOR:
                case ROLL_FORWARD_LATEST_MAJOR:
                    return true;
                default:
                    return available.Major == required.Major;
            }
        }

        /// <summary>
        /// The folder of a dotnet folder that holds a folder for each framework.
        /// </summary>
        public static string GetSharedFolder(string dotNetRoot)
        {
            return Path.Combine(dotNetRoot, SHARED);
        }

        public static string GetFrameworkFolder(string dotNetRoot, string frameworkName)
        {
            return Path.Combine(GetSharedFolder(dotNetRoot), frameworkName);
        }

        public static string GetHostFxrFolder(string dotNetRoot)
        {
            return Path.Combine(dotNetRoot, HOST_FXR);
        }

        /// <summary>
        /// The folders in <paramref name="folder"/> named for a version, such as 11.0.1, by version.
        /// </summary>
        public static IDictionary<Version, string> GetVersionFolders(string folder)
        {
            var versionFolders = new Dictionary<Version, string>();
            if (!Directory.Exists(folder))
                return versionFolders;
            foreach (var versionFolder in Directory.EnumerateDirectories(folder))
            {
                if (Version.TryParse(Path.GetFileName(versionFolder), out var version))
                    versionFolders[version] = versionFolder;
            }
            return versionFolders;
        }
    }

    /// <summary>
    /// A shared framework, such as Microsoft.NETCore.App, the version a program was built for, and
    /// the roll forward policy that says which newer versions it runs on, null for the default.
    /// </summary>
    public sealed record DotNetFramework(string Name, Version Version, string RollForward = null)
    {
        public override string ToString()
        {
            return Name + @" " + Version;
        }
    }
}
