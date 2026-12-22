# Installer NOTES

Design notes for `scripts/installer/`. Aimed at future maintainers who need to
understand *why* the installer looks the way it does - the surface-level "how"
lives in `Setup.iss` + `build.ps1`'s comments.

## Goals (in priority order)

1. **One downloadable EXE** that a non-technical user can double-click and end up
   with `MSConvertGUI` on their Start Menu. No prerequisite hunt, no
   "next-next-next" prompts where they have to read terms.
2. **Per-user OR per-machine** install at the user's choice, surfaced at install
   time with no separate downloads.
3. **Standard uninstall path** (Programs and Features) that cleanly removes
   *everything* this installer added.
4. **CI-buildable** from `dotnet`/`pwsh`-only tooling - no SDKs that require a
   commercial license or a special build environment.
5. **End-to-end testable** - a real install on a TC agent, smoke a vendor file
   through `msconvert-sharp`, real uninstall, assert clean state.

The legacy cpp pwiz installer has historically used WiX (for the MSI) plus Burn
(for the bundle + prereqs). pwiz-sharp started there and moved off - see below.

## Why Inno Setup, not WiX

The trajectory was **WiX 5 → WiX 4.0.5 → Inno**. Three pain points stacked up.

### 1. WiX 5 introduced an "Open Source Maintenance Fee" (OSMF)

In late 2024 the WiX project moved to a model where commercial use of v5+
requires a paid maintenance subscription. The licensing language is broad enough
that "we ship pwiz-sharp installers built by WiX 5" is plausibly in scope, and
keeping that question continuously answered (legal review, license tracking,
renewals) is overhead a long-lived open-source project doesn't want.

We tried sidestepping by **pinning to WiX 4.0.5** (MIT-licensed, OSMF-free) -
that's what `33ddbce2a3` did. But "v4 might change its terms too" remained a
plausible future-state concern, and pinning to a release of an MSI toolkit
nobody upstream is actively maintaining isn't a stable position.

**Inno Setup has never adopted any licensing scheme that's recurring or
ambiguous about commercial use.** Its license has been static since the early
2000s. That's the cleanest answer to the licensing question.

### 2. Burn's per-machine cache complicated the build

Microsoft's "Burn" bundler is the standard way to wrap an MSI + prereq installer
(like the .NET runtime EXE) into a single user-facing `.exe`. Burn requires a
**per-machine cache directory** under `ProgramData\Package Cache\{guid}\` where
it persists the MSI + the bundle for later modify/repair/uninstall operations.

That constraint forces two MSIs:

- `ProteoWizard-Sharp.msi` - per-user payload (installs under `%LocalAppData%`)
- `ProteoWizard-Sharp-perMachine.msi` - per-machine payload (installs under
  `%ProgramFiles%`)

Inside the Burn bundle, the chain picks which MSI runs based on the install
scope the user requested. So you end up building three artifacts: two MSIs +
the bundle. The bundle's per-machine cache itself always lives at the
per-machine path even for "for me" installs - which means Burn-bundled "for
me" installs trigger UAC purely for the cache write, not for any actual
payload deployment. That's a confusing UX wart.

Inno handles install scope at install-time via `PrivilegesRequired=lowest` +
`PrivilegesRequiredOverridesAllowed=dialog`. **One Setup.exe, one payload,
one MSBuild-style staging tree.** UAC fires only when the user picks "for
everyone". The .NET runtime is not installed at all: `ProteoWizard-Setup` carries
it as files beside the programs (see "The .NET runtime travels with the
programs" below).

### 3. WiX's prerequisite-detection language was fiddly

Detecting "is .NET 8 Desktop Runtime installed?" in WiX involves:

- A `bal:Condition` or `WixDependencyExt` reference
- An `<MsiPackage Vital="no">` for the bundled runtime EXE so its non-zero
  return code (e.g. "already installed") doesn't abort the whole bundle
- A `DetectCondition` expression that reads either a registry key or a file
  path via WiX's variable expansion language

Inno's equivalent is **25 lines of Pascal** in `[Code]` that walks
`C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\8.*\` and reports
whether the runtime is present. The filesystem layout is the same shape across
all .NET versions (it's what the `dotnet` host actually walks at startup), so
the check is authoritative regardless of how the runtime got installed
(`dotnet-install.ps1`, runtime installer EXE, MSI repackaged by an enterprise
deployment tool, etc.).

## What the current architecture looks like

```
scripts/installer/
├── Setup.iss              ← one Inno script; the source of truth
├── common/                ← pieces shared with the Osprey and Skyline installers
│   ├── DotNetDesktopRuntime.iss   the NoNetRuntime check for an installed runtime
│   ├── PrivateDotNetRuntime.ps1   makes a stage's executables look for a runtime
│   │                              beside them, and puts the pinned runtime there
│   ├── PrivateDotNetRuntime.iss   which {app}\dotnet is ours; refuses a folder
│   │                              with someone else's
│   ├── RewriteAppHost.proj        the step that rewrites one executable
│   └── InstallType.iss            standard vs version-specific install page
├── build.ps1              ← orchestrator: refresh pins → dotnet build →
│                            stage → private-runtime stage → 2× ISCC → write sidecar
│                            (the pin generator now lives in
│                            build/VendorPinsGenerator, a net8.0 tool so it
│                            also runs on Linux agents with no pwsh)
├── Ensure-InnoSetup.ps1   ← idempotent bootstrap of ISCC.exe; no-op if Inno
│                            Setup is already installed. Osprey's package.ps1
│                            and Skyline's Executables/Installer/build.ps1
│                            call it too
├── cache/                 ← the pinned .NET 10 runtime zips and apphost
│                            template (.gitignored); the Skyline installer
│                            build shares it
└── build/                 ← output artifacts (.gitignored):
    ├── ProteoWizard-Sharp-Setup-<ver>.exe              (~66 MB)
    ├── ProteoWizard-Sharp-NoNetRuntime-Setup-<ver>.exe (~10 MB)
    ├── installer-version.txt
    ├── stage/             ← filtered copy of the dotnet build output,
    │                        executables rewritten and signed
    └── stage-privateruntime/  ← stage/ plus dotnet\
```

### Shared with the Osprey and Skyline installers

`pwiz_tools/Osprey/Installer/Setup.iss` and
`pwiz_tools/Skyline/Executables/Installer/Setup.iss` are built the same way (a
`.ps1` stages a build output and runs ISCC) and `#include` the files under
`common/` rather than carrying their own copies:

- `DotNetDesktopRuntime.iss` - the runtime detection, the bundled-EXE `[Files]` +
  `[Run]` entries and the NoNetRuntime abort, parameterized by `DotNetMajor`.
  pwiz-sharp and Skyline (both framework-dependent) use it; Osprey ships
  self-contained and does not.
- `InstallType.iss` - the standard / version-specific wizard page and the
  `{code:...}` functions `AppId`, `DefaultDirName`-adjustment and
  `UninstallDisplayName` route through. pwiz-sharp and Osprey use it; Skyline
  does not (a Skyline channel always upgrades in place).
- `PrivateDotNetRuntime.iss` - `IsOurPrivateRuntime` for `[InstallDelete]`, and
  a `PrepareToInstall` that refuses a folder with someone else's `dotnet`
  directory in it. pwiz-sharp and Skyline use it.

Both attach their event handlers with Inno 6.1+ event attributes
(`<event('InitializeWizard')>` etc.), so an including script keeps its own
`InitializeWizard` / `NextButtonClick` / `ShouldSkipPage`; Inno calls all of
them. `InstallType.iss` opens with `[Code]` and a `(* *)` comment, so it can be
included from inside a `[Code]` section; `DotNetDesktopRuntime.iss` carries
`[Files]` and `[Run]` sections and must be included from a non-Code position,
after the product's `[Files]` and before its `[Run]` launch entries.

### Two installer variants from one source

`build.ps1` runs ISCC twice over the same script, each time with the stage that
matches the define:

- **Pass 1**: `/DPrivateRuntime` with `stage-privateruntime/` → `ProteoWizard-Setup`.
  The script includes no runtime prerequisite at all: the runtime is in the payload.
- **Pass 2**: `/DNoNetRuntime` with `stage/` → lightweight variant;
  `common/DotNetDesktopRuntime.iss`'s `InitializeSetup` handler aborts with a
  download-link dialog if the runtime is missing.

`Setup.iss` refuses to compile with neither define, because it cannot tell which
stage it was given.

### The .NET runtime travels with the programs

Windows includes .NET Framework but no modern .NET, so almost no user has the
.NET 10 runtime. The first Inno installers embedded Microsoft's runtime installer
and ran it when the runtime was missing. That installer is per-machine: it raised
UAC even for a "for me" install, a user without administrator rights could not
install ProteoWizard at all, and the step took minutes during which Setup showed
a full progress bar and did not respond.

`ProteoWizard-Setup` now carries the runtime as plain files in `{app}\dotnet`
(`common/PrivateDotNetRuntime.ps1`; the Skyline installer is moving to the
same arrangement). Installing only copies files. How it works, and what it costs:

- **The executables are written again, once.** A built executable looks for a
  machine-wide runtime, and the SDK writes one that looks beside itself
  (`AppHostDotNetSearch`) only when publishing. `Update-PrivateDotNetRuntimeAppHosts`
  rewrites each framework-dependent executable in the stage from the apphost
  template with the SDK's own `CreateAppHost` task (`common/RewriteAppHost.proj`),
  the one its publish target runs, to search `AppRelative;EnvironmentVariable;Global`:
  `{app}\dotnet` whenever it exists, ahead of `DOTNET_ROOT`, and otherwise where a
  built executable looks. So `stage-privateruntime/` is a copy of the stage plus
  the runtime folder (`Add-PrivateDotNetRuntime`), the executables are signed once
  and copied signed into it, and every installer ships the same signed files: four
  executable signatures, plus an uninstaller and a Setup.exe per installer (eight
  for the two default installers, ten with `-WithVendorSdks`).
- **The cost: a missing runtime folder no longer fails.** An executable in
  `ProteoWizard-Setup` whose `dotnet` folder is missing runs on the machine's .NET
  when there is one, instead of refusing to start. For a user that beats a dead
  program, but a packaging mistake stops announcing itself: it works on every
  build and test machine, which all have .NET, and fails only for a user without
  it, as "install .NET". Only an absent folder falls back. One that exists but is
  incomplete (no `host\fxr`, or no .NET 10 framework) is still the one the host
  uses, and the program fails to start even with .NET 10 installed.
- **And the NoNetRuntime installer uses a `dotnet` folder too.** Its executables
  are the same files, so one installed into a folder that already has a `dotnet`
  directory would run on that, not on the machine's .NET. Our installers leave
  none behind (`[InstallDelete]` below), and every variant refuses a folder that
  already has someone else's `dotnet` directory in it.
- **So the build proves it.** `build.ps1` runs the staged msconvert with the .NET
  host's trace on and fails unless it reports the app-relative runtime, which the
  host writes only when it took the runtime from the folder; Installer.Tests does
  the same for the installed one, and Skyline's `Test-Installer.ps1` for an
  installed SkylineCmd. Those checks are what stand between a packaging mistake
  and a silent fallback.

`[InstallDelete]` removes `{app}\dotnet` before the files are copied, so an
upgrade in place never leaves an older runtime version beside the new one. It
does so only when the folder holds the `private-runtime.txt` marker the build
puts there: an install can be pointed at any folder, and a `dotnet` directory
that is not ours must not be deleted. A `dotnet` directory without the marker
makes the install stop before copying anything (`PrepareToInstall` in
`common/PrivateDotNetRuntime.iss`): copying our runtime into it would add the
marker, and the next install would then delete the whole directory, someone
else's files included.

This is cheaper to maintain than two parallel `.iss` files (the bulk of the
script - install dirs, shortcuts, registry entries, AppId - is identical and
shouldn't drift between variants). The downside is the conditional preprocessor
syntax requires careful handling inside `[Code]` blocks (Inno's PascalScript
doesn't support `#ifdef`'d local `const` declarations; the runtime check inlines
its URL at the `ShellExec` site instead).

### Version stamping: 4.0.YYDOY-gitsha

`build.ps1` (and `build-linux.sh`) compute the version from:

- **`4.0`** - major version. The pwiz-sharp lineage is on 4.x; cpp pwiz stays
  on its existing 3.x series.
- **`YYDOY`** - 2-digit year + 3-digit day-of-year (e.g. `26140` = 2026-05-20)
  of `HEAD`'s committer date, the same date `build/PwizVersion.targets` uses
  for the assembly versions; today's UTC date only when git gives none. A
  rebuild of a commit, on any day, gets the same version, so a past commit can
  be rebuilt for the monthly release archive with its original version.
  Sortable, year-boundary-safe (the YY increments before DOY resets), and
  zero-padded so lexical sort matches chronological sort.
- **`gitsha`** - 7-char prefix of `HEAD`. Identifies the source commit at a
  glance; matches `git log --abbrev=7` output.

Examples: `4.0.26140-345eff6`, `4.0.26140-a80263e`.

The version threads through three places:

1. **`Setup.iss` `[Setup]` block** - `AppVersion={#MyAppVersion}` is what
   Programs and Features displays. A version-specific install also embeds it
   in the AppId (`{guid}_{version}`), directory and Start Menu group so it
   gets an uninstall slot of its own.
2. **Output filename suffix** - `ProteoWizard-Sharp-Setup-4.0.26140-gitsha.exe`
   so multiple builds can coexist in `installer/build/` without overwriting
   each other (release verification, cherry-pick smoke testing, local debug
   builds piled up while iterating).
3. **`installer-version.txt` sidecar** - `Installer.Tests` reads this to know
   what registry key to look under post-install. The test can't reliably
   parse it back from `Setup.iss` because the build-time `/DMyAppVersion=`
   override beats the in-file `#define` fallback.

`Setup.iss` keeps a `#ifndef MyAppVersion` fallback (`4.0.0-dev`) so direct
ISCC invocations outside `build.ps1` still produce a versioned installer for
local script debugging.

### Standard vs version-specific installs

Inno keys every install on `AppId`, and `Setup.iss` routes it through
`common/InstallType.iss`, which adds a wizard page after the license page:

- **Standard** (default): `AppId` is the bare GUID, the directory is
  `...\ProteoWizard-Sharp\`, the Start Menu group `ProteoWizard-Sharp`. One
  such install per install mode; a newer version upgrades it in place, which
  is what most users want.
- **Version-specific**: `AppId` is `{guid}_{version}`, the directory
  `...\ProteoWizard-Sharp {version}\`, the group `ProteoWizard-Sharp {version}`
  and any Desktop shortcut name carries the version too. Never touched by a
  later version; each one has its own Programs and Features entry and
  uninstalls separately. For pinning an exact build beside the current one.

Silent installs choose with `/INSTALLTYPE=versioned` (default `standard`).
Because `AppId` includes a `{code:...}` constant, Inno requires
`UsePreviousLanguage=no` and `UsePreviousPrivileges=no`, so the install-mode
dialog is asked on every run; and `DisableDirPage=no` so the include can decide
when to skip the directory page (a standard install over an existing one skips
it, a version-specific one never does - Setup looked the previous install up
under the standard AppId before the user chose).

`UsePreviousPrivileges=no` also means a silent run does not inherit the mode of
the install it is upgrading: a scripted upgrade of a per-machine install must
pass `/ALLUSERS` (and of a per-user one `/CURRENTUSER`), or Inno's silent
default - per-user - installs a second copy beside it. The same holds for the
Osprey and Skyline installers (Skyline keeps `=no` deliberately, to ask every
time; it warns interactively when the channel is already installed in the
other mode).

Shared resources (Windows Explorer right-click verbs) use **last-installed-wins**
semantics: each install overwrites the verb's command to point at its own EXEs;
uninstall *doesn't* remove the verb. This is the deliberate choice that the
"latest installed" pwiz-sharp is the one a user gets when they right-click a
.raw file. The trade-off: if the user uninstalls every install they have, the
verb is orphaned until they install something else.

## Alternatives considered and rejected

| | Why not |
|---|---|
| **WiX 5** | OSMF licensing overhead (see above). |
| **WiX 4** | MIT-licensed today, but pinning to a no-longer-actively-maintained release of a Microsoft installer toolkit is a fragile position. The dual-MSI Burn shape is also more complex than what the project needs. |
| **MSIX** | Single-package, modern Windows packaging - appealing on paper. But: per-machine install requires the package be signed by a code-signing cert chained to a Microsoft-trusted root (we don't have that), per-user install isolates the app into a sandbox that complicates the vendor-SDK-extraction-at-runtime flow that `Pwiz.Vendor.Common`'s `VendorSdkLoader` uses, and the registry-based Explorer verb integration is more constrained in MSIX. |
| **Squirrel.Windows / Velopack** | Auto-update friendly, used by VS Code and others. But: per-user-only by default (the `--allUsers` install path requires a separate flow), and the vendor SDK extraction story doesn't fit cleanly. |
| **dotnet tool install** | Works for `msconvert-sharp` (a CLI exe), but doesn't deploy MSConvertGUI / SeeMS (WinForms apps need a host install) and doesn't register Explorer verbs. We do already ship `msconvert-sharp` via dotnet tool for the headless / CI use case. |
| **Manual zip + README** | Forces users to handle PATH, runtime install, Start Menu shortcuts themselves. Fine for advanced users; we still publish a zip for them, but the installer is the default user-facing path. |

## Things to watch / future work

### Code signing

The installer EXEs are currently unsigned. SmartScreen will warn the first
N users until reputation accumulates. A real Authenticode cert + signing the
output of every ISCC run would fix that, but the cert acquisition + signing
infrastructure is its own project. The signing step would slot into `build.ps1`
between the two ISCC passes and the report section.

### Cross-platform

Inno Setup is Windows-only. macOS and Linux installs of pwiz-sharp today rely
on `dotnet tool install` for `msconvert-sharp` and manual unzip for SeeMS.
A proper macOS .pkg / Linux .deb/.rpm story is out of scope for now -
mass-spec data analysis on those platforms tends to use containerized or
script-driven workflows where a per-platform installer adds friction rather
than removes it.

### Vendor SDKs ship via runtime download, not in the installer payload

Vendor SDK DLLs (Thermo's RawFileReader, Bruker's BAF2SQL / TDF SDK, Waters
MassLynx, etc.) are NOT included in the installer. Two reasons: (1) the
combined vendor footprint is ~100 MB which would dominate the installer size,
and (2) most users only ever read one or two vendors' files - shipping all of
them upfront wastes bandwidth.

What the installer DOES ship for vendor support:

- `Pwiz.Vendor.Common.dll` - hosts the `VendorSdkLoader` runtime that fetches
  vendor archives on demand.
- `VendorSdkPins.generated.cs` (compiled into `Pwiz.Vendor.Common.dll`) - a
  table of `(vendor, version, sha256, download URL)` tuples regenerated on
  every build by `build/VendorPinsGenerator` from the 7z archives in the
  source tree.
- `7za.exe` - the unpacker `VendorSdkLoader` shells out to for extraction.

At runtime, the first call into a vendor reader (e.g. opening a `.raw` file
through `Reader_Thermo`) triggers `VendorSdkLoader.Load(vendor)`. That:

1. Looks up the pinned `(version, sha256, url)` for the vendor.
2. Downloads the 7z archive into a per-user cache directory if not already
   present (`%LOCALAPPDATA%\ProteoWizard\vendor\<Vendor>-<Version>.7z`, where
   Version is the archive's short git blob ID; deleted once extracted).
3. Verifies the SHA-256.
4. Extracts via `7za.exe` into the cache.
5. `Assembly.LoadFrom`s the DLLs.

The staging step in `build.ps1` actively *excludes* vendor DLLs from the
installer payload via a name-prefix match against the pin table - even though
the DLLs are present in the local `vendor-assemblies/` directory at build time
(needed for `dotnet build` to resolve references against the SDK types). The
filter ensures they don't leak into the staged tree.

Trade-offs to be aware of:

- **First-vendor-use is online-required.** A user with no network on first
  launch can open mzML / mzXML / MGF / generic formats fine, but vendor-format
  reads fail until the SDK has been fetched at least once. Subsequent calls
  hit the cache and work offline.
- **The pin table is the authority.** Bumping a vendor SDK means dropping a
  new 7z archive into the source tree and re-running `build/VendorPinsGenerator`
  (build.ps1 calls it automatically). The new pin ships in the next installer
  build; users running a previous installer keep fetching their pinned
  version, so vendor-side breaking changes can't silently affect production
  installs.
- **Air-gapped installs** can pre-populate the cache by hand (drop the right
  7z files into `%LocalAppData%\Pwiz.Vendor\sdk\`) or run the vendor readers
  once on a connected machine and copy the cache across.

### .NET runtime version pinning

The runtime the installer carries is pinned in `common/PrivateDotNetRuntime.ps1`:
a version, and the SHA-512 of each of Microsoft's zips for it, taken from
`https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json`.
It never comes from the build machine, so every build of a commit ships the same
runtime. Because users get .NET security fixes only through our installer now,
a .NET 10 security release is a reason to raise the pin and release.

### TeamCity integration

`tcbuild.bat` calls `installer/build.ps1` as part of the standard build via
`build.bat`. `Installer.Tests` then exercises the bundled variant end-to-end:
a silent version-specific install per-user (its own AppId, so it can never
collide with a developer's real install), file deployment check, msconvert
smoke against real vendor samples, silent uninstall, registry-cleanup check;
then the same for a standard install minus the smoke, skipped `Inconclusive`
when a real standard install of that scope exists since it would be upgraded
in place. The per-machine variant is gated `Inconclusive` when the test runner
isn't elevated, so it self-skips on the default TC agent.

The NoNetRuntime variant doesn't have its own TC test - running the same install
flow against a different .exe doesn't add coverage when the .NET runtime is
present on the agent (which it always is, since `dotnet test` runs first).
The `InitializeSetup` abort path is exercised when a developer tries it on a
machine without .NET 8 - manual; not currently CI-covered.
