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
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using SkylineTool;
using Version = System.Version;

namespace SkylineAiConnector
{
    /// <summary>
    /// The connector's conversation with the Skyline that launched it, without any user interface:
    /// what the Windows Forms and the Avalonia windows both do. Skyline passes the name of its legacy
    /// tool service pipe as $(SkylineConnection); its JSON pipe's name derives from the same GUID.
    /// </summary>
    public class ConnectorSession
    {
        /// <summary>
        /// The oldest Skyline the connector supports: the first Skyline-daily with the JSON-RPC
        /// IJsonToolService. A tool added since then answers, when called against an older
        /// Skyline, that it needs a newer one.
        /// </summary>
        public static readonly Version MIN_SKYLINE_VERSION = new Version(26, 1, 1, 83);

        public enum ConnectResult { NotConnected, TooOld, Connected }

        public enum DeployResult { UpToDate, Deployed, DeployedAfterStoppingServer }

        public ConnectorSession(string legacyPipeName)
        {
            LegacyPipeName = legacyPipeName;
            JsonPipeName = JsonToolConstants.GetJsonPipeName(legacyPipeName);
        }

        public string LegacyPipeName { get; }
        public string JsonPipeName { get; }

        public Version SkylineVersion { get; private set; }
        public int SkylineProcessId { get; private set; }

        /// <summary>
        /// The version Skyline reports for itself, with its build kind, once connected.
        /// </summary>
        public string SkylineVersionText { get; private set; }

        public bool AutoConnect { get; private set; }

        /// <summary>
        /// Learns which Skyline this is and, if it is new enough, has it write the connection file that
        /// MCP servers find it by. A Skyline older than MIN_SKYLINE_VERSION has no JSON pipe, and is
        /// asked over the legacy one only so the connector can say that it is too old.
        /// </summary>
        public ConnectResult Connect()
        {
            try
            {
                SkylineVersion = Call(client => Version.Parse(client.GetVersion().Split('-')[0]));
                SkylineProcessId = Call(client => int.Parse(client.GetProcessId()));
            }
            catch
            {
                try
                {
                    ReadVersionFromLegacyPipe();
                }
                catch
                {
                    return ConnectResult.NotConnected;
                }
            }

            if (SkylineVersion < MIN_SKYLINE_VERSION)
                return ConnectResult.TooOld;

            ReadStartMcpConnectionReply(StartMcpConnection(null));
            return ConnectResult.Connected;
        }

        /// <summary>
        /// Turns Skyline's connecting to AI at startup on or off.
        /// </summary>
        public void SetAutoConnect(bool autoConnect)
        {
            ReadStartMcpConnectionReply(StartMcpConnection(autoConnect.ToString()));
        }

        // Short, because the window polls the document path on its UI thread and tries again two seconds
        // later, while the JSON pipe of a Skyline which serves one client at a time is busy whenever the MCP
        // server is in a call
        private const int POLL_CONNECT_TIMEOUT_MILLIS = 200;

        /// <summary>
        /// The path of the document open in Skyline, or null for one never saved.
        /// </summary>
        public string GetDocumentPath()
        {
            // The JSON service gives the path with forward slashes
            return Call(client => client.GetDocumentPath()?.Replace('/', Path.DirectorySeparatorChar),
                POLL_CONNECT_TIMEOUT_MILLIS);
        }

        public bool IsSkylineRunning()
        {
            try
            {
                using var process = Process.GetProcessById(SkylineProcessId);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Copies the MCP server from the tool into ~/.skyline-mcp/server/ when it has changed. A server
        /// that a chat app is running holds its files open, so on failure the running servers are stopped
        /// and the copy tried again; that one is allowed to throw.
        /// </summary>
        public DeployResult DeployMcpServer()
        {
            try
            {
                return McpServerDeployer.Deploy() ? DeployResult.Deployed : DeployResult.UpToDate;
            }
            catch (IOException)
            {
                StopMcpServerProcesses();
                McpServerDeployer.Deploy();
                return DeployResult.DeployedAfterStoppingServer;
            }
            catch (UnauthorizedAccessException)
            {
                StopMcpServerProcesses();
                McpServerDeployer.Deploy();
                return DeployResult.DeployedAfterStoppingServer;
            }
        }

        /// <summary>
        /// Makes one call over Skyline's JSON pipe. Connects for the call and disconnects after it,
        /// because a Skyline from before it served several connections at once would keep the MCP server and other tools out.
        /// </summary>
        private T Call<T>(Func<SkylineJsonToolClient, T> call, int connectTimeoutMillis = 5000)
        {
            using var client = SkylineJsonToolClient.Connect(JsonPipeName, connectTimeoutMillis);
            return call(client);
        }

        /// <summary>
        /// Asks Skyline to write the connection file and returns its JSON reply. A Skyline released before
        /// StartMcpConnection was added to IJsonToolService has it only on the legacy pipe.
        /// TODO: Remove the legacy pipe fallback after Skyline 27.1 ships.
        /// </summary>
        private string StartMcpConnection(string alwaysAtStartup)
        {
            try
            {
                return Call(client => client.StartMcpConnection(alwaysAtStartup));
            }
            catch (JsonRpcException e) when (e.Code == JsonToolConstants.ERROR_METHOD_NOT_FOUND &&
                                             RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return LegacyStartMcpConnection(alwaysAtStartup);
            }
        }

        private void ReadStartMcpConnectionReply(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            AutoConnect = root.TryGetProperty(nameof(JsonToolConstants.JSON.auto_connect), out var autoConnect) &&
                          autoConnect.ValueKind == JsonValueKind.True;
            SkylineVersionText = root.TryGetProperty(nameof(JsonToolConstants.JSON.version), out var version)
                ? version.GetString()
                : SkylineVersion.ToString();
        }

        // TODO: Remove with the legacy pipe after Skyline 27.1 ships.
        private string LegacyStartMcpConnection(string alwaysAtStartup)
        {
#if NETFRAMEWORK
            return (string)new RemoteClient(LegacyPipeName).RemoteCallName(
                nameof(IJsonToolService.StartMcpConnection), new object[] { alwaysAtStartup });
#else
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException();
            return (string)new RemoteClient(LegacyPipeName).RemoteCallName(
                nameof(IJsonToolService.StartMcpConnection), new object[] { alwaysAtStartup });
#endif
        }

        // A Skyline too old for the JSON pipe exists only on Windows.
        // TODO: Remove with the legacy pipe after Skyline 27.1 ships.
        private void ReadVersionFromLegacyPipe()
        {
#if !NETFRAMEWORK
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException();
#endif
            var remoteClient = new RemoteClient(LegacyPipeName);
            var version = (SkylineTool.Version)remoteClient.RemoteCallName(nameof(IToolService.GetVersion), Array.Empty<object>());
            SkylineProcessId = (int)remoteClient.RemoteCallName(nameof(IToolService.GetProcessId), Array.Empty<object>());
            SkylineVersion = new Version(version.Major, version.Minor, version.Build, version.Revision);
        }

        /// <summary>
        /// Kill the running SkylineMcpServer processes started from the folder this connector deploys
        /// to, so that their files can be overwritten. Servers deployed elsewhere, by a sandbox or by
        /// the connector a sandbox runs beside, keep running.
        /// </summary>
        private static void StopMcpServerProcesses()
        {
            foreach (var process in Process.GetProcessesByName(McpServerDeployer.MCP_SERVER_NAME))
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
                   string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(McpServerDeployer.DeployedServerPath),
                       StringComparison.OrdinalIgnoreCase);
        }
    }
}
