# ProteoWizard.Skyline.ToolBuild

Builds a [Skyline](https://skyline.ms) external tool, a program on Skyline's Tools menu, from
its .NET project. Reference it from the project of the program Skyline runs:

```xml
<PackageReference Include="ProteoWizard.Skyline.ToolBuild" Version="26.1.2.345" />
```

Describe the tool in `tool-inf\tool.json` in the project folder, and put its logo (one `.png`,
`.jpg` or `.gif`) and any report definitions (`.skyr`) beside it:

```json
{
  "identifier": "URN:LSID:example.org:MyTool",
  "name": "My Tool",
  "description": "What the tool does.",
  "author": "Your Name",
  "menuItems": [
    { "title": "My Tool", "command": "MyTool.exe", "arguments": "$(SkylineConnection)" }
  ]
}
```

A menu item's `command` is relative to the root of the tool zip. `$(SkylineConnection)` lets
the tool call back into Skyline with `SkylineSession.FromArguments(args)` from the
ProteoWizard.Skyline.JsonToolClient package.

## What it does

On build, `tool-inf` goes into the output folder, and:

* `tool.json` gets the project's `Version` when it has no `"version"`, and the version of the
  ProteoWizard.Skyline.JsonToolClient package as its `"minSkylineVersion"` when it has none,
  since a Skyline older than the client may not have the calls the tool makes;
* an `info.properties` is written from it, for the Tool Store on skyline.ms;
* the build fails on a `tool.json` without an identifier, name, version or menu item command,
  on more than one image in `tool-inf`, and on a `minSkylineVersion` older than the client.

On `dotnet publish`, the publish folder becomes the tool zip, `<AssemblyName>.zip` beside the
publish folder, after a check that every menu item's command is in it. Install the zip with
Skyline's Tools > Tool Store > Install from File.

## Settings

| Property | Default |
|---|---|
| `SkylineToolInfDir` | `tool-inf\` in the project folder |
| `SkylineToolZip` | `true`: publishing makes the zip |
| `SkylineToolZipPath` | `<AssemblyName>.zip` beside the publish folder |
