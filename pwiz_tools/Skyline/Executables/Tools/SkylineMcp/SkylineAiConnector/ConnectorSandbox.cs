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
using System.IO;
using System.Linq;

namespace SkylineAiConnector
{
    /// <summary>
    /// The connector started with --sandbox, as the hidden "AI Connector (Sandbox)" item on Skyline's
    /// Tools menu starts it: for trying a connector other than the one in everyday use without
    /// disturbing it. The sandbox deploys its MCP server to a folder of its own and registers it with
    /// chat apps under a name of its own, both from the connector's version, so the "skyline" server
    /// stays as it is and launching the same connector again reuses the same sandbox.
    /// </summary>
    public static class ConnectorSandbox
    {
        public const string ARGUMENT = "--sandbox";
        public const string DEFAULT_MCP_SERVER_NAME = "skyline";
        private const string SANDBOXES_FOLDER = "sandboxes";

        public static bool IsActive { get; private set; }

        /// <summary>
        /// The name the MCP server is registered under in chat apps: "skyline", or in a sandbox, for
        /// example "skyline-sandbox-26-1-2-344". Letters, digits and hyphens only, because Codex
        /// reads a dot in it as a TOML key separator.
        /// </summary>
        public static string McpServerName { get; private set; } = DEFAULT_MCP_SERVER_NAME;

        /// <summary>
        /// Reads the connector's command line: $(SkylineConnection) first, then --sandbox if given.
        /// </summary>
        public static void ReadArguments(string[] args)
        {
            IsActive = args.Skip(1).Contains(ARGUMENT);
            McpServerName = DEFAULT_MCP_SERVER_NAME;
            if (IsActive)
            {
                string version = typeof(ConnectorSandbox).Assembly.GetName().Version.ToString();
                McpServerName += "-sandbox-" + version.Replace('.', '-');
            }
        }

        /// <summary>
        /// The folder of this sandbox's MCP server, under <paramref name="deployDir"/>.
        /// </summary>
        public static string GetServerDir(string deployDir)
        {
            return Path.Combine(deployDir, SANDBOXES_FOLDER, McpServerName);
        }
    }
}
