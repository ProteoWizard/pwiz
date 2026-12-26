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

using pwiz.Common.SystemUtil;
using pwiz.Skyline.Model.AuditLog;

namespace pwiz.Skyline.Model.Results
{
    /// <summary>
    /// How the results of imported documents were added to a document, as the audit log records it.
    /// </summary>
    public class ImportDocResultsSettings : AuditLogOperationSettings<ImportDocResultsSettings>, IAuditLogComparable
    {
        private readonly MeasuredResults.MergeAction _action;
        private bool _mergeOverride;

        public ImportDocResultsSettings(MeasuredResults.MergeAction action, bool mergePeptides)
        {
            _action = action;
            MergePeptides = mergePeptides;
        }

        [Track]
        public bool Remove
        {
            get { return !_mergeOverride && _action == MeasuredResults.MergeAction.remove; }
        }

        [Track]
        public bool MergeName
        {
            get { return !_mergeOverride && _action == MeasuredResults.MergeAction.merge_names; }
        }

        [Track]
        public bool MergeOrder
        {
            get { return !_mergeOverride && _action == MeasuredResults.MergeAction.merge_indices; }
        }

        [Track]
        public bool AddNew
        {
            get { return !_mergeOverride && _action == MeasuredResults.MergeAction.add; }
        }

        [Track(ignoreDefaultParent:true)]
        public bool MergePeptides { get; private set; }

        public object GetDefaultObject(ObjectInfo<object> info)
        {
            return new ImportDocResultsSettings(MeasuredResults.MergeAction.remove, false) {_mergeOverride = true};
        }
    }
}
