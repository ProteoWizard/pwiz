/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.2) <noreply .at. anthropic.com>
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
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// The Osprey that Skyline downloads into its Tools folder: the zip file of an Osprey
    /// release without its own .NET runtime, which runs on the runtime Skyline has
    /// (<see cref="ToolDotNetRuntimes"/>). It is found in the manifest the release leaves in
    /// its folder on skyline.ms, the one Osprey's own update check reads, and is checked
    /// against the SHA-256 the manifest lists before it is unpacked.
    /// </summary>
    public class OspreyPackage
    {
        public const string PRODUCT_NAME = @"Osprey";
        public const string INSTALL_URL = @"https://skyline.ms/_webdav/home/software/Osprey/installers/%40files/";
        /// <summary>
        /// The subfolder test releases are published to, of Osprey's folder and of Skyline's.
        /// </summary>
        public const string TEST_FOLDER = @"test/";
        /// <summary>
        /// The variable that points Osprey's update check at another folder. Skyline follows
        /// it too, so that one setting moves both.
        /// </summary>
        public const string INSTALL_URL_VARIABLE = @"OSPREY_INSTALL_URL";
        public const string PLATFORM = @"win-x64";

        private const string FOLDER_PREFIX = PRODUCT_NAME + PublishedVersionChecker.NO_NET_RUNTIME_INFIX + @"-";
        // The folder of the package with its own runtime, which Skyline downloaded before this one
        private const string EARLIER_FOLDER_PREFIX = PRODUCT_NAME + @"-";
        private const string FOLDER_SUFFIX = @"-" + PLATFORM;
        private const int BYTES_PER_MB = 1000 * 1000;

        /// <summary>
        /// Makes what reads the manifest and downloads the zip file. For a test to stand in
        /// for the release folder.
        /// </summary>
        public static Func<PublishedVersionChecker> CreateChecker = CreateDefaultChecker;

        /// <summary>
        /// The package of the newest release, or of <paramref name="pinnedVersion"/> when one is
        /// given. Asks skyline.ms, and throws when it does not answer or lists no such package.
        /// </summary>
        public static OspreyPackage Find(Version pinnedVersion)
        {
            var checker = CreateChecker();
            var manifest = checker.DownloadManifest();
            var release = pinnedVersion == null ? manifest.Current : manifest.FindRelease(pinnedVersion);
            if (release == null)
            {
                throw new IOException(string.Format(SkylineResources.OspreyPackage_Find_Osprey__0__is_not_published_at__1__,
                    pinnedVersion, checker.InstallUrl));
            }
            string zipName = release.GetFileName(PublishedFile.KIND_ZIP, PLATFORM, true);
            if (zipName == null)
            {
                throw new IOException(string.Format(SkylineResources.OspreyPackage_Find_The_Osprey__0__release_at__1__has_no_package_for_Skyline_,
                    release.Version, checker.InstallUrl));
            }
            return new OspreyPackage(checker, release, zipName);
        }

        /// <summary>
        /// Whether <paramref name="toolPath"/> is the executable of a package in Skyline's Tools
        /// folder, whatever its version and whether or not it has a runtime of its own. Skyline
        /// downloaded it unless a user or a test registered it there themselves, which the
        /// registration tells apart (SearchTool.AutoInstalled).
        /// </summary>
        public static bool IsPackagePath(string toolPath)
        {
            string folder = Path.GetDirectoryName(toolPath);
            return folder != null && IsPackageFolderName(Path.GetFileName(folder)) &&
                   string.Equals(Path.GetDirectoryName(folder), ToolDescriptionHelpers.GetToolsDirectory(),
                       StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The folder a package of <paramref name="version"/> unpacks to, which is the one
        /// folder in its zip file (Osprey's package.ps1).
        /// </summary>
        public static string GetFolderName(Version version)
        {
            return FOLDER_PREFIX + version + FOLDER_SUFFIX;
        }

        /// <summary>
        /// The version and commit an Osprey executable was built from, as its version
        /// resource states them (26.1.2.360-0123456789), with the commit when it names one.
        /// Null when the file is not there or states no version.
        /// </summary>
        public static string GetInstalledVersionText(string toolPath)
        {
            if (!File.Exists(toolPath))
                return null;
            string productVersion = FileVersionInfo.GetVersionInfo(toolPath).ProductVersion;
            return string.IsNullOrEmpty(productVersion) ? null : productVersion;
        }

        private readonly PublishedVersionChecker _checker;
        private readonly PublishedRelease _release;

        private OspreyPackage(PublishedVersionChecker checker, PublishedRelease release, string zipName)
        {
            _checker = checker;
            _release = release;
            ZipName = zipName;
        }

        public Version Version { get { return _release.Version; } }

        public string ZipName { get; }

        /// <summary>
        /// The version, with the commit when the manifest names one: two releases of a day
        /// share a version.
        /// </summary>
        public string VersionText
        {
            get { return PublishedRelease.GetVersionText(Version, _release.Commit, true); }
        }

        public string FolderName { get { return GetFolderName(Version); } }

        public string ToolPath
        {
            get { return Path.Combine(ToolDescriptionHelpers.GetToolsDirectory(), FolderName, OspreyHelpers.OSPREY_EXE); }
        }

        /// <summary>
        /// The size of the download in megabytes, or null when the manifest does not give it.
        /// </summary>
        public int? DownloadSizeMb
        {
            get
            {
                long? size = _checker.LastManifest?.GetSize(ZipName);
                return size.HasValue ? (int) Math.Ceiling(size.Value / (double) BYTES_PER_MB) : null;
            }
        }

        /// <summary>
        /// Whether this release is what is unpacked in the Tools folder: its version, and
        /// its commit when both the manifest and the executable name one.
        /// </summary>
        public bool IsInstalled
        {
            get
            {
                if (!File.Exists(ToolPath))
                    return false;
                string installed = GetInstalledVersionText(ToolPath);
                string installedCommit = installed == null ? null : GetCommit(installed);
                return _release.Commit == null || installedCommit == null ||
                       PublishedRelease.IsSameCommit(_release.Commit, installedCommit);
            }
        }

        /// <summary>
        /// Downloads the zip file, checks that it is the file the manifest lists, unpacks it in
        /// the Tools folder in place of any other package there, and registers it as the Osprey
        /// Skyline runs.
        /// </summary>
        public void Install(IProgressMonitor progressMonitor)
        {
            string zipPath = _checker.DownloadPublishedFile(progressMonitor, ZipName);
            try
            {
                if (progressMonitor.IsCanceled)
                    return;
                // A file the manifest gives no SHA-256 for has nothing to be checked against
                if (string.IsNullOrEmpty(_checker.LastManifest?.GetSha256(ZipName)) || !_checker.IsPublishedFile(zipPath))
                {
                    throw new IOException(string.Format(
                        SkylineResources.OspreyPackage_Install_The_downloaded_file__0__is_not_the_Osprey_package_that_was_published_,
                        ZipName));
                }
                Unpack(zipPath);
            }
            finally
            {
                FileEx.SafeDelete(zipPath, true);
            }
            string replacedFolder = GetDownloadedPackageFolder();
            Register();
            RemoveOtherPackages(replacedFolder);
        }

        /// <summary>
        /// Registers the unpacked package as the Osprey Skyline runs, in place of any earlier
        /// registration.
        /// </summary>
        public void Register()
        {
            OspreyHelpers.RegisterPackage(ToolPath);
        }

        /// <summary>
        /// Unpacks the zip file beside its place in the Tools folder and moves the package into
        /// place whole, so that a download that fails part way, or one that would replace a
        /// package whose Osprey is running, leaves what was there as it was. A release of this
        /// version from another commit has the same folder, which is first moved aside: Windows
        /// refuses that while any file in it is open.
        /// </summary>
        private void Unpack(string zipPath)
        {
            string toolsFolder = ToolDescriptionHelpers.GetToolsDirectory();
            string stagingFolder = Path.Combine(toolsFolder, @"~" + Guid.NewGuid().ToString(@"N"));
            string packageFolder = Path.Combine(toolsFolder, FolderName);
            string replacedFolder = stagingFolder + @"~";
            Directory.CreateDirectory(stagingFolder);
            try
            {
                System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, stagingFolder);
                string unpackedFolder = Path.Combine(stagingFolder, FolderName);
                if (!File.Exists(Path.Combine(unpackedFolder, OspreyHelpers.OSPREY_EXE)))
                {
                    throw new IOException(string.Format(
                        SkylineResources.OspreyPackage_Install_The_downloaded_file__0__is_not_the_Osprey_package_that_was_published_,
                        ZipName));
                }
                bool replaces = Directory.Exists(packageFolder);
                if (replaces)
                    Directory.Move(packageFolder, replacedFolder);
                try
                {
                    Directory.Move(unpackedFolder, packageFolder);
                }
                catch (Exception)
                {
                    if (replaces)
                        Directory.Move(replacedFolder, packageFolder);
                    throw;
                }
            }
            finally
            {
                DirectoryEx.SafeDelete(stagingFolder);
                DirectoryEx.SafeDelete(replacedFolder);
            }
        }

        /// <summary>
        /// The folder Osprey is downloaded from: the one OSPREY_INSTALL_URL names, or else the
        /// folder of Osprey's releases, and of its test releases for a test build of Skyline,
        /// which gets its own updates from the test folder (<paramref name="skylineInstallUrl"/>).
        /// </summary>
        public static string GetInstallUrl(string environmentUrl, string skylineInstallUrl)
        {
            if (!string.IsNullOrEmpty(environmentUrl))
                return environmentUrl;
            bool testBuild = skylineInstallUrl != null &&
                             skylineInstallUrl.EndsWith(@"/" + TEST_FOLDER, StringComparison.OrdinalIgnoreCase);
            return testBuild ? INSTALL_URL + TEST_FOLDER : INSTALL_URL;
        }

        private static PublishedVersionChecker CreateDefaultChecker()
        {
            string installUrl = GetInstallUrl(Environment.GetEnvironmentVariable(INSTALL_URL_VARIABLE),
                Settings.Default.InstallUrl);
            return new PublishedVersionChecker(PRODUCT_NAME, installUrl, null)
            {
                NoNetRuntime = true
            };
        }

        private static bool IsPackageFolderName(string folderName)
        {
            return HasFolderName(folderName, EARLIER_FOLDER_PREFIX);
        }

        private static bool HasFolderName(string folderName, string prefix)
        {
            return folderName != null && folderName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                   folderName.EndsWith(FOLDER_SUFFIX, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The commit in a version text (26.1.2.360-0123456789-dirty), or null when it names none.
        /// </summary>
        private static string GetCommit(string versionText)
        {
            var parts = versionText.Split('-');
            return parts.Length > 1 && parts[1].All(Uri.IsHexDigit) ? parts[1] : null;
        }

        /// <summary>
        /// Older packages are only disk space once a newer one is registered. One that cannot
        /// be removed, as while its Osprey still runs, is left for the next install.
        /// </summary>
        private void RemoveOtherPackages(string replacedFolder)
        {
            string toolsFolder = ToolDescriptionHelpers.GetToolsDirectory();
            var folders = Directory.GetDirectories(toolsFolder, FOLDER_PREFIX + @"*")
                .Where(folder => HasFolderName(Path.GetFileName(folder), FOLDER_PREFIX)).ToList();
            // And the package this one takes the place of, which may be one with its own runtime
            if (replacedFolder != null && Directory.Exists(replacedFolder))
                folders.Add(replacedFolder);
            foreach (string folder in folders)
            {
                if (!string.Equals(Path.GetFileName(folder), FolderName, StringComparison.OrdinalIgnoreCase))
                    RemoveWhole(folder, toolsFolder);
            }
        }

        /// <summary>
        /// The folder of the registered Osprey when Skyline downloaded it into the Tools folder,
        /// else null: an Osprey a user or a test put there and registered is not Skyline's to remove.
        /// </summary>
        private static string GetDownloadedPackageFolder()
        {
            var tools = Settings.Default.SearchToolList;
            if (!tools.ContainsKey(SearchToolType.Osprey))
                return null;
            var registered = tools[SearchToolType.Osprey];
            return registered.AutoInstalled && IsPackagePath(registered.Path) ? Path.GetDirectoryName(registered.Path) : null;
        }

        /// <summary>
        /// Removes a folder all at once or not at all: it is first renamed, which Windows refuses
        /// while any file in it is open.
        /// </summary>
        private static void RemoveWhole(string folder, string toolsFolder)
        {
            string stagingFolder = Path.Combine(toolsFolder, @"~" + Guid.NewGuid().ToString(@"N"));
            try
            {
                Directory.Move(folder, stagingFolder);
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException)
            {
                Debug.WriteLine($@"Could not remove {folder}: {x.Message}");
                return;
            }
            DirectoryEx.SafeDelete(stagingFolder);
        }
    }
}
