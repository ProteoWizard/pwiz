<#
.SYNOPSIS
Puts a signed Skyline release in its install folder on skyline.ms: the installers first
(Stage), the update manifest later (GoLive).

.DESCRIPTION
A branch's app.config names its product (Skyline, Skyline-daily) and its InstallUrl, a folder
under https://skyline.ms/software/. An installed Skyline reads <ProductName>.json from that
folder and, when it names a newer version, downloads <ProductName>-Setup-<version>.exe from
beside it. So a release is published in two separate acts:

  -Mode Stage    (the "Skyline - Publish signed release" config, after build.ps1 and the
                 installer tests) copies the Setup.exes and the zips into the folder, and
                 writes release-info.json beside them in -InstallerDir: product, version,
                 folder, and the SHA-256 of each file. Installed copies are offered nothing
                 yet; the release can be installed from the folder and announced. Tags the
                 TeamCity build <ProductName>-<version>. Never overwrites a different file of
                 the same name: two releases built on one day share a version. A failed
                 stage removes what it copied.

  -Mode GoLive   (the "Skyline - Go live" config, given a Stage build) checks the folder still
                 holds exactly that build's installers, puts its <ProductName>.json up, and
                 fetches it back anonymously from skyline.ms to confirm the version. This is
                 what offers the release to every installed copy. Refuses to replace a newer
                 live version unless -AllowOlder is given.

The generated <ProductName>.html download page is not published: it reads the manifest, and the
download pages name their version instead.

-DryRun does every check and reports what it would copy, writing nothing to the folder; what
would fail a real run is reported as a warning. With -Branch (as the TeamCity configs pass it),
only the default branch and the release branches (skyline_*) publish for real, and only outside
a personal build; anything else is a dry run.

.PARAMETER SoftwareShare
The folder behind https://skyline.ms/software/ (T:\www\site\skyline.ms\html\software on the
release machines), as the TeamCity agent reaches it.

.PARAMETER InstallerDir
Stage: build.ps1's output (pwiz_tools\Skyline\bin\installer), holding stage\, the installers,
the zips and <ProductName>.json.

.PARAMETER ReleaseBuildId
GoLive: the TeamCity build of "Skyline - Publish signed release" to make live.

.PARAMETER Branch
The TeamCity build's branch (teamcity.build.branch), with -IsDefaultBranch
(teamcity.build.branch.is_default).

.PARAMETER AllowOlder
GoLive: make the release live even though the live manifest names a newer version.
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [ValidateSet('Stage', 'GoLive')] [string] $Mode,
    [Parameter(Mandatory = $true)] [string] $SoftwareShare,
    [string] $InstallerDir,
    [string] $ReleaseBuildId,
    [string] $Branch,
    [string] $IsDefaultBranch,
    [switch] $AllowOlder,
    [switch] $DryRun,
    [switch] $TeamCity
)
$ErrorActionPreference = 'Stop'

$TeamCityUrl = 'https://teamcity.labkey.org'
$ReleaseBuildType = 'ProteoWizard_SkylinePublishSignedRelease'
$SoftwareUrl = 'https://skyline.ms/software/'

function Format-TcMessage([string] $s) {
    $s.Replace('|', '||').Replace("'", "|'").Replace("`n", '|n').Replace("`r", '|r').Replace('[', '|[').Replace(']', '|]')
}
function Fail([string] $message) {
    if ($TeamCity) { Write-Host "##teamcity[buildProblem description='$(Format-TcMessage $message)']" }
    Write-Host "FAILED: $message" -ForegroundColor Red
    exit 1
}
# What would fail a real run: a failure, or in a dry run a warning
function Fail-UnlessDryRun([string] $message) {
    if (-not $DryRun) { Fail $message }
    if ($TeamCity) { Write-Host "##teamcity[message text='$(Format-TcMessage "Dry run: $message")' status='WARNING']" }
    Write-Host "Dry run, would fail: $message" -ForegroundColor Yellow
}
function Get-Sha256([string] $path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
function Test-ReleaseBranch([string] $branch, [bool] $isDefault) { $isDefault -or $branch -like 'skyline_*' }

# The install folder an InstallUrl names: one segment under https://skyline.ms/software/
function Get-InstallFolder([string] $installUrl) {
    if (-not $installUrl.StartsWith($SoftwareUrl, [StringComparison]::OrdinalIgnoreCase)) {
        Fail "InstallUrl $installUrl is not under $SoftwareUrl, which is the only place this script publishes"
    }
    $folder = $installUrl.Substring($SoftwareUrl.Length).TrimEnd('/')
    if ($folder -notmatch '^[A-Za-z0-9._-]+$') {
        Fail "InstallUrl $installUrl does not name a single folder under $SoftwareUrl"
    }
    return $folder
}

# Only master and the release branches publish for real, and not from a personal build
if ($PSBoundParameters.ContainsKey('Branch') -and -not $DryRun) {
    if (-not (Test-ReleaseBranch $Branch ($IsDefaultBranch -eq 'true')) -or $env:BUILD_IS_PERSONAL -eq 'true') {
        Write-Host "Dry run: '$Branch'$(if ($env:BUILD_IS_PERSONAL -eq 'true') { ' (a personal build)' }) is not master or a release branch (skyline_*)"
        $DryRun = [switch]::new($true)
    }
}

if (-not (Test-Path -LiteralPath $SoftwareShare -PathType Container)) {
    Fail "The software share $SoftwareShare is not reachable from $([Environment]::MachineName) as $([Environment]::UserName)"
}

if ($Mode -eq 'Stage') {
    if (-not $InstallerDir) { Fail '-Mode Stage needs -InstallerDir' }
    $InstallerDir = (Resolve-Path -LiteralPath $InstallerDir).Path

    # Product and folder from the staged config, as build.ps1 named the files from it
    $config = Get-ChildItem (Join-Path $InstallerDir 'stage') -Filter '*.dll.config' |
        Where-Object { $_.Name -in 'Skyline.dll.config', 'Skyline-daily.dll.config' } | Select-Object -First 1
    if (-not $config) { Fail "No Skyline.dll.config or Skyline-daily.dll.config in $InstallerDir\stage; run build.ps1 first" }
    [xml] $xml = Get-Content -LiteralPath $config.FullName
    $settings = '/configuration/applicationSettings/pwiz.Skyline.Properties.Settings/setting'
    $installUrl = $xml.SelectSingleNode("$settings[@name='InstallUrl']/value").InnerText
    $productName = $xml.SelectSingleNode("$settings[@name='ProductName']/value").InnerText
    if (-not $productName) { $productName = [IO.Path]::GetFileNameWithoutExtension([IO.Path]::GetFileNameWithoutExtension($config.Name)) }
    $folder = Get-InstallFolder $installUrl

    $manifestPath = Join-Path $InstallerDir "$productName.json"
    if (-not (Test-Path -LiteralPath $manifestPath)) { Fail "No $productName.json in $InstallerDir" }
    $version = (Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json).version
    $names = @("$productName-Setup-$version.exe", "$productName-NoNetRuntime-Setup-$version.exe",
               "$productName-$version.zip", "$productName-NoNetRuntime-$version.zip")
    $files = foreach ($name in $names) {
        $path = Join-Path $InstallerDir $name
        if (-not (Test-Path -LiteralPath $path)) { Fail "$name is missing from $InstallerDir" }
        [ordered] @{ name = $name; sha256 = (Get-Sha256 $path) }
    }

    # What GoLive checks the folder against, and how it finds the manifest and the folder
    $info = [ordered] @{ productName = $productName; version = $version; installUrl = $installUrl; folder = $folder
                         manifest = "$productName.json"; files = @($files) }
    $info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $InstallerDir 'release-info.json') -Encoding utf8

    $targetDir = Join-Path $SoftwareShare $folder
    Write-Host "==> $(if ($DryRun) { 'dry run: ' })stage $productName $version in $targetDir ($installUrl)" -ForegroundColor Cyan
    if (-not (Test-Path -LiteralPath $targetDir -PathType Container)) {
        Fail-UnlessDryRun "The install folder $targetDir does not exist; create it (and check skyline.ms serves it anonymously) before the first release to it"
        exit 0
    }

    # Never replaces a different file: the name carries the version, which two builds of one day share
    $toCopy = foreach ($file in $files) {
        $target = Join-Path $targetDir $file.name
        if (-not (Test-Path -LiteralPath $target)) { $file; continue }
        if ((Get-Sha256 $target) -eq $file.sha256) { Write-Host "    already there: $($file.name)"; continue }
        Fail-UnlessDryRun "$target is a different file from this build's $($file.name). Releases built on one day share a version; this one cannot replace that one."
    }
    if ($DryRun) {
        $toCopy | ForEach-Object { Write-Host "    would copy: $($_.name)" }
        Write-Host "Staged $productName $version (dry run): nothing was copied."
        exit 0
    }

    # Each file is copied under a temporary name and renamed, so the folder never shows a partial
    # file; a failure removes what this run copied, so a rerun is not blocked by its leftovers
    $copied = [Collections.Generic.List[string]]::new()
    $partial = $null
    try {
        foreach ($file in $toCopy) {
            $target = Join-Path $targetDir $file.name
            $partial = "$target.partial"
            Copy-Item -LiteralPath (Join-Path $InstallerDir $file.name) -Destination $partial -Force
            if ((Get-Sha256 $partial) -ne $file.sha256) { throw "The copy of $($file.name) in $targetDir does not match the build's" }
            Move-Item -LiteralPath $partial -Destination $target
            $partial = $null
            $copied.Add($target)
            Write-Host "    copied: $($file.name)"
        }
    }
    catch {
        $failure = $_.Exception.Message
        # Best effort, each on its own: a removal that fails must not stop the others or hide
        # the failure being reported
        foreach ($path in @($partial) + $copied) {
            if (-not $path) { continue }
            try { Remove-Item -LiteralPath $path -Recurse -Force -Confirm:$false -ErrorAction Stop } catch { Write-Host "    could not remove ${path}: $($_.Exception.Message)" }
        }
        Fail "Staging failed and was undone: $failure"
    }
    if ($TeamCity) { Write-Host "##teamcity[addBuildTag '$(Format-TcMessage "$productName-$version")']" }
    Write-Host "Staged $productName $version. Installed copies are offered it only once it goes live."
    exit 0
}

# ----- GoLive -----
if (-not $ReleaseBuildId -or $ReleaseBuildId -notmatch '^\d+$') { Fail '-Mode GoLive needs -ReleaseBuildId, the id of a "Skyline - Publish signed release" build' }
$build = Invoke-RestMethod -Uri "$TeamCityUrl/guestAuth/app/rest/builds/id:${ReleaseBuildId}?fields=id,status,state,branchName,defaultBranch,buildType(id),tags(tag(name))" `
    -Headers @{ Accept = 'application/json' } -TimeoutSec 60
if ($build.buildType.id -ne $ReleaseBuildType) {
    Fail-UnlessDryRun "Build $ReleaseBuildId is a $($build.buildType.id) build, not $ReleaseBuildType"
}
if ($build.state -ne 'finished' -or $build.status -ne 'SUCCESS') { Fail "Build $ReleaseBuildId is $($build.state) $($build.status), not a finished, successful release build" }
if (-not (Test-ReleaseBranch $build.branchName ([bool] $build.defaultBranch))) {
    Fail-UnlessDryRun "Build $ReleaseBuildId is of branch '$($build.branchName)', not master or a release branch (skyline_*)"
}
$info = Invoke-RestMethod -Uri "$TeamCityUrl/guestAuth/app/rest/builds/id:$ReleaseBuildId/artifacts/content/release-info.json" -TimeoutSec 60
$tag = "$($info.productName)-$($info.version)"
if ($tag -notin @($build.tags.tag | ForEach-Object name)) {
    Fail-UnlessDryRun "Build $ReleaseBuildId was not staged as a release (it has no $tag tag)"
}
$folder = Get-InstallFolder $info.installUrl
$targetDir = Join-Path $SoftwareShare $folder
Write-Host "==> $(if ($DryRun) { 'dry run: ' })go live with $tag from build $ReleaseBuildId in $targetDir" -ForegroundColor Cyan

# The folder must hold exactly what was built and tested
foreach ($file in $info.files) {
    $path = Join-Path $targetDir $file.name
    if (-not (Test-Path -LiteralPath $path)) { Fail-UnlessDryRun "$($file.name) is not in $targetDir; stage build $ReleaseBuildId first"; continue }
    if ((Get-Sha256 $path) -ne $file.sha256) { Fail-UnlessDryRun "$path is not the file build $ReleaseBuildId built"; continue }
    Write-Host "    staged: $($file.name)"
}

# The build's manifest, as a file: what is put up is exactly what the build wrote
$manifestName = $info.manifest
$manifestUrl = $info.installUrl + [uri]::EscapeDataString($manifestName)
$downloaded = Join-Path ([IO.Path]::GetTempPath()) "golive-$ReleaseBuildId-$manifestName"
Invoke-WebRequest -Uri "$TeamCityUrl/guestAuth/app/rest/builds/id:$ReleaseBuildId/artifacts/content/$manifestName" -OutFile $downloaded -TimeoutSec 60
$manifestVersion = (ConvertFrom-Json ([IO.File]::ReadAllText($downloaded, [Text.Encoding]::UTF8))).version
if ($manifestVersion -ne $info.version) { Fail "Build $ReleaseBuildId's $manifestName names '$manifestVersion', not $($info.version)" }

# Never moves installed copies back to an older version by accident
$live = $null
try { $live = (Invoke-RestMethod -Uri $manifestUrl -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 60).version }
catch { Write-Host "    no manifest is live at $manifestUrl yet ($($_.Exception.Message))" }
if ($live) {
    Write-Host "    live now: $live"
    if ([version] $info.version -lt [version] $live -and -not $AllowOlder) {
        Fail-UnlessDryRun "$manifestUrl names $live, newer than $($info.version); pass -AllowOlder to go back to an older release"
    }
}
if ($DryRun) {
    Write-Host "Dry run: would put up $manifestName for $($info.version)"
    Remove-Item -LiteralPath $downloaded -Force
    exit 0
}
$partial = Join-Path $targetDir "$manifestName.partial"
Copy-Item -LiteralPath $downloaded -Destination $partial -Force
Move-Item -LiteralPath $partial -Destination (Join-Path $targetDir $manifestName) -Force
Remove-Item -LiteralPath $downloaded -Force

# What every installed copy will read: fetched anonymously, as they do
$served = (Invoke-RestMethod -Uri $manifestUrl -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 60).version
if ($served -ne $info.version) { Fail "$manifestUrl names $served, not $($info.version), after the manifest was put up" }
$installerUrl = $info.installUrl + [uri]::EscapeDataString("$($info.productName)-Setup-$($info.version).exe")
$head = Invoke-WebRequest -Uri $installerUrl -Method Head -TimeoutSec 60
if ($head.StatusCode -ne 200) { Fail "$installerUrl answers $($head.StatusCode)" }
Write-Host "$tag is live: $manifestUrl names $served, and $installerUrl is served" -ForegroundColor Green
exit 0
