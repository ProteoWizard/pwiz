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
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using SkylineTool;
using Timer = System.Windows.Forms.Timer;
using Version = SkylineTool.Version;

namespace SkylineAiConnector
{
    public partial class MainForm : Form
    {
        /// <summary>
        /// The oldest Skyline the connector supports: the first Skyline-daily with the JSON-RPC
        /// IJsonToolService. A tool added since then answers, when called against an older
        /// Skyline, that it needs a newer one.
        /// </summary>
        public static readonly System.Version MIN_SKYLINE_VERSION = new System.Version(26, 1, 1, 83);

        private bool _setupExpanded;
        // Suppress CheckedChanged events while probing initial state
        private bool _suppressCheckEvents;

        private readonly string _versionFormat;
        private readonly string _documentFormat;
        private readonly string _setupButtonExpandText;
        private readonly int _groupHeight;

        private bool _autoConnectEnabled;

        // The JSON pipe takes one client at a time and so is busy while the MCP server is in a call, which
        // can last minutes. Every call is on the UI thread, so it waits only briefly and then uses the legacy pipe.
        private const int CONNECT_TIMEOUT_MILLIS = 200;

        private int _skylineProcessId;
        private string _jsonPipeName;
        private RemoteClient _remoteClient;
        private bool _mcpConnected; // Skyline supports AI connections and has started one
        private bool _claudePartlyRegistered; // The Claude checkbox shows its third state
        private bool _claudeLastAttemptFailed; // Registering or removing Claude last threw
        private Timer _skylineMonitorTimer;

        public MainForm(string[] args)
        {
            InitializeComponent();
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            ConnectorSandbox.ReadArguments(args);
            if (ConnectorSandbox.IsActive)
                Text += " - " + ConnectorSandbox.McpServerName;

            _versionFormat = labelVersion.Text;
            _documentFormat = labelDocument.Text;
            _setupButtonExpandText = buttonSetup.Text;
            _groupHeight = groupBoxSetup.Height;

            ShowHideSetupPane();

            // The $(SkylineConnection) arg is the legacy ToolService pipe name (a GUID).
            // Launching this tool triggers StartToolService() in Skyline, which creates
            // the JsonToolServer pipe. The JSON pipe name is derived from the same GUID.
            // We write the connection file to advertise this Skyline instance to MCP clients.
            try
            {
                ConnectToSkyline(args);
            }
            catch (Exception ex)
            {
                labelStatus.Text = "Error: " + ex.Message;
            }
        }

        private void ConnectToSkyline(string[] args)
        {
            // Nothing below the status line applies until Skyline has started its MCP connection:
            // not at all for a Skyline that is too old or cannot be reached.
            checkAutoConnect.Enabled = false;

            if (args.Length == 0 || string.IsNullOrEmpty(args[0]))
            {
                labelStatus.Text = "No Skyline connection argument provided.";
                return;
            }

            string legacyPipeName = args[0];
            _remoteClient = new RemoteClient(legacyPipeName);
            _jsonPipeName = JsonToolConstants.GetJsonPipeName(legacyPipeName);

            System.Version version;
            int processId;
            try
            {
                processId = GetProcessId();
                // Null when the JSON version does not parse, which still means a Skyline new enough to have the JSON pipe
                version = CallSkyline(client => ParseSkylineVersion(client.GetVersion()), GetLegacyVersion);
            }
            catch
            {
                labelStatus.Text = "Could not connect to Skyline.";
                return;
            }

            if (version != null && version < MIN_SKYLINE_VERSION)
            {
                labelStatus.Text = string.Format("Skyline {0}.{1}.{2}.{3:000} does not support AI connections.",
                    version.Major, version.Minor, version.Build, version.Revision);
                labelVersion.Text = string.Format("This tool requires Skyline-daily {0}.{1}.{2}.{3:000} or later.",
                    MIN_SKYLINE_VERSION.Major, MIN_SKYLINE_VERSION.Minor, MIN_SKYLINE_VERSION.Build, MIN_SKYLINE_VERSION.Revision);
                labelDocument.Visible = false;
                buttonSetup.Enabled = false;

                // Still monitor the Skyline process so the form closes when Skyline exits
                StartSkylineMonitor(processId);
                return;
            }

            string versionString = version?.ToString() ?? string.Empty;

            // Ask Skyline to write the connection file and get auto-connect state
            string mcpResult;
            try
            {
                mcpResult = StartMcpConnection(null);
            }
            catch
            {
                labelStatus.Text = "Could not start MCP connection in Skyline.";
                return;
            }

            _mcpConnected = true;
            checkAutoConnect.Enabled = true;
            _autoConnectEnabled = ParseAutoConnect(mcpResult);
            _suppressCheckEvents = true;
            checkAutoConnect.Checked = _autoConnectEnabled;
            _suppressCheckEvents = false;

            labelStatus.Text = _autoConnectEnabled
                ? "Skyline will connect to AI at startup."
                : "Connected to Skyline";
            labelVersion.Text = string.Format(_versionFormat, ParseVersion(mcpResult) ?? versionString);
            UpdateDocumentPath();

            DeployMcpServer();
            StartSkylineMonitor(processId);

            // Auto-expand setup panel on first use when no AI clients are registered
            if (!ChatAppRegistry.AnyClientRegistered())
            {
                _setupExpanded = true;
                ShowHideSetupPane();
            }
        }

        private void DeployMcpServer()
        {
            try
            {
                if (!McpServerDeployer.Deploy())
                    return; // Already up to date
            }
            catch (IOException)
            {
                // Files are locked by a running MCP server process — stop it and retry
                StopMcpServerProcesses();
                try
                {
                    McpServerDeployer.Deploy();
                }
                catch (Exception ex2)
                {
                    MessageBox.Show(this,
                        "Could not update the MCP server. Close all AI apps using the MCP server, then reconnect.\n\n" +
                        ex2.Message,
                        "MCP Server Update Failed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                MessageBox.Show(this,
                    "The MCP server was updated and a previous instance was stopped.\n\n" +
                    "Please restart your AI apps to reconnect.",
                    "MCP Server Updated",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            // Status label note — settings take effect next time Claude Desktop is launched
            labelStatus.Text = "Connected. MCP server updated.";
        }

        /// <summary>
        /// Kill the running SkylineMcpServer processes started from the folder this connector deploys
        /// to, so that their files can be overwritten. Servers deployed elsewhere, by a sandbox or by
        /// the connector a sandbox runs beside, keep running.
        /// </summary>
        private static void StopMcpServerProcesses()
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(McpServerDeployer.MCP_SERVER_EXE)))
            {
                try
                {
                    if (!process.HasExited && IsDeployedServer(process))
                    {
                        process.Kill();
                        process.WaitForExit(3000);
                    }
                }
                catch
                {
                    // Best effort
                }
                finally
                {
                    process.Dispose();
                }
            }
            // Brief wait for file handles to release
            Thread.Sleep(500);
        }

        private static bool IsDeployedServer(Process process)
        {
            string exePath = process.MainModule?.FileName;
            return exePath != null &&
                   string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(McpServerDeployer.DeployedExePath),
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Start a timer that polls whether the Skyline process is still running.
        /// When Skyline exits, the connector closes itself.
        /// </summary>
        private void StartSkylineMonitor(int processId)
        {
            _skylineProcessId = processId;
            _skylineMonitorTimer = new Timer { Interval = 2000 };
            _skylineMonitorTimer.Tick += SkylineMonitorTimer_Tick;
            _skylineMonitorTimer.Start();
        }

        private void SkylineMonitorTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                Process.GetProcessById(_skylineProcessId);
            }
            catch (ArgumentException)
            {
                // Skyline process no longer exists
                _skylineMonitorTimer.Stop();
                Close();
                return;
            }

            UpdateDocumentPath();
        }

        private void UpdateDocumentPath()
        {
            if (!_mcpConnected)
                return;

            try
            {
                // The JSON service gives the path with forward slashes
                string path = CallSkyline(client => client.GetDocumentPath()?.Replace('/', Path.DirectorySeparatorChar),
                    () => (string)_remoteClient.RemoteCallName("GetDocumentPath", []));
                labelDocument.Text = string.Format(_documentFormat, path ?? "(unsaved)");
                labelDocument.Visible = true;
            }
            catch
            {
                // Skyline may be busy or shutting down — leave label as-is
            }
        }

        // -- Button handlers --

        private void buttonSetup_Click(object sender, EventArgs e)
        {
            ToggleSetupPanel();
        }

        private void buttonClose_Click(object sender, EventArgs e)
        {
            Close();
        }

        // -- Checkbox handlers --

        private const string CLAUDE_PARTLY_REGISTERED =
            "Claude: Skyline is registered for some Claude apps but not all. Click Claude to finish.";

        private void checkClaude_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            // A click on the partly registered state finishes the registration. Left to itself the
            // checkbox would go from there to unchecked, and remove what is registered. When the
            // last attempt failed and left it partly registered, the click removes instead, so
            // there is always a way out of that state.
            bool register = checkClaude.Checked || (_claudePartlyRegistered && !_claudeLastAttemptFailed);
            if (!EnsureClaudeDesktopStopped())
            {
                ShowClaudeRegistration();
                return;
            }
            try
            {
                if (register)
                    ChatAppRegistry.AddToClaude();
                else
                    ChatAppRegistry.RemoveFromClaude();
                _claudeLastAttemptFailed = false;
                if (ShowClaudeRegistration() == ChatAppRegistry.Registration.Partial)
                    labelSetupStatus.Text = CLAUDE_PARTLY_REGISTERED;
                else if (register)
                    labelSetupStatus.Text = "Claude: Registered. Start Claude to use it. A Claude Code session that is open in a terminal needs to be restarted.";
                else
                    labelSetupStatus.Text = "Claude: Removed.";
            }
            catch (Exception ex)
            {
                // Part of it may have been done, so show what is there now
                _claudeLastAttemptFailed = true;
                labelSetupStatus.Text = "Claude: " + ex.Message;
                if (ShowClaudeRegistration() == ChatAppRegistry.Registration.Partial)
                    labelSetupStatus.Text += " Click Claude again to remove Skyline from Claude.";
            }
        }

        /// <summary>
        /// Sets the Claude checkbox from what is registered, without firing its handler: checked
        /// for every Claude app present, unchecked for none, the third state for some of them.
        /// </summary>
        private ChatAppRegistry.Registration ShowClaudeRegistration()
        {
            bool suppressed = _suppressCheckEvents;
            _suppressCheckEvents = true;
            try
            {
                var registration = ChatAppRegistry.GetClaudeRegistration();
                _claudePartlyRegistered = registration == ChatAppRegistry.Registration.Partial;
                checkClaude.CheckState = registration switch
                {
                    ChatAppRegistry.Registration.Full => CheckState.Checked,
                    ChatAppRegistry.Registration.Partial => CheckState.Indeterminate,
                    _ => CheckState.Unchecked
                };
                return registration;
            }
            finally
            {
                _suppressCheckEvents = suppressed;
            }
        }

        private void checkGeminiCli_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            try
            {
                if (checkGeminiCli.Checked)
                {
                    bool registeredAny = false;
                    if (ChatAppRegistry.IsGeminiCliInstalled())
                    {
                        ChatAppRegistry.AddToGeminiCli();
                        registeredAny = true;
                    }
                    if (ChatAppRegistry.IsAntigravityInstalled())
                    {
                        ChatAppRegistry.AddToAntigravity();
                        registeredAny = true;
                    }
                    labelSetupStatus.Text = registeredAny ? "Gemini / Antigravity: Registered." : "Gemini / Antigravity: No installation found.";
                }
                else
                {
                    if (ChatAppRegistry.IsGeminiCliInstalled())
                    {
                        ChatAppRegistry.RemoveFromGeminiCli();
                    }
                    if (ChatAppRegistry.IsAntigravityInstalled())
                    {
                        ChatAppRegistry.RemoveFromAntigravity();
                    }
                    labelSetupStatus.Text = "Gemini / Antigravity: Removed.";
                }
            }
            catch (Exception ex)
            {
                labelSetupStatus.Text = "Gemini / Antigravity: " + ex.Message;
                RevertCheckbox(checkGeminiCli);
            }
        }

        private void checkVSCode_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            try
            {
                if (checkVSCode.Checked)
                {
                    ChatAppRegistry.AddToVSCode();
                    labelSetupStatus.Text = "VS Code: Registered. Restart VS Code to activate.";
                }
                else
                {
                    ChatAppRegistry.RemoveFromVSCode();
                    labelSetupStatus.Text = "VS Code: Removed. Restart VS Code to apply.";
                }
            }
            catch (Exception ex)
            {
                labelSetupStatus.Text = "VS Code: " + ex.Message;
                RevertCheckbox(checkVSCode);
            }
        }

        private void checkCursor_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            try
            {
                if (checkCursor.Checked)
                {
                    ChatAppRegistry.AddToCursor();
                    labelSetupStatus.Text = "Cursor: Registered. Restart Cursor to activate.";
                }
                else
                {
                    ChatAppRegistry.RemoveFromCursor();
                    labelSetupStatus.Text = "Cursor: Removed. Restart Cursor to apply.";
                }
            }
            catch (Exception ex)
            {
                labelSetupStatus.Text = "Cursor: " + ex.Message;
                RevertCheckbox(checkCursor);
            }
        }

        private void checkCodex_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            try
            {
                if (checkCodex.Checked)
                {
                    ChatAppRegistry.AddToCodex();
                    labelSetupStatus.Text = "Codex: Registered. Restart Codex to activate.";
                }
                else
                {
                    ChatAppRegistry.RemoveFromCodex();
                    labelSetupStatus.Text = "Codex: Removed. Restart Codex to apply.";
                }
            }
            catch (Exception ex)
            {
                labelSetupStatus.Text = "Codex: " + ex.Message;
                RevertCheckbox(checkCodex);
            }
        }

        // -- Expand/collapse --

        private void ToggleSetupPanel()
        {
            _setupExpanded = !_setupExpanded;
            ShowHideSetupPane();
        }

        private void ShowHideSetupPane()
        {
            groupBoxSetup.Visible = _setupExpanded;
            buttonSetup.Text = _setupExpanded ? _setupButtonExpandText.Replace(@">>", @"<<") : _setupButtonExpandText;

            int targetHeight = buttonClose.Bottom + 20;
            if (_setupExpanded)
                targetHeight += (groupBoxSetup.Top - buttonClose.Bottom) + _groupHeight;
            MinimumSize = MinimumSize with { Height = 0 };
            ClientSize = ClientSize with { Height = targetHeight };
            MinimumSize = MinimumSize with { Height = Size.Height };

            if (_setupExpanded)
                ProbeRegistrationState();
        }

        /// <summary>
        /// Detect which apps are installed and whether Skyline MCP is registered.
        /// Set checkbox state without firing CheckedChanged events.
        /// </summary>
        private void ProbeRegistrationState()
        {
            _suppressCheckEvents = true;
            try
            {
                // Claude: Claude Desktop (chat and Code tab) and the Claude Code command line
                bool claudeInstalled = ChatAppRegistry.IsClaudeInstalled();
                checkClaude.Enabled = claudeInstalled;
                if (!claudeInstalled)
                    checkClaude.Text = "Claude (not installed)";
                else if (ShowClaudeRegistration() == ChatAppRegistry.Registration.Partial)
                    labelSetupStatus.Text = CLAUDE_PARTLY_REGISTERED;

                // Gemini / Antigravity
                bool geminiInstalled = ChatAppRegistry.IsGeminiCliInstalled();
                bool antigravityInstalled = ChatAppRegistry.IsAntigravityInstalled();
                bool eitherInstalled = geminiInstalled || antigravityInstalled;
                checkGeminiCli.Enabled = eitherInstalled;
                if (eitherInstalled)
                {
                    bool geminiRegistered = !geminiInstalled || ChatAppRegistry.IsRegisteredInGeminiCli();
                    bool antigravityRegistered = !antigravityInstalled || ChatAppRegistry.IsRegisteredInAntigravity();
                    checkGeminiCli.Checked = geminiRegistered && antigravityRegistered;
                    checkGeminiCli.Text = "&Gemini / Antigravity";
                }
                else
                {
                    checkGeminiCli.Checked = false;
                    checkGeminiCli.Text = "Gemini / Antigravity (not installed)";
                }

                // VS Code (Copilot)
                bool vscodeInstalled = ChatAppRegistry.IsVSCodeInstalled();
                checkVSCode.Enabled = vscodeInstalled;
                if (vscodeInstalled)
                    checkVSCode.Checked = ChatAppRegistry.IsRegisteredInVSCode();
                else
                    checkVSCode.Text = "VS Code (Copilot) (not installed)";

                // Cursor
                bool cursorInstalled = ChatAppRegistry.IsCursorInstalled();
                checkCursor.Enabled = cursorInstalled;
                if (cursorInstalled)
                    checkCursor.Checked = ChatAppRegistry.IsRegisteredInCursor();
                else
                    checkCursor.Text = "Cursor (not installed)";

                // Codex
                bool codexInstalled = ChatAppRegistry.IsCodexInstalled();
                checkCodex.Enabled = codexInstalled;
                if (codexInstalled)
                    checkCodex.Checked = ChatAppRegistry.IsRegisteredInCodex();
                else
                    checkCodex.Text = "Codex (ChatGPT) (not installed)";
            }
            finally
            {
                _suppressCheckEvents = false;
            }
        }

        /// <summary>
        /// Claude Desktop keeps its config in memory and overwrites the file on exit, and neither
        /// its chat nor its Code tab sees a change until it has been restarted, which closing its
        /// window does not do: it stays in the notification area. So it is stopped here, with the
        /// user's agreement, before the config files are written.
        /// Returns true if safe to proceed, false if the user cancelled.
        /// </summary>
        private bool EnsureClaudeDesktopStopped()
        {
            if (!ChatAppRegistry.IsClaudeDesktopRunning())
                return true;

            var result = MessageBox.Show(this,
                "Claude is running and must be closed to change its configuration.\n\n" +
                "Close Claude now? Start it again afterward to use the change.",
                "Close Claude?",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning);

            if (result != DialogResult.OK)
                return false;

            ChatAppRegistry.StopClaudeDesktop();
            Thread.Sleep(1000); // Brief wait for processes to exit
            return !ChatAppRegistry.IsClaudeDesktopRunning();
        }

        private void checkAutoConnect_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents || !_mcpConnected)
                return;
            try
            {
                string result = StartMcpConnection(checkAutoConnect.Checked.ToString());
                _autoConnectEnabled = ParseAutoConnect(result);
                labelStatus.Text = _autoConnectEnabled
                    ? "Skyline will connect to AI at startup."
                    : "Connected to Skyline";
            }
            catch (Exception ex)
            {
                labelStatus.Text = "Error: " + ex.Message;
                RevertCheckbox(checkAutoConnect);
            }
        }

        /// <summary>
        /// The first call, made before the connector knows what Skyline supports: every Skyline with
        /// the JSON pipe has GetProcessId on it, and an older one only the legacy pipe.
        /// </summary>
        private int GetProcessId()
        {
            using var client = ConnectJson();
            if (client == null)
                return (int)_remoteClient.RemoteCallName("GetProcessId", []);
            return int.Parse(client.GetProcessId(), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A connection to Skyline's JSON pipe, or null when it has none or the pipe is busy.
        /// </summary>
        private SkylineJsonToolClient ConnectJson()
        {
            try
            {
                return SkylineJsonToolClient.Connect(_jsonPipeName, CONNECT_TIMEOUT_MILLIS);
            }
            catch (Exception ex) when (ex is TimeoutException || ex is IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// Calls Skyline's <see cref="IJsonToolService"/>, or its legacy <see cref="IToolService"/> when it has
        /// no JSON pipe, the pipe is busy, or it answers that it does not have the method. Skyline says which
        /// methods it has, rather than the connector working it out from Skyline's files, because only the
        /// answer is the same wherever and however Skyline runs. The legacy calls go once no supported Skyline
        /// needs them (after Skyline 27.1).
        /// </summary>
        private T CallSkyline<T>(Func<SkylineJsonToolClient, T> callJson, Func<T> callLegacy)
        {
            using var client = ConnectJson();
            if (client == null)
                return callLegacy();
            try
            {
                return callJson(client);
            }
            catch (JsonRpcException ex) when (ex.Code == JsonToolConstants.ERROR_METHOD_NOT_FOUND)
            {
                return callLegacy();
            }
        }

        private string StartMcpConnection(string alwaysAtStartup)
        {
            return CallSkyline(client => client.StartMcpConnection(alwaysAtStartup),
                () => (string)_remoteClient.RemoteCallName("StartMcpConnection", [alwaysAtStartup]));
        }

        private System.Version GetLegacyVersion()
        {
            var version = (Version)_remoteClient.RemoteCallName("GetVersion", []);
            return new System.Version(version.Major, version.Minor, version.Build, version.Revision);
        }

        /// <summary>
        /// Parses the version <see cref="IJsonToolService.GetVersion"/> returns, e.g. "26.1.1.238-6c3244bc0a".
        /// </summary>
        private static System.Version ParseSkylineVersion(string version)
        {
            return System.Version.TryParse(version?.Split('-')[0], out var result) ? result : null;
        }

        private static bool ParseAutoConnect(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.GetProperty(nameof(JsonToolConstants.JSON.auto_connect)).GetBoolean();
            }
            catch
            {
                return false;
            }
        }

        private static string ParseVersion(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(nameof(JsonToolConstants.JSON.version), out var prop)
                ? prop.GetString()
                : null;
        }

        private void RevertCheckbox(CheckBox checkBox)
        {
            _suppressCheckEvents = true;
            checkBox.Checked = !checkBox.Checked;
            _suppressCheckEvents = false;
        }
    }
}
