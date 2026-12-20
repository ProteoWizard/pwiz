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
using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace LocalModelHarness;

/// <summary>
/// Writes one task's transcript as JSON lines: the prompt, each model turn with its token
/// counts and timings, each tool call with its full result, and the setup and check calls.
/// </summary>
public class TranscriptWriter : IDisposable
{
    private readonly StreamWriter _writer;

    public TranscriptWriter(string path)
    {
        Path = path;
        _writer = new StreamWriter(path, false, new UTF8Encoding(false));
    }

    public string Path { get; }

    public void WriteUser(string prompt)
    {
        Write(new JsonObject { [@"type"] = @"user", [@"content"] = prompt });
    }

    public void WriteAssistant(int turn, ChatResponse response)
    {
        var entry = new JsonObject
        {
            [@"type"] = @"assistant",
            [@"turn"] = turn,
            [@"promptTokens"] = response.PromptTokens,
            [@"outputTokens"] = response.OutputTokens,
            [@"loadSeconds"] = response.LoadSeconds,
            [@"promptSeconds"] = response.PromptSeconds,
            [@"outputSeconds"] = response.OutputSeconds,
            [@"totalSeconds"] = response.TotalSeconds,
            [@"doneReason"] = response.DoneReason,
            [@"content"] = response.Content
        };
        if (response.Thinking != null)
            entry[@"thinking"] = response.Thinking;
        if (response.Message[@"tool_calls"] is JsonArray toolCalls)
            entry[@"toolCalls"] = toolCalls.DeepClone();
        Write(entry);
    }

    public void WriteToolResult(ToolCall call, ToolResult result)
    {
        Write(new JsonObject
        {
            [@"type"] = @"tool",
            [@"name"] = call.Name,
            [@"arguments"] = call.RawArguments,
            [@"isError"] = result.IsError,
            [@"imageCount"] = result.Images.Count,
            [@"text"] = result.Text
        });
    }

    public void WriteOrientation(string orientation)
    {
        Write(new JsonObject { [@"type"] = @"orientation", [@"content"] = orientation });
    }

    public void WriteError(int turn, string message)
    {
        Write(new JsonObject { [@"type"] = @"error", [@"turn"] = turn, [@"message"] = message });
    }

    public void WriteSetup(ToolStep step, ToolResult result)
    {
        WriteStep(@"setup", step, result);
    }

    public void WriteCheck(ToolStep step, ToolResult result)
    {
        WriteStep(@"check", step, result);
    }

    public void Dispose()
    {
        _writer.Dispose();
    }

    private void WriteStep(string type, ToolStep step, ToolResult result)
    {
        Write(new JsonObject
        {
            [@"type"] = type,
            [@"name"] = step.Tool,
            [@"arguments"] = step.Arguments.ToJsonString(),
            [@"isError"] = result.IsError,
            [@"text"] = result.Text
        });
    }

    private void Write(JsonObject entry)
    {
        _writer.WriteLine(entry.ToJsonString());
        _writer.Flush();
    }
}
