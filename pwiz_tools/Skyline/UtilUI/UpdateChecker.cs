/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Fable 5.1) <noreply .at. anthropic.com>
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
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.UtilUI
{
    /// <summary>
    /// Finds out whether a newer Skyline than this one has been published. The InstallUrl
    /// application setting is the folder this Skyline was installed from and where a newer
    /// one comes from. In it, named by the ProductName the installer gave this installation
    /// (Skyline or Skyline-daily unless the build said otherwise), are the manifest the
    /// installer build writes, ProductName.json holding <code>{ "version": "26.1.1.260" }</code>,
    /// and each version's installers: ProductName-Setup-version.exe, which carries its own .NET
    /// runtime, and ProductName-NoNetRuntime-Setup-version.exe, which needs one installed.
    /// </summary>
    public class UpdateChecker
    {
        public const string MANIFEST_EXTENSION = ".json";
        public const string NO_NET_RUNTIME_INFIX = "-NoNetRuntime";
        public const string INSTALLER_INFIX = "-Setup-";
        public const string INSTALLER_EXTENSION = ".exe";
        public const string VERSION_PROPERTY = "version";

        public UpdateChecker()
        {
            Version.TryParse(Install.BareVersion, out var currentVersion);
            CurrentVersion = currentVersion;
            // The channel is the assembly's name, Skyline or Skyline-daily, which is also how the
            // installer tells them apart; ProgramContext.Name is a display name that drops the -daily
            // for a developer build.
            var assembly = typeof(Program).Assembly;
            string channel = assembly.GetName().Name;
            // Only a Skyline that the installer put where it runs from is offered the published
            // one; a build output or a copied folder has no installation to upgrade.
            string exeFolder = Path.GetDirectoryName(assembly.Location);
            var registeredInstallations = new RegisteredInstallations(channel);
            Enabled = currentVersion != null && registeredInstallations.IsInstallationFolder(exeFolder);
            CurrentUserInstallation = Enabled && registeredInstallations.IsCurrentUserInstallationFolder(exeFolder);
            RunsInstaller = Enabled && PortableSettingsProvider.IsFolderOwner(exeFolder);
            InstallUrl = Settings.Default.InstallUrl;
            ProductName = string.IsNullOrEmpty(Settings.Default.ProductName) ? channel : Settings.Default.ProductName;
            NoNetRuntime = new PrivateDotNetRuntime().Folder == null;
        }

        /// <summary>
        /// Whether the startup check runs. A check from the Help menu always does.
        /// </summary>
        public bool Enabled { get; set; }

        public Version CurrentVersion { get; set; }

        /// <summary>
        /// The folder the installer and manifest are published in.
        /// </summary>
        public string InstallUrl { get; set; }

        public string ProductName { get; set; }

        /// <summary>
        /// Whether this installation runs on a .NET runtime installed on the machine, and so is
        /// offered the installer without one, keeping the kind of installation the user chose.
        /// </summary>
        public bool NoNetRuntime { get; set; }

        /// <summary>
        /// Whether an update downloads and runs the installer, rather than opening the download in
        /// the browser. It does for the user who owns the installation folder, by the same rule
        /// that keeps their settings beside the executable (see
        /// <see cref="PortableSettingsProvider.IsFolderOwner"/>): the owner of a "for me"
        /// installation, or an elevated administrator for one installed for everyone. Anyone else
        /// could not replace the files, and gets the browser download to pass to someone who can.
        /// </summary>
        public bool RunsInstaller { get; set; }

        /// <summary>
        /// Whether this installation was installed "for me", rather than for everyone.
        /// </summary>
        public bool CurrentUserInstallation { get; set; }

        public Uri ManifestUri
        {
            get { return GetPublishedUri(ProductName + MANIFEST_EXTENSION); }
        }

        public string GetInstallerFileName(Version version)
        {
            string variant = NoNetRuntime ? NO_NET_RUNTIME_INFIX : string.Empty;
            return ProductName + variant + INSTALLER_INFIX + version + INSTALLER_EXTENSION;
        }

        public Uri GetInstallerUri(Version version)
        {
            return GetPublishedUri(GetInstallerFileName(version));
        }

        /// <summary>
        /// The file name is escaped as one path segment, since a product name can hold
        /// characters such as '#' and '%' that mean something else in a URL.
        /// </summary>
        private Uri GetPublishedUri(string fileName)
        {
            string folderUrl = InstallUrl.EndsWith(@"/") ? InstallUrl : InstallUrl + @"/";
            return new Uri(folderUrl + Uri.EscapeDataString(fileName));
        }

        /// <summary>
        /// The published version when it is newer than this one, otherwise null.
        /// </summary>
        public Version CheckForNewerVersion()
        {
            var publishedVersion = DownloadPublishedVersion();
            if (CurrentVersion == null || publishedVersion.CompareTo(CurrentVersion) > 0)
                return publishedVersion;
            return null;
        }

        public Version DownloadPublishedVersion()
        {
            var manifestUri = ManifestUri;
            string json;
            using (var client = new HttpClientWithProgress())
            {
                json = client.DownloadString(manifestUri);
            }
            try
            {
                return Version.Parse(JObject.Parse(json).Value<string>(VERSION_PROPERTY));
            }
            catch (Exception x)
            {
                throw new InvalidDataException(string.Format(
                    SkylineResources.UpdateChecker_DownloadPublishedVersion_The_update_information_at__0__could_not_be_read_,
                    manifestUri), x);
            }
        }

        /// <summary>
        /// Opens the download of the given version's installer in the browser.
        /// </summary>
        public virtual void OpenDownload(IWin32Window parent, Version version)
        {
            // The escaped form, since a product name may contain spaces and the link goes to the shell.
            WebHelpers.OpenLink(parent, GetInstallerUri(version).AbsoluteUri);
        }

        /// <summary>
        /// True if a downloaded installer may be run: it is signed by the publisher that signed
        /// this Skyline (see <see cref="AuthenticodeSignature.IsTrustedInstaller"/>).
        /// </summary>
        public virtual bool IsTrustedInstaller(string installerPath)
        {
            using var process = Process.GetCurrentProcess();
            return AuthenticodeSignature.IsTrustedInstaller(installerPath, process.MainModule?.FileName);
        }

        /// <summary>
        /// Downloads the given version's installer into the temporary folder and returns its path.
        /// </summary>
        public virtual string DownloadInstaller(IProgressMonitor progressMonitor, Version version)
        {
            string installerPath = Path.Combine(Path.GetTempPath(), GetInstallerFileName(version));
            using var httpClient = new HttpClientWithProgress(progressMonitor);
            httpClient.DownloadFile(GetInstallerUri(version), installerPath);
            return installerPath;
        }

        /// <summary>
        /// Starts a downloaded installer with no questions: /SILENT shows only its progress, and
        /// /LAUNCH starts the new Skyline when it is done, since a silent install has no finish
        /// page. The install mode is this installation's, so that the installer replaces it
        /// instead of putting a second one beside it; an installation for everyone needs the
        /// administrator rights its owner already has.
        /// </summary>
        public virtual void RunInstaller(string installerPath)
        {
            string installMode = CurrentUserInstallation ? @"/CURRENTUSER" : @"/ALLUSERS";
            Process.Start(new ProcessStartInfo(installerPath,
                @"/SILENT /SUPPRESSMSGBOXES /NORESTART " + installMode + @" /LAUNCH") { UseShellExecute = true });
        }
    }
}
