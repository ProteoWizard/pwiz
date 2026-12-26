# ProteoWizard.Skyline.JsonToolClient

A client for the JSON-RPC service of a running [Skyline](https://skyline.ms), for programs
that read and change the document open in Skyline. Skyline external tools (programs launched
from Skyline's Tools menu) use it, and so does Skyline's AI Connector.

Supports .NET Framework 4.7.2 and later (through .NET Standard 2.0) and .NET 10 on
every operating system Skyline runs on.

## Connecting from an external tool

Skyline tells a tool how to reach it through the `$(SkylineConnection)` macro in the arguments
of the tool's menu item in `tool-inf\tool.json`:

```json
{ "title": "My Tool", "command": "MyTool.exe", "arguments": "$(SkylineConnection)" }
```

`SkylineSession` finds it among the tool's arguments and connects for each call:

```csharp
using SkylineTool;

var skyline = SkylineSession.FromArguments(args);
string path = skyline.Call(client => client.GetDocumentPath());
var status = skyline.Call(client => client.GetDocumentStatus());
```

`IJsonToolService` lists every call. To run the tool outside Skyline while developing it, start
Skyline, choose Tools > AI Connector, and use `SkylineSession.FindRunning()`.

The ProteoWizard.Skyline.ToolBuild package builds the tool's zip from its project.

## Versions

A package has the version of the Skyline built from the same source. A Skyline older
than the package may not have every call in `IJsonToolService`. A tool that needs a call
added in a given Skyline says so with `minSkylineVersion` in its `tool-inf\tool.json`, and an
older Skyline then refuses to install it.
