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
using System.IO;
using System.Linq;
using System.Reflection;
using pwiz.Common.SystemUtil;
using pwiz.Osprey.Core;

namespace pwiz.Osprey
{
    /// <summary>
    /// What Osprey says and does about a newer published version of itself (see
    /// <see cref="CommandLineUpdate"/>): the notice after a run, and <c>--check-for-updates</c>,
    /// <c>--update</c> and <c>--update-notice</c>.
    ///
    /// The notice is for a released copy, which the packaging marks, and only at a terminal,
    /// so a build from source, a script, a pipeline and a cluster job neither see it nor ask
    /// the server anything. The arguments answer any copy that asks.
    ///
    /// A copy the installer put where it runs is upgraded by the installer, in the way it was
    /// installed: for one user or for all. A version-specific installation is not replaced:
    /// it is told where the newer installer is, for its user to install beside it. A copy
    /// unpacked from a zip file, as every Linux copy is, is told where the newer zip file is.
    /// </summary>
    internal static class OspreyUpdate
    {
        public const string PRODUCT_NAME = "Osprey";
        public const string INSTALL_URL = "https://skyline.ms/_webdav/home/software/Osprey/installers/%40files/";
        /// <summary>
        /// The assembly metadata the packaging adds (package.ps1), with the runtime identifier
        /// of the package as its value.
        /// </summary>
        public const string PACKAGE_METADATA = "OspreyPackage";
        /// <summary>
        /// The subfolder of <see cref="INSTALL_URL"/> test releases are published to, and the
        /// assembly metadata the packaging gives a test build (package.ps1 -TestRelease), which
        /// then looks there for newer versions, as a test build of Skyline looks in its own.
        /// </summary>
        public const string TEST_FOLDER = "test/";
        public const string TEST_RELEASE_METADATA = "OspreyTestRelease";

        private const string RID_WINDOWS = "win-x64";
        private const string RID_LINUX = "linux-x64";
        private const string ZIP_EXTENSION = ".zip";
        private const string UNINSTALL_KEY_SUFFIX = "_is1";

        private static CommandLineUpdate _current;

        /// <summary>
        /// For the copy this process runs from. Found once, on first use.
        /// </summary>
        public static CommandLineUpdate Current
        {
            get { return _current ??= Find(); }
            // For a test to stand in for an installation
            set { _current = value; }
        }

        /// <summary>
        /// Whether this is a released copy, from a package, rather than a build from source.
        /// </summary>
        public static bool IsPackaged
        {
            get { return PackageRuntime != null; }
        }

        /// <summary>
        /// Runs one of the commands and returns the exit code.
        /// </summary>
        public static int RunCommand(OspreyUpdateCommand command, TextWriter writer)
        {
            var update = Current;
            bool success = true;
            switch (command)
            {
                case OspreyUpdateCommand.check:
                    success = update.CheckNow(writer);
                    break;
                case OspreyUpdateCommand.install:
                    success = update.Update(writer);
                    break;
                case OspreyUpdateCommand.notice_on:
                case OspreyUpdateCommand.notice_off:
                    update.SetOff(command == OspreyUpdateCommand.notice_off, writer);
                    break;
            }
            return success ? Program.EXIT_CODE_SUCCESS : Program.EXIT_CODE_RAN_WITH_ERRORS;
        }

        /// <summary>
        /// Starts the check behind the notice when one is due, for a released copy at a
        /// terminal. Returns what to write the notice with after the run, or null.
        /// </summary>
        public static CommandLineUpdate BeginNotice()
        {
            try
            {
                if (!IsPackaged || Console.IsErrorRedirected)
                    return null;
                var update = Current;
                update.RefreshInBackground();
                return update;
            }
            catch (Exception)
            {
                // Telling of a newer version is a courtesy that must never cost a run
                return null;
            }
        }

        /// <summary>
        /// Names Osprey's arguments in what the user is told to type.
        /// </summary>
        public static CommandLineUpdate Create(PublishedVersionChecker checker, string recordFolder)
        {
            return new CommandLineUpdate(checker, recordFolder, PRODUCT_NAME)
            {
                UpdateArgument = OspreyCommandArgs.ARG_UPDATE.ArgumentText,
                // Rendered by the argument, so the notice follows however Osprey spells a value
                NoticeOffArgument = OspreyCommandArgs.ARG_UPDATE_NOTICE + OspreyArgNames.VALUE_OFF,
                BeginDownloadProgress = downloading => new DownloadProgress(downloading)
            };
        }

        private static CommandLineUpdate Find()
        {
            string folder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var version = typeof(OspreyVersion).Assembly.GetName().Version;
            var installation = UninstallRegistry.FindEntry(folder);
            var checker = new PublishedVersionChecker(PRODUCT_NAME, GetInstallUrl(OspreyEnvironment.InstallUrl, IsTestRelease), version)
            {
                CurrentCommit = OspreyVersion.GitHash,
                // A copy without its own .NET runtime is updated to one without, so it stays small
                NoNetRuntime = !HasOwnRuntime,
                CurrentUserInstallation = installation != null && installation.IsCurrentUser
            };
            var update = Create(checker, RecordFolder);
            string runtime = PackageRuntime ?? (OperatingSystem.IsWindows() ? RID_WINDOWS : RID_LINUX);
            update.GetDownloadFileName = published => GetZipFileName(published, runtime, checker.NoNetRuntime);
            update.DownloadPlatform = runtime;
            update.CanRunInstaller = installation != null;
            if (installation == null)
                return update;

            update.AsksForAdministrator = !installation.IsCurrentUser && !CommandLineUpdate.IsAdministrator();
            if (!IsVersionSpecific(installation, version))
            {
                update.InstallationFolder = folder;
            }
            else
            {
                // The newer version goes beside this one, which stays as it is, so the user
                // runs its installer and chooses again how it is installed
                update.IsVersionSpecific = true;
                // Once it is there, it is not told of
                update.FindInstalledVersion = published => FindVersionSpecificFolder(installation, version, published);
            }
            return update;
        }

        /// <summary>
        /// The per-user folder Osprey keeps what it downloads in, where the record of the
        /// latest version seen is kept too: no installation folder is every user's to write.
        /// </summary>
        private static string RecordFolder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify), PRODUCT_NAME);
            }
        }

        /// <summary>
        /// The name package.ps1 gives the zip file of a version for a runtime identifier:
        /// with the .NET runtime, or without for a copy that runs on one installed.
        /// </summary>
        internal static string GetZipFileName(Version version, string runtime, bool noNetRuntime)
        {
            string variant = noNetRuntime ? PublishedVersionChecker.NO_NET_RUNTIME_INFIX : string.Empty;
            return PRODUCT_NAME + variant + @"-" + version + @"-" + runtime + ZIP_EXTENSION;
        }

        /// <summary>
        /// Whether this copy carries its own .NET runtime (a self-contained package), which
        /// then sits in the folder of the program, rather than running on one installed.
        /// </summary>
        private static bool HasOwnRuntime
        {
            get
            {
                string runtimeFolder = Path.GetDirectoryName(typeof(object).Assembly.Location);
                string programFolder = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return string.Equals(runtimeFolder, programFolder,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
        }

        private static string PackageRuntime
        {
            get { return GetMetadata(PACKAGE_METADATA); }
        }

        private static bool IsTestRelease
        {
            get { return GetMetadata(TEST_RELEASE_METADATA) != null; }
        }

        /// <summary>
        /// The folder newer versions are looked for in: the one OSPREY_INSTALL_URL names, or
        /// else the one this copy was released to, which for a test build is the test folder.
        /// </summary>
        internal static string GetInstallUrl(string environmentUrl, bool testRelease)
        {
            if (!string.IsNullOrEmpty(environmentUrl))
                return environmentUrl;
            return testRelease ? INSTALL_URL + TEST_FOLDER : INSTALL_URL;
        }

        private static string GetMetadata(string key)
        {
            string value = typeof(OspreyUpdate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == key)?.Value;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// A version-specific installation is registered under a key that carries its version
        /// (InstallType.iss).
        /// </summary>
        internal static bool IsVersionSpecific(UninstallRegistry.Entry installation, Version version)
        {
            return installation.KeyName != null &&
                   installation.KeyName.EndsWith(@"_" + version + UNINSTALL_KEY_SUFFIX, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Where the version-specific installation of the published version is, registered
        /// as the running one is but for the version in its key, or null when there is none.
        /// </summary>
        private static string FindVersionSpecificFolder(UninstallRegistry.Entry installation, Version version, Version published)
        {
            string versionSuffix = @"_" + version + UNINSTALL_KEY_SUFFIX;
            string publishedKeyName = installation.KeyName.Substring(0, installation.KeyName.Length - versionSuffix.Length) +
                                      @"_" + published + UNINSTALL_KEY_SUFFIX;
            return UninstallRegistry.ReadEntries()
                .Where(entry => string.Equals(entry.KeyName, publishedKeyName, StringComparison.OrdinalIgnoreCase))
                .Select(entry => UninstallRegistry.NormalizeFolder(entry.InstallLocation))
                .FirstOrDefault(installedFolder => installedFolder != null);
        }

        /// <summary>
        /// Shows an installer's download as Osprey shows its other long steps: a heading and
        /// the percent as it advances, from a <see cref="ProgressReporter"/>.
        /// </summary>
        private sealed class DownloadProgress : IProgressMonitor, IDisposable
        {
            private const int PERCENT_COMPLETE = 100;
            private readonly ProgressReporter.Scope _scope;

            public DownloadProgress(string activity)
            {
                _scope = ProgressReporter.Begin(activity, PERCENT_COMPLETE);
            }

            public bool IsCanceled { get { return false; } }

            public bool HasUI { get { return false; } }

            public UpdateProgressResponse UpdateProgress(IProgressStatus status)
            {
                // Negative while the size of the file is not known. The message (the size
                // downloaded of the total) is written with the percent, which Osprey's progress
                // otherwise leaves out, so that an update reads as it does in SkylineCmd.
                if (status.PercentComplete >= 0)
                    _scope.Report(status.PercentComplete, status.Message);
                if (status.PercentComplete >= PERCENT_COMPLETE)
                    _scope.MarkComplete();
                return UpdateProgressResponse.normal;
            }

            public void Dispose()
            {
                _scope.Dispose();
            }
        }
    }
}
