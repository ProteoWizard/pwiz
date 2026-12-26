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
using Newtonsoft.Json.Linq;
using pwiz.Common.CommonResources;

namespace pwiz.Common.SystemUtil
{
    /// <summary>
    /// Finds out whether a newer version of a product than this one has been published. A
    /// product is published in a folder (its install URL) that holds a manifest named for it,
    /// ProductName.json, and the files of each version. The manifest's "version" property is
    /// the current version: <code>{ "version": "26.1.1.260" }</code>. Whatever else the
    /// manifest holds is ignored here, so the file can grow without breaking installed copies.
    /// Nothing in this class depends on the product or on a user interface.
    /// </summary>
    public class PublishedVersionChecker
    {
        public const string MANIFEST_EXTENSION = ".json";
        public const string VERSION_PROPERTY = "version";

        public PublishedVersionChecker(string productName, string installUrl, Version currentVersion)
        {
            ProductName = productName;
            InstallUrl = installUrl;
            CurrentVersion = currentVersion;
        }

        /// <summary>
        /// The version that is running, or null when it is not known, in which case any
        /// published version counts as newer.
        /// </summary>
        public Version CurrentVersion { get; set; }

        /// <summary>
        /// The folder the manifest and the files of each version are published in.
        /// </summary>
        public string InstallUrl { get; set; }

        public string ProductName { get; set; }

        public Uri ManifestUri
        {
            get { return GetPublishedUri(ProductName + MANIFEST_EXTENSION); }
        }

        /// <summary>
        /// The address of a file in the published folder. The file name is escaped as one path
        /// segment, since a product name can hold characters such as '#' and '%' that mean
        /// something else in a URL.
        /// </summary>
        public Uri GetPublishedUri(string fileName)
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
                    MessageResources.PublishedVersionChecker_DownloadPublishedVersion_The_update_information_at__0__could_not_be_read_,
                    manifestUri), x);
            }
        }

        /// <summary>
        /// Downloads a file of the published folder into the temporary folder and returns its path.
        /// The name must be a file name alone: one with a folder in it, as a name taken from a
        /// manifest could have, would be written outside the temporary folder.
        /// </summary>
        public string DownloadPublishedFile(IProgressMonitor progressMonitor, string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !Equals(fileName, Path.GetFileName(fileName)))
                throw new ArgumentException($@"Not a file name: {fileName}", nameof(fileName));
            string filePath = Path.Combine(Path.GetTempPath(), fileName);
            using var httpClient = new HttpClientWithProgress(progressMonitor);
            httpClient.DownloadFile(GetPublishedUri(fileName), filePath);
            return filePath;
        }
    }
}
