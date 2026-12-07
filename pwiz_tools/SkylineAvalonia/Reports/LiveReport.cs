/*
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

using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Databinding;

namespace pwiz.SkylineAvalonia.Reports;

/// <summary>
/// What the live reports show: the open document, its data schema, and the nodes selected in
/// the Targets tree. A new state is made whenever any of them changes.
/// </summary>
internal sealed record LiveReportState(SrmDocument Document, string? DocumentPath, SkylineDataSchema DataSchema,
                                       IReadOnlyList<IdentityPath> Selection, int ReplicateIndex)
{
    public static LiveReportState Create(SrmDocument document, string? path)
    {
        var dataSchema = SkylineDataSchema.MemoryDataSchema(document, SkylineDataSchema.GetLocalizedSchemaLocalizer());
        return new LiveReportState(document, path, dataSchema, Array.Empty<IdentityPath>(), 0);
    }
}

/// <summary>A window of the View > Live Reports menu, kept up to date with the document and selection.</summary>
internal interface ILiveReport
{
    void Update(LiveReportState state);

    /// <summary>Shows a message in place of the report, for one with nothing to show yet.</summary>
    void ShowMessage(string message);
}
