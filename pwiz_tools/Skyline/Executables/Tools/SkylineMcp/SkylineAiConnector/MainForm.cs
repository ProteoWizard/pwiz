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
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using SkylineTool;
using Timer = System.Windows.Forms.Timer;

namespace SkylineAiConnector
{
    public partial class MainForm : Form
    {
        private bool _setupExpanded;
        // Suppress CheckedChanged events while probing initial state
        private bool _suppressCheckEvents;

        private readonly string _versionFormat;
        private readonly string _documentFormat;
        private readonly string _setupButtonExpandText;
        private readonly int _groupHeight;

        private ConnectorSession _session;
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

            var session = new ConnectorSession(args[0]);
            ConnectorSession.ConnectResult result;
            try
            {
                result = session.Connect();
            }
            catch
            {
                labelStatus.Text = "Could not start MCP connection in Skyline.";
                return;
            }

            if (result == ConnectorSession.ConnectResult.NotConnected)
            {
                labelStatus.Text = "Could not connect to Skyline.";
                return;
            }

            if (result == ConnectorSession.ConnectResult.TooOld)
            {
                var version = session.SkylineVersion;
                var minVersion = ConnectorSession.MIN_SKYLINE_VERSION;
                labelStatus.Text = string.Format("Skyline {0}.{1}.{2}.{3:000} does not support AI connections.",
                    version.Major, version.Minor, version.Build, version.Revision);
                labelVersion.Text = string.Format("This tool requires Skyline-daily {0}.{1}.{2}.{3:000} or later.",
                    minVersion.Major, minVersion.Minor, minVersion.Build, minVersion.Revision);
                labelDocument.Visible = false;
                buttonSetup.Enabled = false;

                // Still monitor the Skyline process so the form closes when Skyline exits
                StartSkylineMonitor(session);
                return;
            }

            _session = session;
            checkAutoConnect.Enabled = true;
            _suppressCheckEvents = true;
            checkAutoConnect.Checked = session.AutoConnect;
            _suppressCheckEvents = false;

            ShowAutoConnectStatus();
            labelVersion.Text = string.Format(_versionFormat, session.SkylineVersionText);
            UpdateDocumentPath();

            DeployMcpServer();
            StartSkylineMonitor(session);

            // Auto-expand setup panel on first use when no AI clients are registered
            if (!ChatAppRegistry.AnyClientRegistered())
            {
                _setupExpanded = true;
                ShowHideSetupPane();
            }
        }

        private void DeployMcpServer()
        {
            ConnectorSession.DeployResult result;
            try
            {
                result = _session.DeployMcpServer();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Could not update the MCP server. Close all AI apps using the MCP server, then reconnect.\n\n" +
                    ex.Message,
                    "MCP Server Update Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            if (result == ConnectorSession.DeployResult.UpToDate)
                return;
            if (result == ConnectorSession.DeployResult.DeployedAfterStoppingServer)
            {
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
        /// Start a timer that polls whether the Skyline process is still running.
        /// When Skyline exits, the connector closes itself.
        /// </summary>
        private void StartSkylineMonitor(ConnectorSession session)
        {
            _skylineMonitorTimer = new Timer { Interval = 2000 };
            _skylineMonitorTimer.Tick += (sender, e) =>
            {
                if (!session.IsSkylineRunning())
                {
                    _skylineMonitorTimer.Stop();
                    Close();
                    return;
                }
                UpdateDocumentPath();
            };
            _skylineMonitorTimer.Start();
        }

        private void UpdateDocumentPath()
        {
            if (_session == null)
                return;

            try
            {
                string path = _session.GetDocumentPath();
                labelDocument.Text = string.Format(_documentFormat, path ?? "(unsaved)");
                labelDocument.Visible = true;
            }
            catch
            {
                // Skyline may be busy or shutting down — leave label as-is
            }
        }

        private void ShowAutoConnectStatus()
        {
            labelStatus.Text = _session.AutoConnect
                ? "Skyline will connect to AI at startup."
                : "Connected to Skyline";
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
            if (_suppressCheckEvents || _session == null)
                return;
            try
            {
                _session.SetAutoConnect(checkAutoConnect.Checked);
                ShowAutoConnectStatus();
            }
            catch (Exception ex)
            {
                labelStatus.Text = "Error: " + ex.Message;
                RevertCheckbox(checkAutoConnect);
            }
        }

        private void RevertCheckbox(CheckBox checkBox)
        {
            _suppressCheckEvents = true;
            checkBox.Checked = !checkBox.Checked;
            _suppressCheckEvents = false;
        }
    }
}
