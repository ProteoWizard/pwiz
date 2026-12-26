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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using pwiz.Common.SystemUtil.Zip;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// The contents of tool-inf/tool.json, which describes an external tool to the versions of
    /// Skyline that read it. Older versions read info.properties and the other .properties files in
    /// tool-inf instead, as does the Tool Store, so a tool with a tool.json still ships those.
    /// File names are relative to the tool-inf folder, except menu item commands, which are relative
    /// to the root of the tool zip as in a .properties file.
    /// </summary>
    public class ToolManifest
    {
        public const string FILE_NAME = "tool.json";

        /// <summary>
        /// The folder of a tool zip that holds tool.json and the other files that describe the tool.
        /// </summary>
        public const string TOOL_INF = "tool-inf";

        /// <summary>
        /// The longest tool.json that is read from a tool zip that has not been downloaded, where
        /// one that claims to be enormous would otherwise be read into memory.
        /// </summary>
        public const int MAX_FILE_LENGTH = 1024 * 1024;

        /// <summary>
        /// The longest directory read from a tool zip that has not been downloaded, for the same
        /// reason: room for tens of thousands of files.
        /// </summary>
        public const int MAX_DIRECTORY_LENGTH = 4 * 1024 * 1024;

        private static readonly JsonSerializerSettings SERIALIZER_SETTINGS = new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy() },
            Converters = { new VersionConverter() },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.Indented
        };

        /// <summary>
        /// Reads a tool.json as installing it would, or returns null for one that is just "null".
        /// A tool author's mistake in it, such as a trailing
        /// comma, a version that is not a version, or no identifier, throws
        /// <see cref="InvalidDataException"/>, which callers treat as bad data rather than as a defect
        /// in Skyline. A menu item without a title or a command is left out, and counted in
        /// <see cref="InvalidMenuItemCount"/>, so that the Tool Store and installation agree on which
        /// items the tool has.
        /// </summary>
        public static ToolManifest Deserialize(string json)
        {
            ToolManifest manifest;
            try
            {
                manifest = JsonConvert.DeserializeObject<ToolManifest>(json, SERIALIZER_SETTINGS);
                if (manifest == null)
                    return null;
                // A null list is the same as an empty one, but a null in a list is a mistake
                manifest.ReportFiles = CheckNoNulls(manifest.ReportFiles, @"reportFiles");
                manifest.AnnotationFiles = CheckNoNulls(manifest.AnnotationFiles, @"annotationFiles");
                manifest.Programs = CheckNoNulls(manifest.Programs, @"programs");
                manifest.MenuItems = CheckNoNulls(manifest.MenuItems, @"menuItems");
                foreach (var program in manifest.Programs)
                    program.Packages = CheckNoNulls(program.Packages, @"packages");
                foreach (var menuItem in manifest.MenuItems)
                {
                    menuItem.Annotations = CheckNoNulls(menuItem.Annotations, @"annotations");
                    if (menuItem.Platforms != null)
                        CheckNoNulls(menuItem.Platforms, @"platforms");
                }
            }
            catch (Exception exception) when (exception is JsonException || exception is ArgumentException ||
                                              exception is FormatException || exception is InvalidCastException ||
                                              exception is OverflowException)
            {
                throw new InvalidDataException(exception.Message, exception);
            }
            // ReSharper disable LocalizableElement
            CheckRequired(manifest.Identifier, "identifier");
            CheckRequired(System.Version.TryParse(manifest.Version, out _) ? manifest.Version : null, "version");
            CheckRequired(manifest.Name?.Text, "name");
            // ReSharper restore LocalizableElement
            var validMenuItems = manifest.MenuItems.Where(item =>
                !string.IsNullOrWhiteSpace(item.Title?.Text) && !string.IsNullOrWhiteSpace(item.Command)).ToList();
            manifest.InvalidMenuItemCount = manifest.MenuItems.Count - validMenuItems.Count;
            manifest.MenuItems = validMenuItems;
            return manifest;
        }

        private static void CheckRequired(string value, string propertyName)
        {
            if (string.IsNullOrEmpty(value))
            {
                throw new InvalidDataException(string.Format(
                    Resources.ToolInstaller_UnpackZipTool_Error__The__0__does_not_contain_a_valid__1__attribute_,
                    FILE_NAME, propertyName));
            }
        }

        private static List<T> CheckNoNulls<T>(List<T> list, string propertyName)
        {
            if (list == null)
                return new List<T>();
            if (list.Contains(default))
                throw new JsonSerializationException($@"""{propertyName}"" contains null");
            return list;
        }

        public string Serialize()
        {
            return JsonConvert.SerializeObject(this, SERIALIZER_SETTINGS);
        }

        /// <summary>
        /// Reads tool-inf/tool.json from a tool zip, or returns null if the tool has none. Reads only
        /// the zip's directory and that one entry, so the zip need not be downloaded.
        /// </summary>
        public static ToolManifest ReadFromZip(PartialZipReader zipReader)
        {
            string entryName = TOOL_INF + @"/" + FILE_NAME;
            zipReader.MaxDirectoryLength ??= MAX_DIRECTORY_LENGTH;
            var entry = zipReader.Entries.FirstOrDefault(e =>
                string.Equals(e.Name.Replace('\\', '/'), entryName, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return null;
            // A StreamReader, so that a byte order mark is skipped as File.ReadAllText skips it on installation
            using var reader = new StreamReader(new MemoryStream(zipReader.ReadEntry(entry, MAX_FILE_LENGTH)), Encoding.UTF8);
            return Deserialize(reader.ReadToEnd());
        }

        public string Identifier { get; set; }
        /// <summary>
        /// The tool's own version, kept as the author wrote it, because info.properties and the Tool
        /// Store have always taken any text here.
        /// </summary>
        public string Version { get; set; }
        public LocalizedText Name { get; set; }
        public LocalizedText Description { get; set; }
        public string Author { get; set; }
        public string Organization { get; set; }
        public string Provider { get; set; }

        /// <summary>
        /// The programming languages the tool is written in, e.g. "C#" or "R".
        /// </summary>
        public string Languages { get; set; }

        /// <summary>
        /// The tool's logo image.
        /// </summary>
        public string Icon { get; set; }

        /// <summary>
        /// The oldest version of Skyline that can install the tool at all. A version of Skyline that
        /// reads tool.json but is older than this refuses the installation.
        /// </summary>
        public Version MinSkylineVersion { get; set; }

        /// <summary>
        /// Report definition files (.skyr, or .sky documents whose reports are used).
        /// </summary>
        public List<string> ReportFiles { get; set; } = new List<string>();

        /// <summary>
        /// Skyline documents (.sky) whose annotation definitions the tool adds to Skyline.
        /// </summary>
        public List<string> AnnotationFiles { get; set; } = new List<string>();

        public List<ToolManifestProgram> Programs { get; set; } = new List<ToolManifestProgram>();
        public List<ToolManifestMenuItem> MenuItems { get; set; } = new List<ToolManifestMenuItem>();

        /// <summary>
        /// The menu items <see cref="Deserialize"/> left out because they have no title or command.
        /// </summary>
        [JsonIgnore]
        public int InvalidMenuItemCount { get; private set; }

        /// <summary>
        /// The version of this Skyline, or the highest possible version when it cannot be read,
        /// since a build that cannot report its version is not older than this code.
        /// </summary>
        public static Version CurrentSkylineVersion =>
            System.Version.TryParse(Install.BareVersion, out var version) ? version : new Version(int.MaxValue, int.MaxValue);

        public bool AppliesTo(Version skylineVersion)
        {
            return MinSkylineVersion == null || MinSkylineVersion <= skylineVersion;
        }

        /// <summary>
        /// The menu items a version of Skyline installs on a platform.
        /// </summary>
        public IEnumerable<ToolManifestMenuItem> GetMenuItems(Version skylineVersion, string platform)
        {
            return MenuItems.Where(item => item.AppliesTo(skylineVersion) && item.RunsOn(platform));
        }

        /// <summary>
        /// False when the tool has menu items, but none for the version of Skyline: installing it
        /// would add nothing to the Tools menu, and an update would take away the items of the
        /// installed version. A tool without menu items adds only reports or annotations.
        /// </summary>
        public bool HasMenuItemsFor(Version skylineVersion)
        {
            return MenuItems.Count == 0 || MenuItems.Any(item => item.AppliesTo(skylineVersion));
        }

        /// <summary>
        /// False when the version of Skyline would install menu items from the tool, but none of them
        /// on this platform. A tool without menu items, which adds only reports or annotations, runs
        /// everywhere.
        /// </summary>
        public bool RunsOn(string platform, Version skylineVersion)
        {
            var menuItems = MenuItems.Where(item => item.AppliesTo(skylineVersion)).ToList();
            return menuItems.Count == 0 || menuItems.Any(item => item.RunsOn(platform));
        }

        /// <summary>
        /// The first version of Skyline after <paramref name="skylineVersion"/> that installs more of
        /// the menu items that run on <paramref name="platform"/>, or null if no later version does.
        /// </summary>
        public Version GetNextMenuItemVersion(Version skylineVersion, string platform)
        {
            return MenuItems.Where(item => item.RunsOn(platform))
                .Select(item => item.MinSkylineVersion)
                .Where(version => version != null && version > skylineVersion).Min();
        }

        /// <summary>
        /// Why a version of Skyline on a platform cannot install the tool, or null if it can.
        /// <paramref name="toolName"/> is what the message calls the tool.
        /// </summary>
        public string GetIncompatibilityMessage(string toolName, Version skylineVersion, string platform)
        {
            if (!AppliesTo(skylineVersion))
            {
                return string.Format(
                    ToolsResources.ToolInstaller_UnpackZipTool_The_tool__0__requires__1__version__2__or_later__This_is_version__3__,
                    toolName, ProgramContext.Name, MinSkylineVersion, skylineVersion);
            }
            if (!HasMenuItemsFor(skylineVersion))
            {
                return string.Format(
                    ToolsResources.ToolManifest_GetIncompatibilityMessage_The_tool__0__has_no_Tools_menu_items_for__1__version__2__,
                    toolName, ProgramContext.Name, skylineVersion);
            }
            if (!RunsOn(platform, skylineVersion))
            {
                return string.Format(ToolsResources.ToolInstaller_UnpackZipTool_The_tool__0__does_not_run_on__1__,
                    toolName, ToolManifestMenuItem.GetPlatformDisplayName(platform));
            }
            return null;
        }
    }

    /// <summary>
    /// One item that installing a tool adds to the Tools menu.
    /// </summary>
    public class ToolManifestMenuItem
    {
        /// <summary>
        /// The menu text. A backslash separates the names of submenus.
        /// </summary>
        public LocalizedText Title { get; set; }
        public string Command { get; set; }
        public string Arguments { get; set; }
        public string InitialDirectory { get; set; }
        public bool OutputToImmediateWindow { get; set; }
        public string InputReport { get; set; }
        public string ArgsCollectorDll { get; set; }
        public string ArgsCollectorType { get; set; }

        /// <summary>
        /// Names of the annotations the tool's input report uses.
        /// </summary>
        public List<string> Annotations { get; set; } = new List<string>();

        /// <summary>
        /// The first version of Skyline that installs this item.
        /// </summary>
        public Version MinSkylineVersion { get; set; }

        /// <summary>
        /// The first version of Skyline that does not install this item, so that a different item,
        /// starting at this version, can replace it.
        /// </summary>
        public Version BeforeSkylineVersion { get; set; }

        public const string PLATFORM_WINDOWS = @"windows";
        public const string PLATFORM_MACOS = @"macos";
        public const string PLATFORM_LINUX = @"linux";

        /// <summary>
        /// The operating systems the item's command runs on: any of "windows", "macos" and "linux".
        /// Left out, the item runs on Windows only, as every tool did before Skyline ran anywhere
        /// else. A tool that runs on several gives each its own menu item where the commands differ.
        /// A .NET command such as "MyTool.exe" with its MyTool.dll beside it runs everywhere, because
        /// Skyline starts the dll with dotnet where there are no exe files.
        /// </summary>
        public List<string> Platforms { get; set; }

        /// <summary>
        /// Shown on the Tools menu only while Shift is held as the menu opens: an item for
        /// developers and testers, such as a way to run the tool without changing anything it
        /// shares with other installations of itself.
        /// </summary>
        public bool Hidden { get; set; }

        public bool AppliesTo(Version skylineVersion)
        {
            return (MinSkylineVersion == null || MinSkylineVersion <= skylineVersion) &&
                   (BeforeSkylineVersion == null || skylineVersion < BeforeSkylineVersion);
        }

        public bool RunsOn(string platform)
        {
            if (Platforms == null || Platforms.Count == 0)
                return platform == PLATFORM_WINDOWS;
            return Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The platform name of the operating system Skyline is running on.
        /// </summary>
        public static string CurrentPlatform
        {
            get
            {
                if (OperatingSystem.IsMacOS())
                    return PLATFORM_MACOS;
                if (OperatingSystem.IsLinux())
                    return PLATFORM_LINUX;
                return PLATFORM_WINDOWS;
            }
        }

        /// <summary>
        /// The name of a platform as the user knows it.
        /// </summary>
        public static string GetPlatformDisplayName(string platform)
        {
            switch (platform)
            {
                case PLATFORM_MACOS:
                    return @"macOS";
                case PLATFORM_LINUX:
                    return @"Linux";
                default:
                    return @"Windows";
            }
        }
    }

    /// <summary>
    /// A program, such as R, that a menu item's command runs through a $(ProgramPath(Name,Version))
    /// macro, and the packages the tool needs installed in it.
    /// </summary>
    public class ToolManifestProgram
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public List<ToolPackage> Packages { get; set; } = new List<ToolPackage>();

        /// <summary>
        /// The script that installs the packages. Defaults to InstallPackages.r for R.
        /// </summary>
        public string InstallScript { get; set; }

        /// <summary>
        /// Installed with the tool even when no installed menu item runs it. Set for the program in
        /// the Command of an info.properties, whose packages Skyline has always installed. A tool.json
        /// program is installed only for a menu item that runs it, so that one for another platform
        /// or version of Skyline asks for nothing.
        /// </summary>
        [JsonIgnore]
        public bool InstallWithTool { get; set; }
    }

    /// <summary>
    /// Text shown to the user, in English and optionally other languages. In JSON it is either a
    /// string, or an object from language names (such as "ja" or "zh-Hans") to text, which must
    /// include "en".
    /// </summary>
    [JsonConverter(typeof(LocalizedTextJsonConverter))]
    public class LocalizedText
    {
        public const string DEFAULT_LANGUAGE = "en";

        public LocalizedText()
        {
            Translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public LocalizedText(string text) : this()
        {
            Text = text;
        }

        /// <summary>
        /// The English text, used for any language without a translation.
        /// </summary>
        public string Text { get; set; }

        /// <summary>
        /// Text in languages other than English, by culture name.
        /// </summary>
        public Dictionary<string, string> Translations { get; set; }

        /// <summary>
        /// The text for a culture, trying the culture and then its parents (e.g. "zh-Hans" then
        /// "zh"), and then a translation for a culture within it, before falling back to English.
        /// Skyline's Chinese is "zh-Hans", so that last step is what finds a translation a tool
        /// author named "zh-CN". A translation named "zh-CHS", as the tutorial folders are, counts
        /// as one for "zh-Hans".
        /// </summary>
        public string GetText(CultureInfo culture)
        {
            if (Translations != null)
            {
                for (var c = culture; c != null && !Equals(c, CultureInfo.InvariantCulture); c = c.Parent)
                {
                    if (Translations.TryGetValue(c.Name, out var translation))
                        return translation;
                    var legacyName = LEGACY_CULTURE_NAMES.FirstOrDefault(pair =>
                        string.Equals(pair.Value, c.Name, StringComparison.OrdinalIgnoreCase)).Key;
                    if (legacyName != null && Translations.TryGetValue(legacyName, out translation))
                        return translation;
                    // Text is the English, so a regional English translation never replaces it
                    if (c.Name == DEFAULT_LANGUAGE)
                        return Text;
                }
                foreach (var translation in Translations)
                {
                    if (IsWithin(translation.Key, culture))
                        return translation.Value;
                }
            }
            return Text;
        }

        /// <summary>
        /// The .NET Framework names for Chinese, and the names Skyline's cultures have now. Where
        /// the legacy names sit among the cultures depends on the globalization data of the
        /// operating system, so they are matched by name rather than by their parents.
        /// </summary>
        private static readonly Dictionary<string, string> LEGACY_CULTURE_NAMES =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { @"zh-CHS", @"zh-Hans" },
                { @"zh-CHT", @"zh-Hant" }
            };

        private static bool IsWithin(string cultureName, CultureInfo culture)
        {
            if (LEGACY_CULTURE_NAMES.ContainsKey(cultureName))
                return false;
            CultureInfo c;
            try
            {
                c = CultureInfo.GetCultureInfo(cultureName);
            }
            catch (CultureNotFoundException)
            {
                return false;
            }
            for (c = c.Parent; !Equals(c, CultureInfo.InvariantCulture); c = c.Parent)
            {
                if (string.Equals(c.Name, culture.Name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public override string ToString()
        {
            return Text;
        }
    }

    public class LocalizedTextJsonConverter : JsonConverter<LocalizedText>
    {
        public override LocalizedText ReadJson(JsonReader reader, Type objectType, LocalizedText existingValue,
            bool hasExistingValue, JsonSerializer serializer)
        {
            var token = JToken.Load(reader);
            if (token.Type == JTokenType.Null)
                return null;
            if (token.Type == JTokenType.String)
                return new LocalizedText((string) token);
            if (token.Type != JTokenType.Object)
            {
                throw new JsonSerializationException(
                    $@"Expected a string or an object of languages to text at {token.Path}");
            }

            var localizedText = new LocalizedText();
            foreach (var property in ((JObject) token).Properties())
            {
                if (property.Value.Type != JTokenType.String)
                {
                    throw new JsonSerializationException(
                        $@"Expected text for ""{property.Name}"" at {property.Value.Path}");
                }
                if (string.Equals(property.Name, LocalizedText.DEFAULT_LANGUAGE, StringComparison.OrdinalIgnoreCase))
                    localizedText.Text = (string) property.Value;
                // A blank translation falls back to English, as it does in the saved tool settings
                else if (!string.IsNullOrWhiteSpace((string) property.Value))
                    localizedText.Translations[property.Name] = (string) property.Value;
            }
            if (localizedText.Text == null)
            {
                throw new JsonSerializationException(
                    $@"Missing ""{LocalizedText.DEFAULT_LANGUAGE}"" text at {token.Path}");
            }
            return localizedText;
        }

        public override void WriteJson(JsonWriter writer, LocalizedText value, JsonSerializer serializer)
        {
            if (value.Translations == null || !value.Translations.Any())
            {
                writer.WriteValue(value.Text);
                return;
            }
            writer.WriteStartObject();
            writer.WritePropertyName(LocalizedText.DEFAULT_LANGUAGE);
            writer.WriteValue(value.Text);
            foreach (var translation in value.Translations)
            {
                writer.WritePropertyName(translation.Key);
                writer.WriteValue(translation.Value);
            }
            writer.WriteEndObject();
        }
    }
}
