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
using pwiz.Common.DataBinding;
using pwiz.Skyline.Model.DocSettings;
using pwiz.Skyline.Properties;

namespace pwiz.Skyline.Model.Databinding
{
    /// <summary>
    /// The columns of an empty document, for choosing a column where there are no rows to show. The row itself
    /// cannot be chosen, only the columns beneath it.
    /// </summary>
    public class BrowsingDataSchema : SkylineDataSchema
    {
        public static BrowsingDataSchema GetBrowsingDataSchema()
        {
            var memoryDocumentContainer = new MemoryDocumentContainer();
            var document = new SrmDocument(SrmSettingsList.GetDefault());
            memoryDocumentContainer.SetDocument(document, memoryDocumentContainer.Document);
            return new BrowsingDataSchema(memoryDocumentContainer, GetLocalizedSchemaLocalizer());
        }

        private BrowsingDataSchema(IDocumentContainer documentContainer, DataSchemaLocalizer dataSchemaLocalizer)
            : base(documentContainer, dataSchemaLocalizer)
        {
        }

        public override bool IsRootTypeSelectable(Type type)
        {
            return false;
        }
    }
}
