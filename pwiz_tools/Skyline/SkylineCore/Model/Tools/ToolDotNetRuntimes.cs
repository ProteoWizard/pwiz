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
using System.Formats.Tar;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.Tools
{
    /// <summary>
    /// The .NET runtimes that external tools run on. A framework-dependent .NET tool runs on
    /// the runtime Skyline runs on when that is one it accepts, and otherwise on one Skyline
    /// downloads from Microsoft into the dotnet folder of
    /// <see cref="ToolDescriptionHelpers.GetSharedToolFilesDirectory"/>, where every tool that
    /// needs it shares it, and which Skyline removes when no installed tool needs it any more.
    /// A runtime installed on the machine is never looked for, so that where a tool's runtime
    /// comes from is the same on every platform and every way of installing Skyline.
    /// </summary>
    public class ToolDotNetRuntimes
    {
        public const string DOTNET_FOLDER = "dotnet";
        public const string RELEASE_METADATA_URL = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/";

        public ToolDotNetRuntimes()
        {
            Folder = Path.Combine(ToolDescriptionHelpers.GetSharedToolFilesDirectory(), DOTNET_FOLDER);
            SkylineRuntimeFolder = FindSkylineRuntimeFolder();
            ReleaseMetadataUri = new Uri(RELEASE_METADATA_URL);
            RuntimeIdentifier = GetRuntimeIdentifier();
        }

        /// <summary>
        /// The dotnet folder of runtimes Skyline downloads for tools.
        /// </summary>
        public string Folder { get; set; }

        /// <summary>
        /// The dotnet folder Skyline itself runs on, or null when Skyline is self-contained and
        /// has no runtime a tool could share.
        /// </summary>
        public string SkylineRuntimeFolder { get; set; }

        public Uri ReleaseMetadataUri { get; set; }

        /// <summary>
        /// The platform of the runtime to download, such as win-x64.
        /// </summary>
        public string RuntimeIdentifier { get; set; }

        /// <summary>
        /// The dotnet folder the program needing <paramref name="config"/> runs on now, or null
        /// when it needs one Skyline has not downloaded.
        /// </summary>
        public string FindDotNetRoot(DotNetRuntimeConfig config)
        {
            if (config.IsSatisfiedBy(SkylineRuntimeFolder))
                return SkylineRuntimeFolder;
            if (config.IsSatisfiedBy(Folder))
                return Folder;
            return null;
        }

        /// <summary>
        /// Points a .NET program about to start at a runtime it runs on, downloading the runtime
        /// first if Skyline does not have it, as for a tool installed before it needed one.
        /// Returns false when the download was canceled and the program has no runtime to start on.
        /// </summary>
        public bool PrepareToStart(ProcessStartInfo startInfo, IProgressMonitor progressMonitor)
        {
            if (startInfo.UseShellExecute)
                return true;
            if (DotNetRuntimeConfig.ForProgram(startInfo.FileName) == null)
                return true;
            string dotNetRoot = GetDotNetRoot(startInfo.FileName, progressMonitor);
            if (dotNetRoot == null)
                return false;
            startInfo.Environment[PrivateDotNetRuntime.DOTNET_ROOT] = dotNetRoot;
            // An apphost looks first at the variable for its own architecture, so one inherited from
            // Skyline's environment would otherwise send the tool to another runtime
            startInfo.Environment[ArchitectureDotNetRootVariable] = dotNetRoot;
            return true;
        }

        /// <summary>
        /// The dotnet folder a framework-dependent .NET program runs on, downloading its runtime first
        /// if Skyline does not have it, or null if the program has no runtimeconfig.json or the download
        /// was canceled. Its dotnet host starts the program's dll where there is no exe to start, as on
        /// macOS and Linux.
        /// </summary>
        public string GetDotNetRoot(string programPath, IProgressMonitor progressMonitor)
        {
            var config = DotNetRuntimeConfig.ForProgram(programPath);
            if (config == null)
                return null;
            string dotNetRoot = FindDotNetRoot(config);
            if (dotNetRoot == null)
            {
                Download(config, progressMonitor);
                if (progressMonitor.IsCanceled)
                    return null;
                dotNetRoot = Folder;
            }
            return dotNetRoot;
        }

        /// <summary>
        /// The DOTNET_ROOT variable of the architecture the tools are built for, which is the one
        /// Skyline runs as, such as DOTNET_ROOT_X64.
        /// </summary>
        public static string ArchitectureDotNetRootVariable =>
            PrivateDotNetRuntime.DOTNET_ROOT + @"_" + RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();

        /// <summary>
        /// Downloads the runtimes the tools need that Skyline's own runtime cannot give them, as
        /// when installing them.
        /// </summary>
        public void DownloadFor(IEnumerable<ToolDescription> tools, IProgressMonitor progressMonitor)
        {
            foreach (var config in tools.Select(GetRuntimeConfig).Where(config => config != null))
            {
                if (progressMonitor.IsCanceled)
                    return;
                if (FindDotNetRoot(config) == null)
                    Download(config, progressMonitor);
            }
        }

        /// <summary>
        /// The runtimeconfig.json of a tool's program, in the tool's folder or, for a tool added
        /// by hand, at a full path, or null if it has none.
        /// </summary>
        public static DotNetRuntimeConfig GetRuntimeConfig(ToolDescription tool)
        {
            if (tool.Command == null)
                return null;
            if (tool.Command.StartsWith(ToolMacros.TOOL_DIR))
            {
                if (string.IsNullOrEmpty(tool.ToolDirPath))
                    return null;
                return DotNetRuntimeConfig.ForProgram(tool.Command.Replace(ToolMacros.TOOL_DIR, tool.ToolDirPath));
            }
            // ForProgram takes only a full path, so not a web address or another macro
            return DotNetRuntimeConfig.ForProgram(tool.Command);
        }

        /// <summary>
        /// Removes the downloaded runtimes none of <paramref name="tools"/> runs on: those of a tool
        /// uninstalled or updated to one that needs another, or one that Skyline's own runtime now gives.
        /// A runtime a running tool has open stays, whole, until the next time.
        /// </summary>
        public void RemoveUnneeded(IEnumerable<ToolDescription> tools)
        {
            if (!Directory.Exists(Folder))
                return;
            var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var config in tools.Select(GetRuntimeConfig).Where(config => config != null))
            {
                if (!Equals(FindDotNetRoot(config), Folder))
                    continue;
                foreach (var framework in config.RequiredFrameworks)
                {
                    var version = config.GetBestVersion(Folder, framework);
                    if (version != null)
                        needed.Add(GetVersionFolder(framework.Name, version));
                }
            }

            var keptCoreVersions = new HashSet<Version>();
            foreach (string frameworkFolder in GetSubfolders(DotNetRuntimeConfig.GetSharedFolder(Folder)))
            {
                string frameworkName = Path.GetFileName(frameworkFolder);
                foreach (var versionFolder in DotNetRuntimeConfig.GetVersionFolders(frameworkFolder))
                {
                    if (needed.Contains(GetVersionFolder(frameworkName, versionFolder.Key)))
                    {
                        if (frameworkName == DotNetRuntimeConfig.FRAMEWORK_NETCORE)
                            keptCoreVersions.Add(versionFolder.Key);
                    }
                    else
                    {
                        DeleteWhole(versionFolder.Value, Folder);
                    }
                }
            }
            // The host came with a version of Microsoft.NETCore.App
            foreach (var hostFolder in DotNetRuntimeConfig.GetVersionFolders(DotNetRuntimeConfig.GetHostFxrFolder(Folder)))
            {
                if (!keptCoreVersions.Contains(hostFolder.Key))
                    DeleteWhole(hostFolder.Value, Folder);
            }
            if (keptCoreVersions.Count == 0)
            {
                string sharedFolder = Path.GetDirectoryName(Folder);
                if (sharedFolder != null)
                {
                    DeleteWhole(Folder, sharedFolder);
                    if (Directory.Exists(sharedFolder) && !Directory.EnumerateFileSystemEntries(sharedFolder).Any())
                        DirectoryEx.SafeDelete(sharedFolder);
                }
            }
        }

        /// <summary>
        /// Deletes a folder all at once or not at all. It is first renamed into a "~" folder in
        /// <paramref name="stagingParent"/>, which Windows refuses while any file in it is open, as
        /// by a running tool or another Skyline downloading into it. A recursive delete would
        /// instead remove every file it could and leave a runtime that looks present but is not.
        /// </summary>
        private static void DeleteWhole(string folder, string stagingParent)
        {
            string stagingFolder = Path.Combine(stagingParent, @"~" + Guid.NewGuid().ToString(@"N"));
            try
            {
                Directory.Move(folder, stagingFolder);
            }
            catch (Exception)
            {
                // In use, so it stays until the next time
                return;
            }
            DirectoryEx.SafeDelete(stagingFolder);
        }

        private string GetVersionFolder(string frameworkName, Version version)
        {
            return Path.Combine(DotNetRuntimeConfig.GetFrameworkFolder(Folder, frameworkName), version.ToString());
        }

        /// <summary>
        /// Downloads the newest release of the runtime the program accepts from Microsoft into
        /// <see cref="Folder"/>, checking each file against the hash Microsoft publishes for it.
        /// </summary>
        public void Download(DotNetRuntimeConfig config, IProgressMonitor progressMonitor)
        {
            // The host and Microsoft.NETCore.App come in the runtime, which every program needs
            var frameworks = config.RequiredFrameworks;
            string channel = frameworks.First(f => f.Name == DotNetRuntimeConfig.FRAMEWORK_NETCORE).Version.ToString(2);
            IProgressStatus status = new ProgressStatus(string.Format(
                ToolsResources.ToolDotNetRuntimes_Download_Downloading__NET__0__runtime, channel));
            progressMonitor.UpdateProgress(status);
            using var httpClient = new HttpClientWithProgress(progressMonitor, status);
            var releases = JObject.Parse(httpClient.DownloadString(new Uri(ReleaseMetadataUri, channel + @"/releases.json")));
            var release = FindRelease(releases, frameworks);
            foreach (var framework in frameworks)
            {
                string frameworkName = framework.Name;
                bool hasHost = DotNetRuntimeConfig.GetVersionFolders(DotNetRuntimeConfig.GetHostFxrFolder(Folder)).Count > 0;
                if (config.GetBestVersion(Folder, framework) != null &&
                    (frameworkName != DotNetRuntimeConfig.FRAMEWORK_NETCORE || hasHost))
                {
                    continue;
                }
                var file = FindFile(release, frameworkName);
                if (file == null)
                {
                    throw new IOException(string.Format(
                        ToolsResources.ToolDotNetRuntimes_Download_Microsoft_offers_no_download_of__0___1__for__2__,
                        frameworkName, channel, RuntimeIdentifier));
                }
                DownloadAndExtract(httpClient, new Uri((string) file[@"url"]), (string) file[@"hash"]);
                if (progressMonitor.IsCanceled)
                    return;
            }
            if (!config.IsSatisfiedBy(Folder))
            {
                throw new IOException(string.Format(
                    ToolsResources.ToolDotNetRuntimes_Download_Microsoft_offers_no_download_of__0___1__for__2__,
                    string.Join(@", ", config.Frameworks), channel, RuntimeIdentifier));
            }
            progressMonitor.UpdateProgress(status.Complete());
        }

        /// <summary>
        /// The newest release of the channel whose versions of every framework the program needs,
        /// and of the runtime, are ones it runs on: the latest patch, unless its roll forward policy
        /// asks for an exact version. Null if there is none.
        /// </summary>
        private static JObject FindRelease(JObject releases, IList<DotNetFramework> frameworks)
        {
            return (releases[@"releases"] as JArray)?.OfType<JObject>()
                .OrderByDescending(release => (string) release[@"release-date"], StringComparer.Ordinal)
                .FirstOrDefault(release => frameworks.All(framework =>
                {
                    string product = GetProduct(framework.Name);
                    return product != null &&
                           Version.TryParse((string) release[product]?[@"version"], out var version) &&
                           DotNetRuntimeConfig.Accepts(framework, version);
                }));
        }

        private static string GetProduct(string frameworkName)
        {
            switch (frameworkName)
            {
                case DotNetRuntimeConfig.FRAMEWORK_NETCORE:
                    return @"runtime";
                case DotNetRuntimeConfig.FRAMEWORK_WINDOWS_DESKTOP:
                    return @"windowsdesktop";
                case DotNetRuntimeConfig.FRAMEWORK_ASPNETCORE:
                    return @"aspnetcore-runtime";
                default:
                    return null;
            }
        }

        private JObject FindFile(JObject release, string frameworkName)
        {
            string product = GetProduct(frameworkName);
            string filePrefix;
            switch (frameworkName)
            {
                case DotNetRuntimeConfig.FRAMEWORK_NETCORE:
                    filePrefix = @"dotnet-runtime-";
                    break;
                case DotNetRuntimeConfig.FRAMEWORK_WINDOWS_DESKTOP:
                    filePrefix = @"windowsdesktop-runtime-";
                    break;
                case DotNetRuntimeConfig.FRAMEWORK_ASPNETCORE:
                    filePrefix = @"aspnetcore-runtime-";
                    break;
                default:
                    return null;
            }
            string fileName = filePrefix + RuntimeIdentifier + (IsZip ? @".zip" : @".tar.gz");
            return (release?[product]?[@"files"] as JArray)?.OfType<JObject>()
                .FirstOrDefault(file => (string) file[@"name"] == fileName && !string.IsNullOrEmpty((string) file[@"url"]));
        }

        private bool IsZip => RuntimeIdentifier.StartsWith(@"win-");

        /// <summary>
        /// Downloads one runtime archive, checks it, and moves the versions of the host and the
        /// frameworks in it into <see cref="Folder"/>, so that a program never finds one half there.
        /// </summary>
        private void DownloadAndExtract(HttpClientWithProgress httpClient, Uri uri, string hash)
        {
            Directory.CreateDirectory(Folder);
            string stagingFolder = Path.Combine(Folder, @"~" + Guid.NewGuid().ToString(@"N"));
            string archivePath = stagingFolder + (IsZip ? @".zip" : @".tar.gz");
            try
            {
                httpClient.DownloadFile(uri, archivePath);
                string actualHash;
                using (var stream = File.OpenRead(archivePath))
                using (var sha512 = SHA512.Create())
                {
                    actualHash = string.Concat(sha512.ComputeHash(stream).Select(b => b.ToString(@"x2", CultureInfo.InvariantCulture)));
                }
                if (!string.Equals(actualHash, hash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException(string.Format(
                        ToolsResources.ToolDotNetRuntimes_DownloadAndExtract_The_file__0__does_not_match_the_hash_Microsoft_publishes_for_it_,
                        uri));
                }
                Directory.CreateDirectory(stagingFolder);
                if (IsZip)
                {
                    ZipFile.ExtractToDirectory(archivePath, stagingFolder);
                }
                else
                {
                    using var archive = File.OpenRead(archivePath);
                    using var tar = new GZipStream(archive, CompressionMode.Decompress);
                    TarFile.ExtractToDirectory(tar, stagingFolder, false);
                }
                MoveVersionFolders(DotNetRuntimeConfig.GetHostFxrFolder(stagingFolder), DotNetRuntimeConfig.GetHostFxrFolder(Folder));
                foreach (string frameworkFolder in GetSubfolders(DotNetRuntimeConfig.GetSharedFolder(stagingFolder)))
                {
                    MoveVersionFolders(frameworkFolder,
                        DotNetRuntimeConfig.GetFrameworkFolder(Folder, Path.GetFileName(frameworkFolder)));
                }
                MoveDotNetHost(stagingFolder);
            }
            finally
            {
                FileEx.SafeDelete(archivePath, true);
                DirectoryEx.SafeDelete(stagingFolder);
            }
        }

        /// <summary>
        /// The dotnet host, which starts a program's dll where the tool has no exe for this platform,
        /// as on macOS and Linux, and with which the AI Connector registers its MCP server. Any version
        /// starts the newest host/fxr beside it, so the first one downloaded stays, and stays open while
        /// a program it started runs.
        /// </summary>
        private void MoveDotNetHost(string stagingFolder)
        {
            string hostName = OperatingSystem.IsWindows() ? @"dotnet.exe" : @"dotnet";
            string source = Path.Combine(stagingFolder, hostName);
            string target = Path.Combine(Folder, hostName);
            if (!File.Exists(source) || File.Exists(target))
                return;
            try
            {
                File.Move(source, target);
            }
            catch (IOException) when (File.Exists(target))
            {
                // Another Skyline downloaded a runtime at the same time
            }
        }

        private static IEnumerable<string> GetSubfolders(string folder)
        {
            return Directory.Exists(folder) ? Directory.EnumerateDirectories(folder) : Enumerable.Empty<string>();
        }

        private static void MoveVersionFolders(string sourceFolder, string targetFolder)
        {
            foreach (var versionFolder in DotNetRuntimeConfig.GetVersionFolders(sourceFolder))
            {
                string target = Path.Combine(targetFolder, Path.GetFileName(versionFolder.Value));
                if (Directory.Exists(target))
                    continue;
                Directory.CreateDirectory(targetFolder);
                try
                {
                    Directory.Move(versionFolder.Value, target);
                }
                catch (IOException) when (Directory.Exists(target))
                {
                    // Another Skyline downloaded the same version at the same time
                }
            }
        }

        /// <summary>
        /// The dotnet folder this process runs on: three levels above its core library, which is in
        /// dotnet/shared/Microsoft.NETCore.App/&lt;version&gt;/, whether that folder is beside
        /// Skyline or installed on the machine. Null for a self-contained Skyline, whose core
        /// library is in its own folder.
        /// </summary>
        private static string FindSkylineRuntimeFolder()
        {
            string coreFolder = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (string.IsNullOrEmpty(coreFolder))
                return null;
            string frameworkFolder = Path.GetDirectoryName(coreFolder);
            if (!string.Equals(Path.GetFileName(frameworkFolder), DotNetRuntimeConfig.FRAMEWORK_NETCORE, StringComparison.OrdinalIgnoreCase))
                return null;
            return Path.GetDirectoryName(Path.GetDirectoryName(frameworkFolder));
        }

        private static string GetRuntimeIdentifier()
        {
            string os = OperatingSystem.IsWindows() ? @"win" : OperatingSystem.IsMacOS() ? @"osx" : @"linux";
            // The architecture Skyline runs as, which is not the machine's when it is emulated, as
            // x64 Skyline is on Windows on Arm, and which the tools it installs are built for
            return os + @"-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        }
    }
}
