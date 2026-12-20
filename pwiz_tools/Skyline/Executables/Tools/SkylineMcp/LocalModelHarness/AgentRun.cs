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
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;

namespace LocalModelHarness;

/// <summary>
/// Runs one task: the chat loop between the model and the MCP server, then the task's checks.
/// </summary>
public class AgentRun
{
    // Ollama drops the oldest text when the prompt exceeds num_ctx. A prompt this close to the
    // limit has probably lost some, and the model's behavior after that cannot be trusted.
    private const double CONTEXT_FULL_FRACTION = 0.95;

    private readonly OllamaClient _ollama;
    private readonly ToolRouter _router;
    private readonly TranscriptWriter _transcript;

    public AgentRun(OllamaClient ollama, ToolRouter router, TranscriptWriter transcript)
    {
        _ollama = ollama;
        _router = router;
        _transcript = transcript;
    }

    public string SystemPrompt { get; set; }
    public int MaxTurns { get; set; } = 20;

    /// <summary>
    /// When set, describes Skyline's state after the task's setup, appended to the system prompt.
    /// </summary>
    public Orientation Orientation { get; set; }

    /// <summary>
    /// Echo each turn to the console as it happens.
    /// </summary>
    public bool Verbose { get; set; } = true;

    public TaskOutcome Run(HarnessTask task, int attempt)
    {
        var outcome = new TaskOutcome { TaskName = task.Name, Attempt = attempt };
        var stopwatch = Stopwatch.StartNew();

        foreach (var step in task.Setup)
        {
            var setupResult = _router.Host.CallTool(step.Tool, step.Arguments);
            _transcript.WriteSetup(step, setupResult);
            if (setupResult.IsError)
            {
                outcome.Failures.Add($@"Setup step {step.Tool} failed: {setupResult.Text}");
                return outcome;
            }
        }

        string systemPrompt = SystemPrompt ?? string.Empty;
        if (Orientation != null)
        {
            string orientation = Orientation.Build();
            _transcript.WriteOrientation(orientation);
            systemPrompt = (systemPrompt + Environment.NewLine + Environment.NewLine + orientation).Trim();
        }
        var messages = new JsonArray();
        if (systemPrompt.Length > 0)
            messages.Add(new JsonObject { [@"role"] = @"system", [@"content"] = systemPrompt });
        messages.Add(new JsonObject { [@"role"] = @"user", [@"content"] = task.Prompt });
        _transcript.WriteUser(task.Prompt);
        WriteConsole($@"> {task.Prompt}");

        for (int turn = 1; turn <= MaxTurns; turn++)
        {
            ChatResponse response;
            try
            {
                response = _ollama.Chat(messages, _router.OllamaTools);
            }
            catch (Exception e)
            {
                // Ollama fails a request outright when truncating it to num_ctx removed every user
                // message ("no user query found in messages"); a long tool result is the usual cause.
                outcome.Failures.Add($@"The model request on turn {turn} failed: {e.Message}");
                _transcript.WriteError(turn, e.Message);
                WriteConsole($@"  [turn {turn}: request failed: {e.Message}]");
                break;
            }
            outcome.Turns = turn;
            outcome.RecordResponse(response);
            if (response.PromptTokens >= _ollama.ContextLength * CONTEXT_FULL_FRACTION)
                outcome.ContextOverflow = true;
            _transcript.WriteAssistant(turn, response);
            WriteConsole($@"  [turn {turn}: {response.PromptTokens} prompt tokens, {response.OutputTokens} out, {response.TotalSeconds:F1}s]");

            messages.Add(response.ToHistoryMessage());
            if (response.ToolCalls.Count == 0)
            {
                outcome.FinalAnswer = response.Content;
                WriteConsole(response.Content);
                break;
            }
            foreach (var call in response.ToolCalls)
                messages.Add(ExecuteToolCall(call, outcome));
        }

        if (outcome.FinalAnswer != null)
            CheckAnswer(task, outcome);
        else if (outcome.Failures.Count == 0)
            outcome.Failures.Add($@"No final answer after {MaxTurns} turns.");
        RunChecks(task, outcome);
        outcome.Seconds = stopwatch.Elapsed.TotalSeconds;
        return outcome;
    }

    private JsonObject ExecuteToolCall(ToolCall call, TaskOutcome outcome)
    {
        outcome.ToolCalls++;
        var result = _router.Call(call);
        if (result.IsUnknownTool)
            outcome.UnknownToolCalls++;
        if (result.IsError)
            outcome.ToolErrors++;
        _transcript.WriteToolResult(call, result);
        WriteConsole($@"  {call.Name}({call.RawArguments}) -> {Abbreviate(result.Text)}{(result.IsError ? @" [ERROR]" : string.Empty)}");

        var message = new JsonObject
        {
            [@"role"] = @"tool",
            [@"tool_name"] = call.Name,
            [@"content"] = result.Text
        };
        if (result.Images.Count > 0)
            message[@"images"] = new JsonArray(result.Images.Select(image => (JsonNode)image).ToArray());
        return message;
    }

    private static void CheckAnswer(HarnessTask task, TaskOutcome outcome)
    {
        foreach (var expected in task.AnswerContains)
        {
            if (outcome.FinalAnswer.IndexOf(expected, StringComparison.OrdinalIgnoreCase) < 0)
                outcome.Failures.Add($@"The answer does not contain '{expected}'.");
        }
    }

    private void RunChecks(HarnessTask task, TaskOutcome outcome)
    {
        foreach (var check in task.Checks)
        {
            var result = _router.Host.CallTool(check.Tool, check.Arguments);
            _transcript.WriteCheck(check, result);
            if (result.IsError)
            {
                outcome.Failures.Add($@"Check {check.Tool} failed: {result.Text}");
            }
            else if (check.Contains != null &&
                     result.Text.IndexOf(check.Contains, StringComparison.OrdinalIgnoreCase) < 0)
            {
                outcome.Failures.Add($@"Check {check.Tool} result does not contain '{check.Contains}'.");
            }
        }
    }

    private void WriteConsole(string text)
    {
        if (Verbose)
            Console.WriteLine(text);
    }

    private static string Abbreviate(string text)
    {
        const int maxLength = 200;
        string oneLine = text.Replace("\r", string.Empty).Replace('\n', ' ');
        return oneLine.Length <= maxLength ? oneLine : oneLine.Substring(0, maxLength) + @"...";
    }
}

/// <summary>
/// How a task went: whether it passed and the measurements the summary reports.
/// </summary>
public class TaskOutcome
{
    public string TaskName { get; set; }
    public int Attempt { get; set; }
    public int Turns { get; set; }
    public int ToolCalls { get; set; }
    public int ToolErrors { get; set; }
    public int UnknownToolCalls { get; set; }
    public int MaxPromptTokens { get; private set; }
    public int TotalOutputTokens { get; private set; }
    public double ModelSeconds { get; private set; }
    public double Seconds { get; set; }
    public bool ContextOverflow { get; set; }
    public string FinalAnswer { get; set; }
    public List<string> Failures { get; } = new List<string>();

    public bool Passed
    {
        get { return Failures.Count == 0 && !ContextOverflow; }
    }

    public void RecordResponse(ChatResponse response)
    {
        MaxPromptTokens = Math.Max(MaxPromptTokens, response.PromptTokens);
        TotalOutputTokens += response.OutputTokens;
        ModelSeconds += response.TotalSeconds;
    }
}
