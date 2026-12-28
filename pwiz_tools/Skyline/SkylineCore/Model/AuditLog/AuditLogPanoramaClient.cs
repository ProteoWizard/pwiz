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
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using pwiz.PanoramaClient;

namespace pwiz.Skyline.Model.AuditLog
{
    /// <summary>
    /// Talks to the Panorama folder that records a document's audit log for 21 CFR Part 11: records a save of the
    /// document, and reads the latest state the folder recorded.
    /// </summary>
    public class AuditLogPanoramaClient
    {
        private const string CONTROLLER = @"targetedms";

        public AuditLogPanoramaClient(PanoramaServer server, string folderPath)
        {
            Server = server;
            FolderPath = folderPath;
            RequestHelperFactory = () => new HttpPanoramaRequestHelper(Server);
        }

        public PanoramaServer Server { get; }
        public string FolderPath { get; }

        /// <summary>
        /// Creates the helper that sends the requests. Tests replace it to answer without a server.
        /// </summary>
        public Func<IRequestHelper> RequestHelperFactory { get; set; }

        /// <summary>
        /// Sends a save of the document. The server records only the audit log entries it does not already hold.
        /// </summary>
        public RecordedAuditLogState Record(AuditLogAnchorRequest request)
        {
            var uri = PanoramaUtil.CallNewInterface(Server.URI, CONTROLLER, FolderPath, @"anchorAuditLog", string.Empty, true);
            using var requestHelper = RequestHelperFactory();
            var response = requestHelper.Post(uri, request.ToJson(),
                AuditLogStrings.AuditLogPanoramaClient_Record_The_audit_log_could_not_be_recorded_on_Panorama_);
            return RecordedAuditLogState.FromJson(response, response);
        }

        /// <summary>
        /// Returns the latest state the folder recorded for the document, or null when it has recorded none.
        /// </summary>
        public RecordedAuditLogState GetRecordedState(string documentGuid)
        {
            var uri = PanoramaUtil.CallNewInterface(Server.URI, CONTROLLER, FolderPath, @"getAuditLogAnchor",
                @"documentGUID=" + Uri.EscapeDataString(documentGuid), true);
            using var requestHelper = RequestHelperFactory();
            var response = requestHelper.Get(uri,
                AuditLogStrings.AuditLogPanoramaClient_GetRecordedState_The_audit_log_recorded_on_Panorama_could_not_be_read_);
            return response[@"anchor"] is JObject anchor ? RecordedAuditLogState.FromJson(anchor, response) : null;
        }
    }

    /// <summary>
    /// One save of a document as sent to Panorama: its whole audit log chain, oldest entry first, and the hashes of
    /// the files that were written.
    /// </summary>
    public class AuditLogAnchorRequest
    {
        /// <summary>
        /// Builds the request from the audit log exactly as it was written to disk by a save.
        /// </summary>
        public static AuditLogAnchorRequest FromSavedAuditLog(string documentGuid, AuditLogList savedAuditLog)
        {
            var entries = new List<AuditLogAnchorEntry>();
            string parentHash = null;
            foreach (var entry in savedAuditLog.AuditLogEntries.Enumerate().Reverse())
            {
                if (entry.Hash == null)
                    throw new InvalidOperationException(@"Audit log entry has no hash; the document must be saved first");
                entries.Add(new AuditLogAnchorEntry(entry.Hash.HashString, parentHash, GetRecordingChange(entry)));
                parentHash = entry.Hash.HashString;
            }
            return new AuditLogAnchorRequest
            {
                DocumentGuid = documentGuid,
                Entries = entries,
                RootHash = savedAuditLog.RootHash?.HashString,
                DocumentHash = savedAuditLog.DocumentHash?.HashString,
                FormatVersion = savedAuditLog.FormatVersion?.ToString(),
                SkylineVersion = AuditLogEntry._skylineVersion,
                ClientUserName = AuditLogEntry._user,
                ClientTimeUtc = DateTime.UtcNow,
                ClientTimeZoneOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now)
            };
        }

        /// <summary>
        /// Returns "started" or "stopped" for an entry that bound the document to a Panorama folder or unbound it,
        /// otherwise null. The folder shows a recorded state that includes a stop, since the document's saves were
        /// not recorded until the next start.
        /// </summary>
        private static string GetRecordingChange(AuditLogEntry entry)
        {
            switch (entry.UndoRedo?.MessageInfo.TypeName)
            {
                case nameof(AuditLogMessages.started_recording_on_panorama):
                    return @"started";
                case nameof(AuditLogMessages.stopped_recording_on_panorama):
                    return @"stopped";
                default:
                    return null;
            }
        }

        public string DocumentGuid { get; set; }
        public IList<AuditLogAnchorEntry> Entries { get; set; }
        public string RootHash { get; set; }
        public string DocumentHash { get; set; }
        public string SkydHash { get; set; }
        public string FormatVersion { get; set; }
        public string SkylineVersion { get; set; }
        public string ClientUserName { get; set; }
        public DateTime ClientTimeUtc { get; set; }
        public TimeSpan ClientTimeZoneOffset { get; set; }

        public string ToJson()
        {
            var json = new JObject
            {
                [@"documentGUID"] = DocumentGuid,
                [@"entries"] = new JArray(Entries.Select(entry => new JObject
                {
                    [@"entryHash"] = entry.EntryHash,
                    [@"parentEntryHash"] = entry.ParentEntryHash,
                    [@"recording"] = entry.RecordingChange
                })),
                [@"rootHash"] = RootHash,
                [@"documentHash"] = DocumentHash,
                [@"skydHash"] = SkydHash,
                [@"formatVersion"] = FormatVersion,
                [@"skylineVersion"] = SkylineVersion,
                [@"clientUserName"] = ClientUserName,
                [@"clientTime"] = ClientTimeUtc.ToString(@"yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                [@"clientTimeZoneOffset"] = (int) ClientTimeZoneOffset.TotalMinutes
            };
            return json.ToString(Formatting.None);
        }
    }

    public class AuditLogAnchorEntry
    {
        public AuditLogAnchorEntry(string entryHash, string parentEntryHash, string recordingChange)
        {
            EntryHash = entryHash;
            ParentEntryHash = parentEntryHash;
            RecordingChange = recordingChange;
        }

        public string EntryHash { get; }
        public string ParentEntryHash { get; }

        /// <summary>
        /// "started" or "stopped" for an entry that bound or unbound the Panorama folder, otherwise null.
        /// </summary>
        public string RecordingChange { get; }
    }

    /// <summary>
    /// A document state recorded by Panorama: the audit log head and file hashes, who sent it and the server time,
    /// and the electronic signatures on the document's recorded states.
    /// </summary>
    public class RecordedAuditLogState
    {
        public static RecordedAuditLogState FromJson(JObject anchor, JObject response)
        {
            return new RecordedAuditLogState
            {
                AnchorId = anchor.Value<int>(@"anchorId"),
                HeadEntryHash = anchor.Value<string>(@"headEntryHash"),
                DocumentHash = anchor.Value<string>(@"documentHash"),
                SkydHash = anchor.Value<string>(@"skydHash"),
                ServerUser = anchor.Value<string>(@"serverUser"),
                ServerUserDisplayName = anchor.Value<string>(@"serverUserDisplayName"),
                ServerTimeUtc = ParseUtc(anchor.Value<string>(@"serverTime")),
                AlreadyRecorded = response.Value<bool?>(@"alreadyAnchored") ?? false,
                Signatures = (response[@"signatures"] as JArray ?? new JArray())
                    .OfType<JObject>().Select(RecordedSignature.FromJson).ToList()
            };
        }

        public int AnchorId { get; private set; }
        public string HeadEntryHash { get; private set; }
        public string DocumentHash { get; private set; }
        public string SkydHash { get; private set; }
        public string ServerUser { get; private set; }
        public string ServerUserDisplayName { get; private set; }
        public DateTime ServerTimeUtc { get; private set; }

        /// <summary>
        /// True when the server already held this exact save, so nothing new was recorded.
        /// </summary>
        public bool AlreadyRecorded { get; private set; }

        public IList<RecordedSignature> Signatures { get; private set; }

        internal static DateTime ParseUtc(string isoTime)
        {
            return DateTime.Parse(isoTime, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        }
    }

    public class RecordedSignature
    {
        public static RecordedSignature FromJson(JObject json)
        {
            return new RecordedSignature
            {
                AnchorId = json.Value<int>(@"anchorId"),
                Meaning = json.Value<string>(@"meaning"),
                SignerDisplayName = json.Value<string>(@"signerDisplayName"),
                Signer = json.Value<string>(@"signer"),
                SignedTimeUtc = RecordedAuditLogState.ParseUtc(json.Value<string>(@"signedTime"))
            };
        }

        public int AnchorId { get; private set; }
        public string Meaning { get; private set; }
        public string SignerDisplayName { get; private set; }
        public string Signer { get; private set; }
        public DateTime SignedTimeUtc { get; private set; }

        public override string ToString()
        {
            return string.Format(AuditLogStrings.RecordedSignature_ToString__0__by__1__on__2_,
                MeaningText, SignerDisplayName ?? Signer, SignedTimeUtc.ToLocalTime());
        }

        private string MeaningText
        {
            get
            {
                switch (Meaning)
                {
                    case @"Authored":
                        return AuditLogStrings.RecordedSignature_MeaningText_Authored;
                    case @"Reviewed":
                        return AuditLogStrings.RecordedSignature_MeaningText_Reviewed;
                    case @"Approved":
                        return AuditLogStrings.RecordedSignature_MeaningText_Approved;
                    default:
                        return Meaning;
                }
            }
        }
    }

    /// <summary>
    /// The electronic signatures on the latest signed state of a document recorded on Panorama, and whether the
    /// document has changed since that state.
    /// </summary>
    public class AuditLogSignatureStatus
    {
        /// <summary>
        /// Returns null when no recorded state of the document is signed.
        /// </summary>
        /// <param name="recorded">The latest state the folder recorded, with the signatures on all its states</param>
        /// <param name="documentIsRecordedState">True when the document is exactly the latest recorded state</param>
        public static AuditLogSignatureStatus FromRecordedState(RecordedAuditLogState recorded, bool documentIsRecordedState)
        {
            if (recorded == null || recorded.Signatures.Count == 0)
                return null;
            int signedAnchorId = recorded.Signatures.Max(signature => signature.AnchorId);
            return new AuditLogSignatureStatus
            {
                Signatures = recorded.Signatures.Where(signature => signature.AnchorId == signedAnchorId).ToList(),
                ChangedSinceSigned = !documentIsRecordedState || signedAnchorId != recorded.AnchorId
            };
        }

        public IList<RecordedSignature> Signatures { get; private set; }
        public bool ChangedSinceSigned { get; private set; }

        public string SignaturesText => string.Join(@"; ", Signatures);

        public override string ToString()
        {
            return ChangedSinceSigned
                ? string.Format(AuditLogStrings.AuditLogSignatureStatus_ToString_Changed_since_signed___0_, SignaturesText)
                : SignaturesText;
        }
    }
}
