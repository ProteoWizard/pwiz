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
using Ionic.Zip;
using pwiz.Common.SystemUtil;
using pwiz.Skyline;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Lib;
using pwiz.Skyline.Model.Tools;
using pwiz.Skyline.Model.Util;

namespace pwiz.SkylineTestUtil
{
    /// <summary>
    /// The Osprey package a test downloads from TeamCity when it has no local Osprey build. The server
    /// is down for minutes at a time, for a restart or under load, so a test asks it for the latest
    /// build but falls back on a package an earlier test left in the download cache.
    /// </summary>
    public static class OspreyPackageTestUtil
    {
        private const string PACKAGE_PATTERN = @"Osprey-*-win-x64.zip";

        /// <summary>
        /// Installs an Osprey package in the Tools folder and returns the path to its executable.
        /// </summary>
        /// <param name="revision">The commit whose own Osprey build is preferred to the latest master build, or null</param>
        public static string Install(string revision = null)
        {
            var downloadInfo = GetDownloadInfo(revision, SimpleFileDownloader.GetCachedDownloadsDirectory());
            Console.WriteLine(@"# Osprey for this test: {0}", downloadInfo.DownloadUrl);
            // The URL is used as given, since the tool mirror holds no Osprey package
            bool savedUseOriginalUrls = ProgramContext.UseOriginalURLs;
            try
            {
                ProgramContext.UseOriginalURLs = true;
                AssertEx.IsTrue(SimpleFileDownloader.DownloadRequiredFiles(new[] { downloadInfo }, new SilentProgressMonitor()),
                    @"failed to download Osprey from " + downloadInfo.DownloadUrl);
            }
            finally
            {
                ProgramContext.UseOriginalURLs = savedUseOriginalUrls;
            }
            AssertEx.FileExists(downloadInfo.ToolPath);
            return downloadInfo.ToolPath;
        }

        /// <summary>
        /// The build of <paramref name="revision"/> when it has one, else the latest master build, else,
        /// when TeamCity does not answer, the newest package in <paramref name="cacheDirectory"/>.
        /// Throws the server's error when there is no such package either.
        /// </summary>
        public static FileDownloadInfo GetDownloadInfo(string revision, string cacheDirectory)
        {
            try
            {
                if (!string.IsNullOrEmpty(revision) && OspreyHelpers.TryGetRevisionBuildDownloadInfo(revision, out var downloadInfo))
                    return downloadInfo;
                return OspreyHelpers.GetLatestBuildDownloadInfo();
            }
            catch (NetworkRequestException x) when (IsServerUnavailable(x) && FindCachedPackage(cacheDirectory) != null)
            {
                return CreateCachedDownloadInfo(FindCachedPackage(cacheDirectory));
            }
        }

        /// <summary>
        /// True for a failure to get an answer from TeamCity, which says nothing about the code under
        /// test. Reported to the console, since a test that goes on without the server tests less.
        /// </summary>
        public static bool IsServerUnavailable(NetworkRequestException x)
        {
            if (!x.IsTransient())
                return false;
            Console.WriteLine(@"# TeamCity is unavailable: {0}", x.Message);
            return true;
        }

        private static string FindCachedPackage(string cacheDirectory)
        {
            if (!Directory.Exists(cacheDirectory))
                return null;
            return new DirectoryInfo(cacheDirectory).GetFiles(PACKAGE_PATTERN)
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }

        private static FileDownloadInfo CreateCachedDownloadInfo(string zipPath)
        {
            // The zip's one top-level folder, which the zip's own name may differ from by a revision
            string folderName;
            using (var zipFile = ZipFile.Read(zipPath))
                folderName = zipFile.Entries.First().FileName.Split('/').First();
            string toolsDirectory = ToolDescriptionHelpers.GetToolsDirectory();
            string toolPath = Path.Combine(toolsDirectory, folderName, OspreyHelpers.OSPREY_EXE);
            return new FileDownloadInfo
            {
                Filename = folderName,
                MirrorFilename = Path.GetFileName(zipPath),
                InstallPath = toolsDirectory,
                CheckInstalledPath = toolPath,
                DownloadUrl = new Uri(zipPath),
                OverwriteExisting = true,
                Unzip = true,
                ToolType = SearchToolType.Osprey,
                ToolPath = toolPath,
                ToolExtraArgs = OspreyHelpers.OspreyArgs
            };
        }
    }
}
