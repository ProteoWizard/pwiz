# LocalModelHarness

Drives the Skyline MCP server with an open-weight model served by [Ollama](https://ollama.com),
to measure how well local models use the Skyline tools and whether changes to the server help.
It does what an MCP chat app does: starts `SkylineMcpServer.exe` over stdio, sends the model the
tool definitions with every request, runs the tool calls the model makes and returns the results,
until the model answers without calling a tool.

A developer tool: not part of the AI Connector ZIP and not built by `Build-Skyline.ps1`.

## Before running

- Ollama running with the model pulled (`ollama pull qwen3.8:27b`).
- Skyline running with **Tools > AI Connector** connected, as for any MCP client. The server
  starts without one, so `--list-tools` works with no Skyline.
- By default the harness starts the server the AI Connector installed, in
  `%USERPROFILE%\.skyline-mcp\server`. Use `--server` for one built from this checkout.

## Examples

```
LocalModelHarness --list-tools
LocalModelHarness --list-tools --tools-file Tasks\core-tools.txt
LocalModelHarness --prompt "How many replicates does the document have?" --log-dir D:\test\openweights-runs
LocalModelHarness --tasks Tasks\my-tasks.json --tools-file Tasks\core-tools.txt --log-dir D:\test\openweights-runs
```

To compare tool designs, give the same tasks several times under each:

```
LocalModelHarness --tasks Tasks\rat-plasma.json --var DATA=<folder> --repeat 3 --label full
LocalModelHarness --tasks Tasks\rat-plasma.json --var DATA=<folder> --repeat 3 --tools-file Tasks\core-tools.txt --label core
LocalModelHarness --tasks Tasks\rat-plasma.json --var DATA=<folder> --repeat 3 --tools-file Tasks\core-tools.txt --compact --label compact
LocalModelHarness --tasks Tasks\rat-plasma.json --var DATA=<folder> --repeat 3 --tools-file Tasks\core-tools.txt --compact --orient --label compact-orient
```

- `--compact` adds `skyline_help` and `skyline_call` to the offered tools. `skyline_help` lists
  the topics in `Tasks\tool-topics.json` (a tool no topic names falls under "other") and, for a
  topic or tool name, returns the full descriptions and parameters; `skyline_call` runs any
  server tool by name. The model can then reach every tool while being sent only a few.
- `--orient` appends a description of Skyline's state to the system prompt after each task's
  setup: the document status, any open dialog, and typical next steps for a document in that
  state. The harness builds it from existing tools to measure whether it helps; in a real
  implementation Skyline would produce it.
- `--repeat` runs every task several times and prints a pass rate per task. The model is not
  deterministic, so one attempt per task cannot tell a real difference from luck.

`--list-tools` prints each tool definition's size and measures what the offered set costs in
prompt tokens with the chosen model. Ollama silently drops the oldest text from a prompt longer
than `num_ctx`, so the harness always sends `--num-ctx` (default 32768) and fails any task whose
prompt reached it.

## Task files

```json
{
  "systemPrompt": "optional; replaces the default",
  "tasks": [
    {
      "name": "replicate-count",
      "prompt": "How many replicates does the document have?",
      "setup": [ { "tool": "skyline_run_command", "arguments": { "args": "..." } } ],
      "answerContains": [ "3" ],
      "checks": [ { "tool": "skyline_get_document_status", "arguments": {}, "contains": "Replicates: 3" } ]
    }
  ]
}
```

`setup` and `checks` are tool calls the harness makes itself, before and after the model works.
A check passes when its result contains `contains` (ignoring case), so a task is scored on the
state it left in Skyline, not only on what the model said.

## Output

Each run makes a folder `<log-dir>\<yyyyMMdd-HHmmss>-<model>` with:

- `run.json` - the options and system prompt
- `tools.json` - the tool definitions exactly as the model saw them
- `NN-<task>.jsonl` - the transcript: every model turn with token counts and timings (and the
  model's thinking, when on), every tool call with its full result, the setup and check calls
- `summary.tsv` - one row per task: passed, turns, tool calls, tool errors, calls to tools that
  do not exist, largest prompt, time
