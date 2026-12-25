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
using System.Reflection;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using pwiz.Skyline;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;
using pwiz.Skyline.ToolsUI;
using pwiz.SkylineTestUtil;
using SkylineTool;

namespace pwiz.SkylineTestConnected
{
    /// <summary>
    /// Installs an AI Connector tool zip and runs its hidden "AI Connector (Sandbox)" menu item, as a
    /// tester would with Shift held: the connector starts on the runtime Skyline picks for it, connects
    /// to this Skyline, and deploys its MCP server to a sandbox folder of its own, leaving the server
    /// in everyday use as it was. The sandboxed server then answers MCP calls about this Skyline.
    /// </summary>
    [TestClass]
    public class AiConnectorSandboxTest : AbstractFunctionalTestEx
    {
        private const string CONNECTOR_EXE = "SkylineAiConnector.exe";
        private const string MCP_SERVER_EXE = "SkylineMcpServer.exe";
        private const string MCP_SERVER_FOLDER = "mcp-server";
        private const string SANDBOX_ARGUMENT = "--sandbox";
        private const int WAIT_MILLIS = 60 * 1000;

        [TestMethod, NoParallelTesting(TestExclusionReason.SHARED_DIRECTORY_WRITE)]
        public void TestAiConnectorSandbox()
        {
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            VerifySandbox(TestContext.GetProjectDirectory(
                @"Executables\Tools\SkylineMcp\SkylineAiConnector\SkylineAiConnector.zip"));

            // The Avalonia connector from Skyline/work/20261206_maui_msconvertgui_seems, built once
            // and left to drift from this Skyline: the same zip layout, with a different window
            VerifySandbox(TestContext.GetProjectDirectory(@"TestConnected\SkylineAiConnector-Avalonia.zip"));
        }

        private void VerifySandbox(string zipPath)
        {
            Assert.IsTrue(File.Exists(zipPath), @"Missing tool zip " + zipPath);
            RunDlg<ConfigureToolsDlg>(SkylineWindow.ShowConfigureToolsDlg, dlg =>
            {
                dlg.RemoveAllTools();
                dlg.OkDialog();
            });
            RunDlg<ConfigureToolsDlg>(SkylineWindow.ShowConfigureToolsDlg, dlg =>
            {
                dlg.InstallZipTool(zipPath);
                dlg.OkDialog();
            });

            var tools = Settings.Default.ToolList.ToList();
            Assert.AreEqual(2, tools.Count, @"Expected the AI Connector and its sandbox item");
            Assert.IsFalse(tools[0].Hidden);
            Assert.IsTrue(tools[1].Hidden);
            StringAssert.Contains(tools[1].Arguments, SANDBOX_ARGUMENT);

            // The hidden item is on the Tools menu only with Shift held
            RunUI(() =>
            {
                SkylineWindow.PopulateToolsMenu(false);
                Assert.IsNull(SkylineWindow.GetToolMenuItem(1));
                SkylineWindow.PopulateToolsMenu(true);
                Assert.AreEqual(tools[1].DisplayTitle, SkylineWindow.GetToolText(1));
            });

            string toolDir = tools[1].ToolDirPath;
            string connectorPath = Path.Combine(toolDir, tools[1].Command.Substring(ToolMacros.TOOL_DIR.Length + 1));
            string sandboxServerDir = GetSandboxServerDir(connectorPath);
            string sourceServerDir = Path.Combine(toolDir, MCP_SERVER_FOLDER);
            string everydayServerPath = Path.Combine(JsonToolConstants.GetConnectionDirectory(), @"server", MCP_SERVER_EXE);
            var everydayServerTime = GetLastWriteTimeUtc(everydayServerPath);
            DirectoryEx.SafeDelete(sandboxServerDir);

            try
            {
                RunUI(() => SkylineWindow.RunTool(1));

                // Deployed once every file of the tool's MCP server is there at its full size
                WaitForCondition(WAIT_MILLIS, () => IsDeployed(sourceServerDir, sandboxServerDir),
                    @"The sandbox connector did not deploy its MCP server to " + sandboxServerDir);
                Assert.IsTrue(File.Exists(
                        JsonToolConstants.GetConnectionFilePath(Program.MainJsonRpcDispatcher.PipeName)),
                    @"The connector did not have Skyline write its connection file");
                Assert.AreEqual(everydayServerTime, GetLastWriteTimeUtc(everydayServerPath),
                    @"The sandbox connector changed the MCP server in everyday use");

                VerifyMcpServer(Path.Combine(sandboxServerDir, MCP_SERVER_EXE));
            }
            finally
            {
                StopConnector(toolDir);
                DirectoryEx.SafeDelete(sandboxServerDir);
                string sandboxesDir = Path.GetDirectoryName(sandboxServerDir);
                if (Directory.Exists(sandboxesDir) && !Directory.EnumerateFileSystemEntries(sandboxesDir).Any())
                    DirectoryEx.SafeDelete(sandboxesDir);
            }
        }

        /// <summary>
        /// Where the connector at <paramref name="connectorPath"/> deploys its MCP server in a sandbox:
        /// a folder named for the connector's version, as ConnectorSandbox in the connector names it.
        /// </summary>
        private static string GetSandboxServerDir(string connectorPath)
        {
            // A .NET exe is a launcher for the .dll beside it, which holds the version
            string assemblyPath = Path.ChangeExtension(connectorPath, @".dll");
            if (!File.Exists(assemblyPath))
                assemblyPath = connectorPath;
            string version = AssemblyName.GetAssemblyName(assemblyPath).Version.ToString();
            return Path.Combine(JsonToolConstants.GetConnectionDirectory(), @"sandboxes",
                @"skyline-sandbox-" + version.Replace('.', '-'));
        }

        private static DateTime? GetLastWriteTimeUtc(string path)
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }

        private static bool IsDeployed(string sourceDir, string targetDir)
        {
            return Directory.GetFiles(sourceDir).All(sourceFile =>
            {
                var targetFile = new FileInfo(Path.Combine(targetDir, Path.GetFileName(sourceFile)));
                return targetFile.Exists && targetFile.Length == new FileInfo(sourceFile).Length;
            });
        }

        private static void StopConnector(string toolDir)
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(CONNECTOR_EXE)))
            {
                using (process)
                {
                    try
                    {
                        string exePath = process.MainModule?.FileName;
                        if (exePath != null && exePath.StartsWith(toolDir, StringComparison.OrdinalIgnoreCase))
                        {
                            process.Kill();
                            process.WaitForExit(5000);
                        }
                    }
                    catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                    {
                        // Exited already, or not one this test can see into, which it did not start
                    }
                }
            }
        }

        /// <summary>
        /// Starts the sandboxed MCP server as a chat app would and asks it for this Skyline's version.
        /// </summary>
        private void VerifyMcpServer(string serverPath)
        {
            var startInfo = new ProcessStartInfo(serverPath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.Environment[@"SKYLINE_MCP_TEST"] = @"1";
            using var process = Process.Start(startInfo);
            Assert.IsNotNull(process);
            try
            {
                var stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
                int id = 0;
                McpCall(process, stdin, ref id, @"initialize", new JObject
                {
                    [@"protocolVersion"] = @"2024-11-05",
                    [@"capabilities"] = new JObject(),
                    [@"clientInfo"] = new JObject { [@"name"] = @"test", [@"version"] = @"1.0" }
                });
                Send(stdin, new JObject { [@"jsonrpc"] = @"2.0", [@"method"] = @"notifications/initialized" });

                // Other Skylines on this computer may be connected too
                int processId = Process.GetCurrentProcess().Id;
                CallTool(process, stdin, ref id, @"skyline_set_instance", new JObject { [@"processId"] = processId });
                string version = CallTool(process, stdin, ref id, @"skyline_get_version", new JObject());
                Assert.AreEqual(Install.Version, version);
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill();
            }
        }

        private static string CallTool(Process process, StreamWriter stdin, ref int id, string toolName, JObject arguments)
        {
            var result = McpCall(process, stdin, ref id, @"tools/call",
                new JObject { [@"name"] = toolName, [@"arguments"] = arguments });
            Assert.AreNotEqual(true, (bool?) result[@"isError"], @"{0} failed: {1}", toolName, result);
            return (string) result[@"content"]?[0]?[@"text"];
        }

        private static JObject McpCall(Process process, StreamWriter stdin, ref int id, string method, JObject parameters)
        {
            int requestId = ++id;
            Send(stdin, new JObject
            {
                [@"jsonrpc"] = @"2.0",
                [@"id"] = requestId,
                [@"method"] = method,
                [@"params"] = parameters
            });
            while (true)
            {
                string line = process.StandardOutput.ReadLine();
                if (line == null)
                    Assert.Fail(@"The MCP server stopped: {0}", process.StandardError.ReadToEnd());
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var message = JObject.Parse(line);
                if ((int?) message[@"id"] != requestId)
                    continue;
                Assert.IsNull(message[@"error"], @"{0} failed: {1}", method, line);
                return (JObject) message[@"result"];
            }
        }

        private static void Send(StreamWriter writer, JObject message)
        {
            writer.WriteLine(message.ToString(Formatting.None));
            writer.Flush();
        }
    }
}
