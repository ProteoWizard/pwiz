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
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;

namespace LocalModelHarness;

/// <summary>
/// The tools the model is offered and where its calls go. Without topics, the offered server
/// tools pass straight through. With topics (--compact), skyline_help and skyline_call are added:
/// help describes any server tool and call runs any server tool by name, so the model can reach
/// the whole server while being sent only a few definitions.
/// </summary>
public class ToolRouter
{
    public const string HELP_TOOL = @"skyline_help";
    public const string CALL_TOOL = @"skyline_call";

    private readonly HashSet<string> _offeredNames;
    private readonly ToolTopics _topics;

    public ToolRouter(McpToolHost host, IList<McpClientTool> offeredTools, ToolTopics topics)
    {
        Host = host;
        _topics = topics;
        OllamaTools = McpToolHost.ToOllamaTools(offeredTools);
        if (topics != null)
        {
            OllamaTools.Add(CreateHelpTool());
            OllamaTools.Add(CreateCallTool());
        }
        _offeredNames = OllamaTools.Select(tool => tool[@"function"][@"name"].GetValue<string>()).ToHashSet();
    }

    public McpToolHost Host { get; }
    public JsonArray OllamaTools { get; }

    public bool IsCompact
    {
        get { return _topics != null; }
    }

    public ToolResult Call(ToolCall call)
    {
        if (!_offeredNames.Contains(call.Name))
            return ToolResult.UnknownTool(DescribeUnknownTool(call.Name));
        if (call.ArgumentError != null)
            return ToolResult.Error(call.ArgumentError);
        switch (call.Name)
        {
            case HELP_TOOL:
                return Help(call.Arguments);
            case CALL_TOOL:
                return CallByName(call.Arguments);
            default:
                return Host.CallTool(call.Name, call.Arguments);
        }
    }

    private ToolResult Help(JsonObject arguments)
    {
        string topic = arguments[@"topic"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(topic))
            return ToolResult.Success(_topics.DescribeTopics());
        string description = _topics.DescribeTopic(topic.Trim());
        if (description == null)
        {
            return ToolResult.Error($@"There is no topic or tool named '{topic}'. The topics are: " +
                                    $@"{string.Join(@", ", _topics.TopicNames)}.");
        }
        return ToolResult.Success(description);
    }

    private ToolResult CallByName(JsonObject arguments)
    {
        string toolName = arguments[@"tool"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(toolName) || !Host.HasTool(toolName))
        {
            return ToolResult.UnknownTool($@"There is no Skyline tool named '{toolName}'. " +
                                          $@"Call {HELP_TOOL} to list the topics and their tools.");
        }
        var toolArguments = arguments[@"arguments"] switch
        {
            null => new JsonObject(),
            JsonObject jsonObject => (JsonObject)jsonObject.DeepClone(),
            JsonValue value when value.TryGetValue(out string text) => TryParseObject(text),
            _ => null
        };
        if (toolArguments == null)
            return ToolResult.Error(@"'arguments' must be a JSON object holding the tool's parameters.");
        return Host.CallTool(toolName, toolArguments);
    }

    private string DescribeUnknownTool(string name)
    {
        // The model is told what it may call, as a chat app's error would, so the run measures
        // whether it recovers rather than ending at its first invented name.
        string text = $@"There is no tool named '{name}'. The available tools are: {string.Join(@", ", _offeredNames.OrderBy(n => n))}.";
        if (IsCompact && Host.HasTool(name))
            text += $@" '{name}' exists: run it with {CALL_TOOL}.";
        return text;
    }

    private static JsonObject CreateHelpTool()
    {
        return CreateTool(HELP_TOOL,
            @"List the topics of Skyline tools, each with its tool names. With a topic or a tool name, " +
            @"returns those tools' full descriptions and parameters. Run any of them with " + CALL_TOOL + @".",
            new JsonObject
            {
                [@"topic"] = new JsonObject
                {
                    [@"type"] = @"string",
                    [@"description"] = @"A topic name or a tool name. Omit it to list the topics."
                }
            }, new JsonArray());
    }

    private static JsonObject CreateCallTool()
    {
        return CreateTool(CALL_TOOL,
            @"Run any Skyline tool by name, including those " + HELP_TOOL + @" describes.",
            new JsonObject
            {
                [@"tool"] = new JsonObject
                {
                    [@"type"] = @"string",
                    [@"description"] = @"The tool's name, for example skyline_show_full_scan."
                },
                [@"arguments"] = new JsonObject
                {
                    [@"type"] = @"object",
                    [@"description"] = @"The tool's parameters, as " + HELP_TOOL + @" describes them."
                }
            }, new JsonArray(@"tool"));
    }

    private static JsonObject CreateTool(string name, string description, JsonObject properties, JsonArray required)
    {
        return new JsonObject
        {
            [@"type"] = @"function",
            [@"function"] = new JsonObject
            {
                [@"name"] = name,
                [@"description"] = description,
                [@"parameters"] = new JsonObject
                {
                    [@"type"] = @"object",
                    [@"properties"] = properties,
                    [@"required"] = required
                }
            }
        };
    }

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
