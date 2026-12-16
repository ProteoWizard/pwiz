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
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Properties;
using pwiz.Skyline.ToolsUI;
using pwiz.Skyline.Util;
using pwiz.SkylineTestUtil;

namespace pwiz.SkylineTestFunctional
{
    /// <summary>
    /// Installs .NET tools that need a runtime Skyline does not run on, and checks that Skyline
    /// downloads it once into the ToolsShared folder for all of them, checks it against the hash
    /// Microsoft publishes, starts the tools on it, and removes it with the last tool that needs it.
    /// </summary>
    [TestClass]
    public class ToolDotNetRuntimesTest : AbstractFunctionalTest
    {
        private const string RUNTIME_VERSION = "99.0.1";
        private const string RUNTIME_CHANNEL = "99.0";
        private const string BAD_HASH_CHANNEL = "98.0";
        private const string EXACT_VERSION_CHANNEL = "97.0";
        private const string EXACT_VERSION = "97.0.1";

        private readonly Dictionary<Uri, byte[]> _responses = new Dictionary<Uri, byte[]>();
        private int _toolCountBefore;

        [TestMethod]
        public void TestToolDotNetRuntimes()
        {
            TestFilesZip = @"TestFunctional\ToolDotNetRuntimesTest.zip";
            RunFunctionalTest();
        }

        protected override void DoTest()
        {
            var runtimes = new ToolDotNetRuntimes();
            AddRelease(runtimes, RUNTIME_CHANNEL, null, RUNTIME_VERSION);
            AddRelease(runtimes, BAD_HASH_CHANNEL, new string('0', 128), "98.0.1");
            AddRelease(runtimes, EXACT_VERSION_CHANNEL, null, "97.0.2", EXACT_VERSION);
            using var helper = new HttpClientTestHelper(new HttpClientTestBehavior
            {
                ResponseFactory = uri => _responses.TryGetValue(uri, out var bytes) ? new MemoryStream(bytes) : null
            });

            _toolCountBefore = Settings.Default.ToolList.Count;
            VerifySharedDownload(runtimes);
            VerifyToolsStartOnTheirRuntime(runtimes);
            VerifyMismatchedHashRejected(runtimes);
            VerifyExactVersionDownloaded(runtimes);
            VerifyRemovedWithLastTool(runtimes);
        }

        /// <summary>
        /// Two tools need .NET 99: the first install downloads it, the second finds it there.
        /// </summary>
        private void VerifySharedDownload(ToolDotNetRuntimes runtimes)
        {
            InstallTool(MakeToolZip(@"NetToolA", RUNTIME_CHANNEL + @".0"));
            Assert.IsTrue(Directory.Exists(GetCoreFolder(runtimes, RUNTIME_VERSION)));
            Assert.IsTrue(Directory.Exists(Path.Combine(DotNetRuntimeConfig.GetHostFxrFolder(runtimes.Folder), RUNTIME_VERSION)));
            Assert.IsFalse(Directory.EnumerateDirectories(runtimes.Folder).Any(folder => Path.GetFileName(folder).StartsWith(@"~")),
                @"The staging folder was not removed");

            // A second download would find the version folder there and leave this file alone
            string marker = Path.Combine(GetCoreFolder(runtimes, RUNTIME_VERSION), @"marker.txt");
            File.WriteAllText(marker, string.Empty);
            InstallTool(MakeToolZip(@"NetToolB", RUNTIME_CHANNEL + @".0"));
            Assert.IsTrue(File.Exists(marker));
            Assert.AreEqual(_toolCountBefore + 2, Settings.Default.ToolList.Count);
        }

        /// <summary>
        /// A tool that accepts the runtime Skyline runs on is started on it, with nothing downloaded;
        /// one that needs .NET 99 is started on the downloaded runtime.
        /// </summary>
        private void VerifyToolsStartOnTheirRuntime(ToolDotNetRuntimes runtimes)
        {
            var tool = Settings.Default.ToolList.Single(t => t.Title == @"NetToolA");
            var startInfo = new ProcessStartInfo(tool.Command.Replace(ToolMacros.TOOL_DIR, tool.ToolDirPath));
            runtimes.PrepareToStart(startInfo, new SilentProgressMonitor());
            Assert.AreEqual(runtimes.Folder, startInfo.Environment[PrivateDotNetRuntime.DOTNET_ROOT]);

            Assert.IsNotNull(runtimes.SkylineRuntimeFolder);
            string skylineVersionTool = WriteProgram(TestFilesDir.GetTestPath(@"SkylineVersionTool"),
                @"SkylineVersionTool", new Version(Environment.Version.Major, 0, 0).ToString());
            var skylineStartInfo = new ProcessStartInfo(skylineVersionTool);
            runtimes.PrepareToStart(skylineStartInfo, new SilentProgressMonitor());
            Assert.AreEqual(runtimes.SkylineRuntimeFolder, skylineStartInfo.Environment[PrivateDotNetRuntime.DOTNET_ROOT]);
        }

        /// <summary>
        /// A runtime that does not match its published hash is not used, but the tool stays installed.
        /// </summary>
        private void VerifyMismatchedHashRejected(ToolDotNetRuntimes runtimes)
        {
            string toolZip = MakeToolZip(@"NetToolC", BAD_HASH_CHANNEL + @".0");
            var configureToolsDlg = ShowDialog<ConfigureToolsDlg>(SkylineWindow.ShowConfigureToolsDlg);
            RunDlg<MessageDlg>(() => configureToolsDlg.InstallZipTool(toolZip), messageDlg =>
            {
                AssertEx.Contains(messageDlg.Message,
                    ToolsUIResources.ToolInstallUI_UpdateDotNetRuntimes_The_tool_is_installed__but_the__NET_runtime_it_needs_could_not_be_downloaded__Skyline_will_try_again_when_you_run_the_tool_);
                AssertEx.Contains(messageDlg.Message, string.Format(
                    ToolsResources.ToolDotNetRuntimes_DownloadAndExtract_The_file__0__does_not_match_the_hash_Microsoft_publishes_for_it_,
                    GetRuntimeUri(BAD_HASH_CHANNEL + @".1", runtimes)));
                messageDlg.OkDialog();
            });
            OkDialog(configureToolsDlg, configureToolsDlg.OkDialog);
            Assert.AreEqual(_toolCountBefore + 3, Settings.Default.ToolList.Count);
            Assert.IsFalse(Directory.Exists(GetCoreFolder(runtimes, @"98.0.1")));
        }

        /// <summary>
        /// A tool that runs only on the version it was built for gets that release, not the
        /// channel's latest patch.
        /// </summary>
        private void VerifyExactVersionDownloaded(ToolDotNetRuntimes runtimes)
        {
            InstallTool(MakeToolZip(@"NetToolD", EXACT_VERSION, DotNetRuntimeConfig.ROLL_FORWARD_DISABLE));
            Assert.IsTrue(Directory.Exists(GetCoreFolder(runtimes, EXACT_VERSION)));
            Assert.IsFalse(Directory.Exists(GetCoreFolder(runtimes, @"97.0.2")));
        }

        /// <summary>
        /// Uninstalling one of the two tools that need .NET 99 leaves it; uninstalling the other
        /// removes it, and with no runtime left, the whole dotnet folder.
        /// </summary>
        private void VerifyRemovedWithLastTool(ToolDotNetRuntimes runtimes)
        {
            RemoveTool(@"NetToolD");
            Assert.IsFalse(Directory.Exists(GetCoreFolder(runtimes, EXACT_VERSION)));
            RemoveTool(@"NetToolC");
            RemoveTool(@"NetToolA");
            Assert.IsTrue(Directory.Exists(GetCoreFolder(runtimes, RUNTIME_VERSION)));
            RemoveTool(@"NetToolB");
            Assert.IsFalse(Directory.Exists(ToolDescriptionHelpers.GetSharedToolFilesDirectory()));
        }

        private void InstallTool(string toolZip)
        {
            var configureToolsDlg = ShowDialog<ConfigureToolsDlg>(SkylineWindow.ShowConfigureToolsDlg);
            RunUI(() => configureToolsDlg.InstallZipTool(toolZip));
            OkDialog(configureToolsDlg, configureToolsDlg.OkDialog);
        }

        private void RemoveTool(string title)
        {
            var configureToolsDlg = ShowDialog<ConfigureToolsDlg>(SkylineWindow.ShowConfigureToolsDlg);
            RunUI(() =>
            {
                configureToolsDlg.listTools.SelectedIndex = configureToolsDlg.ToolList.IndexOf(
                    configureToolsDlg.ToolList.Single(tool => tool.Title == title));
                configureToolsDlg.Remove();
            });
            OkDialog(configureToolsDlg, configureToolsDlg.OkDialog);
        }

        /// <summary>
        /// A tool zip whose one menu item is a framework-dependent .NET program built for
        /// <paramref name="netCoreVersion"/>.
        /// </summary>
        private string MakeToolZip(string name, string netCoreVersion, string rollForward = null)
        {
            string folder = TestFilesDir.GetTestPath(name);
            string toolInf = Path.Combine(folder, ToolManifest.TOOL_INF);
            Directory.CreateDirectory(toolInf);
            File.WriteAllLines(Path.Combine(toolInf, @"info.properties"), new[]
            {
                @"Name = " + name,
                @"Version = 1.0",
                @"Identifier = URN:LSID:skyline.ms:" + name
            });
            File.WriteAllLines(Path.Combine(toolInf, name + @".properties"), new[]
            {
                @"Title = " + name,
                @"Command = $(ToolDir)\\" + name + @".exe" // .properties escapes a backslash
            });
            WriteProgram(folder, name, netCoreVersion, rollForward);
            string zipPath = folder + @".zip";
            ZipFile.CreateFromDirectory(folder, zipPath);
            return zipPath;
        }

        private static string WriteProgram(string folder, string name, string netCoreVersion, string rollForward = null)
        {
            Directory.CreateDirectory(folder);
            string exePath = Path.Combine(folder, name + @".exe");
            File.WriteAllText(exePath, string.Empty);
            var runtimeOptions = new JObject
            {
                [@"framework"] = new JObject
                {
                    [@"name"] = DotNetRuntimeConfig.FRAMEWORK_NETCORE,
                    [@"version"] = netCoreVersion
                }
            };
            if (rollForward != null)
                runtimeOptions[@"rollForward"] = rollForward;
            var runtimeConfig = new JObject { [@"runtimeOptions"] = runtimeOptions };
            File.WriteAllText(Path.ChangeExtension(exePath, @".runtimeconfig.json"), runtimeConfig.ToString());
            return exePath;
        }

        /// <summary>
        /// Serves a releases.json for <paramref name="channel"/> listing <paramref name="versions"/>,
        /// newest first as Microsoft lists them, and a runtime archive for each, a host and a
        /// Microsoft.NETCore.App folder of its version, under the hash given, or the archive's own
        /// when none is.
        /// </summary>
        private void AddRelease(ToolDotNetRuntimes runtimes, string channel, string hash, params string[] versions)
        {
            var releaseArray = new JArray();
            for (int i = 0; i < versions.Length; i++)
            {
                string version = versions[i];
                byte[] archive;
                using (var stream = new MemoryStream())
                {
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                    {
                        AddEntry(zip, @"host/fxr/" + version + @"/hostfxr.dll");
                        AddEntry(zip, @"shared/" + DotNetRuntimeConfig.FRAMEWORK_NETCORE + @"/" + version + @"/System.Private.CoreLib.dll");
                    }
                    archive = stream.ToArray();
                }
                var runtimeUri = GetRuntimeUri(version, runtimes);
                _responses[runtimeUri] = archive;
                releaseArray.Add(new JObject
                {
                    [@"release-date"] = new DateTime(2026, 1, versions.Length - i).ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture),
                    [@"release-version"] = version,
                    [@"runtime"] = new JObject
                    {
                        [@"version"] = version,
                        [@"files"] = new JArray(new JObject
                        {
                            [@"name"] = @"dotnet-runtime-" + runtimes.RuntimeIdentifier + @".zip",
                            [@"rid"] = runtimes.RuntimeIdentifier,
                            [@"url"] = runtimeUri.AbsoluteUri,
                            [@"hash"] = hash ?? string.Concat(SHA512.HashData(archive).Select(b => b.ToString(@"x2", CultureInfo.InvariantCulture)))
                        })
                    }
                });
            }

            var releases = new JObject
            {
                [@"latest-release"] = versions[0],
                [@"releases"] = releaseArray
            };
            _responses[new Uri(runtimes.ReleaseMetadataUri, channel + @"/releases.json")] =
                System.Text.Encoding.UTF8.GetBytes(releases.ToString());
        }

        private static Uri GetRuntimeUri(string version, ToolDotNetRuntimes runtimes)
        {
            return new Uri($@"https://builds.dotnet.microsoft.com/dotnet/Runtime/{version}/dotnet-runtime-{version}-{runtimes.RuntimeIdentifier}.zip");
        }

        private static void AddEntry(ZipArchive zip, string path)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open());
            writer.Write(path);
        }

        private static string GetCoreFolder(ToolDotNetRuntimes runtimes, string version)
        {
            return Path.Combine(DotNetRuntimeConfig.GetFrameworkFolder(runtimes.Folder, DotNetRuntimeConfig.FRAMEWORK_NETCORE), version);
        }
    }
}
