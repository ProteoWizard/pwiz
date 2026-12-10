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
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SkylineAiConnector
{
    /// <summary>
    /// The AI Connector window: says which Skyline it is connected to, turns on Skyline's connecting
    /// at startup, and registers the Skyline MCP server with the chat apps installed. It closes itself
    /// when that Skyline exits.
    /// </summary>
    internal class ConnectorWindow : Window
    {
        private const string SETUP_TEXT = "Setup >>";
        private const string SETUP_EXPANDED_TEXT = "Setup <<";

        private readonly TextBlock _status = new TextBlock { FontSize = 16, FontWeight = FontWeight.Bold, Text = "Connecting..." };
        private readonly TextBlock _version = new TextBlock();
        private readonly TextBlock _document = new TextBlock { IsVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly CheckBox _autoConnect = new CheckBox { Content = "Configure Skyline to connect at startup" };
        private readonly Button _setup = new Button { Content = SETUP_TEXT, MinWidth = 75, HorizontalContentAlignment = HorizontalAlignment.Center };
        private readonly Button _close = new Button { Content = "Close", MinWidth = 75, HorizontalContentAlignment = HorizontalAlignment.Center };
        private readonly Border _setupPane;
        private readonly TextBlock _setupStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 32 };
        private readonly List<(ChatApp App, CheckBox CheckBox)> _chatApps;

        private ConnectorSession _session;
        private DispatcherTimer _skylineMonitor;
        // Set while the window itself changes a check box, so its handler does not act on the change
        private bool _settingCheckBoxes;

        public ConnectorWindow(string[] args)
        {
            ConnectorSandbox.ReadArguments(args);
            Title = ConnectorSandbox.IsActive ? "AI Connector - " + ConnectorSandbox.McpServerName : "AI Connector";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SkylineAiConnector/SkylineAiConnector.ico")));

            _chatApps = ChatApp.All.Select(app => (app, new CheckBox { Content = app.Name })).ToList();
            var appList = new StackPanel { Spacing = 2 };
            foreach (var (app, checkBox) in _chatApps)
            {
                var chatApp = app;
                checkBox.IsCheckedChanged += (sender, e) => ChatAppCheckedChanged(chatApp, (CheckBox)sender);
                appList.Children.Add(checkBox);
            }
            _setupPane = new Border
            {
                IsVisible = false,
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(10, 6),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Register Skyline MCP server with:", FontWeight = FontWeight.SemiBold },
                        appList,
                        _setupStatus
                    }
                }
            };

            _setup.Click += (sender, e) => ShowSetupPane(!_setupPane.IsVisible);
            _close.Click += (sender, e) => Close();
            _autoConnect.IsCheckedChanged += (sender, e) => AutoConnectCheckedChanged();

            Content = new StackPanel
            {
                Margin = new Thickness(12),
                Spacing = 8,
                Children =
                {
                    _status,
                    new StackPanel
                    {
                        Margin = new Thickness(10, 4, 0, 0),
                        Spacing = 6,
                        Children = { _version, _document, _autoConnect }
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 6,
                        Children = { _setup, _close }
                    },
                    _setupPane
                }
            };

            Opened += (sender, e) => ConnectToSkyline(args);
            Closed += (sender, e) => _skylineMonitor?.Stop();
        }

        private void ConnectToSkyline(string[] args)
        {
            if (args.Length == 0 || string.IsNullOrEmpty(args[0]))
            {
                _status.Text = "No Skyline connection argument provided.";
                return;
            }

            var session = new ConnectorSession(args[0]);
            ConnectorSession.ConnectResult result;
            try
            {
                result = session.Connect();
            }
            catch (Exception ex)
            {
                _status.Text = "Could not start MCP connection in Skyline.";
                _version.Text = ex.Message;
                return;
            }

            if (result == ConnectorSession.ConnectResult.NotConnected)
            {
                _status.Text = "Could not connect to Skyline.";
                return;
            }

            StartSkylineMonitor(session);
            if (result == ConnectorSession.ConnectResult.TooOld)
            {
                var version = session.SkylineVersion;
                var minVersion = ConnectorSession.MIN_SKYLINE_VERSION;
                _status.Text = string.Format("Skyline {0}.{1}.{2}.{3:000} does not support AI connections.",
                    version.Major, version.Minor, version.Build, version.Revision);
                _version.Text = string.Format("This tool requires Skyline-daily {0}.{1}.{2}.{3:000} or later.",
                    minVersion.Major, minVersion.Minor, minVersion.Build, minVersion.Revision);
                _setup.IsEnabled = false;
                _autoConnect.IsEnabled = false;
                return;
            }

            _session = session;
            SetChecked(_autoConnect, session.AutoConnect);
            ShowAutoConnectStatus();
            _version.Text = "Version: " + session.SkylineVersionText;
            UpdateDocumentPath();
            DeployMcpServer();

            // Open the setup pane on first use, when no chat app has the server yet
            if (!ChatAppRegistry.AnyClientRegistered())
                ShowSetupPane(true);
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
                new MessageDialog("MCP Server Update Failed",
                    "Could not update the MCP server. Close all AI apps using the MCP server, then reconnect.\n\n" +
                    ex.Message, "OK").Show(this, null);
                return;
            }

            if (result == ConnectorSession.DeployResult.UpToDate)
                return;
            if (result == ConnectorSession.DeployResult.DeployedAfterStoppingServer)
            {
                new MessageDialog("MCP Server Updated",
                    "The MCP server was updated and a previous instance was stopped.\n\n" +
                    "Please restart your AI apps to reconnect.", "OK").Show(this, null);
            }
            _status.Text = "Connected. MCP server updated.";
        }

        private void StartSkylineMonitor(ConnectorSession session)
        {
            _skylineMonitor = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _skylineMonitor.Tick += (sender, e) =>
            {
                if (!session.IsSkylineRunning())
                {
                    _skylineMonitor.Stop();
                    Close();
                    return;
                }
                UpdateDocumentPath();
            };
            _skylineMonitor.Start();
        }

        private void UpdateDocumentPath()
        {
            if (_session == null)
                return;
            try
            {
                _document.Text = "Document: " + (_session.GetDocumentPath() ?? "(unsaved)");
                _document.IsVisible = true;
            }
            catch
            {
                // Skyline may be busy or shutting down; leave the label as it is
            }
        }

        private void AutoConnectCheckedChanged()
        {
            if (_settingCheckBoxes || _session == null)
                return;
            try
            {
                _session.SetAutoConnect(_autoConnect.IsChecked == true);
                ShowAutoConnectStatus();
            }
            catch (Exception ex)
            {
                _status.Text = "Error: " + ex.Message;
                SetChecked(_autoConnect, _autoConnect.IsChecked != true);
            }
        }

        private void ShowAutoConnectStatus()
        {
            _status.Text = _session.AutoConnect ? "Skyline will connect to AI at startup." : "Connected to Skyline";
        }

        private void ShowSetupPane(bool show)
        {
            _setupPane.IsVisible = show;
            _setup.Content = show ? SETUP_EXPANDED_TEXT : SETUP_TEXT;
            if (show)
                ShowRegistrationState();
        }

        /// <summary>
        /// Checks the box of each installed chat app that has the Skyline MCP server, and disables the
        /// boxes of chat apps that are not installed.
        /// </summary>
        private void ShowRegistrationState()
        {
            foreach (var (app, checkBox) in _chatApps)
            {
                bool installed = app.IsInstalled();
                checkBox.IsEnabled = installed;
                checkBox.Content = installed ? app.Name : app.Name + " (not installed)";
                SetChecked(checkBox, installed && app.IsRegistered());
            }
        }

        private void ChatAppCheckedChanged(ChatApp app, CheckBox checkBox)
        {
            if (_settingCheckBoxes)
                return;
            bool register = checkBox.IsChecked == true;
            if (app.MustNotBeRunning && ChatAppRegistry.IsClaudeDesktopRunning())
            {
                AskToStopClaudeDesktop(() => ChangeRegistration(app, checkBox, register),
                    () => SetChecked(checkBox, !register));
                return;
            }
            ChangeRegistration(app, checkBox, register);
        }

        private void ChangeRegistration(ChatApp app, CheckBox checkBox, bool register)
        {
            try
            {
                if (register)
                    app.Register();
                else
                    app.Unregister();
                _setupStatus.Text = app.Name + ": " + (register ? app.RegisteredMessage : app.RemovedMessage);
            }
            catch (Exception ex)
            {
                _setupStatus.Text = app.Name + ": " + ex.Message;
                SetChecked(checkBox, !register);
            }
        }

        /// <summary>
        /// Asks the user to close Claude Desktop, then offers to stop it if they did not. Calls onStopped
        /// once it is no longer running, or onCancelled.
        /// </summary>
        private void AskToStopClaudeDesktop(Action onStopped, Action onCancelled)
        {
            new MessageDialog("Claude Desktop Running",
                "Claude Desktop must be closed before changing its configuration.\n\n" +
                "Please close Claude Desktop, then click OK.", "OK").Show(this, answer =>
            {
                if (!ChatAppRegistry.IsClaudeDesktopRunning())
                {
                    onStopped();
                    return;
                }
                new MessageDialog("Stop Claude Desktop?",
                    "Claude Desktop is still running.\n\nWould you like to stop it now?", "Yes", "No").Show(this, stop =>
                {
                    if (stop == "Yes")
                    {
                        ChatAppRegistry.StopClaudeDesktop();
                        Thread.Sleep(1000); // Brief wait for processes to exit
                        if (!ChatAppRegistry.IsClaudeDesktopRunning())
                        {
                            onStopped();
                            return;
                        }
                    }
                    onCancelled();
                });
            });
        }

        private void SetChecked(CheckBox checkBox, bool isChecked)
        {
            _settingCheckBoxes = true;
            try
            {
                checkBox.IsChecked = isChecked;
            }
            finally
            {
                _settingCheckBoxes = false;
            }
        }
    }
}
