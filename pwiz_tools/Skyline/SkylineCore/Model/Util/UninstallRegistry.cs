/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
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
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// The Uninstall entries of Programs and Features, which record the folder an installer put
    /// each program in, under HKEY_LOCAL_MACHINE for an installation for everyone and under
    /// HKEY_CURRENT_USER for one installed "for me".
    /// </summary>
    public static class UninstallRegistry
    {
        private const string UNINSTALL_KEY_PATH = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        private const string DISPLAY_VERSION = @"DisplayVersion";
        private const string INSTALL_LOCATION = @"InstallLocation";
        private const string UNINSTALL_STRING = @"UninstallString";
        private const string QUIET_UNINSTALL_STRING = @"QuietUninstallString";

        /// <summary>
        /// What one Uninstall registry entry says about an installation.
        /// </summary>
        public class UninstallEntry
        {
            public string DisplayVersion { get; set; }
            public string InstallLocation { get; set; }
            public string UninstallCommand { get; set; }
        }

        /// <summary>
        /// Whether an installation for everyone is registered in the folder, which is where an
        /// administrator chose to install it, under Program Files or anywhere else.
        /// </summary>
        [SupportedOSPlatform("windows")]
        public static bool IsMachineInstallationFolder(string folder)
        {
            return IsRegisteredFolder(folder, RegistryHive.LocalMachine);
        }

        /// <summary>
        /// Whether an Uninstall entry in any of the hives names the folder as its install
        /// location.
        /// </summary>
        [SupportedOSPlatform("windows")]
        public static bool IsRegisteredFolder(string folder, params RegistryHive[] hives)
        {
            folder = NormalizeFolder(folder);
            return folder != null && ReadUninstallEntries(hives).Any(entry =>
                string.Equals(NormalizeFolder(entry.InstallLocation), folder, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The Uninstall entries of every program on the machine in the hives, from both
        /// registry views, since an installer can register in either.
        /// </summary>
        [SupportedOSPlatform("windows")]
        public static IEnumerable<UninstallEntry> ReadUninstallEntries(params RegistryHive[] hives)
        {
            var entries = new List<UninstallEntry>();
            foreach (var hive in hives)
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    ReadUninstallEntries(hive, view, entries);
            }
            return entries;
        }

        /// <summary>
        /// The folder an install location names, without quotes or a trailing separator, or
        /// null for an entry that names none.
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
        private static void ReadUninstallEntries(RegistryHive hive, RegistryView view, ICollection<UninstallEntry> entries)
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
                            if (subKey != null)
                                entries.Add(ReadUninstallEntry(subKey));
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
        private static UninstallEntry ReadUninstallEntry(RegistryKey subKey)
        {
            return new UninstallEntry
            {
                DisplayVersion = subKey.GetValue(DISPLAY_VERSION) as string,
                InstallLocation = subKey.GetValue(INSTALL_LOCATION) as string,
                // The interactive command, so that the user gets to confirm, and the quiet one
                // when that is all the installer registered.
                UninstallCommand = subKey.GetValue(UNINSTALL_STRING) as string ??
                                   subKey.GetValue(QUIET_UNINSTALL_STRING) as string
            };
        }
    }
}
