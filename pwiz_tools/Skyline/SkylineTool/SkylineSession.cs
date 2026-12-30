/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;

namespace SkylineTool
{
    /// <summary>
    /// The way an external tool talks to the Skyline that started it. It finds Skyline's pipe
    /// from the tool's command line and connects anew for each call, because Skyline closes the
    /// pipe after every response.
    ///
    /// <para><b>Usage</b>, in a tool whose tool.json menu item has
    /// <c>"arguments": "$(SkylineConnection)"</c>:</para>
    /// <code>
    /// var skyline = SkylineSession.FromArguments(args);
    /// string path = skyline.Call(client => client.GetDocumentPath());
    /// skyline.Call(client => client.RunCommand(new[] { "--integrate-all" }));
    /// </code>
    /// </summary>
    // Connects through SkylineJsonToolClient, which needs Windows named pipes
    [SupportedOSPlatform("windows")]
    public class SkylineSession
    {
        /// <summary>
        /// A session for the Skyline named by <paramref name="connectionName"/>: the value of the
        /// $(SkylineConnection) macro, or the name of Skyline's JSON pipe.
        /// </summary>
        public SkylineSession(string connectionName)
        {
            if (string.IsNullOrEmpty(connectionName))
                throw new ArgumentException(@"No Skyline connection name.", nameof(connectionName));
            // $(SkylineConnection) names Skyline's legacy tool service, whose pipe speaks another
            // protocol: a JSON request sent there fails with "0x00 is invalid start of value"
            PipeName = connectionName.StartsWith(JsonToolConstants.JSON_PIPE_PREFIX, StringComparison.Ordinal)
                ? connectionName
                : JsonToolConstants.GetJsonPipeName(connectionName);
        }

        /// <summary>
        /// A session for the Skyline that started this tool, from the tool's command line. The
        /// connection name is the argument that $(SkylineConnection) became, wherever it is
        /// among the arguments.
        /// </summary>
        /// <exception cref="ArgumentException">No argument is a Skyline connection name: the
        /// menu item's arguments do not include $(SkylineConnection).</exception>
        public static SkylineSession FromArguments(string[] args)
        {
            var connectionName = args?.FirstOrDefault(IsConnectionName);
            if (connectionName == null)
            {
                throw new ArgumentException(
                    @"No Skyline connection among the arguments. Add $(SkylineConnection) to the arguments of the tool's menu item.",
                    nameof(args));
            }
            return new SkylineSession(connectionName);
        }

        /// <summary>
        /// A session for the Skyline that connected to the AI Connector most recently, for
        /// running a tool outside Skyline while developing it. Null when no running Skyline has
        /// connected: start Skyline and choose Tools > AI Connector.
        /// </summary>
        public static SkylineSession FindRunning()
        {
            string directory = JsonToolConstants.GetConnectionDirectory();
            if (!Directory.Exists(directory))
                return null;
            var newest = Directory.GetFiles(directory,
                    JsonToolConstants.CONNECTION_FILE_PREFIX + @"*" + JsonToolConstants.CONNECTION_FILE_EXT)
                .Select(ReadConnectionFile)
                .Where(connection => connection != null && IsRunning(connection.ProcessId))
                .OrderByDescending(connection => connection.ConnectedAt, StringComparer.Ordinal)
                .FirstOrDefault();
            return newest == null ? null : new SkylineSession(newest.PipeName);
        }

        /// <summary>
        /// The name of Skyline's JSON pipe.
        /// </summary>
        public string PipeName { get; }

        /// <summary>
        /// How long a call waits for Skyline to accept the connection, which it does not do while
        /// it is busy with another call or showing a dialog.
        /// </summary>
        public int ConnectTimeoutMillis { get; set; } = 5000;

        /// <summary>
        /// Connects to Skyline, makes the calls in <paramref name="calls"/>, and disconnects.
        /// </summary>
        public T Call<T>(Func<IJsonToolService, T> calls)
        {
            using var client = SkylineJsonToolClient.Connect(PipeName, ConnectTimeoutMillis);
            return calls(client);
        }

        /// <summary>
        /// Connects to Skyline, makes the calls in <paramref name="calls"/>, and disconnects.
        /// </summary>
        public void Call(Action<IJsonToolService> calls)
        {
            using var client = SkylineJsonToolClient.Connect(PipeName, ConnectTimeoutMillis);
            calls(client);
        }

        private static bool IsConnectionName(string arg)
        {
            return arg != null &&
                   (Guid.TryParse(arg, out _) ||
                    arg.StartsWith(JsonToolConstants.JSON_PIPE_PREFIX, StringComparison.Ordinal));
        }

        private class ConnectionFile
        {
            public string PipeName { get; set; }
            public int ProcessId { get; set; }
            public string ConnectedAt { get; set; }
        }

        private static ConnectionFile ReadConnectionFile(string path)
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;
                return new ConnectionFile
                {
                    PipeName = root.GetProperty(nameof(JsonToolConstants.JSON.pipe_name)).GetString(),
                    ProcessId = root.GetProperty(nameof(JsonToolConstants.JSON.process_id)).GetInt32(),
                    // ISO 8601, so ordinal order is time order
                    ConnectedAt = root.GetProperty(nameof(JsonToolConstants.JSON.connected_at)).GetString()
                };
            }
            catch (Exception)
            {
                // Being written, or left by another version: not a Skyline to connect to
                return null;
            }
        }

        private static bool IsRunning(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return !process.HasExited;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
