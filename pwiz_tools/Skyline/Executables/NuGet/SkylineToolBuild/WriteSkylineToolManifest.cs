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
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace pwiz.Skyline.ToolBuild
{
    /// <summary>
    /// Checks a tool's tool-inf\tool.json and writes the tool-inf files that go into the tool zip:
    /// tool.json, with the version and minSkylineVersion filled in when the author left them out,
    /// and info.properties, which the Tool Store on skyline.ms reads when the tool is uploaded.
    /// </summary>
    public class WriteSkylineToolManifest : Task
    {
        private const string TOOL_JSON = @"tool.json";
        private const string INFO_PROPERTIES = @"info.properties";
        private static readonly string[] IMAGE_EXTENSIONS = { @".png", @".jpg", @".jpeg", @".gif" };

        /// <summary>The author's tool-inf\tool.json.</summary>
        [Required]
        public string ManifestFile { get; set; }

        /// <summary>The other files in the author's tool-inf folder.</summary>
        public ITaskItem[] ToolInfFiles { get; set; }

        /// <summary>The folder to write tool.json and info.properties to.</summary>
        [Required]
        public string OutputDirectory { get; set; }

        /// <summary>The project's version, for a tool.json without one.</summary>
        public string Version { get; set; }

        /// <summary>
        /// The version of the ProteoWizard.Skyline.JsonToolClient package the tool uses, if any.
        /// A Skyline older than it may not have the calls the tool makes, so the tool's
        /// minSkylineVersion is this when tool.json has none, and must not be older.
        /// </summary>
        public string JsonToolClientVersion { get; set; }

        /// <summary>The commands of the menu items, relative to the root of the tool zip.</summary>
        [Output]
        public ITaskItem[] Commands { get; set; }

        public override bool Execute()
        {
            string text;
            XElement root;
            try
            {
                text = File.ReadAllText(ManifestFile);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text), XmlDictionaryReaderQuotas.Max);
                root = XElement.Load(reader);
            }
            catch (Exception exception)
            {
                Log.LogError(null, @"SKYTOOL001", null, ManifestFile, 0, 0, 0, 0, @"{0} is not valid JSON: {1}", TOOL_JSON, exception.Message);
                return false;
            }

            var identifier = GetString(root, @"identifier");
            var name = GetText(root.Element(@"name"));
            var version = GetString(root, @"version");
            var minSkylineVersion = GetString(root, @"minSkylineVersion");
            var additions = new List<string>();
            if (version == null && !string.IsNullOrEmpty(Version))
            {
                version = Version;
                additions.Add(JsonProperty(@"version", version));
            }
            if (minSkylineVersion == null && !string.IsNullOrEmpty(JsonToolClientVersion))
            {
                minSkylineVersion = JsonToolClientVersion;
                additions.Add(JsonProperty(@"minSkylineVersion", minSkylineVersion));
            }

            if (string.IsNullOrEmpty(identifier))
                Error(@"SKYTOOL002", @"tool.json has no ""identifier"", such as ""URN:LSID:<organization>:<Tool>""");
            if (string.IsNullOrEmpty(name))
                Error(@"SKYTOOL003", @"tool.json has no ""name""");
            if (!System.Version.TryParse(version ?? string.Empty, out _))
                Error(@"SKYTOOL004", @"tool.json ""version"" ""{0}"" is not a version such as 1.0.0", version);
            CheckMinSkylineVersion(minSkylineVersion);
            Commands = CheckMenuItems(root.Element(@"menuItems"));
            CheckLogo(GetString(root, @"icon"));
            if (Log.HasLoggedErrors)
                return false;

            Directory.CreateDirectory(OutputDirectory);
            WriteIfDifferent(Path.Combine(OutputDirectory, TOOL_JSON), AddProperties(text, additions));
            WriteIfDifferent(Path.Combine(OutputDirectory, INFO_PROPERTIES), GetInfoProperties(root, name, version, identifier));
            return true;
        }

        private void CheckMinSkylineVersion(string minSkylineVersion)
        {
            if (minSkylineVersion == null)
                return;
            if (!System.Version.TryParse(minSkylineVersion, out var minVersion))
            {
                Error(@"SKYTOOL005", @"tool.json ""minSkylineVersion"" ""{0}"" is not a Skyline version such as 26.1.2.345", minSkylineVersion);
                return;
            }
            if (System.Version.TryParse(JsonToolClientVersion ?? string.Empty, out var clientVersion) && minVersion < clientVersion)
            {
                Error(@"SKYTOOL006",
                    @"tool.json ""minSkylineVersion"" {0} is older than the ProteoWizard.Skyline.JsonToolClient package, {1}, so an older Skyline could install a tool that makes calls it does not have. Remove ""minSkylineVersion"" to use the package's version.",
                    minSkylineVersion, JsonToolClientVersion);
            }
        }

        private ITaskItem[] CheckMenuItems(XElement menuItems)
        {
            var commands = new List<ITaskItem>();
            var items = menuItems?.Elements().ToList() ?? new List<XElement>();
            foreach (var menuItem in items)
            {
                var title = GetText(menuItem.Element(@"title"));
                var command = GetString(menuItem, @"command");
                if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(command))
                {
                    Error(@"SKYTOOL007", @"A menu item in tool.json has no ""title"" or no ""command"", and Skyline would leave it out");
                    continue;
                }
                // $(ProgramPath(...)) runs a program Skyline installs, such as R or Python, and a
                // web address opens in the browser
                if (!command.StartsWith(@"$(") && !IsWebAddress(command))
                {
                    var item = new TaskItem(command.Replace('\\', Path.DirectorySeparatorChar));
                    item.SetMetadata(@"Title", title);
                    commands.Add(item);
                }
            }
            return commands.ToArray();
        }

        private static bool IsWebAddress(string command)
        {
            return command.StartsWith(@"http://", StringComparison.OrdinalIgnoreCase) ||
                   command.StartsWith(@"https://", StringComparison.OrdinalIgnoreCase);
        }

        private void CheckLogo(string icon)
        {
            // Only an image beside tool.json can be the logo; those in subfolders, such as
            // pictures for documentation, are not
            var images = (ToolInfFiles ?? new ITaskItem[0])
                .Where(file => string.IsNullOrEmpty(file.GetMetadata(@"RecursiveDir")))
                .Select(file => Path.GetFileName(file.ItemSpec))
                .Where(fileName => IMAGE_EXTENSIONS.Contains(Path.GetExtension(fileName).ToLowerInvariant()))
                .ToList();
            if (images.Count > 1)
            {
                Error(@"SKYTOOL008", @"tool-inf holds {0} images ({1}). The Tool Store takes the tool's logo from the one image in tool-inf.",
                    images.Count, string.Join(@", ", images));
            }
            else if (icon != null && !images.Contains(icon, StringComparer.OrdinalIgnoreCase))
            {
                Error(@"SKYTOOL009", @"tool.json ""icon"" ""{0}"" is not an image in tool-inf", icon);
            }
            else if (images.Count == 0)
            {
                Log.LogWarning(null, @"SKYTOOL010", null, ManifestFile, 0, 0, 0, 0,
                    @"tool-inf has no logo image, so the Tool Store and Skyline show the default tool logo. Add one .png, .jpg or .gif to tool-inf.");
            }
        }

        /// <summary>
        /// The author's tool.json with <paramref name="additions"/> inserted at the start of the
        /// top-level object, so that everything the author wrote stays as written.
        /// </summary>
        private static string AddProperties(string text, IList<string> additions)
        {
            if (additions.Count == 0)
                return text;
            int brace = text.IndexOf('{');
            var inserted = new StringBuilder();
            foreach (var addition in additions)
                inserted.Append(Environment.NewLine).Append(@"  ").Append(addition).Append(',');
            return text.Substring(0, brace + 1) + inserted + text.Substring(brace + 1);
        }

        private static string GetInfoProperties(XElement root, string name, string version, string identifier)
        {
            var lines = new List<string>
            {
                @"# Written from tool.json by ProteoWizard.Skyline.ToolBuild for the Tool Store on skyline.ms.",
                @"# Skyline installs the tool from tool.json.",
                PropertiesLine(@"Name", name),
                PropertiesLine(@"Version", version),
                PropertiesLine(@"Identifier", identifier),
            };
            foreach (var key in new[] { @"Author", @"Organization", @"Provider", @"Languages" })
            {
                var value = GetString(root, key.ToLowerInvariant());
                if (!string.IsNullOrEmpty(value))
                    lines.Add(PropertiesLine(key, value));
            }
            var description = GetText(root.Element(@"description"));
            if (!string.IsNullOrEmpty(description))
                lines.Add(PropertiesLine(@"Description", description));
            return string.Join(Environment.NewLine, lines) + Environment.NewLine;
        }

        private static string PropertiesLine(string key, string value)
        {
            // A .properties value is one line; \n keeps a description's paragraph breaks
            return key + @" = " + value.Replace(@"\", @"\\").Replace("\r\n", @"\n").Replace("\n", @"\n");
        }

        private static string JsonProperty(string name, string value)
        {
            return @"""" + name + @""": """ + value.Replace(@"\", @"\\").Replace(@"""", @"\""") + @"""";
        }

        /// <summary>
        /// The text of a localized value: the string itself, or the "en" text of an object from
        /// language names to text.
        /// </summary>
        private static string GetText(XElement element)
        {
            if (element == null)
                return null;
            if ((string)element.Attribute(@"type") == @"object")
                return GetString(element, @"en");
            return element.Value;
        }

        private static string GetString(XElement parent, string name)
        {
            var element = parent.Element(name);
            return element == null || (string)element.Attribute(@"type") == @"null" ? null : element.Value;
        }

        private void Error(string code, string message, params object[] args)
        {
            Log.LogError(null, code, null, ManifestFile, 0, 0, 0, 0, message, args);
        }

        private static void WriteIfDifferent(string path, string text)
        {
            // Leaves the file's time alone when nothing changed, so the copy to the output is skipped
            if (File.Exists(path) && File.ReadAllText(path) == text)
                return;
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }
}
