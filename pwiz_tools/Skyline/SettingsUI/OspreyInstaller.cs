/*
 * Original author: Brendan MacLean <brendanx .at. uw.edu>,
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
using System.IO;
using System.Windows.Forms;
using pwiz.Skyline.Alerts;
using pwiz.Skyline.Controls;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Util;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.SettingsUI
{
    /// <summary>
    /// The one install of Osprey that Skyline's two library predictions share: the Osprey Search
    /// wizard, and Build Library's AlphaPeptDeep source, which has Osprey predict the document's
    /// precursors. Osprey is Skyline's own tool - one zip from its release on skyline.ms, no
    /// licence - so the gate is a confirmation naming the download size and a progress dialog,
    /// not a dialog of its own.
    /// </summary>
    public static class OspreyInstaller
    {
        // With an Osprey to go on with, another release is looked for once in a session, the
        // first time Osprey is needed, whether or not skyline.ms answers and the user accepts
        private static bool _lookedForNewer;

        /// <summary>
        /// Returns true once Osprey is installed: an Osprey a user registered, the package this
        /// build installs already in the Tools folder, or that package downloaded now with the
        /// user's consent. A build that takes the newest release (OspreyHelpers.UsesPinnedPackage)
        /// offers one newer than the package it has, and goes on with the one it has when the
        /// user declines or skyline.ms does not answer.
        /// </summary>
        public static bool EnsureInstalled(Control parent)
        {
            DropStaleRegistration();
            string registered = OspreyHelpers.OspreyBinary;
            bool hasOsprey = File.Exists(registered);
            // An Osprey that Skyline did not download is its user's choice, and stays
            if (hasOsprey && !IsDownloadedPackage(registered))
                return true;
            if (hasOsprey && !IsNewerWanted(registered))
                return true;

            OspreyPackage package = null;
            try
            {
                using (var longWaitDlg = new LongWaitDlg(allowCancel: false))
                {
                    longWaitDlg.Message = SkylineResources.OspreyInstaller_EnsureInstalled_Looking_for_the_latest_Osprey_build;
                    longWaitDlg.PerformWork(parent, 500, () => package = OspreyPackage.Find(OspreyHelpers.PinnedVersion));
                }
            }
            catch (Exception x)
            {
                // The package Skyline has still runs
                _lookedForNewer = true;
                if (hasOsprey)
                    return true;
                MessageDlg.ShowWithException(parent, SkylineResources.SkylineWindow_EnsureOspreyInstalled_Failed_to_download_Osprey_, x);
                return false;
            }
            _lookedForNewer = true;
            // Installed already, with its registration lost or pointing at an older package
            if (package.IsInstalled)
            {
                package.Register();
                return true;
            }

            int sizeMb = package.DownloadSizeMb ?? OspreyHelpers.OSPREY_DOWNLOAD_SIZE_MB;
            string message = hasOsprey
                ? string.Format(SkylineResources.OspreyInstaller_EnsureInstalled_Osprey__0__is_available__Skyline_has__1___Skyline_can_download_it__about__2__MB__to_its_Tools_folder_,
                    package.VersionText, OspreyPackage.GetInstalledVersionText(registered), sizeMb)
                : string.Format(SkylineResources.SkylineWindow_EnsureOspreyInstalled_Osprey__0__is_not_installed__Skyline_can_download_it__about__1__MB__to_its_Tools_folder_,
                    package.VersionText, sizeMb);
            var choice = MultiButtonMsgDlg.Show(parent, message, SkylineResources.SkylineWindow_EnsureOspreyInstalled_Download);
            if (choice != DialogResult.OK)
                return hasOsprey;

            try
            {
                using (var longWaitDlg = new LongWaitDlg())
                {
                    longWaitDlg.Text = SkylineResources.SkylineWindow_EnsureOspreyInstalled_Downloading_Osprey;
                    longWaitDlg.PerformWork(parent, 500, broker => package.Install(broker));
                }
            }
            catch (Exception x)
            {
                MessageDlg.ShowWithException(parent, SkylineResources.SkylineWindow_EnsureOspreyInstalled_Failed_to_download_Osprey_, x);
            }
            return File.Exists(OspreyHelpers.OspreyBinary);
        }

        /// <summary>
        /// Whether to ask skyline.ms for another package than the one Skyline has: the pinned
        /// one when this build pins a release and has another, else the newest, once in a session.
        /// </summary>
        private static bool IsNewerWanted(string registered)
        {
            if (_lookedForNewer)
                return false;
            return !OspreyHelpers.UsesPinnedPackage ||
                   !string.Equals(registered, OspreyHelpers.OspreyDefaultBinary, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether the registered Osprey is one Skyline downloaded into its Tools folder, now or
        /// in an earlier version, rather than one a user or a test registered.
        /// </summary>
        private static bool IsDownloadedPackage(string registered)
        {
            var tools = Settings.Default.SearchToolList;
            return OspreyPackage.IsPackagePath(registered) &&
                   tools.ContainsKey(SearchToolType.Osprey) && tools[SearchToolType.Osprey].AutoInstalled;
        }

        /// <summary>
        /// Forgets a registered Osprey whose executable is gone: a developer build that moved, or a
        /// package deleted from the Tools folder. Left in place it would hide the pinned package,
        /// installed or downloadable; dropped, the pinned package takes over. A registration whose
        /// file exists is kept whatever its version, since a test or a developer registers a build
        /// of their own on purpose.
        /// </summary>
        private static void DropStaleRegistration()
        {
            var tools = Settings.Default.SearchToolList;
            if (!tools.ContainsKey(SearchToolType.Osprey))
                return;
            var registered = tools[SearchToolType.Osprey];
            if (!File.Exists(registered.Path))
                Settings.Default.SearchToolList = tools.ChangeRemove(registered);
        }
    }
}
