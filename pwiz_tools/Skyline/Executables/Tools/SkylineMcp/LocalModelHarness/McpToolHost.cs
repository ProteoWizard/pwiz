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
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace LocalModelHarness;

/// <summary>
/// Starts the Skyline MCP server over stdio and calls its tools. The MCP client API is
/// asynchronous; this class waits on it, because the harness does one thing at a time.
/// </summary>
public class McpToolHost : IDisposable
{
    private readonly McpClient _client;
    private readonly Dictionary<string, McpClientTool> _toolsByName;

    public McpToolHost(string serverPath, IList<string> serverArguments)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = @"Skyline",
            Command = serverPath,
            Arguments = serverArguments.ToList()
        });
        _client = McpClient.CreateAsync(transport).GetAwaiter().GetResult();
        AllTools = _client.ListToolsAsync().GetAwaiter().GetResult().ToList();
        _toolsByName = AllTools.ToDictionary(tool => tool.Name);
    }

    /// <summary>
    /// Every tool the server offers, before any filtering.
    /// </summary>
    public IList<McpClientTool> AllTools { get; }

    public bool HasTool(string name)
    {
        return _toolsByName.ContainsKey(name);
    }

    /// <summary>
    /// The tools in the form Ollama's "tools" parameter takes.
    /// </summary>
    public static JsonArray ToOllamaTools(IEnumerable<McpClientTool> tools)
    {
        var array = new JsonArray();
        foreach (var tool in tools)
            array.Add(ToOllamaTool(tool));
        return array;
    }

    public static JsonObject ToOllamaTool(McpClientTool tool)
    {
        return new JsonObject
        {
            [@"type"] = @"function",
            [@"function"] = new JsonObject
            {
                [@"name"] = tool.Name,
                [@"description"] = tool.Description ?? string.Empty,
                [@"parameters"] = JsonNode.Parse(tool.JsonSchema.GetRawText())
            }
        };
    }

    public ToolResult CallTool(string name, JsonObject arguments)
    {
        var argumentValues = new Dictionary<string, object>();
        foreach (var pair in arguments)
        {
            argumentValues[pair.Key] = pair.Value == null
                ? default(JsonElement?)
                : JsonSerializer.SerializeToElement(pair.Value);
        }
        try
        {
            var result = _client.CallToolAsync(name, argumentValues).GetAwaiter().GetResult();
            return ToolResult.FromCallToolResult(result);
        }
        catch (Exception e)
        {
            // A protocol error (for example arguments that fail the schema) is reported to the
            // model as a failed call, the way a chat app would show it.
            return ToolResult.Error(e.Message);
        }
    }

    public void Dispose()
    {
        _client.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

/// <summary>
/// What a tool returned: its text, any images (base64) and whether it reported an error.
/// </summary>
public class ToolResult
{
    private const string ERROR_PREFIX = @"Error:";

    public static ToolResult Success(string text)
    {
        return new ToolResult(text, new List<string>(), false);
    }

    public static ToolResult Error(string text)
    {
        return new ToolResult(text, new List<string>(), true);
    }

    /// <summary>
    /// A call to a tool that does not exist or was not offered, which says the model invented
    /// or misremembered a name.
    /// </summary>
    public static ToolResult UnknownTool(string text)
    {
        return new ToolResult(text, new List<string>(), true, true);
    }

    public static ToolResult FromCallToolResult(CallToolResult result)
    {
        var text = new StringBuilder();
        var images = new List<string>();
        foreach (var block in result.Content)
        {
            switch (block)
            {
                case TextContentBlock textBlock:
                    if (text.Length > 0)
                        text.AppendLine();
                    text.Append(textBlock.Text);
                    break;
                case ImageContentBlock imageBlock:
                    // Already base64 text, which is also what Ollama takes.
                    images.Add(imageBlock.Data.ToString());
                    break;
            }
        }
        // The Skyline server reports most failures as ordinary text starting "Error:" rather
        // than setting isError, so both count as errors.
        string resultText = text.ToString();
        bool isError = result.IsError == true || resultText.StartsWith(ERROR_PREFIX, StringComparison.Ordinal);
        return new ToolResult(resultText, images, isError);
    }

    public ToolResult(string text, IList<string> images, bool isError, bool isUnknownTool = false)
    {
        Text = text;
        Images = images;
        IsError = isError;
        IsUnknownTool = isUnknownTool;
    }

    public string Text { get; }
    public IList<string> Images { get; }
    public bool IsError { get; }
    public bool IsUnknownTool { get; }
}
