/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Windows.Forms;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Properties;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.UtilUI
{
    /// <summary>
    /// Finds out whether a newer Skyline than this one has been published, and installs it.
    /// The InstallUrl application setting is the folder this Skyline was installed from and
    /// where a newer one comes from. In it, named by the ProductName the installer gave this
    /// installation (Skyline or Skyline-daily unless the build said otherwise), are the
    /// manifest ProductName.json, which <see cref="PublishedVersionChecker"/> reads, and each
    /// version's installers: ProductName-Setup-version.exe, which carries its own .NET
    /// runtime, and ProductName-NoNetRuntime-Setup-version.exe, which needs one installed.
    /// </summary>
    public class UpdateChecker : PublishedVersionChecker
    {
        public UpdateChecker() : base(GetProductName(), Settings.Default.InstallUrl, GetCurrentVersion())
        {
            var assembly = typeof(Program).Assembly;
            CurrentCommit = Install.GitHash;
            string channel = GetChannel();
            // Only a Skyline that the installer put where it runs from is offered the published
            // one; a build output or a copied folder has no installation to upgrade.
            string exeFolder = Path.GetDirectoryName(assembly.Location);
            var registeredInstallations = new RegisteredInstallations(channel);
            Enabled = CurrentVersion != null && registeredInstallations.IsInstallationFolder(exeFolder);
            CurrentUserInstallation = Enabled && registeredInstallations.IsCurrentUserInstallationFolder(exeFolder);
            // The installer of an installation for everyone asks Windows for administrator rights
            RunsInstaller = Enabled && (!CurrentUserInstallation || PortableSettingsProvider.IsFolderOwner(exeFolder));
            NoNetRuntime = new PrivateDotNetRuntime().Folder == null;
        }

        /// <summary>
        /// Whether the startup check runs. A check from the Help menu always does.
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// Whether an update downloads and runs the installer, rather than opening the download in
        /// the browser. It does for an installation for everyone, whose installer asks Windows
        /// for administrator rights, and for the owner of a "for me" installation (see
        /// <see cref="PortableSettingsProvider.IsFolderOwner"/>). Anyone else could not replace
        /// the files, and gets the browser download to pass to someone who can.
        /// </summary>
        public bool RunsInstaller { get; set; }

        /// <summary>
        /// Opens the download of the given version's installer in the browser.
        /// </summary>
        public virtual void OpenDownload(IWin32Window parent, Version version)
        {
            // The escaped form, since a product name may contain spaces and the link goes to the shell.
            WebHelpers.OpenLink(parent, GetInstallerUri(version).AbsoluteUri);
        }

        /// <summary>
        /// Also starts the new Skyline when the installer is done (/LAUNCH), since a silent
        /// install has no finish page.
        /// </summary>
        public override void RunInstaller(string installerPath)
        {
            StartInstaller(installerPath, @"/LAUNCH");
        }

        /// <summary>
        /// The channel is the assembly's name, Skyline or Skyline-daily, which is also how the
        /// installer tells them apart; ProgramContext.Name is a display name that drops the -daily
        /// for a developer build.
        /// </summary>
        private static string GetChannel()
        {
            return typeof(Program).Assembly.GetName().Name;
        }

        private static string GetProductName()
        {
            return string.IsNullOrEmpty(Settings.Default.ProductName) ? GetChannel() : Settings.Default.ProductName;
        }

        private static Version GetCurrentVersion()
        {
            Version.TryParse(Install.BareVersion, out var currentVersion);
            return currentVersion;
        }
    }
}
