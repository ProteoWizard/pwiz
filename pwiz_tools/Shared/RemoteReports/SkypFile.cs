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
using System.Globalization;
using System.IO;

namespace pwiz.Skyline.RemoteReports
{
    /// <summary>
    /// A .skyp file, which Panorama offers in place of downloading a .sky.zip: the WebDAV address of
    /// the .sky.zip, then optional lines such as "FileSize:475831" and
    /// "DownloadingUser:someone@example.org". Other lines are ignored, as Skyline ignores them.
    /// </summary>
    public sealed class SkypFile
    {
        public const string EXT = @".skyp";

        private const string FILE_SIZE = @"FileSize";
        private const string DOWNLOADING_USER = @"DownloadingUser";

        public static SkypFile Load(string path)
        {
            using var reader = File.OpenText(path);
            return Read(reader, Path.GetFileName(path));
        }

        /// <param name="reader">The contents of the file.</param>
        /// <param name="name">What to call the file in an error message.</param>
        public static SkypFile Read(TextReader reader, string name)
        {
            SkypFile result = null;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0)
                    continue;
                if (result == null)
                    result = new SkypFile(ParseUri(line, name));
                else
                    result.ReadProperty(line);
            }
            return result ?? throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                RemoteReportsResources.SkypFile__0__does_not_contain_the_address_of_a_Skyline_document, name));
        }

        private SkypFile(Uri skyZipUri)
        {
            SkyZipUri = skyZipUri;
        }

        public Uri SkyZipUri { get; }

        /// <summary>The size of the .sky.zip when the .skyp was made, if it says.</summary>
        public long? FileSize { get; private set; }

        /// <summary>The Panorama user who downloaded the .skyp, if it says.</summary>
        public string DownloadingUser { get; private set; }

        private static Uri ParseUri(string line, string name)
        {
            if (!Uri.TryCreate(line, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                    RemoteReportsResources.SkypFile__0__should_start_with_the_http_address_of_a_Skyline_document__but_starts_with___1__,
                    name, line));
            }
            return uri;
        }

        private void ReadProperty(string line)
        {
            int colon = line.IndexOf(':');
            if (colon < 0)
                return;
            string value = line.Substring(colon + 1).Trim();
            switch (line.Substring(0, colon).Trim())
            {
                case FILE_SIZE:
                    if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long fileSize))
                        FileSize = fileSize;
                    break;
                case DOWNLOADING_USER:
                    if (value.Length > 0)
                        DownloadingUser = value;
                    break;
            }
        }
    }
}
