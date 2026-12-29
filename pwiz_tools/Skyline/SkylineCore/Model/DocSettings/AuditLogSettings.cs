/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.6) <noreply .at. anthropic.com>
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
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;
using pwiz.Common.DataBinding;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;
using pwiz.Skyline.Model.Util;

namespace pwiz.Skyline.Model.DocSettings
{
    /// <summary>
    /// How a document's audit log is kept. A document without audit logging has none.
    /// </summary>
    [XmlRoot("audit_log_settings")]
    public class AuditLogSettings : Immutable, IXmlSerializable
    {
        public const int DEFAULT_MAX_FILE_MEGABYTES = 100;
        private const int NO_LIMIT = -1; // In XML

        public static readonly AuditLogSettings DEFAULT = new AuditLogSettings
        {
            RememberFiles = true,
            MaxFileMegabytes = DEFAULT_MAX_FILE_MEGABYTES
        };

        private AuditLogSettings()
        {
        }

        /// <summary>
        /// Panorama folder that records this document's audit log for 21 CFR Part 11: each save sends the hashes of
        /// the audit log entries there, and opening the document checks it against what the folder recorded.
        /// Null when the document is not bound to a folder.
        /// </summary>
        [Track]
        public Uri PanoramaUri { get; private set; }

        public AuditLogSettings ChangePanoramaUri(Uri newUri)
        {
            if (newUri != null && !newUri.IsWellFormedOriginalString())
                throw new ArgumentException(string.Format(DocSettingsResources.DataSettings_ChangePanoramaPublishUri_The_URI__0__is_not_well_formed_, newUri));
            return ChangeProp(ImClone(this), im => im.PanoramaUri = newUri);
        }

        /// <summary>
        /// True if the audit log keeps the contents of files that are used to change the document
        /// (<see cref="AuditLogFile"/>). It always has their path, size and hash.
        /// </summary>
        [Track]
        public bool RememberFiles { get; private set; }

        public AuditLogSettings ChangeRememberFiles(bool rememberFiles)
        {
            return ChangeProp(ImClone(this), im => im.RememberFiles = rememberFiles);
        }

        /// <summary>
        /// The size of the largest file whose contents are kept, or null if there is no limit.
        /// </summary>
        public int? MaxFileMegabytes { get; private set; }

        /// <summary>
        /// The value of <see cref="MaxFileMegabytes"/> in the audit log, which says when there is no limit.
        /// </summary>
        [Track]
        public ILocalizableText MaxFileSize
        {
            get
            {
                return MaxFileMegabytes.HasValue
                    ? new NumberText(MaxFileMegabytes.Value)
                    : new ResourceText(AuditLogStrings.ResourceManager, nameof(AuditLogStrings.AuditLogSettings_MaxFileSize_No_limit));
            }
        }

        public AuditLogSettings ChangeMaxFileMegabytes(int? megabytes)
        {
            return ChangeProp(ImClone(this), im => im.MaxFileMegabytes = megabytes);
        }

        /// <summary>
        /// True if the audit log has the hashes of the mass spectrometry data files that results are imported from.
        /// It always has their paths.
        /// </summary>
        [Track]
        public bool HashResultsFiles { get; private set; }

        public AuditLogSettings ChangeHashResultsFiles(bool hashResultsFiles)
        {
            return ChangeProp(ImClone(this), im => im.HashResultsFiles = hashResultsFiles);
        }

        #region Implementation of IXmlSerializable
        private enum ATTR
        {
            panorama_uri,
            remember_files,
            max_file_mb,
            hash_results_files
        }

        public static AuditLogSettings Deserialize(XmlReader reader)
        {
            return reader.Deserialize(new AuditLogSettings());
        }

        XmlSchema IXmlSerializable.GetSchema()
        {
            return null;
        }

        void IXmlSerializable.ReadXml(XmlReader reader)
        {
            var uri = reader.GetAttribute(ATTR.panorama_uri);
            if (!string.IsNullOrEmpty(uri))
                PanoramaUri = new Uri(uri);
            RememberFiles = reader.GetBoolAttribute(ATTR.remember_files, true);
            var maxFileMegabytes = reader.GetIntAttribute(ATTR.max_file_mb, DEFAULT_MAX_FILE_MEGABYTES);
            MaxFileMegabytes = maxFileMegabytes < 0 ? null : maxFileMegabytes;
            HashResultsFiles = reader.GetBoolAttribute(ATTR.hash_results_files);
            reader.Skip();
        }

        void IXmlSerializable.WriteXml(XmlWriter writer)
        {
            if (PanoramaUri != null)
                writer.WriteAttributeIfString(ATTR.panorama_uri, PanoramaUri.AbsoluteUri);
            writer.WriteAttribute(ATTR.remember_files, RememberFiles, true);
            writer.WriteAttribute(ATTR.max_file_mb, MaxFileMegabytes ?? NO_LIMIT, DEFAULT_MAX_FILE_MEGABYTES);
            writer.WriteAttribute(ATTR.hash_results_files, HashResultsFiles, false);
        }
        #endregion

        #region object overrides
        protected bool Equals(AuditLogSettings other)
        {
            return Equals(PanoramaUri, other.PanoramaUri) && RememberFiles == other.RememberFiles &&
                   MaxFileMegabytes == other.MaxFileMegabytes && HashResultsFiles == other.HashResultsFiles;
        }

        public override bool Equals(object obj)
        {
            if (ReferenceEquals(null, obj)) return false;
            if (ReferenceEquals(this, obj)) return true;
            if (obj.GetType() != GetType()) return false;
            return Equals((AuditLogSettings)obj);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(PanoramaUri, RememberFiles, MaxFileMegabytes, HashResultsFiles);
        }
        #endregion
    }
}
