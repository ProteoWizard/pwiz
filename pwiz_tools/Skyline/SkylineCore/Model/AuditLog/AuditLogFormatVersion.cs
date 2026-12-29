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
using System.Linq;
using pwiz.Skyline.Model.Serialization;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// What an audit log file (.skyl) can hold. There is an instance for each document format in
    /// which that changed, either because the XML is different or because Skyline has different
    /// messages or other text that the audit log refers to by name.
    /// </summary>
    public class AuditLogFormatVersion : IComparable<AuditLogFormatVersion>
    {
        private const string SCHEMA_RESOURCE_NAMES = @"4.21";
        private const string SCHEMA_MESSAGE_TEXT = @"26.12";
        private const string SCHEMA_FILES = @"26.13";

        public static readonly AuditLogFormatVersion V4_2 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_4_2, SCHEMA_RESOURCE_NAMES, MessageType.start_log_existing_doc);
        public static readonly AuditLogFormatVersion V19_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_19_1, SCHEMA_RESOURCE_NAMES, MessageType.removed_peaks);
        public static readonly AuditLogFormatVersion V20_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_20_1, SCHEMA_RESOURCE_NAMES, MessageType.changed_quantitative);
        public static readonly AuditLogFormatVersion V20_2 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_20_2, SCHEMA_RESOURCE_NAMES, MessageType.edited_ion_mobility_library);
        // The hash of each entry depends on the entry before it
        public static readonly AuditLogFormatVersion V20_21 = new AuditLogFormatVersion(
            DocumentFormat.SEQUENTIAL_LOG_HASH, SCHEMA_RESOURCE_NAMES, MessageType.edited_ion_mobility_library);
        public static readonly AuditLogFormatVersion V21_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_21_1, SCHEMA_RESOURCE_NAMES, MessageType.permuted_isotope_label_complete);
        public static readonly AuditLogFormatVersion V21_2 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_21_2, SCHEMA_RESOURCE_NAMES, MessageType.permuted_isotope_label_complete);
        public static readonly AuditLogFormatVersion V22_2 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_22_2, SCHEMA_RESOURCE_NAMES, MessageType.associated_peptides_with_protein_groups);
        public static readonly AuditLogFormatVersion V23_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_23_1, SCHEMA_RESOURCE_NAMES, MessageType.added_spectrum_filter);
        public static readonly AuditLogFormatVersion V24_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_24_1, SCHEMA_RESOURCE_NAMES, MessageType.added_spectrum_filter);
        public static readonly AuditLogFormatVersion V25_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_25_1, SCHEMA_RESOURCE_NAMES, MessageType.added_spectrum_filter);
        public static readonly AuditLogFormatVersion V26_1 = new AuditLogFormatVersion(
            DocumentFormat.VERSION_26_1, SCHEMA_RESOURCE_NAMES, MessageType.files_tree_spectral_library_update);
        // Messages are English text with their arguments in place, and not the names of resources,
        // and hashes are SHA-256
        public static readonly AuditLogFormatVersion V26_12 = new AuditLogFormatVersion(
            DocumentFormat.AUDIT_LOG_MESSAGE_TEXT, SCHEMA_MESSAGE_TEXT, null);
        // Entries list the files that the change read
        public static readonly AuditLogFormatVersion V26_13 = new AuditLogFormatVersion(
            DocumentFormat.AUDIT_LOG_FILES, SCHEMA_FILES, null);

        public static readonly AuditLogFormatVersion CURRENT = V26_13;

        private static readonly AuditLogFormatVersion[] ALL =
        {
            V4_2, V19_1, V20_1, V20_2, V20_21, V21_1, V21_2, V22_2, V23_1, V24_1, V25_1, V26_1, V26_12, V26_13
        };

        private readonly MessageType? _lastMessageType;

        private AuditLogFormatVersion(DocumentFormat documentFormat, string schemaVersion, MessageType? lastMessageType)
        {
            DocumentFormat = documentFormat;
            SchemaVersion = schemaVersion;
            _lastMessageType = lastMessageType;
        }

        /// <summary>
        /// The audit log format of files whose "format_version" is the given document format.
        /// </summary>
        public static AuditLogFormatVersion FromDocumentFormat(DocumentFormat documentFormat)
        {
            return ALL.LastOrDefault(version => version.DocumentFormat <= documentFormat) ?? ALL[0];
        }

        /// <summary>
        /// The first document format that has this audit log format.
        /// </summary>
        public DocumentFormat DocumentFormat { get; }

        /// <summary>
        /// The version in the name of the XML schema document, e.g. "4.21" for "Skyl_4.21.xsd".
        /// </summary>
        public string SchemaVersion { get; }

        /// <summary>
        /// Returns text as this format saves it and includes it in hashes. An XML reader gives a
        /// line feed for every carriage return, with or without a line feed after it, so text with
        /// only line feeds has the same hash for every reader. Formats before the one with message
        /// text have hashes of the carriage returns, and their text is returned as it is.
        /// </summary>
        public string NormalizeLineEndings(string text)
        {
            return HasMessageText ? text?.Replace("\r\n", "\n").Replace('\r', '\n') : text;
        }

        /// <summary>
        /// Whether messages are English text with their arguments in place, instead of the name of a
        /// message type and its arguments.
        /// </summary>
        public bool HasMessageText
        {
            get { return !_lastMessageType.HasValue; }
        }

        /// <summary>
        /// Whether the hash of each entry depends on the entry before it.
        /// </summary>
        public bool HasSequentialHash
        {
            get { return CompareTo(V20_21) >= 0; }
        }

        /// <summary>
        /// Whether entries can have an <see cref="AuditLogFile"/> for each file that the change read.
        /// </summary>
        public bool HasFiles
        {
            get { return CompareTo(V26_13) >= 0; }
        }

        /// <summary>
        /// Whether a message can be given by the name of its type.
        /// </summary>
        public bool SupportsMessageType(MessageType messageType)
        {
            return messageType <= _lastMessageType;
        }

        public int CompareTo(AuditLogFormatVersion other)
        {
            return DocumentFormat.CompareTo(other.DocumentFormat);
        }

        public override string ToString()
        {
            return DocumentFormat.ToString();
        }
    }
}
