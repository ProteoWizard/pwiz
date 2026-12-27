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

namespace pwiz.Skyline.Model.Lib
{
    /// <summary>
    /// How entries of a library are added to a document, as the audit log records it.
    /// </summary>
    public class ViewLibrarySettings : AuditLogOperationSettings<ViewLibrarySettings>
    {
        public ViewLibrarySettings(bool associateProteins, GlobalQValueFilter qValueFilter)
        {
            AssociateProteins = associateProteins;
            QValueFilter = qValueFilter;
        }

        [Track(defaultValues:typeof(DefaultValuesFalse))]
        public bool AssociateProteins { get; private set; }

        /// <summary>
        /// The filter Add All applied, null when adding a single entry or when there was none.
        /// </summary>
        [TrackChildren(defaultValues: typeof(DefaultValuesNull))]
        public GlobalQValueFilter QValueFilter { get; private set; }
    }
}
