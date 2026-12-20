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
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalModelHarness;

/// <summary>
/// Calls Ollama's /api/chat without streaming, sending the conversation and the tool
/// definitions each turn, the way an MCP chat app does.
/// </summary>
public class OllamaClient : IDisposable
{
    private readonly HttpClient _httpClient;

    public OllamaClient(string baseUrl)
    {
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + '/'),
            // A CPU-only machine can take many minutes to read a long prompt.
            Timeout = TimeSpan.FromHours(1)
        };
    }

    public string Model { get; set; }

    /// <summary>
    /// The num_ctx sent with every request. Ollama silently drops the oldest text from a
    /// prompt longer than this, so it is always sent rather than left to the server default.
    /// </summary>
    public int ContextLength { get; set; }

    /// <summary>
    /// Null leaves thinking at the model's default.
    /// </summary>
    public bool? Think { get; set; }

    /// <summary>
    /// When set, the most tokens to generate (num_predict).
    /// </summary>
    public int? MaxOutputTokens { get; set; }

    public ChatResponse Chat(JsonArray messages, JsonArray tools)
    {
        var options = new JsonObject { [@"num_ctx"] = ContextLength };
        if (MaxOutputTokens.HasValue)
            options[@"num_predict"] = MaxOutputTokens.Value;
        var request = new JsonObject
        {
            [@"model"] = Model,
            [@"stream"] = false,
            [@"messages"] = messages.DeepClone(),
            [@"options"] = options
        };
        if (tools != null && tools.Count > 0)
            request[@"tools"] = tools.DeepClone();
        if (Think.HasValue)
            request[@"think"] = Think.Value;

        using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, @"application/json");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, @"api/chat");
        httpRequest.Content = content;
        using var response = _httpClient.Send(httpRequest);
        string body = ReadBody(response);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($@"Ollama returned {(int)response.StatusCode}: {body}");
        return new ChatResponse(JsonNode.Parse(body).AsObject());
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private static string ReadBody(HttpResponseMessage response)
    {
        using var stream = response.Content.ReadAsStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// One reply from /api/chat: the assistant message, the tool calls in it and Ollama's timings.
/// </summary>
public class ChatResponse
{
    private const double NANOSECONDS_PER_SECOND = 1e9;

    public ChatResponse(JsonObject json)
    {
        Json = json;
        Message = json[@"message"]?.AsObject() ?? new JsonObject();
        Content = Message[@"content"]?.GetValue<string>() ?? string.Empty;
        Thinking = Message[@"thinking"]?.GetValue<string>();
        ToolCalls = ReadToolCalls(Message);
        PromptTokens = ReadInt(json, @"prompt_eval_count");
        OutputTokens = ReadInt(json, @"eval_count");
        LoadSeconds = ReadSeconds(json, @"load_duration");
        PromptSeconds = ReadSeconds(json, @"prompt_eval_duration");
        OutputSeconds = ReadSeconds(json, @"eval_duration");
        TotalSeconds = ReadSeconds(json, @"total_duration");
        DoneReason = json[@"done_reason"]?.GetValue<string>();
    }

    public JsonObject Json { get; }
    public JsonObject Message { get; }
    public string Content { get; }
    public string Thinking { get; }
    public IList<ToolCall> ToolCalls { get; }
    public int PromptTokens { get; }
    public int OutputTokens { get; }
    public double LoadSeconds { get; }
    public double PromptSeconds { get; }
    public double OutputSeconds { get; }
    public double TotalSeconds { get; }
    public string DoneReason { get; }

    /// <summary>
    /// The assistant message to append to the conversation. Thinking is left out: it is
    /// not needed by later turns and would only fill the context.
    /// </summary>
    public JsonObject ToHistoryMessage()
    {
        var message = new JsonObject
        {
            [@"role"] = @"assistant",
            [@"content"] = Content
        };
        if (Message[@"tool_calls"] is JsonArray toolCalls)
            message[@"tool_calls"] = toolCalls.DeepClone();
        return message;
    }

    private static IList<ToolCall> ReadToolCalls(JsonObject message)
    {
        var calls = new List<ToolCall>();
        if (message[@"tool_calls"] is not JsonArray array)
            return calls;
        foreach (var item in array)
        {
            var function = item?[@"function"];
            if (function == null)
                continue;
            calls.Add(new ToolCall(function[@"name"]?.GetValue<string>() ?? string.Empty,
                function[@"arguments"]));
        }
        return calls;
    }

    private static int ReadInt(JsonObject json, string name)
    {
        return json[name]?.GetValue<int>() ?? 0;
    }

    private static double ReadSeconds(JsonObject json, string name)
    {
        return (json[name]?.GetValue<long>() ?? 0) / NANOSECONDS_PER_SECOND;
    }
}

/// <summary>
/// A tool call as the model wrote it. <see cref="ArgumentError"/> is set when the
/// arguments are not a JSON object, which small models sometimes produce.
/// </summary>
public class ToolCall
{
    public ToolCall(string name, JsonNode arguments)
    {
        Name = name;
        RawArguments = arguments?.ToJsonString() ?? @"{}";
        switch (arguments)
        {
            case null:
                Arguments = new JsonObject();
                break;
            case JsonObject jsonObject:
                Arguments = jsonObject;
                break;
            case JsonValue value when value.TryGetValue(out string text):
                // Some models send the arguments as a JSON string holding the object.
                Arguments = TryParseObject(text);
                if (Arguments == null)
                    ArgumentError = $@"The arguments were a string that is not a JSON object: {text}";
                break;
            default:
                ArgumentError = $@"The arguments must be a JSON object, not: {RawArguments}";
                break;
        }
    }

    public string Name { get; }
    public JsonObject Arguments { get; }
    public string RawArguments { get; }
    public string ArgumentError { get; }

    private static JsonObject TryParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
