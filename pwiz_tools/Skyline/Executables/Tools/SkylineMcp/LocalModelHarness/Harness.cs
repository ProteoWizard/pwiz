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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;

namespace LocalModelHarness;

/// <summary>
/// One invocation of the harness: starts the MCP server, chooses the tools to offer, runs the
/// tasks and writes the run folder (tools.json, a transcript per task, summary.tsv).
/// </summary>
public class Harness
{
    public const string DEFAULT_SYSTEM_PROMPT =
        @"You operate Skyline, an application for targeted mass spectrometry, through the tools provided. " +
        @"Use the tools to learn about the open document and to change it; never guess a value a tool can read. " +
        @"When the request is done, reply to the user with a short answer.";

    private readonly HarnessOptions _options;

    public Harness(HarnessOptions options)
    {
        _options = options;
    }

    public void Run()
    {
        using var host = new McpToolHost(_options.ServerPath, new List<string>());
        var offeredTools = SelectTools(host);
        var topics = _options.Compact ? new ToolTopics(_options.TopicsFile, host.AllTools) : null;
        var router = new ToolRouter(host, offeredTools, topics);
        var tools = router.OllamaTools;
        using var ollama = new OllamaClient(_options.OllamaUrl)
        {
            Model = _options.Model,
            ContextLength = _options.ContextLength,
            Think = _options.Think
        };

        if (_options.ListTools)
        {
            ListTools(ollama, offeredTools, tools);
            return;
        }

        var taskFile = _options.TasksFile != null
            ? TaskFile.Load(_options.TasksFile, _options.Variables)
            : new TaskFile { Tasks = { new HarnessTask { Name = @"prompt", Prompt = _options.Prompt } } };
        string systemPrompt = _options.SystemPrompt ?? taskFile.SystemPrompt ?? DEFAULT_SYSTEM_PROMPT;

        string runDir = CreateRunDirectory();
        File.WriteAllText(Path.Combine(runDir, @"tools.json"), tools.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        WriteRunInfo(runDir, systemPrompt, tools.Count);
        Console.WriteLine($@"Model {_options.Model}, {tools.Count} tools offered ({host.AllTools.Count} on the server)" +
                          $@"{(router.IsCompact ? @", compact" : string.Empty)}{(_options.Orient ? @", orientation" : string.Empty)}, " +
                          $@"num_ctx {_options.ContextLength}, {_options.Repeat} attempt(s) per task");
        Console.WriteLine($@"Run folder: {runDir}");

        var orientation = _options.Orient ? new Orientation(host) { MentionTopics = router.IsCompact } : null;
        var outcomes = new List<TaskOutcome>();
        for (int i = 0; i < taskFile.Tasks.Count; i++)
        {
            var task = taskFile.Tasks[i];
            for (int attempt = 1; attempt <= _options.Repeat; attempt++)
            {
                string transcriptPath = Path.Combine(runDir, $@"{i + 1:D2}-{SafeFileName(task.Name)}-{attempt}.jsonl");
                using var transcript = new TranscriptWriter(transcriptPath);
                var agent = new AgentRun(ollama, router, transcript)
                {
                    SystemPrompt = systemPrompt,
                    MaxTurns = _options.MaxTurns,
                    Verbose = !_options.Quiet,
                    Orientation = orientation
                };
                Console.WriteLine();
                Console.WriteLine($@"=== {task.Name} ({attempt}/{_options.Repeat}) ===");
                var outcome = agent.Run(task, attempt);
                outcomes.Add(outcome);
                Console.WriteLine(DescribeOutcome(outcome));
            }
        }

        string summaryPath = Path.Combine(runDir, @"summary.tsv");
        WriteSummary(summaryPath, outcomes);
        Console.WriteLine();
        foreach (var group in outcomes.GroupBy(o => o.TaskName))
        {
            Console.WriteLine($@"{group.Count(o => o.Passed)}/{group.Count()}  {group.Key}  " +
                              $@"(mean {group.Average(o => o.Turns):F1} turns, {group.Average(o => o.Seconds):F1}s)");
        }
        Console.WriteLine($@"Passed {outcomes.Count(o => o.Passed)} of {outcomes.Count}. Summary: {summaryPath}");
    }

    private IList<McpClientTool> SelectTools(McpToolHost host)
    {
        if (_options.Tools == null)
            return host.AllTools;
        var unknown = _options.Tools.Where(name => !host.HasTool(name)).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException($@"The server has no tool named {string.Join(@", ", unknown)}. " +
                                        @"Run with --list-tools to see the names.");
        }
        var wanted = _options.Tools.ToHashSet();
        return host.AllTools.Where(tool => wanted.Contains(tool.Name)).ToList();
    }

    private void ListTools(OllamaClient ollama, IList<McpClientTool> offeredTools, JsonArray tools)
    {
        var sizes = offeredTools
            .Select(tool => (tool.Name, Size: McpToolHost.ToOllamaTool(tool).ToJsonString().Length))
            .OrderByDescending(entry => entry.Size)
            .ToList();
        foreach (var (name, size) in sizes)
            Console.WriteLine($@"{size,7}  {name}");
        Console.WriteLine($@"{sizes.Sum(entry => entry.Size),7}  characters in {sizes.Count} tool definitions");

        // The real cost is what the model's tokenizer and chat template make of the definitions,
        // so measure it: the same one-word prompt with and without the tools.
        ollama.MaxOutputTokens = 1;
        var messages = new JsonArray(new JsonObject { [@"role"] = @"user", [@"content"] = @"Hello" });
        int withTools = ollama.Chat(messages, tools).PromptTokens;
        int withoutTools = ollama.Chat(messages, null).PromptTokens;
        Console.WriteLine($@"{withTools - withoutTools,7}  prompt tokens for the tools with {_options.Model} " +
                          $@"({100.0 * (withTools - withoutTools) / _options.ContextLength:F0}% of num_ctx {_options.ContextLength})");
    }

    private string CreateRunDirectory()
    {
        string stamp = DateTime.Now.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string name = $@"{stamp}-{SafeFileName(_options.Model)}";
        if (!string.IsNullOrEmpty(_options.Label))
            name += @"-" + SafeFileName(_options.Label);
        string runDir = Path.Combine(Path.GetFullPath(_options.LogDir), name);
        Directory.CreateDirectory(runDir);
        return runDir;
    }

    private void WriteRunInfo(string runDir, string systemPrompt, int toolCount)
    {
        var info = new JsonObject
        {
            [@"model"] = _options.Model,
            [@"ollama"] = _options.OllamaUrl,
            [@"numCtx"] = _options.ContextLength,
            [@"think"] = _options.Think,
            [@"maxTurns"] = _options.MaxTurns,
            [@"server"] = _options.ServerPath,
            [@"tasks"] = _options.TasksFile,
            [@"toolCount"] = toolCount,
            [@"compact"] = _options.Compact,
            [@"orient"] = _options.Orient,
            [@"repeat"] = _options.Repeat,
            [@"label"] = _options.Label,
            [@"systemPrompt"] = systemPrompt
        };
        File.WriteAllText(Path.Combine(runDir, @"run.json"), info.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string DescribeOutcome(TaskOutcome outcome)
    {
        var text = new StringBuilder();
        text.Append(outcome.Passed ? @"PASS" : @"FAIL");
        text.Append($@"  {outcome.Turns} turns, {outcome.ToolCalls} tool calls ({outcome.ToolErrors} errors, " +
                    $@"{outcome.UnknownToolCalls} unknown), max prompt {outcome.MaxPromptTokens} tokens, {outcome.Seconds:F1}s");
        if (outcome.ContextOverflow)
            text.AppendLine().Append(@"  The prompt reached num_ctx; Ollama may have dropped the start of the conversation.");
        foreach (var failure in outcome.Failures)
            text.AppendLine().Append(@"  ").Append(failure);
        return text.ToString();
    }

    private static void WriteSummary(string path, IList<TaskOutcome> outcomes)
    {
        var lines = new List<string>
        {
            string.Join("\t", @"Task", @"Attempt", @"Passed", @"Turns", @"ToolCalls", @"ToolErrors", @"UnknownTools",
                @"MaxPromptTokens", @"OutputTokens", @"ModelSeconds", @"Seconds", @"ContextOverflow", @"Failures")
        };
        foreach (var outcome in outcomes)
        {
            lines.Add(string.Join("\t", outcome.TaskName, outcome.Attempt, outcome.Passed, outcome.Turns, outcome.ToolCalls,
                outcome.ToolErrors, outcome.UnknownToolCalls, outcome.MaxPromptTokens, outcome.TotalOutputTokens,
                outcome.ModelSeconds.ToString(@"F1", CultureInfo.InvariantCulture),
                outcome.Seconds.ToString(@"F1", CultureInfo.InvariantCulture),
                outcome.ContextOverflow, string.Join(@" | ", outcome.Failures).Replace('\t', ' ')));
        }
        File.WriteAllLines(path, lines);
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { ':' }).ToHashSet();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
