/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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

using System.Text.Json;
using Pwiz.Data.MsData;

namespace MSConvertGUI;

/// <summary>
/// Named presets, each a '|'-delimited command line in &lt;name&gt;.cmdline. The extension is not
/// .cfg, to keep them apart from msconvert's own config files. "&lt;format&gt; Defaults" presets load
/// when a file of that format is first added; "Generic Defaults" otherwise.
/// </summary>
internal sealed class PresetStore
{
    public const string GenericDefaults = "Generic Defaults";
    public const string Extension = ".cmdline";

    public PresetStore(string folder)
    {
        Folder = folder;
    }

    /// <summary>The presets of the user's MSConvertGUI settings folder: %APPDATA%\MSConvertGUI on
    /// Windows, ~/.config/MSConvertGUI on Linux.</summary>
    public static PresetStore ForCurrentUser() => new(AppSettings.SettingsFolder);

    public string Folder { get; }

    public IList<string> GetNames()
    {
        if (!Directory.Exists(Folder))
            return new List<string>();
        return Directory.GetFiles(Folder, "*" + Extension)
                        .Select(Path.GetFileNameWithoutExtension)
                        .OfType<string>()
                        .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
    }

    public string GetPath(string name) => Path.Combine(Folder, name + Extension);

    public bool Exists(string name) => File.Exists(GetPath(name));

    public string Read(string name) => File.ReadAllText(GetPath(name));

    public void Write(string name, string commandLine)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(GetPath(name), commandLine);
    }

    /// <summary>The name of the defaults preset for a data format; the generic one when none.</summary>
    public static string DefaultsNameFor(string? dataType)
    {
        return string.IsNullOrEmpty(dataType) ? GenericDefaults : dataType + " Defaults";
    }

    /// <summary>The first token of a preset that this msconvert can no longer write, and why; null when
    /// every token is supported.</summary>
    public static KeyValuePair<string, string>? FindUnsupportedOption(string commandLine)
    {
        foreach (var token in commandLine.Split('|'))
        {
            if (UnsupportedWriteFormats.TryGetReason(token, out var reason))
                return new KeyValuePair<string, string>(token, reason);
        }
        return null;
    }
}

/// <summary>Settings that outlive a session, saved as JSON in the MSConvertGUI settings folder.</summary>
internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    public static string SettingsFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MSConvertGUI");

    private static string SettingsPath => Path.Combine(SettingsFolder, "settings.json");

    public int NumFilesToConvertInParallel { get; set; } = 1;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // A settings file that cannot be read gets replaced by the defaults on the next save.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsFolder);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, s_jsonOptions));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Losing a setting is better than failing the action that changed it.
        }
    }
}
