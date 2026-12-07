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
                 the same name: two releases built on one day share a version.

  -Mode GoLive   (the "Skyline - Go live" config, given a Stage build) checks the folder still
                 holds exactly that build's installers, puts its <ProductName>.json up, and
                 fetches it back anonymously from skyline.ms to confirm the version. This is
                 what offers the release to every installed copy.

-DryRun does every check and reports what it would copy, writing nothing to the folder.

.PARAMETER SoftwareShare
The folder behind https://skyline.ms/software/ (T:\www\site\skyline.ms\html\software on the
release machines), as the TeamCity agent reaches it.

.PARAMETER InstallerDir
Stage: build.ps1's output (pwiz_tools\Skyline\bin\installer), holding stage\, the installers,
the zips and <ProductName>.json.

.PARAMETER ReleaseBuildId
GoLive: the TeamCity build of "Skyline - Publish signed release" to make live.
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [ValidateSet('Stage', 'GoLive')] [string] $Mode,
    [Parameter(Mandatory = $true)] [string] $SoftwareShare,
    [string] $InstallerDir,
    [string] $ReleaseBuildId,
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
function Get-Sha256([string] $path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }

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

# Copies a file into the install folder, unless the same content is already there. Never
# replaces a different file: the name carries the version, which two builds of one day share.
function Publish-File([string] $source, [string] $targetDir, [string] $sha256) {
    $name = Split-Path -Leaf $source
    $target = Join-Path $targetDir $name
    if (Test-Path -LiteralPath $target) {
        if ((Get-Sha256 $target) -eq $sha256) { Write-Host "    already there: $name"; return }
        Fail "$target is a different file from this build's $name. Releases built on one day share a version; this one cannot replace that one."
    }
    if ($DryRun) { Write-Host "    would copy: $name"; return }
    # Copied under a temporary name and renamed, so the folder never shows a partial file
    $partial = "$target.partial"
    Copy-Item -LiteralPath $source -Destination $partial -Force
    if ((Get-Sha256 $partial) -ne $sha256) { Remove-Item -LiteralPath $partial; Fail "The copy of $name in $targetDir does not match the build's" }
    Move-Item -LiteralPath $partial -Destination $target
    Write-Host "    copied: $name"
}

function Invoke-TeamCityGuest([string] $path) {
    Invoke-RestMethod -Uri "$TeamCityUrl/guestAuth/app/rest$path" -Headers @{ Accept = 'application/json' } -TimeoutSec 60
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
        Fail "The install folder $targetDir does not exist; create it (and check skyline.ms serves it anonymously) before the first release to it"
    }
    foreach ($file in $files) { Publish-File (Join-Path $InstallerDir $file.name) $targetDir $file.sha256 }
    if ($TeamCity -and -not $DryRun) { Write-Host "##teamcity[addBuildTag '$(Format-TcMessage "$productName-$version")']" }
    Write-Host "Staged $productName $version$(if ($DryRun) { ' (dry run)' }). Installed copies are offered it only once it goes live."
    exit 0
}

# ----- GoLive -----
if (-not $ReleaseBuildId -or $ReleaseBuildId -notmatch '^\d+$') { Fail '-Mode GoLive needs -ReleaseBuildId, the id of a "Skyline - Publish signed release" build' }
$build = Invoke-TeamCityGuest "/builds/id:${ReleaseBuildId}?fields=id,status,state,branchName,buildType(id),tags(tag(name))"
if ($build.buildType.id -ne $ReleaseBuildType) {
    # A dry run may read a test copy of the release config (a PR build in another slot)
    if (-not $DryRun) { Fail "Build $ReleaseBuildId is a $($build.buildType.id) build, not $ReleaseBuildType" }
    Write-Host "Dry run: build $ReleaseBuildId is a $($build.buildType.id) build, not $ReleaseBuildType"
}
if ($build.state -ne 'finished' -or $build.status -ne 'SUCCESS') { Fail "Build $ReleaseBuildId is $($build.state) $($build.status), not a finished, successful release build" }
$info = Invoke-RestMethod -Uri "$TeamCityUrl/guestAuth/app/rest/builds/id:$ReleaseBuildId/artifacts/content/release-info.json" -TimeoutSec 60
$tag = "$($info.productName)-$($info.version)"
if (-not $DryRun -and $tag -notin @($build.tags.tag | ForEach-Object name)) {
    Fail "Build $ReleaseBuildId was not staged as a release (no $tag tag; a PR build is a dry run)"
}
$folder = Get-InstallFolder $info.installUrl
$targetDir = Join-Path $SoftwareShare $folder
Write-Host "==> $(if ($DryRun) { 'dry run: ' })go live with $tag from build $ReleaseBuildId in $targetDir" -ForegroundColor Cyan

# The folder must hold exactly what was built and tested
foreach ($file in $info.files) {
    $path = Join-Path $targetDir $file.name
    if (-not (Test-Path -LiteralPath $path)) {
        if ($DryRun) { Write-Host "    not staged: $($file.name)"; continue }
        Fail "$($file.name) is not in $targetDir; stage build $ReleaseBuildId first"
    }
    if ((Get-Sha256 $path) -ne $file.sha256) { Fail "$path is not the file build $ReleaseBuildId built" }
    Write-Host "    staged: $($file.name)"
}

$manifestName = $info.manifest
$manifestUrl = $info.installUrl + [uri]::EscapeDataString($manifestName)
$manifestText = (Invoke-WebRequest -Uri "$TeamCityUrl/guestAuth/app/rest/builds/id:$ReleaseBuildId/artifacts/content/$manifestName" -TimeoutSec 60).Content
if ((ConvertFrom-Json $manifestText).version -ne $info.version) { Fail "Build $ReleaseBuildId's $manifestName does not name version $($info.version)" }
if ($DryRun) {
    $live = try { (Invoke-RestMethod -Uri $manifestUrl -TimeoutSec 60).version } catch { "(none: $($_.Exception.Message))" }
    Write-Host "Dry run: would put up $manifestName for $($info.version); $manifestUrl names $live now"
    exit 0
}
$partial = Join-Path $targetDir "$manifestName.partial"
Set-Content -LiteralPath $partial -Value $manifestText -NoNewline -Encoding utf8
Move-Item -LiteralPath $partial -Destination (Join-Path $targetDir $manifestName) -Force

# What every installed copy will read: fetched anonymously, as they do
$served = (Invoke-RestMethod -Uri $manifestUrl -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 60).version
if ($served -ne $info.version) { Fail "$manifestUrl names $served, not $($info.version), after the manifest was put up" }
$installerUrl = $info.installUrl + [uri]::EscapeDataString("$($info.productName)-Setup-$($info.version).exe")
$head = Invoke-WebRequest -Uri $installerUrl -Method Head -TimeoutSec 60
if ($head.StatusCode -ne 200) { Fail "$installerUrl answers $($head.StatusCode)" }
Write-Host "$tag is live: $manifestUrl names $served, and $installerUrl is served" -ForegroundColor Green
exit 0
