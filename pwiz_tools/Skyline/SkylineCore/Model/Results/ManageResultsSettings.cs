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

using System.Collections.Generic;
using System.Linq;
using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// What Manage Results does to the replicates and the library runs of a document, as the audit log records it.
    /// </summary>
    public class ManageResultsSettings : AuditLogOperationSettings<ManageResultsSettings>, IAuditLogComparable
    {
        private readonly bool _removedAllReplicates;
        private readonly bool _removedAllLibraryRuns;

        public override MessageInfo MessageInfo
        {
            get { return new MessageInfo(MessageType.managed_results, SrmDocument.DOCUMENT_TYPE.none); }
        }

        public ManageResultsSettings(List<RenamedReplicate> renamedReplicates, List<string> removedReplicates, List<string> removedLibraryRuns,
            bool removedAllReplicates, bool removedAllLibraryRuns, bool removeCorrespondingReplicates, bool removeCorrespondingLibraryRuns)
        {
            RenamedReplicates = renamedReplicates;
            RemovedReplicates = removedReplicates;
            RemovedLibraryRuns = removedLibraryRuns;
            _removedAllReplicates = removedAllReplicates;
            _removedAllLibraryRuns = removedAllLibraryRuns;
            RemoveCorrespondingReplicates = removeCorrespondingReplicates;
            RemoveCorrespondingLibraryRuns = removeCorrespondingLibraryRuns;
        }

        protected override AuditLogEntry CreateEntry(SrmDocumentPair docPair)
        {
            var entry = base.CreateEntry(docPair);

            if (RenamedReplicates.Count != 0)
            {
                entry = entry.AppendAllInfo(RenamedReplicates.Select(r => DetailLogMessage.FromLogMessage(r.ToMessage(LogLevel.all_info))));
            }

            if (_removedAllLibraryRuns)
            {
                entry = entry.AppendAllInfo(new[] { new MessageInfo(MessageType.removed_all_libraries, docPair.OldDocumentType) });
            }
            else
            {
                entry = entry.AppendAllInfo(RemovedLibraryRuns.Select(run =>
                    new MessageInfo(MessageType.removed_library_run, docPair.OldDocumentType, run)).ToList());
            }

            if (_removedAllReplicates)
            {
                entry = entry.AppendAllInfo(new[] { new MessageInfo(MessageType.removed_all_replicates, docPair.OldDocumentType) });
            }
            else
            {
                entry = entry.AppendAllInfo(RemovedReplicates.Select(repl =>
                    new MessageInfo(MessageType.removed_replicate, docPair.OldDocumentType, repl)).ToList());
            }

            return entry;
        }

        public List<RenamedReplicate> RenamedReplicates { get; private set; }
        public List<string> RemovedReplicates { get; private set; }
        public List<string> RemovedLibraryRuns { get; private set; }

        [Track]
        public bool RemoveCorrespondingReplicates { get; private set; }
        [Track]
        public bool RemoveCorrespondingLibraryRuns { get; private set; }

        public object GetDefaultObject(ObjectInfo<object> info)
        {
            return new ManageResultsSettings(null, null, null, false, false, false, false);
        }
    }

    /// <summary>The name a replicate had and the one it was given.</summary>
    public class RenamedReplicate
    {
        public RenamedReplicate(string oldName, string newName)
        {
            OldName = oldName;
            NewName = newName;
        }

        public LogMessage ToMessage(LogLevel level)
        {
            return new MessageInfo(MessageType.renamed_replicate, SrmDocument.DOCUMENT_TYPE.none, OldName, NewName).ToMessage(level);
        }

        public string OldName { get; set; }
        public string NewName { get; set; }
    }
}
