/*
 * Original author: Brendan MacLean <brendanx .at. u.washington.edu>,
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
using System.Xml.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline
{
    /// <summary>
    /// Tells the user of the command line that a newer version has been published, for a copy
    /// the installer put where it runs from. The run itself never waits on the network: it
    /// reports what an earlier run learned and, when that has grown old, asks again on a
    /// background thread (see <see cref="UpdateNotice"/>). The notice goes to the error stream
    /// and only when that is a terminal, so a script, a pipeline or a cluster job neither sees
    /// it nor asks the server anything.
    /// </summary>
    public class CommandLineUpdateNotice
    {
        private const string CONFIG_EXTENSION = ".dll.config";
        private const string INSTALL_URL_SETTING = "InstallUrl";
        private const string PRODUCT_NAME_SETTING = "ProductName";
        private const string DEFAULT_COMMAND_NAME = "SkylineCmd";
        // The programs an installation is named for, the one that is not released first
        private static readonly string[] CHANNELS = { @"Skyline-daily", @"Skyline" };

        private static CommandLineUpdateNotice _installed;
        private static bool _installedKnown;

        private readonly PublishedVersionChecker _checker;
        private readonly UpdateNotice _notice;

        public CommandLineUpdateNotice(PublishedVersionChecker checker, string recordFolder, string commandName)
        {
            _checker = checker;
            _notice = new UpdateNotice(checker, recordFolder);
            CommandName = commandName;
        }

        /// <summary>
        /// The notice for the installation this process runs from, or null when it does not
        /// run from one, as in a build output or a copied folder. Found once, on first use.
        /// </summary>
        public static CommandLineUpdateNotice Installed
        {
            get
            {
                if (!_installedKnown)
                {
                    _installed = FindInstalled();
                    _installedKnown = true;
                }
                return _installed;
            }
            // For a test to stand in for an installation, or for none
            set
            {
                _installed = value;
                _installedKnown = true;
            }
        }

        public UpdateNotice Notice { get { return _notice; } }

        /// <summary>
        /// What the user typed to run this program, for telling them what to type next.
        /// </summary>
        public string CommandName { get; }

        /// <summary>
        /// Starts a check on a background thread when one is due.
        /// </summary>
        public void RefreshInBackground()
        {
            _notice.RefreshInBackground();
        }

        /// <summary>
        /// Writes a line or two about a newer version that an earlier run learned of, or nothing.
        /// </summary>
        public void WriteNotice(TextWriter writer)
        {
            var newerVersion = _notice.GetNewerVersion();
            if (newerVersion == null)
                return;
            writer.WriteLine();
            writer.WriteLine(GetAvailableMessage(newerVersion));
            writer.WriteLine(SkylineResources.CommandLineUpdateNotice_WriteNotice_To_turn_off_this_notice___0_,
                CommandName + @" " + (CommandArgs.ARG_UPDATE_NOTICE + CommandArgs.ARG_VALUE_UPDATE_NOTICE_OFF));
        }

        /// <summary>
        /// Asks now what is published and writes the answer. Returns false when the answer
        /// could not be had.
        /// </summary>
        public bool CheckNow(TextWriter writer)
        {
            Version published;
            try
            {
                published = _notice.Refresh();
            }
            catch (Exception x)
            {
                writer.WriteLine(SkylineResources.CommandLineUpdateNotice_CheckNow_Error__Failed_to_check_for_a_newer_version_of__0____1_,
                    _checker.ProductName, x.Message);
                return false;
            }

            var current = _checker.CurrentVersion;
            if (current == null || published.CompareTo(current) > 0)
                writer.WriteLine(GetAvailableMessage(published));
            else
                writer.WriteLine(SkylineResources.CommandLineUpdateNotice_CheckNow__0___1__is_the_latest_version_, _checker.ProductName, current);
            return true;
        }

        /// <summary>
        /// Turns the notice, and the checks behind it, off or on for this user.
        /// </summary>
        public void SetOff(bool off, TextWriter writer)
        {
            _notice.IsOff = off;
            writer.WriteLine(off
                ? SkylineResources.CommandLineUpdateNotice_SetOff_The_notice_of_a_newer_version_is_off_
                : SkylineResources.CommandLineUpdateNotice_SetOff_The_notice_of_a_newer_version_is_on_);
        }

        public static void WriteNotInstalled(TextWriter writer)
        {
            writer.WriteLine(SkylineResources.CommandLineUpdateNotice_WriteNotInstalled_Newer_versions_are_checked_for_only_by_a_copy_that_the_Skyline_installer_installed_);
        }

        private string GetAvailableMessage(Version newerVersion)
        {
            return string.Format(SkylineResources.CommandLineUpdateNotice_GetAvailableMessage__0___1__is_available__this_is__2___To_install_it__start__0__and_choose_Help___Check_for_Updates_,
                _checker.ProductName, newerVersion, _checker.CurrentVersion);
        }

        /// <summary>
        /// An installation is a folder Programs and Features lists. What it is called and
        /// where it is published are application settings of the program it is named for,
        /// which the installer build wrote into that program's configuration file, not this
        /// one's.
        /// </summary>
        private static CommandLineUpdateNotice FindInstalled()
        {
            try
            {
                string folder = Path.GetDirectoryName(typeof(CommandLineUpdateNotice).Assembly.Location);
                if (string.IsNullOrEmpty(folder) || !UninstallRegistry.IsInstallationFolder(folder))
                    return null;
                string channel = CHANNELS.FirstOrDefault(name => File.Exists(Path.Combine(folder, name + CONFIG_EXTENSION)));
                if (channel == null || !Version.TryParse(Install.BareVersion, out var currentVersion))
                    return null;
                var config = XDocument.Load(Path.Combine(folder, channel + CONFIG_EXTENSION));
                string installUrl = ReadSetting(config, INSTALL_URL_SETTING);
                if (string.IsNullOrEmpty(installUrl))
                    return null;
                string productName = ReadSetting(config, PRODUCT_NAME_SETTING);
                if (string.IsNullOrEmpty(productName))
                    productName = channel;
                string commandName = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
                if (string.IsNullOrEmpty(commandName))
                    commandName = DEFAULT_COMMAND_NAME;
                return new CommandLineUpdateNotice(new PublishedVersionChecker(productName, installUrl, currentVersion),
                    PortableSettingsProvider.GetConfigFolder(folder), commandName);
            }
            catch (Exception)
            {
                // Telling of a newer version is a courtesy that must never cost a run
                return null;
            }
        }

        private static string ReadSetting(XDocument config, string name)
        {
            return config.Descendants(@"setting")
                .FirstOrDefault(setting => Equals(name, (string)setting.Attribute(@"name")))
                ?.Element(@"value")?.Value;
        }
    }
}
