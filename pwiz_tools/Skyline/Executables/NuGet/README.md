# NuGet packages for Skyline external tools

Each folder here is a package project. It imports `ProteoWizardNuGet.props`, which gives it
the package metadata and the version of the Skyline built from the same commit. Building
Skyline (`build.bat`, `Build-Skyline.ps1`) builds them, and each build leaves exactly one
`.nupkg` and `.snupkg` per package in `pwiz_tools\Skyline\bin\nuget`.

| Package | Project |
|---|---|
| ProteoWizard.Skyline.JsonToolClient | `SkylineJsonToolClient` |

Package IDs start with `ProteoWizard.`: nuget.org reserves the `Skyline.` prefix for Skyline
Communications.

## Publishing

Packages go to the NuGet test server, int.nugettest.org, until the first release to
nuget.org. Make an API key on int.nugettest.org, put it in an environment variable, and push
from `pwiz_tools\Skyline`:

```
dotnet nuget push bin\nuget\ProteoWizard.Skyline.JsonToolClient.*.nupkg --source https://apiint.nugettest.org/v3/index.json --api-key %NUGET_TEST_API_KEY%
```

The `.snupkg` beside it is pushed with it. A server refuses a version it already has, and the
version changes only with the date of the commit, so a second push from the same day needs
`-p:SkylineNumericVersion=...` on the build.

A tool restores from the test server with a `nuget.config` beside its solution:

```xml
<configuration>
  <packageSources>
    <add key="nugettest" value="https://apiint.nugettest.org/v3/index.json" />
  </packageSources>
</configuration>
```
