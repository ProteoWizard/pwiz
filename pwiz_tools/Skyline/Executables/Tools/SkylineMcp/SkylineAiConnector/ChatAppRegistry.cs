/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 4.6) <noreply .at. anthropic.com>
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
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkylineAiConnector
{
    /// <summary>
    /// Detects chat app installations and registers/unregisters the Skyline
    /// MCP server in each app's configuration.
    /// - Claude Desktop: direct JSON edit of claude_desktop_config.json
    /// - Claude Code (the CLI and the Code tab in Claude Desktop): user scope in ~/.claude.json,
    ///   through the `claude` CLI when it is installed, else a direct JSON edit
    /// - Gemini CLI: direct JSON edit of ~/.gemini/settings.json
    /// - VS Code (Copilot): direct JSON edit of Code/User/mcp.json in the user config folder
    ///   (%APPDATA% on Windows, ~/Library/Application Support on macOS, ~/.config on Linux)
    /// - Cursor: direct JSON edit of ~/.cursor/mcp.json
    /// - Codex: delegates to the `codex` CLI to edit ~/.codex/config.toml, which it reads directly
    /// </summary>
    public static class ChatAppRegistry
    {
        private const string MCP_SERVER_NAME = "skyline";
        private const string MCP_SERVERS_KEY = "mcpServers";
        private const string SERVERS_KEY = "servers"; // VS Code uses a different key
        private const string CLAUDE_PROCESS_NAME = "claude";
        private const string MAC_CLAUDE_DESKTOP_PROCESS_NAME = "Claude";
        private const string MAC_CLAUDE_DESKTOP_APP = "/Applications/Claude.app";
        private const string WINDOWS_APPS_PATH_MARKER = @"\WindowsApps\";
        private const string INSTALLER_PATH_MARKER = @"\" + CLAUDE_INSTALLER_FOLDER + @"\";

        private static readonly JsonSerializerOptions WRITE_OPTIONS = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        /// <summary>
        /// How much of a group of chat apps the server is registered with. Not a check box state, because
        /// both the Windows Forms and the Avalonia windows show it.
        /// </summary>
        public enum Registration { None, Partial, Full }

        // -- Claude (Claude Desktop and Claude Code as one choice) --

        /// <summary>
        /// True if any Claude app is installed: Claude Desktop or Claude Code. They are one choice
        /// for the user, because Claude Desktop's Code tab is Claude Code and reads Claude Code's
        /// configuration, while its chat reads Claude Desktop's.
        /// </summary>
        public static bool IsClaudeInstalled()
        {
            return IsClaudeDesktopInstalled() || IsClaudeCodeInstalled();
        }

        /// <summary>
        /// How much of Claude the server is registered with: every Claude app that is installed
        /// (Full), none (None), or some of them (Partial). Someone who registered with an earlier
        /// connector is in the last state when its Claude Desktop entry is in a folder current
        /// builds do not read.
        /// </summary>
        public static Registration GetClaudeRegistration()
        {
            var registered = new List<bool>();
            if (IsClaudeDesktopInstalled())
                registered.Add(IsRegisteredInClaudeDesktop());
            if (IsClaudeCodeInstalled())
                registered.Add(IsRegisteredInClaudeCode());
            if (!registered.Contains(true))
                return Registration.None;
            return registered.Contains(false) ? Registration.Partial : Registration.Full;
        }

        public static void AddToClaude()
        {
            if (IsClaudeDesktopInstalled())
                AddToClaudeDesktop();
            if (IsClaudeCodeInstalled())
                AddToClaudeCode();
        }

        public static void RemoveFromClaude()
        {
            if (IsClaudeDesktopInstalled())
                RemoveFromClaudeDesktop();
            if (IsClaudeCodeInstalled() && IsRegisteredInClaudeCode())
                RemoveFromClaudeCode();
        }

        // -- Claude Desktop --

        private const string CLAUDE_DESKTOP_CONFIG = "claude_desktop_config.json";
        private const string CLAUDE_DATA_FOLDER = "Claude";
        private const string CLAUDE_DATA_ROOT_FOLDER = "Claude-Data";
        private const string CLAUDE_STORE_PACKAGE_PREFIX = "Claude_";
        private const string CLAUDE_INSTALLER_FOLDER = "AnthropicClaude";

        /// <summary>
        /// The config files to keep the Skyline entry in, the one Claude Desktop most likely reads
        /// first. A Windows Store install can virtualize its app data into its package folder, where
        /// that copy shadows %APPDATA%\Claude, so every existing copy is written. Current Claude
        /// Desktop builds do not create the file until a local MCP server is added; when there is
        /// none, it goes in every data folder the installed app already has, since which of them
        /// the installed build reads is not known.
        /// </summary>
        private static string[] ClaudeDesktopConfigPaths
        {
            get
            {
                var dataFolders = GetClaudeDesktopDataFolders();
                // A Claude-Data folder gets the entry even before it holds a config file. Otherwise
                // a file an earlier connector left in a folder current builds do not read would be
                // the only one written, and would count as the registration.
                var currentFolders = GetCurrentClaudeDesktopDataFolders();
                var existingFiles = dataFolders
                    .Where(folder => currentFolders.Contains(folder) || File.Exists(Path.Combine(folder, CLAUDE_DESKTOP_CONFIG)))
                    .Select(folder => Path.Combine(folder, CLAUDE_DESKTOP_CONFIG)).ToArray();
                if (existingFiles.Length > 0)
                    return existingFiles;
                var existingFolders = dataFolders.Where(Directory.Exists).ToArray();
                if (existingFolders.Length == 0)
                    existingFolders = new[] { dataFolders.Last() };
                return existingFolders.Select(folder => Path.Combine(folder, CLAUDE_DESKTOP_CONFIG)).ToArray();
            }
        }

        /// <summary>
        /// True if Claude Desktop is installed. Checks for the app's data folder, its Windows Store
        /// package, or the folder of the standalone installer - not for the config file, which
        /// current Claude Desktop builds no longer create on their own.
        /// </summary>
        public static bool IsClaudeDesktopInstalled()
        {
            if (GetClaudeDesktopDataFolders().Any(Directory.Exists))
                return true;
            if (GetClaudeStorePackageDirectories().Length > 0)
                return true;
            if (McpServerDeployer.IsMacOS)
                return Directory.Exists(MAC_CLAUDE_DESKTOP_APP);
            return McpServerDeployer.IsWindows && Directory.Exists(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                CLAUDE_INSTALLER_FOLDER));
        }

        public static bool IsRegisteredInClaudeDesktop()
        {
            return IsRegisteredInJsonConfig(ClaudeDesktopConfigPaths[0], MCP_SERVERS_KEY);
        }

        public static void AddToClaudeDesktop()
        {
            foreach (string configPath in ClaudeDesktopConfigPaths)
                AddToJsonConfig(configPath, MCP_SERVERS_KEY, BuildServerEntry());
        }

        public static void RemoveFromClaudeDesktop()
        {
            // Nothing to remove without a config file, and writing one here would create the
            // data folder that makes Claude Desktop look installed.
            foreach (string configPath in ClaudeDesktopConfigPaths.Where(File.Exists))
                RemoveFromJsonConfig(configPath, MCP_SERVERS_KEY);
        }

        /// <summary>
        /// True if any Claude Desktop processes (Windows Store app or standalone installer) are
        /// running. Distinguished from Claude Code by the install path.
        /// </summary>
        public static bool IsClaudeDesktopRunning()
        {
            var processes = GetClaudeDesktopProcesses();
            foreach (var p in processes)
                p.Dispose();
            return processes.Length > 0;
        }

        /// <summary>
        /// Kill all running Claude Desktop processes so that the config file
        /// can be safely written without being overwritten on app exit.
        /// </summary>
        public static void StopClaudeDesktop()
        {
            foreach (var process in GetClaudeDesktopProcesses())
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill();
                }
                catch
                {
                    // Best effort - process may have exited between check and kill
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        // -- Claude Code --

        private static string ClaudeCodeConfigPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".claude.json");
            }
        }

        /// <summary>
        /// True if Claude Code runs for this user: the claude command line program, or the Code tab
        /// in Claude Desktop, which runs Claude Code without putting claude on PATH. Both create
        /// ~/.claude.json and read the MCP servers registered in it, and neither reads the ones in
        /// claude_desktop_config.json, which only Claude Desktop's chat uses.
        /// </summary>
        public static bool IsClaudeCodeInstalled()
        {
            return File.Exists(ClaudeCodeConfigPath) || FindClaudeCli() != null;
        }

        public static bool IsRegisteredInClaudeCode()
        {
            // User-scope MCPs are at the top-level mcpServers key in ~/.claude.json
            return IsRegisteredInJsonConfig(ClaudeCodeConfigPath, MCP_SERVERS_KEY);
        }

        /// <summary>
        /// Registers the server with user scope. Through the claude command when it is installed,
        /// since Claude Code rewrites ~/.claude.json while it runs and the command changes the file
        /// the way Claude Code does; otherwise, as with only Claude Desktop installed, by adding the
        /// entry the command would write.
        /// </summary>
        public static void AddToClaudeCode()
        {
            string claudeCli = FindClaudeCli();
            if (claudeCli != null)
            {
                // The command refuses to add a server that is already there ("already exists in
                // user config"), as it is when only Claude Desktop's registration was missing. An
                // entry that already runs the deployed server is left as it is; only one that
                // points elsewhere is replaced, since a failed add after the remove would lose it.
                if (HasJsonEntry(ClaudeCodeConfigPath, root => IsEntryForServer(root[MCP_SERVERS_KEY]?[MCP_SERVER_NAME])))
                    return;
                if (IsRegisteredInClaudeCode())
                    RunClaudeCli(claudeCli, $@"mcp remove -s user {MCP_SERVER_NAME}");
                // Quoted so a user profile path with a space stays one argument
                RunClaudeCli(claudeCli, $@"mcp add -s user {MCP_SERVER_NAME} -- " +
                                        string.Join(" ", GetServerCommandLine().Select(QuoteArgument)));
                return;
            }
            AddToJsonConfig(ClaudeCodeConfigPath, MCP_SERVERS_KEY, BuildStdioServerEntry(), false);
        }

        public static void RemoveFromClaudeCode()
        {
            string claudeCli = FindClaudeCli();
            if (claudeCli != null)
            {
                RunClaudeCli(claudeCli, $@"mcp remove -s user {MCP_SERVER_NAME}");
                return;
            }
            RemoveFromJsonConfig(ClaudeCodeConfigPath, MCP_SERVERS_KEY, false);
        }

        // -- Gemini CLI --

        private static string GeminiCliConfigPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".gemini", "settings.json");
            }
        }

        public static bool IsGeminiCliInstalled()
        {
            if (!McpServerDeployer.IsWindows)
                return FindOnPath("gemini") != null;
            // Check for gemini.cmd in npm global bin
            string npmGemini = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "npm", "gemini.cmd");
            return File.Exists(npmGemini);
        }

        public static bool IsRegisteredInGeminiCli()
        {
            return IsRegisteredInJsonConfig(GeminiCliConfigPath, MCP_SERVERS_KEY);
        }

        public static void AddToGeminiCli()
        {
            AddToJsonConfig(GeminiCliConfigPath, MCP_SERVERS_KEY, BuildServerEntry());
        }

        public static void RemoveFromGeminiCli()
        {
            RemoveFromJsonConfig(GeminiCliConfigPath, MCP_SERVERS_KEY);
        }

        // -- Antigravity --

        private static string AntigravityConfigPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".gemini", "config", "mcp_config.json");
            }
        }

        public static bool IsAntigravityInstalled()
        {
            string antigravityDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".gemini", "antigravity");
            return Directory.Exists(antigravityDir) || File.Exists(AntigravityConfigPath);
        }

        public static bool IsRegisteredInAntigravity()
        {
            return IsRegisteredInJsonConfig(AntigravityConfigPath, MCP_SERVERS_KEY);
        }

        public static void AddToAntigravity()
        {
            AddToJsonConfig(AntigravityConfigPath, MCP_SERVERS_KEY, BuildServerEntry());
        }

        public static void RemoveFromAntigravity()
        {
            RemoveFromJsonConfig(AntigravityConfigPath, MCP_SERVERS_KEY);
        }

        // -- VS Code (GitHub Copilot) --

        private static string VSCodeConfigPath
        {
            get
            {
                return Path.Combine(UserConfigFolder, "Code", "User", "mcp.json");
            }
        }

        public static bool IsVSCodeInstalled()
        {
            if (McpServerDeployer.IsMacOS)
                return Directory.Exists("/Applications/Visual Studio Code.app");
            if (!McpServerDeployer.IsWindows)
                return FindOnPath("code") != null;
            string vscodePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Microsoft VS Code", "Code.exe");
            return File.Exists(vscodePath);
        }

        public static bool IsRegisteredInVSCode()
        {
            return IsRegisteredInJsonConfig(VSCodeConfigPath, SERVERS_KEY);
        }

        public static void AddToVSCode()
        {
            // VS Code requires "type": "stdio" in the server entry
            AddToJsonConfig(VSCodeConfigPath, SERVERS_KEY, BuildStdioServerEntry());
        }

        public static void RemoveFromVSCode()
        {
            RemoveFromJsonConfig(VSCodeConfigPath, SERVERS_KEY);
        }

        // -- Cursor --

        private static string CursorConfigPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".cursor", "mcp.json");
            }
        }

        public static bool IsCursorInstalled()
        {
            if (McpServerDeployer.IsMacOS)
                return Directory.Exists("/Applications/Cursor.app");
            if (!McpServerDeployer.IsWindows)
                return FindOnPath("cursor") != null;
            string cursorPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "cursor", "Cursor.exe");
            return File.Exists(cursorPath);
        }

        public static bool IsRegisteredInCursor()
        {
            return IsRegisteredInJsonConfig(CursorConfigPath, MCP_SERVERS_KEY);
        }

        public static void AddToCursor()
        {
            AddToJsonConfig(CursorConfigPath, MCP_SERVERS_KEY, BuildServerEntry());
        }

        public static void RemoveFromCursor()
        {
            RemoveFromJsonConfig(CursorConfigPath, MCP_SERVERS_KEY);
        }

        // -- Codex --

        private const string CODEX_SERVER_TABLE = "[mcp_servers." + MCP_SERVER_NAME + "]";

        private static string CodexHome
        {
            get
            {
                string codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (!string.IsNullOrEmpty(codexHome))
                    return codexHome;
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".codex");
            }
        }

        public static bool IsCodexInstalled()
        {
            // Every Codex front end (CLI, desktop app, IDE extension) creates this folder on first run
            return Directory.Exists(CodexHome);
        }

        /// <summary>
        /// Read from config.toml rather than through `codex mcp list`, which loads auth and
        /// cloud configuration and can refresh tokens over the network.
        /// </summary>
        public static bool IsRegisteredInCodex()
        {
            string configPath = Path.Combine(CodexHome, "config.toml");
            try
            {
                if (!File.Exists(configPath))
                    return false;
                foreach (string line in File.ReadLines(configPath))
                {
                    if (line.Trim() == CODEX_SERVER_TABLE)
                        return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static void AddToCodex()
        {
            RunCodexCli(new[] { "mcp", "add", MCP_SERVER_NAME, "--" }.Concat(GetServerCommandLine()).ToArray());
        }

        public static void RemoveFromCodex()
        {
            RunCodexCli("mcp", "remove", MCP_SERVER_NAME);
        }

        /// <summary>
        /// Find the codex CLI the user runs from a terminal first, falling back to the copy
        /// bundled with the desktop app.
        /// </summary>
        private static string FindCodexExe()
        {
            if (!McpServerDeployer.IsWindows)
                return FindOnPath("codex");
            foreach (string directory in GetPathFolders())
            {
                string exePath = Path.Combine(directory, "codex.exe");
                if (File.Exists(exePath))
                    return exePath;
                // npm, whatever its prefix, puts a codex.cmd shim beside its node_modules. Launch the
                // native binary directly to avoid cmd.exe argument quoting.
                if (File.Exists(Path.Combine(directory, "codex.cmd")))
                {
                    string npmExe = FindNpmCodexExe(Path.Combine(directory, "node_modules", "@openai"));
                    if (npmExe != null)
                        return npmExe;
                }
            }

            // The desktop app bundles a CLI in a versioned directory that is not on PATH.
            string newestExe = null;
            foreach (string directory in GetDirectoriesSafe(Path.Combine(
                         Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "OpenAI", "Codex", "bin"), "*"))
            {
                string exePath = Path.Combine(directory, "codex.exe");
                if (File.Exists(exePath) && (newestExe == null || File.GetLastWriteTimeUtc(exePath) > File.GetLastWriteTimeUtc(newestExe)))
                    newestExe = exePath;
            }
            return newestExe;
        }

        /// <summary>
        /// The npm package ships a native codex.exe per platform under vendor\&lt;target triple&gt;,
        /// either in @openai/codex itself or in a platform package such as @openai/codex-win32-x64.
        /// </summary>
        private static string FindNpmCodexExe(string openAiPackagesDir)
        {
            string targetTriple = RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? "aarch64-pc-windows-msvc"
                : "x86_64-pc-windows-msvc";
            foreach (string package in GetDirectoriesSafe(openAiPackagesDir, "codex*"))
            {
                try
                {
                    foreach (string exePath in Directory.EnumerateFiles(package, "codex.exe", SearchOption.AllDirectories))
                    {
                        if (exePath.IndexOf(targetTriple, StringComparison.OrdinalIgnoreCase) >= 0)
                            return exePath;
                    }
                }
                catch (IOException)
                {
                    // Dangling junction left by npm link, or similar
                }
                catch (UnauthorizedAccessException)
                {
                    // Unlike EnumerationOptions on .NET Core, .NET Framework does not skip inaccessible folders
                }
            }
            return null;
        }

        /// <summary>
        /// Claude Desktop data folders, the one the app most likely reads first: the folders of
        /// %LOCALAPPDATA%\Claude-Data\, one per package, where builds since late 2026 keep their
        /// settings (its README.txt calls %APPDATA%\Claude the place of older files); then each
        /// Windows Store package's virtualized
        /// %LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\, then the standard
        /// %APPDATA%\Claude\.
        /// </summary>
        private static List<string> GetClaudeDesktopDataFolders()
        {
            var dataFolders = GetCurrentClaudeDesktopDataFolders().ToList();
            dataFolders.AddRange(GetClaudeStorePackageDirectories()
                .Select(packageDir => Path.Combine(packageDir, "LocalCache", "Roaming", CLAUDE_DATA_FOLDER)));
            dataFolders.Add(Path.Combine(UserConfigFolder, CLAUDE_DATA_FOLDER));
            return dataFolders;
        }

        /// <summary>
        /// The folders of %LOCALAPPDATA%\Claude-Data\, where current Windows Claude Desktop builds keep
        /// their settings.
        /// </summary>
        private static string[] GetCurrentClaudeDesktopDataFolders()
        {
            if (!McpServerDeployer.IsWindows)
                return Array.Empty<string>();
            return GetDirectoriesSafe(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    CLAUDE_DATA_ROOT_FOLDER), "*");
        }

        /// <summary>
        /// Where desktop apps keep per-user settings: %APPDATA% on Windows, ~/Library/Application Support
        /// on macOS, and ~/.config (or $XDG_CONFIG_HOME) on Linux. .NET gives ~/.config for ApplicationData
        /// on macOS too, which is not where macOS apps look.
        /// </summary>
        private static string UserConfigFolder
        {
            get
            {
                if (McpServerDeployer.IsMacOS)
                {
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Library", "Application Support");
                }
                return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
        }

        private static string[] GetClaudeStorePackageDirectories()
        {
            if (!McpServerDeployer.IsWindows)
                return Array.Empty<string>();
            return GetDirectoriesSafe(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Packages"),
                CLAUDE_STORE_PACKAGE_PREFIX + "*");
        }

        private static string[] GetDirectoriesSafe(string directory, string searchPattern)
        {
            try
            {
                return Directory.Exists(directory)
                    ? Directory.GetDirectories(directory, searchPattern)
                    : Array.Empty<string>();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        private static void RunCodexCli(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = FindCodexExe() ?? throw new InvalidOperationException("Codex CLI was not found."),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // Registration is user-wide; do not pick up a project-specific Codex configuration.
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                // .NET Framework has no ProcessStartInfo.ArgumentList
                Arguments = string.Join(" ", arguments.Select(QuoteArgument))
            };
            using var process = Process.Start(startInfo);
            if (process == null)
                throw new InvalidOperationException("Failed to start Codex CLI.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                throw new InvalidOperationException("Codex CLI timed out.");
            }
            output.GetAwaiter().GetResult();
            string errorText = error.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("Codex CLI failed: " +
                    (string.IsNullOrWhiteSpace(errorText) ? "exit code " + process.ExitCode : errorText.Trim()));
            }
        }

        /// <summary>
        /// Quote one command-line argument the way CommandLineToArgvW parses it back, as
        /// ProcessStartInfo.ArgumentList does on .NET Core: backslashes are literal except
        /// before a quote, where each must be doubled.
        /// </summary>
        private static string QuoteArgument(string argument)
        {
            if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
                return argument;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                sb.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
                sb.Append(c);
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            return sb.Append('"').ToString();
        }

        // -- Shared JSON config helpers --

        /// <summary>
        /// Add/update the skyline MCP server entry in a JSON config file.
        /// Creates the file and parent directory if they don't exist.
        /// </summary>
        private static void AddToJsonConfig(string configPath, string serversKey, JsonObject serverEntry,
            bool replaceUnreadable = true)
        {
            EditJsonFile(configPath, root =>
            {
                var servers = EnsureObject(root, serversKey);
                servers[MCP_SERVER_NAME] = serverEntry;
            }, replaceUnreadable);
        }

        /// <summary>
        /// Remove the skyline MCP server entry from a JSON config file.
        /// </summary>
        private static void RemoveFromJsonConfig(string configPath, string serversKey, bool replaceUnreadable = true)
        {
            EditJsonFile(configPath, root =>
            {
                var servers = root[serversKey]?.AsObject();
                servers?.Remove(MCP_SERVER_NAME);
            }, replaceUnreadable);
        }

        /// <summary>
        /// Check whether the skyline MCP server is registered in a JSON config file.
        /// </summary>
        private static bool IsRegisteredInJsonConfig(string configPath, string serversKey)
        {
            return HasJsonEntry(configPath,
                root => root[serversKey]?[MCP_SERVER_NAME]);
        }

        // -- Server entry builders --

        /// <summary>
        /// Standard server entry used by Claude Desktop, Gemini CLI, and Cursor.
        /// </summary>
        private static JsonObject BuildServerEntry()
        {
            var entry = new JsonObject
            {
                ["command"] = McpServerDeployer.ServerCommand
            };
            AddServerArguments(entry);
            return entry;
        }

        /// <summary>
        /// Server entry with "type": "stdio", which VS Code requires and the claude command writes.
        /// </summary>
        private static JsonObject BuildStdioServerEntry()
        {
            var entry = new JsonObject
            {
                ["type"] = "stdio",
                ["command"] = McpServerDeployer.ServerCommand
            };
            AddServerArguments(entry);
            return entry;
        }

        // The native Windows server takes none; dotnet elsewhere takes the server dll.
        private static void AddServerArguments(JsonObject entry)
        {
            var arguments = McpServerDeployer.ServerArguments;
            if (arguments.Length == 0)
                return;
            var array = new JsonArray();
            foreach (string argument in arguments)
                array.Add(argument);
            entry["args"] = array;
        }

        // The command and its arguments after the "--" of `claude mcp add` and `codex mcp add`
        private static string[] GetServerCommandLine()
        {
            return new[] { McpServerDeployer.ServerCommand }.Concat(McpServerDeployer.ServerArguments).ToArray();
        }

        // -- Helpers --

        /// <summary>
        /// The full path of a program in a PATH folder, or in ~/.local/bin, where Claude Code's installer
        /// puts it. On macOS and Linux also in the folders shells add to PATH for programs installed per
        /// user or by Homebrew, which an app started from the desktop does not inherit.
        /// </summary>
        private static string FindOnPath(string fileName)
        {
            var folders = GetPathFolders();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            folders.Add(Path.Combine(home, ".local", "bin"));
            if (!McpServerDeployer.IsWindows)
            {
                folders.AddRange(new[]
                {
                    Path.Combine(home, ".claude", "local"),
                    Path.Combine(home, ".npm-global", "bin"),
                    "/opt/homebrew/bin",
                    "/usr/local/bin",
                    "/usr/bin"
                });
            }
            return folders.Select(folder => Path.Combine(folder, fileName)).FirstOrDefault(File.Exists);
        }

        /// <summary>
        /// The folders to look for a command line program in. This process's PATH is the one
        /// Skyline was started with, and so the one of whatever started Skyline: it lacks a program
        /// installed since then, as when Skyline was already running, or was started by a browser
        /// or an installer that was. So on Windows the PATH now in the registry is searched too.
        /// </summary>
        private static List<string> GetPathFolders()
        {
            var folders = new List<string>();
            foreach (string path in new[]
                     {
                         Environment.GetEnvironmentVariable("PATH"),
                         Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
                         Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
                     })
            {
                foreach (string pathEntry in (path ?? string.Empty).Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(pathEntry))
                        continue;
                    string folder = Environment.ExpandEnvironmentVariables(pathEntry.Trim().Trim('"'));
                    // Not a valid path, or one already listed: the process PATH usually holds the other two
                    if (folder.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
                        !folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                    {
                        folders.Add(folder);
                    }
                }
            }
            return folders;
        }

        /// <summary>
        /// The full path of the claude command, or null if it is not installed.
        /// </summary>
        private static string FindClaudeCli()
        {
            return FindOnPath(McpServerDeployer.IsWindows ? CLAUDE_PROCESS_NAME + ".exe" : CLAUDE_PROCESS_NAME);
        }

        private static void RunClaudeCli(string claudeCli, string arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = claudeCli,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(startInfo))
            {
                if (process == null)
                    throw new InvalidOperationException("Failed to start claude CLI");
                // Read while waiting, so a full pipe cannot block the command
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(10000))
                {
                    process.Kill();
                    throw new InvalidOperationException("claude CLI timed out.");
                }
                output.GetAwaiter().GetResult();
                string errorText = error.GetAwaiter().GetResult();
                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException("claude CLI failed: " +
                        (string.IsNullOrWhiteSpace(errorText) ? "exit code " + process.ExitCode : errorText.Trim()));
                }
            }
        }

        /// <summary>
        /// Returns the server entry if it starts the deployed server the way this platform does, the
        /// command and then its arguments, else null.
        /// </summary>
        private static JsonNode IsEntryForServer(JsonNode entry)
        {
            var commandLine = new List<string>();
            if ((entry?["command"] as JsonValue)?.TryGetValue(out string command) != true)
                return null;
            commandLine.Add(command);
            foreach (var argument in entry["args"] as JsonArray ?? new JsonArray())
            {
                if ((argument as JsonValue)?.TryGetValue(out string text) != true)
                    return null;
                commandLine.Add(text);
            }
            var comparison = McpServerDeployer.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var serverCommandLine = GetServerCommandLine();
            return commandLine.Count == serverCommandLine.Length &&
                   commandLine.Zip(serverCommandLine, (actual, expected) =>
                       string.Equals(actual.Replace('\\', '/'), expected, comparison)).All(match => match)
                ? entry
                : null;
        }

        private static bool HasJsonEntry(string configPath, Func<JsonObject, JsonNode> findEntry)
        {
            if (!File.Exists(configPath))
                return false;
            try
            {
                string json = File.ReadAllText(configPath);
                var root = JsonNode.Parse(json)?.AsObject();
                return root != null && findEntry(root) != null;
            }
            catch
            {
                return false;
            }
        }

        /// <param name="configPath">The JSON file to edit, created if missing.</param>
        /// <param name="edit">The change to make to the file's root object.</param>
        /// <param name="replaceUnreadable">Whether a file that is not a JSON object is backed up and
        /// replaced. False for a file that holds much more than MCP servers, such as ~/.claude.json,
        /// which holds all of Claude Code's state; then nothing is written and the failure is thrown.</param>
        private static void EditJsonFile(string configPath, Action<JsonObject> edit, bool replaceUnreadable = true)
        {
            JsonObject root = null;
            if (File.Exists(configPath))
            {
                try
                {
                    string json = File.ReadAllText(configPath);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        // "as", not AsObject(): a well-formed file whose root is not an object (an array,
                        // say) is as unusable to us as a malformed one, and AsObject() throws for it.
                        root = JsonNode.Parse(json) as JsonObject;
                        if (root == null)
                            BackupUnreadableFile(configPath, replaceUnreadable); // Replaced below -- keep whatever was there.
                    }
                }
                catch (JsonException)
                {
                    // The existing config is malformed. Back it up before we overwrite it with a fresh
                    // config below, so the user can recover whatever was there if it mattered.
                    BackupUnreadableFile(configPath, replaceUnreadable);
                }
                // Any other failure -- most likely the file being locked by the chat app that owns it --
                // means we do not know what is in the config, only that something is. Overwriting it here
                // would silently discard every other MCP server the user has registered, and the ".bak"
                // copy would fail under the same lock, so there would be nothing to recover from. Let it
                // out instead: every caller reports the failure and leaves the file alone.
            }

            if (root == null)
            {
                root = new JsonObject();
            }

            edit(root);

            string directory = Path.GetDirectoryName(configPath);
            if (directory != null)
                Directory.CreateDirectory(directory);
            File.WriteAllText(configPath, root.ToJsonString(WRITE_OPTIONS));
        }

        private static void BackupUnreadableFile(string filePath, bool replaceUnreadable)
        {
            if (!replaceUnreadable)
                throw new InvalidOperationException(filePath + " could not be read as JSON, so it was left unchanged.");
            TryBackupFile(filePath);
        }

        // Makes a best-effort copy of a file alongside the original (".bak") before it is overwritten.
        // Any failure is ignored: the backup is a convenience, not something the caller depends on.
        private static void TryBackupFile(string filePath)
        {
            try
            {
                File.Copy(filePath, filePath + ".bak", true);
            }
            catch
            {
                // Best effort -- if the backup cannot be written, proceed with the overwrite anyway.
            }
        }

        private static JsonObject EnsureObject(JsonObject parent, string key)
        {
            if (parent[key] is JsonObject existing)
                return existing;
            var obj = new JsonObject();
            parent[key] = obj;
            return obj;
        }

        /// <summary>
        /// Get all Claude Desktop processes: on Windows the Store app under WindowsApps or the standalone
        /// installer under AnthropicClaude, on macOS the one in Claude.app. Excludes Claude Code processes,
        /// which run from other paths.
        /// </summary>
        private static Process[] GetClaudeDesktopProcesses()
        {
            var result = new List<Process>();
            string processName = McpServerDeployer.IsMacOS ? MAC_CLAUDE_DESKTOP_PROCESS_NAME : CLAUDE_PROCESS_NAME;
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    string path = process.MainModule?.FileName;
                    if (path != null &&
                        (path.IndexOf(WINDOWS_APPS_PATH_MARKER, StringComparison.OrdinalIgnoreCase) >= 0 ||
                         path.IndexOf(INSTALLER_PATH_MARKER, StringComparison.OrdinalIgnoreCase) >= 0 ||
                         path.StartsWith(MAC_CLAUDE_DESKTOP_APP + "/", StringComparison.Ordinal)))
                    {
                        result.Add(process);
                        continue;
                    }
                }
                catch
                {
                    // Access denied or process exited - skip
                }
                process.Dispose();
            }
            return result.ToArray();
        }

        /// <summary>
        /// Returns true if the MCP server is registered in any installed AI client.
        /// Used to auto-expand the setup panel on first launch.
        /// </summary>
        public static bool AnyClientRegistered()
        {
            return (IsClaudeDesktopInstalled() && IsRegisteredInClaudeDesktop()) ||
                   (IsClaudeCodeInstalled() && IsRegisteredInClaudeCode()) || // Either: a partial registration counts
                   (IsGeminiCliInstalled() && IsRegisteredInGeminiCli()) ||
                   (IsAntigravityInstalled() && IsRegisteredInAntigravity()) ||
                   (IsVSCodeInstalled() && IsRegisteredInVSCode()) ||
                   (IsCursorInstalled() && IsRegisteredInCursor()) ||
                   (IsCodexInstalled() && IsRegisteredInCodex());
        }
    }
}
