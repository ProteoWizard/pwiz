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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SkylineTool;

namespace SkylineAiConnector
{
    /// <summary>
    /// Copies the MCP server out of the installed tool into ~/.skyline-mcp/server/, where the chat apps
    /// are told to start it, and says how to start it. On Windows the server is a native executable that
    /// needs no .NET runtime. Elsewhere it is a framework-dependent SkylineMcpServer.dll, started with the
    /// dotnet of the runtime this connector, and so Skyline, runs on.
    /// </summary>
    public static class McpServerDeployer
    {
        public const string MCP_SERVER_NAME = "SkylineMcpServer";
        public const string MCP_SERVER_EXE = MCP_SERVER_NAME + ".exe";
        public const string MCP_SERVER_DLL = MCP_SERVER_NAME + ".dll";
        private const string NATIVE_SERVER_SUBFOLDER = "mcp-server";
        private const string PORTABLE_SERVER_SUBFOLDER = "mcp-server-net10";
        private const string SERVER_SUBFOLDER = "server";

        /// <summary>
        /// The deployment target directory: ~/.skyline-mcp/
        /// </summary>
        public static string DeployDir
        {
            get { return JsonToolConstants.GetConnectionDirectory(); }
        }

        /// <summary>
        /// The server/ subdirectory where MCP server files are deployed, or a sandbox's own folder.
        /// </summary>
        public static string ServerDir
        {
            get
            {
                return ConnectorSandbox.IsActive
                    ? ConnectorSandbox.GetServerDir(DeployDir)
                    : Path.Combine(DeployDir, SERVER_SUBFOLDER);
            }
        }

        /// <summary>
        /// The deployed file a chat app starts: the native exe on Windows, the dll elsewhere.
        /// </summary>
        public static string DeployedServerPath
        {
            get { return Path.Combine(ServerDir, IsWindows ? MCP_SERVER_EXE : MCP_SERVER_DLL); }
        }

        /// <summary>
        /// The program a chat app runs to start the server, with forward slashes, which every chat
        /// app's config accepts.
        /// </summary>
        public static string ServerCommand
        {
            get { return ToConfigPath(IsWindows ? DeployedServerPath : DotnetPath); }
        }

        /// <summary>
        /// The arguments that go with <see cref="ServerCommand"/>: none for the native exe, the path of
        /// the dll for dotnet.
        /// </summary>
        public static string[] ServerArguments
        {
            get { return IsWindows ? Array.Empty<string>() : new[] { ToConfigPath(DeployedServerPath) }; }
        }

        public static bool IsWindows
        {
            get { return RuntimeInformation.IsOSPlatform(OSPlatform.Windows); }
        }

        public static bool IsMacOS
        {
            get { return RuntimeInformation.IsOSPlatform(OSPlatform.OSX); }
        }

        /// <summary>
        /// Deploy the MCP server to ~/.skyline-mcp/server/ if needed, copying everything in the
        /// tool's server folder for this platform. Returns true if deployment occurred, false if
        /// already up to date. Throws if the source directory is missing.
        /// </summary>
        public static bool Deploy()
        {
            string sourceDir = SourceDir;
            if (!Directory.Exists(sourceDir))
            {
                throw new InvalidOperationException(
                    "MCP server files not found at: " + sourceDir +
                    "\nThe tool installation may be incomplete.");
            }

            string sourceServer = Path.Combine(sourceDir, Path.GetFileName(DeployedServerPath));
            if (!File.Exists(sourceServer))
            {
                throw new InvalidOperationException(
                    "MCP server not found: " + sourceServer);
            }

            // Check if deployment is needed by comparing timestamp and size. Size check is needed
            // because Skyline tool re-install extracts from ZIP, which can preserve original
            // timestamps even when content has changed.
            string deployedServer = DeployedServerPath;
            if (File.Exists(deployedServer))
            {
                var sourceTime = File.GetLastWriteTimeUtc(sourceServer);
                var deployedTime = File.GetLastWriteTimeUtc(deployedServer);
                var sourceSize = new FileInfo(sourceServer).Length;
                var deployedSize = new FileInfo(deployedServer).Length;
                if (sourceTime <= deployedTime && sourceSize == deployedSize)
                    return false; // Already up to date
            }

            foreach (string sourceFile in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string targetFile = Path.Combine(ServerDir, sourceFile.Substring(sourceDir.Length).TrimStart(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile));
                // Windows refuses to replace a file a running server has open. Elsewhere replacing it in
                // place would change the code under a running server, so it is unlinked first: the
                // running server keeps the old file and the next one gets the new.
                if (!IsWindows && File.Exists(targetFile))
                    File.Delete(targetFile);
                File.Copy(sourceFile, targetFile, true);
            }

            return true;
        }

        /// <summary>
        /// The folder at the root of the installed tool ZIP that holds the server for this platform:
        /// next to the .NET Framework connector, which is at the root, or one folder up from the
        /// .NET 10 connector, which is in net10/.
        /// </summary>
        private static string SourceDir
        {
            get
            {
                string subfolder = IsWindows ? NATIVE_SERVER_SUBFOLDER : PORTABLE_SERVER_SUBFOLDER;
                string connectorDir = AppDomain.CurrentDomain.BaseDirectory;
                string sourceDir = Path.Combine(connectorDir, subfolder);
                if (!Directory.Exists(sourceDir))
                {
                    string parentDir = Path.GetDirectoryName(connectorDir.TrimEnd(Path.DirectorySeparatorChar));
                    if (parentDir != null && Directory.Exists(Path.Combine(parentDir, subfolder)))
                        sourceDir = Path.Combine(parentDir, subfolder);
                }
                return sourceDir;
            }
        }

        /// <summary>
        /// The dotnet host of the runtime this process runs on, which is the runtime Skyline launched the
        /// connector with. Chat apps do not start the server from a shell, so "dotnet" on PATH would
        /// often not be found; the runtime folder is three levels above the folder of its core library
        /// (dotnet/shared/Microsoft.NETCore.App/&lt;version&gt;/).
        /// </summary>
        private static string DotnetPath
        {
            get
            {
                string hostName = IsWindows ? "dotnet.exe" : "dotnet";
                string processPath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (processPath != null && Path.GetFileName(processPath) == hostName)
                    return processPath;
                string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
                string dotnetRoot = string.IsNullOrEmpty(runtimeDir)
                    ? null
                    : Directory.GetParent(runtimeDir)?.Parent?.Parent?.FullName;
                if (dotnetRoot != null && File.Exists(Path.Combine(dotnetRoot, hostName)))
                    return Path.Combine(dotnetRoot, hostName);
                string environmentRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
                if (!string.IsNullOrEmpty(environmentRoot) && File.Exists(Path.Combine(environmentRoot, hostName)))
                    return Path.Combine(environmentRoot, hostName);
                return hostName;
            }
        }

        private static string ToConfigPath(string path)
        {
            return path.Replace('\\', '/');
        }
    }
}
