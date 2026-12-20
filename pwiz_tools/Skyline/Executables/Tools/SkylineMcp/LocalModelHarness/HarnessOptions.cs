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

namespace LocalModelHarness;

/// <summary>
/// The command line. Every option has a default, so a bare --prompt is a complete run.
/// </summary>
public class HarnessOptions
{
    public const string USAGE =
        @"LocalModelHarness - drive the Skyline MCP server with a model served by Ollama

Usage:
  LocalModelHarness --prompt <text> [options]
  LocalModelHarness --tasks <file.json> [options]
  LocalModelHarness --list-tools [options]

Options:
  --model <name>        Ollama model (default qwen3.8:27b)
  --ollama <url>        Ollama server (default http://localhost:11434)
  --num-ctx <tokens>    Context length sent with every request (default 32768)
  --think / --no-think  Turn the model's thinking on or off (default: the model's own)
  --max-turns <n>       Model turns per task before giving up (default 20)
  --tools <a,b,...>     Offer only these tools (default: every tool the server lists)
  --tools-file <path>   The same, one tool name per line
  --compact             Also offer skyline_help and skyline_call, which reach every
                        server tool, grouped by the topics in --topics-file
  --topics-file <path>  Topics for --compact (default Tasks\tool-topics.json)
  --orient              Describe Skyline's state in the system prompt after setup
  --repeat <n>          Run every task n times and report pass rates (default 1)
  --label <text>        Added to the run folder name, to tell conditions apart
  --server <path>       SkylineMcpServer.exe (default %USERPROFILE%\.skyline-mcp\server)
  --system <text>       System prompt; overrides the task file's
  --var NAME=VALUE      Replace $(NAME) in the task file (repeatable)
  --log-dir <dir>       Where each run's folder is created (default .\harness-runs)
  --quiet               Print only the summary
  --list-tools          Print each tool's definition size, and the measured prompt
                        tokens of the offered set, then exit
";

    public string Model { get; set; } = @"qwen3.8:27b";
    public string OllamaUrl { get; set; } = @"http://localhost:11434";
    public int ContextLength { get; set; } = 32768;
    public bool? Think { get; set; }
    public int MaxTurns { get; set; } = 20;
    public List<string> Tools { get; set; }
    public string ServerPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".skyline-mcp", @"server", @"SkylineMcpServer.exe");
    public string SystemPrompt { get; set; }
    public string Prompt { get; set; }
    public string TasksFile { get; set; }
    public string LogDir { get; set; } = @"harness-runs";

    /// <summary>
    /// Values for $(NAME) in a task file, so the file need not hold paths on one computer.
    /// </summary>
    public Dictionary<string, string> Variables { get; } = new Dictionary<string, string>();
    public bool Quiet { get; set; }
    public bool ListTools { get; set; }
    public bool Compact { get; set; }
    public string TopicsFile { get; set; } = Path.Combine(AppContext.BaseDirectory, @"Tasks", @"tool-topics.json");
    public bool Orient { get; set; }
    public int Repeat { get; set; } = 1;
    public string Label { get; set; }

    /// <summary>
    /// Parses the command line. Throws <see cref="ArgumentException"/> with a message for
    /// the user when it is not valid.
    /// </summary>
    public static HarnessOptions Parse(IList<string> args)
    {
        var options = new HarnessOptions();
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case @"--model":
                    options.Model = Value(args, ref i);
                    break;
                case @"--ollama":
                    options.OllamaUrl = Value(args, ref i);
                    break;
                case @"--num-ctx":
                    options.ContextLength = IntValue(args, ref i);
                    break;
                case @"--think":
                    options.Think = true;
                    break;
                case @"--no-think":
                    options.Think = false;
                    break;
                case @"--max-turns":
                    options.MaxTurns = IntValue(args, ref i);
                    break;
                case @"--tools":
                    options.Tools = SplitNames(Value(args, ref i).Split(','));
                    break;
                case @"--tools-file":
                    options.Tools = SplitNames(File.ReadAllLines(Value(args, ref i)));
                    break;
                case @"--server":
                    options.ServerPath = Value(args, ref i);
                    break;
                case @"--system":
                    options.SystemPrompt = Value(args, ref i);
                    break;
                case @"--prompt":
                    options.Prompt = Value(args, ref i);
                    break;
                case @"--tasks":
                    options.TasksFile = Value(args, ref i);
                    break;
                case @"--var":
                    AddVariable(options.Variables, Value(args, ref i));
                    break;
                case @"--log-dir":
                    options.LogDir = Value(args, ref i);
                    break;
                case @"--quiet":
                    options.Quiet = true;
                    break;
                case @"--list-tools":
                    options.ListTools = true;
                    break;
                case @"--compact":
                    options.Compact = true;
                    break;
                case @"--topics-file":
                    options.TopicsFile = Value(args, ref i);
                    break;
                case @"--orient":
                    options.Orient = true;
                    break;
                case @"--repeat":
                    options.Repeat = IntValue(args, ref i);
                    break;
                case @"--label":
                    options.Label = Value(args, ref i);
                    break;
                default:
                    throw new ArgumentException($@"Unknown option '{arg}'.");
            }
        }
        if (!options.ListTools && (options.Prompt == null) == (options.TasksFile == null))
            throw new ArgumentException(@"Give exactly one of --prompt and --tasks.");
        return options;
    }

    private static string Value(IList<string> args, ref int i)
    {
        if (i + 1 >= args.Count)
            throw new ArgumentException($@"{args[i]} needs a value.");
        return args[++i];
    }

    private static int IntValue(IList<string> args, ref int i)
    {
        string name = args[i];
        string value = Value(args, ref i);
        if (!int.TryParse(value, out int result) || result <= 0)
            throw new ArgumentException($@"{name} needs a positive whole number, not '{value}'.");
        return result;
    }

    private static void AddVariable(IDictionary<string, string> variables, string assignment)
    {
        int equals = assignment.IndexOf('=');
        if (equals <= 0)
            throw new ArgumentException($@"--var needs NAME=VALUE, not '{assignment}'.");
        variables[assignment.Substring(0, equals)] = assignment.Substring(equals + 1);
    }

    private static List<string> SplitNames(IEnumerable<string> names)
    {
        // Lines starting with # are comments, so a tool list file can say why each tool is in it.
        return names.Select(name => name.Trim())
            .Where(name => name.Length > 0 && !name.StartsWith(@"#"))
            .ToList();
    }
}
