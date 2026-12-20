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
using System.Linq;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;

namespace LocalModelHarness;

/// <summary>
/// The topics skyline_help offers: every server tool in a named group, so a model can find
/// tools it was not given directly. Stands in for a catalog Skyline itself would serve.
/// </summary>
public class ToolTopics
{
    public const string OTHER_TOPIC = @"other";

    private readonly List<Topic> _topics;
    private readonly Dictionary<string, McpClientTool> _toolsByName;

    public ToolTopics(string path, IList<McpClientTool> allTools)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        var file = JsonSerializer.Deserialize<TopicFile>(File.ReadAllText(path), options);
        _toolsByName = allTools.ToDictionary(tool => tool.Name);

        // Keep only tools the server has, and put the ones no topic names under "other".
        _topics = file.Topics.Select(topic => new Topic
        {
            Name = topic.Name,
            Description = topic.Description,
            Tools = topic.Tools.Where(_toolsByName.ContainsKey).ToList()
        }).Where(topic => topic.Tools.Count > 0).ToList();
        var assigned = _topics.SelectMany(topic => topic.Tools).ToHashSet();
        var unassigned = allTools.Select(tool => tool.Name).Where(name => !assigned.Contains(name)).ToList();
        if (unassigned.Count > 0)
            _topics.Add(new Topic { Name = OTHER_TOPIC, Description = @"Tools in no other topic", Tools = unassigned });
    }

    /// <summary>
    /// What skyline_help returns without a topic: each topic with its tool names.
    /// </summary>
    public string DescribeTopics()
    {
        var text = new StringBuilder();
        text.AppendLine(@"Skyline tool topics. Call skyline_help with a topic (or a tool name) for the full descriptions " +
                        @"and parameters, then call the tool with skyline_call.");
        foreach (var topic in _topics)
            text.AppendLine($@"- {topic.Name}: {topic.Description}. Tools: {string.Join(@", ", topic.Tools)}");
        return text.ToString();
    }

    /// <summary>
    /// What skyline_help returns for a topic or a single tool name, or null when it is neither.
    /// </summary>
    public string DescribeTopic(string topicOrTool)
    {
        var topic = _topics.FirstOrDefault(t => string.Equals(t.Name, topicOrTool, StringComparison.OrdinalIgnoreCase));
        IEnumerable<string> toolNames;
        if (topic != null)
            toolNames = topic.Tools;
        else if (_toolsByName.ContainsKey(topicOrTool))
            toolNames = new[] { topicOrTool };
        else
            return null;

        var text = new StringBuilder();
        foreach (var name in toolNames)
        {
            var tool = _toolsByName[name];
            text.AppendLine($@"## {tool.Name}");
            text.AppendLine(tool.Description);
            text.AppendLine($@"Parameters (JSON schema): {tool.JsonSchema.GetRawText()}");
            text.AppendLine();
        }
        return text.ToString();
    }

    public IEnumerable<string> TopicNames
    {
        get { return _topics.Select(topic => topic.Name); }
    }

    public class TopicFile
    {
        public List<Topic> Topics { get; set; } = new List<Topic>();
    }

    public class Topic
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public List<string> Tools { get; set; } = new List<string>();
    }
}
