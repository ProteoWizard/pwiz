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
        private Timer _skylineMonitorTimer;

        public MainForm(string[] args)
        {
            InitializeComponent();
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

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

        private void checkClaudeDesktop_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            if (!EnsureClaudeDesktopStopped())
            {
                RevertCheckbox(checkClaudeDesktop);
                return;
            }
            try
            {
                if (checkClaudeDesktop.Checked)
                {
                    ChatAppRegistry.AddToClaudeDesktop();
                    labelSetupStatus.Text = "Claude Desktop: Registered. Start Claude Desktop to activate.";
                }
                else
                {
                    ChatAppRegistry.RemoveFromClaudeDesktop();
                    labelSetupStatus.Text = "Claude Desktop: Removed.";
                }
            }
            catch (Exception ex)
            {
                labelSetupStatus.Text = "Claude Desktop: " + ex.Message;
                RevertCheckbox(checkClaudeDesktop);
            }
        }

        private void checkClaudeCode_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressCheckEvents)
                return;
            try
            {
                if (checkClaudeCode.Checked)
                {
                    ChatAppRegistry.AddToClaudeCode();
                    labelSetupStatus.Text = "Claude Code: Registered. Start a new Claude Code or Code tab session to use it.";
                }
                else
                {
                    ChatAppRegistry.RemoveFromClaudeCode();
                    labelSetupStatus.Text = "Claude Code: Removed. Start a new Claude Code or Code tab session to apply.";
                }
            }
            catch (Exception ex)
            {
                labelSetupStatus.Text = "Claude Code: " + ex.Message;
                RevertCheckbox(checkClaudeCode);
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
                // Claude Desktop
                bool desktopInstalled = ChatAppRegistry.IsClaudeDesktopInstalled();
                checkClaudeDesktop.Enabled = desktopInstalled;
                if (desktopInstalled)
                    checkClaudeDesktop.Checked = ChatAppRegistry.IsRegisteredInClaudeDesktop();
                else
                    checkClaudeDesktop.Text = "Claude Desktop (not installed)";

                // Claude Code
                bool codeInstalled = ChatAppRegistry.IsClaudeCodeInstalled();
                checkClaudeCode.Enabled = codeInstalled;
                if (codeInstalled)
                    checkClaudeCode.Checked = ChatAppRegistry.IsRegisteredInClaudeCode();
                else
                    checkClaudeCode.Text = "Claude Code (not installed)";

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
        /// Claude Desktop keeps its config in memory and overwrites the file on exit.
        /// Ensure it is fully stopped before we write to the config file.
        /// Returns true if safe to proceed, false if the user cancelled.
        /// </summary>
        private bool EnsureClaudeDesktopStopped()
        {
            if (!ChatAppRegistry.IsClaudeDesktopRunning())
                return true;

            MessageBox.Show(this,
                "Claude Desktop must be closed before changing its configuration.\n\n" +
                "Please close Claude Desktop, then click OK.",
                "Claude Desktop Running",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            if (!ChatAppRegistry.IsClaudeDesktopRunning())
                return true;

            var result = MessageBox.Show(this,
                "Claude Desktop is still running.\n\n" +
                "Would you like to stop it now?",
                "Stop Claude Desktop?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (result != DialogResult.Yes)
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
