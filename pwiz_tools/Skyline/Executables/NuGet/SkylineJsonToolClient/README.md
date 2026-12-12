# ProteoWizard.Skyline.JsonToolClient

A client for the JSON-RPC service of a running [Skyline](https://skyline.ms), for programs
that read and change the document open in Skyline. Skyline external tools (programs launched
from Skyline's Tools menu) use it.

Supports .NET Framework 4.7.2 and later (through .NET Standard 2.0) and .NET 10 on Windows.

## Connecting from an external tool

Skyline passes its connection name to a tool through the `$(SkylineConnection)` macro in the
tool's `tool-inf\*.properties` file:

```
Title = My Tool
Command = $(ToolDir)\MyTool.exe
Arguments = --connection_name $(SkylineConnection)
```

The tool turns the name into a pipe name and connects:

```csharp
using SkylineTool;

string pipeName = JsonToolConstants.GetJsonPipeName(connectionName);
using (var client = SkylineJsonToolClient.Connect(pipeName))
{
    string path = client.GetDocumentPath();
    var status = client.GetDocumentStatus();
}
```

`IJsonToolService` lists every call.

## Versions

A package has the version of the Skyline built from the same source. A Skyline older
than the package may not have every call in `IJsonToolService`. A tool that needs a call
added in a given Skyline says so with `minSkylineVersion` in its `tool-inf\tool.json`, and an
older Skyline then refuses to install it.
