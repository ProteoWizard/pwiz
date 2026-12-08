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

namespace pwiz.SkylineTesterAvalonia;

/// <summary>
/// What the window remembers between runs of this program: the user interface the tests ran against
/// and the tests that were checked. Kept in the user's settings folder, apart from SkylineTester's
/// test list, which other tools read.
/// </summary>
internal sealed class TesterSettings
{
    public string? Ui { get; set; }
    public List<string> CheckedTests { get; set; } = new();

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"SkylineTesterAvalonia", @"settings.json");

    /// <summary>The saved settings, or new ones when there are none or they cannot be read.</summary>
    public static TesterSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<TesterSettings>(File.ReadAllText(FilePath)) ?? new TesterSettings();
        }
        catch (Exception)
        {
            // Unreadable settings are no reason not to start
        }
        return new TesterSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
