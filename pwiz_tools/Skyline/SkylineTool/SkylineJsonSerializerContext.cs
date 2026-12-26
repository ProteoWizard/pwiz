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
using System.Text.Json.Serialization;

namespace SkylineTool
{
    /// <summary>
    /// Compile-time JSON serialization for every argument and result of an <see cref="IJsonToolService"/>
    /// call: snake_case names, read case-insensitively. <see cref="SkylineJsonToolClient"/> serializes only
    /// through this, so it works the same in a program published with Native AOT, which cannot make
    /// serializers at run time. A type missing here fails at run time with a
    /// <see cref="System.NotSupportedException"/> naming it.
    ///
    /// <para>Public so that a tool referencing the ProteoWizard.Skyline.JsonToolClient package, such as
    /// the AOT-published MCP server, can read and write these types the same way.</para>
    ///
    /// <para>Kept apart from IJsonToolService.cs and JsonToolModels.cs, which reference no JSON library.</para>
    /// </summary>
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true)]
    // Arguments, including the values PerformAction may be given
    [JsonSerializable(typeof(string))]
    [JsonSerializable(typeof(string[]))]
    [JsonSerializable(typeof(int))]
    [JsonSerializable(typeof(long))]
    [JsonSerializable(typeof(bool))]
    [JsonSerializable(typeof(double))]
    [JsonSerializable(typeof(ReportDefinition))]
    [JsonSerializable(typeof(ReportFilter[]))]
    [JsonSerializable(typeof(Rectangle))]
    [JsonSerializable(typeof(UiElementPath))]
    // Results
    [JsonSerializable(typeof(ActionResult))]
    [JsonSerializable(typeof(ControlInfo[]))]
    [JsonSerializable(typeof(DocumentStatus))]
    [JsonSerializable(typeof(FormInfo[]))]
    [JsonSerializable(typeof(ImageBytesMetadata))]
    [JsonSerializable(typeof(JobInfo[]))]
    [JsonSerializable(typeof(LocationEntry[]))]
    [JsonSerializable(typeof(ReportDocTopicDetail))]
    [JsonSerializable(typeof(ReportDocTopicSummary[]))]
    [JsonSerializable(typeof(ReportMetadata))]
    [JsonSerializable(typeof(ReportRowsResult))]
    [JsonSerializable(typeof(SelectionInfo))]
    [JsonSerializable(typeof(TutorialImageMetadata))]
    [JsonSerializable(typeof(TutorialListItem[]))]
    [JsonSerializable(typeof(TutorialMetadata))]
    [JsonSerializable(typeof(UndoRedoEntry[]))]
    [JsonSerializable(typeof(WindowSize))]
    public partial class SkylineJsonSerializerContext : JsonSerializerContext
    {
    }
}
