/*
 * Original author: Don Marsh <donmarsh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 *
 * Copyright 2012 University of Washington - Seattle, WA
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
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using pwiz.Common.SystemUtil;

namespace pwiz.Skyline.Model.Util
{
    public static class Install
    {
        static Install()
        {
            var assembly = typeof(Install).Assembly; // SkylineCore, stamped with the same version as Skyline
            try
            {
                string productVersion;
                var versionAttribute = assembly.GetCustomAttributes(false)
                    .OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault();
                if (versionAttribute != null)
                {
                    productVersion = versionAttribute.InformationalVersion;
                    if (productVersion.Contains(@"(developer build)"))
                    {
                        IsDeveloperInstall = true;
                        productVersion = productVersion.Replace(@"(developer build)", "").Trim();
                    }
                    else if (productVersion.Contains(@"(automated build)"))
                    {
                        IsAutomatedBuild = true;
                        productVersion = productVersion.Replace(@"(automated build)", "").Trim();
                    }
                }
                else
                {
                    // win32 version info
                    productVersion = FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion?.Trim();
                }

                Version = productVersion;
            }
            catch (Exception)
            {
                Version = string.Empty;
            }

            IsRunningOnWine = ProcessEx.IsRunningOnWine;
        }
        public enum InstallType { release, daily, developer }

        public static InstallType Type
        {
            get
            {
                if (IsDeveloperInstall)
                {
                    return InstallType.developer;
                }
                return Build == 0 ? InstallType.release : InstallType.daily;
            }
        }

        public static bool IsDeveloperInstall { get; }

        /// <summary>
        /// Whether features that are in the code but not yet released are offered to the user:
        /// Osprey Search, the Carafe source and Koina's FASTA option in Build Library, and Osprey
        /// as a search tool. True in a developer build and under tests, which exercise them;
        /// false in a released build, where nothing may lead to them. Every place that offers
        /// one asks this, so releasing them is a change here.
        /// </summary>
        public static bool ShowUnreleasedFeatures
        {
            get { return ShowUnreleasedFeaturesForTest ?? (IsDeveloperInstall || ProgramContext.UnitTest); }
        }

        /// <summary>
        /// Set by a test to see what a released build offers, or does not.
        /// </summary>
        public static bool? ShowUnreleasedFeaturesForTest { get; set; }
        public static bool IsAutomatedBuild { get; private set; }
        public static bool IsRunningOnWine { get; }

        /// <summary>
        /// Whether this is a 64-bit process. Read the process, not the assembly: this used to ask whether
        /// our own assembly was AnyCPU, which .NET 8 cannot answer at all - AssemblyName.ProcessorArchitecture
        /// is obsolete there and always reports None, so every net8 build called itself 32-bit. That silently
        /// cut <see cref="pwiz.Skyline.Model.SrmDocument.MAX_TRANSITION_COUNT"/> to a fifth, dropped the
        /// "(64-Bit)" marker from audit logs, and reported "32bit" in error reports. An AnyCPU assembly also
        /// says nothing about how the process was actually launched, so this is the more truthful question
        /// on both frameworks.
        /// </summary>
        public static bool Is64Bit
        {
            get { return Environment.Is64BitProcess; }
        }

        public static string BitsText
        {
            get { return Is64Bit ? @"64" : @"32"; }
        }

        public static int MajorVersion
        {
            get { return VersionPart(0); }
        }

        public static int MinorVersion
        {
            get { return VersionPart(1); }
        }

        public static int Build
        {
            get { return VersionPart(2); }
        }

        public static int Revision
        {
            get { return VersionPart(3); }
        }

        public static string GitHash
        {
            get
            {
                var parts = Version.Split('-');
                return parts.Length > 1 ? parts[1] : string.Empty;
            }
        }

        /// <summary>
        /// Version string without git hash suffix (e.g. "26.1.1.238").
        /// </summary>
        public static string BareVersion
        {
            get { return Version.Split('-')[0]; }
        }

        public static string Version
        {
            get;
        }

        private static int VersionPart(int index)
        {
            string[] versionParts = BareVersion.Split('.');
            return (versionParts.Length > index ? Convert.ToInt32(versionParts[index]) : 0);
        }

        public static string Url32
        {
            get
            {
                return Type == InstallType.release
                    ? @"https://skyline.ms/skyline32.url"
                    : Type == InstallType.daily
                        ? @"https://skyline.ms/skyline-daily32.url" // Keep -daily
                        : string.Empty;
            }
        }

        public static string ProgramNameAndVersion
        {
            get
            {
                return string.Format(@"{0} ({1}-bit{2}{3}) {4}",
                                     ProgramContext.Name, BitsText,
                                    (IsDeveloperInstall ? @" : developer build" : string.Empty),
                                    (IsAutomatedBuild ? @" : automated build" : string.Empty),
                                     Regex.Replace(Version, @"(\d+\.\d+\.\d+\.\d+)-(\S+)", "$1 ($2)"));
            } 
        }

        [Localizable(false)]
        public static string TutorialVersionFolder
        {
            get
            {
                return $"{MajorVersion}-{MinorVersion}";
            }
        }

        public static string GetUserAgentString()
        {
            StringBuilder sb = new StringBuilder(@"Mozilla/5.0");
            var osVersion = Environment.OSVersion;
            var platformParts = new List<string>();
            if (osVersion.Platform == PlatformID.Win32NT)
            {
                // Specify the Windows version number
                // Most browsers just use the Major and Minor parts of the version number, but we include
                // the build in order to be able to distinguish Windows 10 (10.0.19042) from Windows 11 (10.0.22000)
                platformParts.Add(string.Format(@"Windows NT {0}.{1}.{2}", 
                    osVersion.Version.Major, osVersion.Version.Minor, osVersion.Version.Build));
                if (Environment.Is64BitOperatingSystem)
                {
                    // Consider: should we bother trying to distinguish between Win64 and WOW64?
                    platformParts.Add(@"Win64");
                    platformParts.Add(@"x64");
                }
            }

            if (platformParts.Count > 0)
            {
                sb.Append(string.Format(@" ({0})", string.Join(@"; ", platformParts)));
            }

            return sb.ToString();
        }
    }
}
