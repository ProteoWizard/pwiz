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
using System.Text.Json.Serialization;
using Pwiz.Data.MsData.Readers;

namespace Pwiz.SeeMS;

/// <summary>
/// The user's settings and recent files, kept as JSON in the user's application data folder so they
/// survive a restart on every platform.
/// </summary>
internal sealed class AppSettings
{
    /// <summary>How many recent files the File menu lists.</summary>
    public const int MaxRecentFiles = 8;

    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    /// <summary>The settings this process uses, loaded once at startup.</summary>
    public static AppSettings Current { get; private set; } = new();

    [JsonIgnore]
    private string? FilePath { get; set; }

    public bool TimeInMinutes { get; set; } = true;
    public int DecimalPlaces { get; set; } = 4;
    public string LastBrowseDirectory { get; set; } = string.Empty;

    public bool SimAsSpectra { get; set; }
    public bool SrmAsSpectra { get; set; }
    public bool CombineIonMobilitySpectra { get; set; }
    public bool IgnoreZeroIntensityPoints { get; set; }
    public bool AcceptZeroLengthSpectra { get; set; }

    public bool ShowScanMzLabels { get; set; }
    public bool ShowScanIntensityLabels { get; set; }
    public bool ShowChromatogramTimeLabels { get; set; }
    public bool ShowChromatogramIntensityLabels { get; set; } = true;

    /// <summary>Where the window was last, or null to let the system place it.</summary>
    public double? WindowX { get; set; }
    public double? WindowY { get; set; }
    public double WindowWidth { get; set; } = 1200;
    public double WindowHeight { get; set; } = 800;
    public bool WindowMaximized { get; set; } = true;

    /// <summary>Data sources opened, most recent first, as <see cref="MSDataRunPath"/> strings.</summary>
    public List<string> RecentFiles { get; set; } = new();

    /// <summary>Hidden spectrum list columns, by key.</summary>
    public List<string> HiddenSpectrumColumns { get; set; } = new();

    /// <summary>The reader settings the View menu chooses, for the next file opened.</summary>
    public ReaderConfig CreateReaderConfig(int runIndex) => new()
    {
        SimAsSpectra = SimAsSpectra,
        SrmAsSpectra = SrmAsSpectra,
        CombineIonMobilitySpectra = CombineIonMobilitySpectra,
        IgnoreZeroIntensityPoints = IgnoreZeroIntensityPoints,
        AcceptZeroLengthSpectra = AcceptZeroLengthSpectra,
        AllowMsMsWithoutPrecursor = false,
        RunIndex = runIndex,
    };

    /// <summary>Moves <paramref name="runPath"/> to the top of the recent files.</summary>
    public void AddRecentFile(string runPath)
    {
        RecentFiles.RemoveAll(path => string.Equals(path, runPath, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, runPath);
        if (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
    }

    /// <summary>Reads the settings file; defaults when there is none or it cannot be read.</summary>
    public static AppSettings Load(string path)
    {
        AppSettings settings;
        try
        {
            settings = File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), s_jsonOptions) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            settings = new AppSettings();
        }
        settings.FilePath = path;
        settings.DecimalPlaces = Math.Clamp(settings.DecimalPlaces, 0, 5);
        return settings;
    }

    /// <summary>Loads the user's settings into <see cref="Current"/>.</summary>
    public static void LoadForCurrentUser() => Current = Load(DefaultPath);

    /// <summary>The user's settings file.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ProteoWizard", "SeeMS", "settings.json");

    /// <summary>Writes the settings back; a failure to write loses the change, not the session.</summary>
    public void Save()
    {
        if (FilePath == null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, s_jsonOptions));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Program.Log("Could not save settings: " + e.Message);
        }
    }
}
