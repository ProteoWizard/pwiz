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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// Reads the Uninstall entries of the Windows registry, where Programs and Features keeps
    /// what an installer put on the machine and where. It tells an executable whether it was
    /// installed in its folder rather than built or copied there.
    /// </summary>
    public static class UninstallRegistry
    {
        private const string UNINSTALL_KEY_PATH = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        private const string DISPLAY_VERSION = @"DisplayVersion";
        private const string INSTALL_LOCATION = @"InstallLocation";
        private const string UNINSTALL_STRING = @"UninstallString";
        private const string QUIET_UNINSTALL_STRING = @"QuietUninstallString";
        private const string INNO_SELECTED_TASKS = @"Inno Setup: Selected Tasks";

        /// <summary>
        /// What one Uninstall registry entry says.
        /// </summary>
        public class Entry
        {
            /// <summary>
            /// The name of the entry's registry key, which an installer derives from the
            /// identity of what it installed.
            /// </summary>
            public string KeyName { get; set; }
            /// <summary>
            /// Whether the entry is under HKEY_CURRENT_USER: installed "for me", which an
            /// installer can replace without administrator rights. One installed for everyone
            /// is under HKEY_LOCAL_MACHINE.
            /// </summary>
            public bool IsCurrentUser { get; set; }
            public string DisplayVersion { get; set; }
            public string InstallLocation { get; set; }
            public string UninstallCommand { get; set; }
            /// <summary>
            /// The optional tasks chosen when an Inno Setup installer installed it, separated
            /// by commas and empty when none was chosen, or null for another kind of installer.
            /// </summary>
            public string SelectedTasks { get; set; }
        }

        /// <summary>
        /// Whether Programs and Features lists an installation in the folder. Never on a
        /// system without that registry.
        /// </summary>
        public static bool IsInstallationFolder(string folder)
        {
            return OperatingSystem.IsWindows() &&
                   IsRegisteredFolder(folder, RegistryHive.CurrentUser, RegistryHive.LocalMachine);
        }

        /// <summary>
        /// Whether the installation in the folder is the current user's own, installed "for me"
        /// and registered under HKEY_CURRENT_USER, which an installer can replace without
        /// administrator rights; one installed for everyone is registered under
        /// HKEY_LOCAL_MACHINE.
        /// </summary>
        public static bool IsCurrentUserInstallationFolder(string folder)
        {
            return OperatingSystem.IsWindows() && IsRegisteredFolder(folder, RegistryHive.CurrentUser);
        }

        /// <summary>
        /// The entry of the installation in the folder, the current user's own first, or
        /// null when Programs and Features lists none there.
        /// </summary>
        public static Entry FindEntry(string folder)
        {
            folder = NormalizeFolder(folder);
            if (folder == null)
                return null;
            return ReadEntries().FirstOrDefault(entry =>
                string.Equals(NormalizeFolder(entry.InstallLocation), folder, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The Uninstall entries of every program on the machine, from both hives and both
        /// registry views, since an installer can register in any of them.
        /// </summary>
        public static IEnumerable<Entry> ReadEntries()
        {
            if (!OperatingSystem.IsWindows())
                return Array.Empty<Entry>();
            return ReadEntries(RegistryHive.CurrentUser, RegistryHive.LocalMachine);
        }

        /// <summary>
        /// The folder an entry names, without quotes or a trailing separator, or null when it
        /// names none.
        /// </summary>
        public static string NormalizeFolder(string installLocation)
        {
            if (string.IsNullOrWhiteSpace(installLocation))
                return null;
            var folder = installLocation.Trim().Trim('"')
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return folder.Length == 0 ? null : folder;
        }

        [SupportedOSPlatform("windows")]
        private static bool IsRegisteredFolder(string folder, params RegistryHive[] hives)
        {
            folder = NormalizeFolder(folder);
            return folder != null && ReadEntries(hives).Any(entry =>
                string.Equals(NormalizeFolder(entry.InstallLocation), folder, StringComparison.OrdinalIgnoreCase));
        }

        [SupportedOSPlatform("windows")]
        private static IEnumerable<Entry> ReadEntries(params RegistryHive[] hives)
        {
            var entries = new List<Entry>();
            foreach (var hive in hives)
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    ReadEntries(hive, view, entries);
            }
            return entries;
        }

        [SupportedOSPlatform("windows")]
        private static void ReadEntries(RegistryHive hive, RegistryView view, ICollection<Entry> entries)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var uninstallKey = baseKey.OpenSubKey(UNINSTALL_KEY_PATH))
                {
                    if (uninstallKey == null)
                        return;
                    foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                    {
                        using (var subKey = uninstallKey.OpenSubKey(subKeyName))
                        {
                            if (subKey == null)
                                continue;
                            var entry = ReadEntry(subKey);
                            entry.KeyName = subKeyName;
                            entry.IsCurrentUser = hive == RegistryHive.CurrentUser;
                            entries.Add(entry);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // An unreadable part of the registry costs the caller nothing but the
                // installations registered there.
            }
        }

        [SupportedOSPlatform("windows")]
        private static Entry ReadEntry(RegistryKey subKey)
        {
            return new Entry
            {
                DisplayVersion = subKey.GetValue(DISPLAY_VERSION) as string,
                InstallLocation = subKey.GetValue(INSTALL_LOCATION) as string,
                // The interactive command, so that the user gets to confirm, and the quiet one
                // when that is all the installer registered.
                UninstallCommand = subKey.GetValue(UNINSTALL_STRING) as string ??
                                   subKey.GetValue(QUIET_UNINSTALL_STRING) as string,
                SelectedTasks = subKey.GetValue(INNO_SELECTED_TASKS) as string
            };
        }
    }
}
