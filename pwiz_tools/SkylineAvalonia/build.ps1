#Requires -Version 7.2
<#
.SYNOPSIS
    Publishes SkylineAvalonia for one or more platforms, from Windows, macOS or Linux.

.DESCRIPTION
    Runs `dotnet publish` once per runtime identifier and leaves each platform's app in
    bin/publish/<Configuration>/SkylineAvalonia-<rid>/, ready to copy to the target machine. With -Package it also
    makes a .zip (Windows) or .tar.gz (macOS, Linux) of each one next to those folders.

    Every build goes through an artifacts path (bin/publish/artifacts), never the projects' own bin
    and obj folders, so a build for another platform cannot overwrite or re-restore the Windows
    build with the vendor readers that build.bat and Visual Studio make. UniqueArtifactsProjectNames.props
    keeps the two projects named Common apart in that path.

    A Windows build is self-contained. A macOS or Linux build instead carries the official .NET
    runtime in a dotnet folder beside the app, the layout of a machine-wide install, and its apphost
    looks only there (AppHostRelativeDotNet). External tools need that layout to share Skyline's
    runtime: Skyline starts a .NET tool such as the AI Connector with dotnet/dotnet, and the
    connector starts the MCP server the same way. A self-contained folder has no dotnet host to
    share. Neither build is trimmed, so the two layouts are about the same size. The runtime is the
    latest .NET 10 patch, downloaded from Microsoft once, checked against its SHA-512 and kept in
    bin/publish/dotnet-runtime.

    Every build agrees to the vendor SDK licences (-p:IAgreeToVendorLicenses=true), and each
    target gets the vendor readers that exist for it: all of them on win-x64; Thermo, Waters and
    Bruker TDF/TSF/BAF on linux-x64; Thermo on osx-x64 (Waters and Bruker are staged there too,
    but as their Linux libraries, which macOS cannot load); Thermo on every ARM64 target, from
    the AnyCPU copies of its assemblies that the build makes (ThermoAnyCpu.targets). Which
    processors each vendor is built for is set per vendor in
    pwiz_tools/Shared/Lib/PwizVendorSupport.props. The vendor files may not be redistributed
    publicly, so neither may these builds.

    The target machine needs:
      Linux   A desktop with X11, or Wayland with Xwayland, plus fontconfig and a font: on Debian,
              including Android's Linux Terminal, `sudo apt install libfontconfig1 libx11-6
              libice6 libsm6 xwayland fonts-dejavu-core`. A Raspberry Pi needs a 64-bit OS for
              linux-arm64.
      macOS   Nothing for a copy made with scp or a USB drive. The SDK gives the app the ad hoc
              signature Apple silicon requires even when building on Windows or Linux, but it is
              not notarized, so a copy downloaded through a browser is quarantined:
              `xattr -dr com.apple.quarantine SkylineAvalonia-osx-arm64` clears that.
      Any     Nothing else by default; the .NET 10 runtime with -FrameworkDependent.

.PARAMETER Configuration
    Debug or Release. Release by default.

.PARAMETER Runtime
    The platforms to build: win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64, or all.
    Several may be given, comma separated. The machine running the script by default.

.PARAMETER FrameworkDependent
    Leave the .NET runtime out (about 70 MB smaller); the target must have .NET 10 installed, and
    the app finds it as any .NET app does (DOTNET_ROOT, then the machine-wide install).

.PARAMETER Package
    Also make bin/publish/<Configuration>/SkylineAvalonia-<rid>.zip or .tar.gz. A .tar.gz marks
    the executables executable, which a copy from a Windows file system does not.

.PARAMETER NoWarningsAsErrors
    Leave warnings as warnings, as build.bat's --no-warnings-as-errors does.

.EXAMPLE
    pwsh -File build.ps1
    The machine's own platform, Release.

.EXAMPLE
    pwsh -File build.ps1 -Runtime linux-arm64 -Package
    A Pixel phone's Linux Terminal, or a Raspberry Pi with a 64-bit OS.

.EXAMPLE
    pwsh -File build.ps1 -Runtime all -Package
    Every platform.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string[]]$Runtime = @([System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier),

    [switch]$FrameworkDependent,

    [switch]$Package,

    [switch]$NoWarningsAsErrors
)

$ErrorActionPreference = 'Stop'

<#
    A .tar.gz of a folder, with Unix modes set from the files' contents rather than the file
    system: a Windows file system has no executable bit, so the apphost, createdump and any
    script would otherwise unpack without one. Native executables (ELF, Mach-O) and scripts
    (#!) get 755, everything else 644. Shared libraries are ELF too and take 755, as a Linux
    build marks them.
#>
function New-TarGz {
    param(
        [Parameter(Mandatory)] [string]$SourceDirectory,
        [Parameter(Mandatory)] [string]$Archive
    )

    $executableMode = [System.IO.UnixFileMode]'UserRead, UserWrite, UserExecute, GroupRead, GroupExecute, OtherRead, OtherExecute'
    $fileMode = [System.IO.UnixFileMode]'UserRead, UserWrite, GroupRead, OtherRead'
    $root = (Resolve-Path $SourceDirectory).Path
    $rootName = Split-Path $root -Leaf

    if (Test-Path $Archive) { Remove-Item $Archive -Force }
    $fileStream = [System.IO.File]::Create($Archive)
    $gzip = [System.IO.Compression.GZipStream]::new($fileStream, [System.IO.Compression.CompressionLevel]::Optimal)
    $writer = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Pax, $false)
    try {
        $rootEntry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::Directory, "$rootName/")
        $rootEntry.Mode = $executableMode
        $writer.WriteEntry($rootEntry)

        foreach ($item in Get-ChildItem $root -Recurse | Sort-Object FullName) {
            $name = "$rootName/" + [System.IO.Path]::GetRelativePath($root, $item.FullName).Replace('\', '/')
            if ($item.PSIsContainer) {
                $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::Directory, "$name/")
                $entry.Mode = $executableMode
                $writer.WriteEntry($entry)
                continue
            }
            $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, $name)
            $entry.Mode = if (Test-NativeExecutableOrScript $item.FullName) { $executableMode } else { $fileMode }
            $entry.ModificationTime = $item.LastWriteTimeUtc
            $content = [System.IO.File]::OpenRead($item.FullName)
            try {
                $entry.DataStream = $content
                $writer.WriteEntry($entry)
            }
            finally {
                $content.Dispose()
            }
        }
    }
    finally {
        $writer.Dispose()
        $gzip.Dispose()
        $fileStream.Dispose()
    }
}

function Test-NativeExecutableOrScript {
    param([Parameter(Mandatory)] [string]$Path)

    $header = [byte[]]::new(4)
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $read = $stream.Read($header, 0, 4)
    }
    finally {
        $stream.Dispose()
    }
    if ($read -lt 2) {
        return $false
    }
    $magic = [System.BitConverter]::ToString($header)
    return $magic -eq '7F-45-4C-46' -or                                  # ELF
        $magic -in @('CF-FA-ED-FE', 'FE-ED-FA-CF', 'CA-FE-BA-BE') -or   # Mach-O 64-bit, either byte order; universal
        ($header[0] -eq 0x23 -and $header[1] -eq 0x21)                   # #!
}

<#
    Unpacks the latest .NET 10 runtime for a macOS or Linux runtime identifier into Destination,
    in the layout of a machine-wide install (dotnet, host/fxr, shared/Microsoft.NETCore.App). The
    archive is downloaded from Microsoft once per version into CacheDirectory and checked against
    the SHA-512 in the release metadata, also when it comes from the cache.
#>
function Install-DotNetRuntime {
    param(
        [Parameter(Mandatory)] [string]$RuntimeIdentifier,
        [Parameter(Mandatory)] [string]$Destination,
        [Parameter(Mandatory)] [string]$CacheDirectory
    )

    $releases = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json'
    $version = $releases.'latest-runtime'
    $release = $releases.releases | Where-Object { $_.runtime.version -eq $version } | Select-Object -First 1
    $file = $release.runtime.files |
        Where-Object { $_.rid -eq $RuntimeIdentifier -and $_.name -like 'dotnet-runtime-*.tar.gz' } |
        Select-Object -First 1
    if (-not $file) {
        throw "No .NET $version runtime archive for $RuntimeIdentifier in the release metadata."
    }

    $archive = Join-Path $CacheDirectory "dotnet-runtime-$version-$RuntimeIdentifier.tar.gz"
    if (-not (Test-Path $archive) -or (Get-FileHash $archive -Algorithm SHA512).Hash -ne $file.hash) {
        New-Item -ItemType Directory -Force $CacheDirectory | Out-Null
        Write-Host "Downloading .NET runtime $version for $RuntimeIdentifier"
        Invoke-WebRequest $file.url -OutFile $archive
        if ((Get-FileHash $archive -Algorithm SHA512).Hash -ne $file.hash) {
            Remove-Item $archive -Force
            throw "The .NET $version runtime for $RuntimeIdentifier does not match its SHA-512."
        }
    }

    New-Item -ItemType Directory -Force $Destination | Out-Null
    $fileStream = [System.IO.File]::OpenRead($archive)
    $gzip = [System.IO.Compression.GZipStream]::new($fileStream, [System.IO.Compression.CompressionMode]::Decompress)
    try {
        [System.Formats.Tar.TarFile]::ExtractToDirectory($gzip, $Destination, $true)
    }
    finally {
        $gzip.Dispose()
        $fileStream.Dispose()
    }
    return $version
}

$supportedRuntimes = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')

# 'all', and comma-separated values passed as one string by `pwsh -File`.
$runtimes = @($Runtime | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($runtimes -contains 'all') {
    $runtimes = $supportedRuntimes
}
foreach ($rid in $runtimes) {
    if ($rid -notin $supportedRuntimes) {
        throw "Unsupported runtime '$rid'. Use one or more of: $($supportedRuntimes -join ', '), all."
    }
}
$runtimes = @($runtimes | Select-Object -Unique)

$project = Join-Path $PSScriptRoot 'SkylineAvalonia.csproj'
$publishRoot = Join-Path $PSScriptRoot 'bin' 'publish'
$artifactsPath = Join-Path $publishRoot 'artifacts'
$configOutput = Join-Path $publishRoot $Configuration
$uniqueNamesProps = Join-Path $PSScriptRoot 'UniqueArtifactsProjectNames.props'

& dotnet --version
if ($LASTEXITCODE -ne 0) {
    throw 'dotnet is not on PATH; install the .NET 10 SDK.'
}

$results = @()
foreach ($rid in $runtimes) {
    # Named for the app as well as the platform, because the archives unpack to this folder.
    $output = Join-Path $configOutput "SkylineAvalonia-$rid"

    Write-Host ''
    Write-Host "=== SkylineAvalonia $Configuration $rid ===" -ForegroundColor Cyan

    # A folder left from an earlier build could keep files this build no longer makes, such as
    # vendor libraries from a build that had them.
    if (Test-Path $output) {
        Remove-Item $output -Recurse -Force
    }

    # RuntimeIdentifiers replaces the Windows-only list in Shared\Common\Common.csproj, whose
    # plain 'win' has no runtime pack and fails a self-contained publish (NETSDK1082). It names
    # only this runtime: an escaped list (%3B) reaches the SDK as one unknown identifier, and a
    # quoted one would not pass the same way through every shell this script runs in.
    $privateRuntime = -not $FrameworkDependent -and -not $rid.StartsWith('win-')
    $selfContained = -not $FrameworkDependent -and -not $privateRuntime
    $publishArgs = @(
        'publish', $project,
        '-c', $Configuration,
        '-r', $rid,
        '--self-contained', $(if ($selfContained) { 'true' } else { 'false' }),
        '--artifacts-path', $artifactsPath,
        '-o', $output,
        '-nologo',
        "-p:RuntimeIdentifiers=$rid",
        '-p:IAgreeToVendorLicenses=true',
        "-p:CustomBeforeDirectoryBuildProps=$uniqueNamesProps",
        # SkylineAlgorithms packs itself on every build into the local feed the external tools
        # restore from (Skyline\Executables\NuGet\ProteoWizardNuGet.props). That package is
        # build.bat's to make, not a per-platform publish's.
        '-p:GeneratePackageOnBuild=false'
    )
    if ($NoWarningsAsErrors) {
        $publishArgs += '-p:PwizWarningsAsErrors=false'
    }
    if ($privateRuntime) {
        $publishArgs += '-p:AppHostRelativeDotNet=dotnet'
    }

    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $rid."
    }

    if ($privateRuntime) {
        $runtimeVersion = Install-DotNetRuntime -RuntimeIdentifier $rid -Destination (Join-Path $output 'dotnet') `
            -CacheDirectory (Join-Path $publishRoot 'dotnet-runtime')
        Write-Host ".NET runtime $runtimeVersion in $(Join-Path $output 'dotnet')"
    }

    $result = [pscustomobject]@{ Runtime = $rid; Output = $output; Package = $null }

    if ($Package) {
        if ($rid.StartsWith('win-')) {
            $archive = Join-Path $configOutput "SkylineAvalonia-$rid.zip"
            if (Test-Path $archive) { Remove-Item $archive -Force }
            [System.IO.Compression.ZipFile]::CreateFromDirectory($output, $archive,
                [System.IO.Compression.CompressionLevel]::Optimal, $true)
        }
        else {
            $archive = Join-Path $configOutput "SkylineAvalonia-$rid.tar.gz"
            New-TarGz -SourceDirectory $output -Archive $archive
        }
        $result.Package = $archive
    }

    $results += $result
}

Write-Host ''
Write-Host 'Built:' -ForegroundColor Green
$results | Format-List Runtime, Output, Package | Out-Host
