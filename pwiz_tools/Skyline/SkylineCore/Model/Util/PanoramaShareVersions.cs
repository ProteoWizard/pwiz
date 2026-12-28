/*
 * Original author: Shannon Joyner <saj9191 .at. gmail.com>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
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

using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using pwiz.Common.SystemUtil;
using pwiz.PanoramaClient;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Serialization;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Util
{
    /// <summary>
    /// The Skyline versions a document can be shared as for a Panorama server, from the .skyd
    /// and audit log versions the server reports it supports.
    /// </summary>
    public class PanoramaShareVersions
    {
        public PanoramaShareVersions(IPanoramaClient panoramaClient)
        {
            PanoramaClient = panoramaClient;
        }

        public IPanoramaClient PanoramaClient { get; }

        /// <summary>
        /// Changes the version in the share type if it is later than the server supports. A share
        /// type without a version is changed too, unless the server supports the current version,
        /// because the document may be saved in the current version.
        /// </summary>
        public ShareType DecideShareTypeVersion(SrmDocument document, ShareType shareType)
        {
            var supportedVersion = GetSupportedVersion(document);
            return (shareType.SkylineVersion ?? SkylineVersion.CURRENT).CompareTo(supportedVersion) <= 0
                ? shareType
                : shareType.ChangeSkylineVersion(supportedVersion);
        }

        /// <summary>
        /// The latest version of Skyline that the document can be shared as.
        /// </summary>
        public SkylineVersion GetSupportedVersion(SrmDocument document)
        {
            var cacheVersion = GetDocumentCacheVersion(document);
            var hasAuditLog = document.Settings.DataSettings.AuditLogging;
            var latestVersion = SkylineVersion.SupportedForSharing().First();
            if (cacheVersion == null && !hasAuditLog)
            {
                return latestVersion;
            }

            var serverVersionsJson = PanoramaClient.SupportedVersionsJson();
            var supportedSkydVersion = GetSupportedSkydVersion(serverVersionsJson);
            var supportedAuditLogVersion = GetSupportedAuditLogVersion(serverVersionsJson);
            var isSkydSupported = cacheVersion == null || supportedSkydVersion >= CacheFormat.GetVersionRequired(cacheVersion.Value);
            if (isSkydSupported && (!hasAuditLog || latestVersion.AuditLogFormatVersion.CompareTo(supportedAuditLogVersion) <= 0))
            {
                // Since the cache version does not change when the document is shared, it can be shared as the latest Skyline
                // version even if the cache version associated with that version is higher than what the server supports. 
                // Example scenario:
                // Document cache version is 14; max version supported by server is 14; current Skyline version is associated
                // with cache version 15. In this case the document can be shared as the current Skyline version even though
                // the cache version associated with the current version is higher than what the server supports. When the document
                // is shared the cache format of the document will remain at 14. Only the document format (.sky XML) will change.
                return latestVersion;
            }
            // Find the highest Skyline version whose cache and audit log formats are both supported by the server.
            foreach (var skylineVersion in SkylineVersion.SupportedForSharing())
            {
                if ((cacheVersion == null || supportedSkydVersion >= CacheFormat.GetVersionRequired(skylineVersion.CacheFormatVersion)) &&
                    (!hasAuditLog || skylineVersion.AuditLogFormatVersion.CompareTo(supportedAuditLogVersion) <= 0))
                {
                    return skylineVersion;
                }
            }
            throw new PanoramaServerException(string.Format(
                Resources.PublishDocumentDlg_ServerSupportsSkydVersion_, (int?)cacheVersion));
        }

        private static CacheFormatVersion? GetDocumentCacheVersion(SrmDocument document)
        {
            var settings = document.Settings;
            Assume.IsTrue(document.IsLoaded);
            return settings.HasResults ? settings.MeasuredResults.CacheVersion : null;
        }

        private static CacheFormatVersion GetSupportedSkydVersion(JObject serverVersionsJson)
        {
            if (serverVersionsJson == null)
            {
                // There was an error getting the server-supported skyd version for some reason.
                // Perhaps this is an older server that did not understand the request, or
                // the returned JSON was malformed. Let the document upload continue.
                return CacheFormatVersion.CURRENT;
            }

            JToken serverSkydVersion;
            if (serverVersionsJson.TryGetValue(@"SKYD_version", out serverSkydVersion))
            {
                int version;
                if (int.TryParse(serverSkydVersion.Value<string>(), out version))
                {
                    return (CacheFormatVersion) version;
                }
            }

            return CacheFormatVersion.CURRENT;
        }

        /// <summary>
        /// The latest audit log format that the server can read, which it gives as the
        /// "format_version" of the audit log file. A server that does not say reads
        /// <see cref="AuditLogFormatVersion.V26_1"/>.
        /// </summary>
        private static AuditLogFormatVersion GetSupportedAuditLogVersion(JObject serverVersionsJson)
        {
            if (serverVersionsJson != null && serverVersionsJson.TryGetValue(@"audit_log_version", out var serverAuditLogVersion) &&
                double.TryParse(serverAuditLogVersion.Value<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var version))
            {
                return AuditLogFormatVersion.FromDocumentFormat(new DocumentFormat(version));
            }

            return AuditLogFormatVersion.V26_1;
        }
    }
}
