/*
 * Original author: Nick Shulman <nicksh .at. uw.edu>,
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
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalModelHarness;

/// <summary>
/// A task file: an optional system prompt and the tasks to give the model, in order.
/// </summary>
public class TaskFile
{
    public string SystemPrompt { get; set; }
    public List<HarnessTask> Tasks { get; set; } = new List<HarnessTask>();

    /// <summary>
    /// Reads a task file, replacing each $(NAME) with its value from <paramref name="variables"/>.
    /// </summary>
    public static TaskFile Load(string path, IDictionary<string, string> variables)
    {
        string text = File.ReadAllText(path);
        foreach (var pair in variables)
        {
            // The value lands inside JSON strings, so a Windows path's backslashes are escaped.
            string encoded = JsonSerializer.Serialize(pair.Value);
            text = text.Replace($@"$({pair.Key})", encoded.Substring(1, encoded.Length - 2));
        }
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        return JsonSerializer.Deserialize<TaskFile>(text, options);
    }
}

/// <summary>
/// One prompt for the model. Setup steps run before it and checks after it, both called by
/// the harness directly rather than by the model, so a task is scored on the state it left
/// in Skyline as well as on what the model answered.
/// </summary>
public class HarnessTask
{
    public string Name { get; set; }
    public string Prompt { get; set; }

    /// <summary>
    /// Tool calls that put Skyline in the state the task starts from.
    /// </summary>
    public List<ToolStep> Setup { get; set; } = new List<ToolStep>();

    /// <summary>
    /// Text the final answer must contain, ignoring case. All must be present.
    /// </summary>
    public List<string> AnswerContains { get; set; } = new List<string>();

    /// <summary>
    /// Tool calls whose results must contain the given text after the model finishes.
    /// </summary>
    public List<ToolStep> Checks { get; set; } = new List<ToolStep>();
}

public class ToolStep
{
    public string Tool { get; set; }
    public JsonObject Arguments { get; set; } = new JsonObject();

    /// <summary>
    /// For a check, text the result must contain, ignoring case.
    /// </summary>
    public string Contains { get; set; }
}
