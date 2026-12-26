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
    /// Finds what the command line says and does about a newer version (see
    /// <see cref="CommandLineUpdate"/>), which is only for a copy the installer put where
    /// it runs from. The notice goes to the error stream and only when that is a terminal,
    /// so a script, a pipeline or a cluster job neither sees it nor asks the server anything.
    /// </summary>
    public static class CommandLineUpdateNotice
    {
        private const string CONFIG_EXTENSION = ".dll.config";
        private const string INSTALL_URL_SETTING = "InstallUrl";
        private const string PRODUCT_NAME_SETTING = "ProductName";
        private const string DEFAULT_COMMAND_NAME = "SkylineCmd";
        // The programs an installation is named for, the one that is not released first
        private static readonly string[] CHANNELS = { @"Skyline-daily", @"Skyline" };

        /// <summary>
        /// True in the command-line program, which CommandLineProgram.Run says. A command line
        /// also runs inside Skyline, from its Immediate Window and its tool server, where the
        /// commands about newer versions are refused: an installer they started would end
        /// Skyline under its user, who has Help > Check for Updates.
        /// </summary>
        public static bool IsCommandLineProgram { get; set; }

        private static CommandLineUpdate _installed;
        private static bool _installedKnown;

        /// <summary>
        /// For the installation this process runs from, or null when it does not run from
        /// one, as in a build output or a copied folder. Found once, on first use.
        /// </summary>
        public static CommandLineUpdate Installed
        {
            get
            {
                if (!_installedKnown)
                {
                    if (!IsCommandLineProgram)
                        return null;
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

        /// <summary>
        /// Names this program's arguments in what the user is told to type.
        /// </summary>
        public static CommandLineUpdate Create(PublishedVersionChecker checker, string recordFolder, string commandName)
        {
            return new CommandLineUpdate(checker, recordFolder, commandName)
            {
                UpdateArgument = CommandArgs.ARG_UPDATE.ArgumentText,
                NoticeOffArgument = CommandArgs.ARG_UPDATE_NOTICE + CommandArgs.ARG_VALUE_UPDATE_NOTICE_OFF
            };
        }

        /// <summary>
        /// An installation is a folder Programs and Features lists. What it is called and
        /// where it is published are application settings of the program it is named for,
        /// which the installer build wrote into that program's configuration file, not this
        /// one's.
        /// </summary>
        private static CommandLineUpdate FindInstalled()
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
                var checker = new PublishedVersionChecker(productName, installUrl, currentVersion)
                {
                    CurrentCommit = Install.GitHash,
                    // The same installer as the one that made this installation
                    NoNetRuntime = new PrivateDotNetRuntime().Folder == null,
                    CurrentUserInstallation = UninstallRegistry.IsCurrentUserInstallationFolder(folder)
                };
                var update = Create(checker, PortableSettingsProvider.GetConfigFolder(folder), commandName);
                update.InstallationFolder = folder;
                update.AsksForAdministrator = !checker.CurrentUserInstallation && !CommandLineUpdate.IsAdministrator();
                return update;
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
