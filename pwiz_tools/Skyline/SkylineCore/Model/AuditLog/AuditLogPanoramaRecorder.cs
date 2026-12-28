/*
 * Original author: Nick Shulman <nicksh .at. u.washington.edu>,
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
using System.Security.Cryptography;
using pwiz.PanoramaClient;
using pwiz.Skyline.Model.Results;
using pwiz.Skyline.Model.Util.Extensions;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// How an opened document compares with the latest state its Panorama folder recorded.
    /// </summary>
    public enum AuditLogRecordStatus
    {
        /// <summary>The document is the state the folder recorded last.</summary>
        verified,
        /// <summary>The document continues the recorded state with entries the folder has not received yet.</summary>
        newer_than_recorded,
        /// <summary>The folder has recorded nothing for this document yet.</summary>
        not_recorded,
        /// <summary>The recorded state is not in this document's audit log: an older copy, or a changed log.</summary>
        older_or_changed,
        /// <summary>The audit log matches, but the document file was changed outside Skyline.</summary>
        document_changed,
        /// <summary>The document matches, but its results file (.skyd) differs from the one recorded.</summary>
        results_changed
    }

    /// <summary>
    /// Records saves of documents bound to a Panorama folder (<see cref="DocSettings.AuditLogSettings.PanoramaUri"/>).
    /// Keeps no state of its own: each save sends the whole audit log chain written to disk, and the folder records
    /// whatever it does not already hold, so a save made while the server could not be reached is caught up by the
    /// next one.
    /// </summary>
    public class AuditLogPanoramaRecorder
    {
        private readonly IList<PanoramaServer> _servers;

        public AuditLogPanoramaRecorder(IEnumerable<PanoramaServer> servers)
        {
            _servers = servers.ToList();
            ClientFactory = (server, folderPath) => new AuditLogPanoramaClient(server, folderPath);
        }

        /// <summary>
        /// Creates the client for a server and folder. Tests replace it to answer without a server.
        /// </summary>
        public Func<PanoramaServer, string, AuditLogPanoramaClient> ClientFactory { get; set; }

        public IList<PanoramaServer> Servers => _servers;

        public static bool IsBound(SrmDocument document)
        {
            return document.Settings.DataSettings.AuditLogSettings?.PanoramaUri != null;
        }

        /// <summary>
        /// Reads the save that just wrote <paramref name="documentPath"/> into a request for the bound folder. Call it
        /// right after the save, before another save can rewrite the audit log file.
        /// </summary>
        public static AuditLogAnchorRequest CreateSaveRequest(SrmDocument document, string documentPath)
        {
            if (!AuditLogList.ReadFromFile(SrmDocument.GetAuditLogPath(documentPath), out var savedAuditLog))
                throw new InvalidOperationException(@"The saved audit log could not be read");
            return AuditLogAnchorRequest.FromSavedAuditLog(document.Settings.DataSettings.DocumentGuid, savedAuditLog);
        }

        /// <summary>
        /// Sends a save to the folder the document is bound to, with the hash of its results file. Call it after the
        /// save has finished writing the results file, off the UI thread, since that file can be large. Throws when
        /// the save cannot be recorded.
        /// </summary>
        public RecordedAuditLogState RecordSave(SrmDocument document, string documentPath, AuditLogAnchorRequest request)
        {
            request.SkydHash = HashResultsFile(documentPath);
            return GetClient(document.Settings.DataSettings.AuditLogSettings.PanoramaUri).Record(request);
        }

        /// <summary>
        /// Returns the SHA-256 hash of the document's results file (.skyd), or null when it has none. Shares the file
        /// fully, so hashing never stops Skyline from replacing it.
        /// </summary>
        public static string HashResultsFile(string documentPath)
        {
            var resultsPath = ChromatogramCache.FinalPathForName(documentPath, null);
            if (!File.Exists(resultsPath))
                return null;
            using var stream = new FileStream(resultsPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 0x10000, FileOptions.SequentialScan);
            using var sha256 = SHA256.Create();
            return Convert.ToBase64String(sha256.ComputeHash(stream));
        }

        /// <summary>
        /// Returns the latest state the bound folder recorded for the document, or null when it has recorded none.
        /// </summary>
        public RecordedAuditLogState GetRecordedState(SrmDocument document)
        {
            return GetClient(document.Settings.DataSettings.AuditLogSettings.PanoramaUri)
                .GetRecordedState(document.Settings.DataSettings.DocumentGuid);
        }

        /// <summary>
        /// Throws unless the folder can record the document's audit log: the server refuses folders not set up
        /// for 21 CFR Part 11.
        /// </summary>
        public void CheckFolder(Uri folderUri, string documentGuid)
        {
            GetClient(folderUri).GetRecordedState(documentGuid);
        }

        /// <summary>
        /// Compares an opened document with the latest state its folder recorded. When the document matches, its
        /// results file is hashed too, so call it off the UI thread.
        /// </summary>
        public static AuditLogRecordStatus CheckDocument(SrmDocument document, string documentPath, RecordedAuditLogState recorded)
        {
            if (recorded == null)
                return AuditLogRecordStatus.not_recorded;

            var entries = document.AuditLog.AuditLogEntries.Enumerate().ToList(); // Newest first
            var savedHashes = entries.Where(entry => entry.Hash != null).Select(entry => entry.Hash.HashString).ToList();
            if (!savedHashes.Contains(recorded.HeadEntryHash))
                return AuditLogRecordStatus.older_or_changed;
            if (!Equals(savedHashes.FirstOrDefault(), recorded.HeadEntryHash))
                return AuditLogRecordStatus.newer_than_recorded;
            // An entry without a hash was added on open because the document did not match its saved audit log
            if (entries.Any(entry => entry.Hash == null) || !Equals(document.DocumentHash, recorded.DocumentHash))
                return AuditLogRecordStatus.document_changed;
            if (recorded.SkydHash != null && !Equals(HashResultsFile(documentPath), recorded.SkydHash))
                return AuditLogRecordStatus.results_changed;
            return AuditLogRecordStatus.verified;
        }

        /// <summary>
        /// Returns a client for the folder, using the saved Panorama server with the folder's host and port.
        /// </summary>
        public AuditLogPanoramaClient GetClient(Uri folderUri)
        {
            var server = _servers.FirstOrDefault(s => Equals(s.URI.Authority, folderUri.Authority));
            if (server == null)
            {
                throw new PanoramaServerException(TextUtil.LineSeparate(
                    string.Format(SkylineResources.SkylineWindow_PublishToSavedUri_The_server__0__is_not_in_your_list_of_Panorama_servers_, folderUri.Host),
                    SkylineResources.SkylineWindow_PublishToSavedUri_Go_to_Tools___Options___Panorama_tab_to_add_the_server_to_your_settings_));
            }
            return ClientFactory(server, PanoramaServer.GetFolderPath(server, folderUri));
        }
    }
}
