/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.7) <noreply .at. anthropic.com>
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
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SkylineMcpServer;

/// <summary>
/// Describes one installed Skyline release detected on this machine.
/// Mirrors the discovery logic in
/// pwiz_tools/Skyline/Executables/SharedBatch/SharedBatch/SkylineInstallations.cs
/// without taking a project reference, since the MCP server is intentionally
/// standalone. Returns POCOs the LLM (and tests) can reason about, rather
/// than writing Settings.Default side-effects.
/// </summary>
public class SkylineInstallation
{
    public const string SKYLINE = "Skyline";
    public const string SKYLINE_DAILY = "Skyline-daily";

    public const string SCOPE_CLICK_ONCE = "user_clickonce";
    public const string SCOPE_ADMIN = "system_admin";
    public const string SCOPE_USER = "user_installer";

    /// <summary>
    /// Display name, currently the same as <see cref="Release"/>.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Canonical release identifier: <see cref="SKYLINE"/> or
    /// <see cref="SKYLINE_DAILY"/>.
    /// </summary>
    public string Release { get; set; }

    /// <summary>
    /// Version string: FileVersionInfo.ProductVersion of the GUI exe. For a
    /// ClickOnce install that is the newest copy in the ClickOnce application
    /// store; when none is found there, the version in the deployment URL
    /// inside the .appref-ms, otherwise "ClickOnce (auto-update)".
    /// </summary>
    public string Version { get; set; }

    /// <summary>
    /// <see cref="SCOPE_ADMIN"/> for installs for everyone (under
    /// %ProgramFiles%, or registered for the machine),
    /// <see cref="SCOPE_USER"/> for an installer's "for me" install,
    /// <see cref="SCOPE_CLICK_ONCE"/> for per-user ClickOnce installs.
    /// </summary>
    public string InstallScope { get; set; }

    /// <summary>
    /// Path to launch the GUI. For admin installs this is Skyline.exe /
    /// Skyline-daily.exe directly. For ClickOnce this is the .appref-ms
    /// shortcut, which must be launched via Process.Start with
    /// UseShellExecute=true.
    /// </summary>
    public string GuiPath { get; set; }

    /// <summary>
    /// Path to SkylineCmd.exe for admin installs, or null for ClickOnce
    /// installs (SkylineCmd.exe is not part of the ClickOnce payload).
    /// SkylineCmd.exe uses its own user.config separate from the GUI;
    /// the tool description explains how --save-settings populates it.
    /// </summary>
    public string CliPath { get; set; }

    /// <summary>
    /// Path to the bundled SkylineRunner.exe / SkylineDailyRunner.exe shim
    /// for ClickOnce installs, or null for admin installs. The shim
    /// launches the user's GUI Skyline in headless CMD mode so it runs
    /// in the same user.config as the GUI (custom reports etc. visible).
    /// </summary>
    public string RunnerPath { get; set; }

    /// <summary>
    /// Enumerate all detected Skyline installs: those an installer
    /// registered in Programs and Features, for everyone or for this user,
    /// those under %ProgramFiles%, and ClickOnce installs from the Programs
    /// folder. When more than one is present for the same release, all are
    /// returned and the caller chooses.
    /// </summary>
    public static List<SkylineInstallation> FindAll()
    {
        var results = new List<SkylineInstallation>();
        if (OperatingSystem.IsWindows())
            results.AddRange(FindRegistered());
        // The same folder is not listed twice
        var folders = new HashSet<string>(results.Select(install => Path.GetDirectoryName(install.CliPath)),
            StringComparer.OrdinalIgnoreCase);
        results.AddRange(FindAdministrative().Where(install => !folders.Contains(Path.GetDirectoryName(install.CliPath))));
        results.AddRange(FindClickOnce());
        return results;
    }

    // SharedBatch constants kept identical so future maintainers can grep
    // both implementations together.
    private const string SKYLINE_EXE = "Skyline.exe";
    private const string SKYLINE_DAILY_EXE = "Skyline-daily.exe";
    private const string SKYLINE_CMD_EXE = "SkylineCmd.exe";
    private const string SKYLINE_RUNNER_EXE = "SkylineRunner.exe";
    private const string SKYLINE_DAILY_RUNNER_EXE = "SkylineDailyRunner.exe";
    private const string APPREF_EXT = ".appref-ms";
    private const string MACCOSS_LAB_FOLDER = "MacCoss Lab, UW";

    private const string UNINSTALL_KEY_PATH = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string INSTALL_LOCATION = "InstallLocation";

    /// <summary>
    /// Installs the Skyline installer registered in Programs and Features. An
    /// install "for me" goes where the user chose, by default under
    /// %LOCALAPPDATA%\Programs, and is registered under HKEY_CURRENT_USER, so
    /// the registry is the only place that says where it is. Mirrors
    /// pwiz_tools/Skyline/UtilUI/RegisteredInstallations.cs.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<SkylineInstallation> FindRegistered()
    {
        var results = new List<SkylineInstallation>();
        var foldersSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, scope) in new[]
                 {
                     (RegistryHive.CurrentUser, SCOPE_USER),
                     (RegistryHive.LocalMachine, SCOPE_ADMIN)
                 })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstallKey = baseKey.OpenSubKey(UNINSTALL_KEY_PATH);
                    if (uninstallKey == null)
                        continue;
                    foreach (string name in uninstallKey.GetSubKeyNames())
                    {
                        using var entryKey = uninstallKey.OpenSubKey(name);
                        string folder = (entryKey?.GetValue(INSTALL_LOCATION) as string)?.Trim().Trim('"')
                            .TrimEnd(Path.DirectorySeparatorChar);
                        if (string.IsNullOrEmpty(folder) || !foldersSeen.Add(folder))
                            continue;
                        var install = FromInstallFolder(folder, scope);
                        if (install != null)
                            results.Add(install);
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException ||
                                           ex is IOException)
                {
                    // A hive or view this process cannot read lists nothing
                }
            }
        }
        return results;
    }

    /// <summary>
    /// The install in a folder, or null if the folder does not hold one. The
    /// folder is a Skyline install when it has the GUI exe of one of the
    /// releases and SkylineCmd.exe.
    /// </summary>
    private static SkylineInstallation FromInstallFolder(string folder, string scope)
    {
        foreach (var (release, guiExe) in new[]
                 {
                     (SKYLINE, SKYLINE_EXE),
                     (SKYLINE_DAILY, SKYLINE_DAILY_EXE)
                 })
        {
            string guiPath = Path.Combine(folder, guiExe);
            string cliPath = Path.Combine(folder, SKYLINE_CMD_EXE);
            if (!File.Exists(guiPath) || !File.Exists(cliPath))
                continue;
            return new SkylineInstallation
            {
                Name = release,
                Release = release,
                Version = TryGetFileVersion(guiPath),
                InstallScope = scope,
                GuiPath = guiPath,
                CliPath = cliPath,
                RunnerPath = null
            };
        }
        return null;
    }

    private static IEnumerable<SkylineInstallation> FindAdministrative()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var (release, guiExe) in new[]
                 {
                     (SKYLINE, SKYLINE_EXE),
                     (SKYLINE_DAILY, SKYLINE_DAILY_EXE)
                 })
        {
            string installDir = Path.Combine(programFiles, release);
            string guiPath = Path.Combine(installDir, guiExe);
            string cliPath = Path.Combine(installDir, SKYLINE_CMD_EXE);
            if (!Directory.Exists(installDir) || !File.Exists(cliPath))
                continue;
            yield return new SkylineInstallation
            {
                Name = release,
                Release = release,
                Version = TryGetFileVersion(File.Exists(guiPath) ? guiPath : cliPath),
                InstallScope = SCOPE_ADMIN,
                GuiPath = File.Exists(guiPath) ? guiPath : null,
                CliPath = cliPath,
                RunnerPath = null
            };
        }
    }

    private static IEnumerable<SkylineInstallation> FindClickOnce()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (var (release, runnerExe) in new[]
                 {
                     (SKYLINE, SKYLINE_RUNNER_EXE),
                     (SKYLINE_DAILY, SKYLINE_DAILY_RUNNER_EXE)
                 })
        {
            string shortcutPath = FindClickOnceShortcut(release);
            if (shortcutPath == null)
                continue;
            string exePath = FindClickOnceExe(release + ".exe");
            // The runner shim is bundled with the MCP server via Content Include,
            // so it sits next to this assembly. We do not File.Exists-check here:
            // if the shim is missing the MCP server itself is broken (packaging
            // bug), and a shell invocation will surface that loudly. Returning the
            // expected path keeps the row invariant that every install has exactly
            // one of CliPath / RunnerPath populated.
            string runnerPath = Path.Combine(baseDir, runnerExe);
            yield return new SkylineInstallation
            {
                Name = release,
                Release = release,
                Version = exePath != null ? TryGetFileVersion(exePath) : TryParseClickOnceVersion(shortcutPath),
                InstallScope = SCOPE_CLICK_ONCE,
                GuiPath = shortcutPath,
                CliPath = null,
                RunnerPath = runnerPath
            };
        }
    }

    private static string FindClickOnceShortcut(string release)
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        string shortcutName = release + APPREF_EXT;
        foreach (string candidate in new[]
                 {
                     Path.Combine(programs, MACCOSS_LAB_FOLDER, shortcutName),
                     Path.Combine(programs, release, shortcutName)
                 })
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// The newest copy of a ClickOnce application's executable in the ClickOnce
    /// application store, %LOCALAPPDATA%\Apps\2.0\[x]\[y]\[application], or
    /// null. The store keeps the version before an update too, so the highest
    /// file version is the installed one. Used for the version only: a
    /// ClickOnce application is started through its shortcut.
    /// </summary>
    private static string FindClickOnceExe(string exeName)
    {
        string newestExe = null;
        Version newestVersion = null;
        string store = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Apps", "2.0");
        try
        {
            if (!Directory.Exists(store))
                return null;
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
            foreach (string exePath in Directory.EnumerateFiles(store, exeName, options))
            {
                if (!System.Version.TryParse(FileVersionInfo.GetVersionInfo(exePath).FileVersion, out var version))
                    continue;
                if (newestVersion == null || version > newestVersion)
                {
                    newestVersion = version;
                    newestExe = exePath;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // Whatever was found before the store could not be read further
        }
        return newestExe;
    }

    private static string TryGetFileVersion(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            return info.ProductVersion ?? info.FileVersion ?? "unknown";
        }
        catch
        {
            return "unknown";
        }
    }

    // ClickOnce .appref-ms is UTF-8 text containing a deployment URL that
    // usually carries the version (e.g. ".../skyline-23.1.0.380/...").
    // Some files have a UTF-16 BOM; ReadAllText auto-detects. Parsing this
    // is best-effort: if the version isn't in the URL, return a label that
    // makes it clear the install auto-updates.
    private static readonly Regex VERSION_IN_URL = new(@"(\d+\.\d+\.\d+\.\d+)", RegexOptions.Compiled);

    private static string TryParseClickOnceVersion(string apprefPath)
    {
        try
        {
            string contents = File.ReadAllText(apprefPath);
            var match = VERSION_IN_URL.Match(contents);
            if (match.Success)
                return match.Groups[1].Value;
        }
        catch
        {
            // Fall through to the generic label
        }
        return "ClickOnce (auto-update)";
    }
}
