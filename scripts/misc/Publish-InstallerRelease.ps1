<#
.SYNOPSIS
    Records what an installer build produced (Describe), and later makes one such build a
    release (Release).

.DESCRIPTION
    A release is two separate clicks on TeamCity, so the installers can be downloaded and tried
    between them:

      -Mode Describe  (the build config, after packaging and the installer test) writes
                      release-info.json beside the installers: product, version, commit, and
                      the SHA-256 and signature of each file. It also records the files a
                      release replaces in the download folder, when the product has them:
                      <Product>.html (a download page) and <Product>.json (the update
                      manifest installed copies read to learn the published version). The build keeps its installers for
                      a limited time only. A build that is never released (a test build of a
                      branch, a release candidate that is scrapped) expires on its own.

      -Mode Release   (the release config, given a build of the build config) downloads that
                      build's installers, checks each against release-info.json and checks its
                      signature again, then:
                        * publishes them for users in the product's folder on skyline.ms (-PublishTo)
                        * replaces the download page, when the build made one (in a folder on
                          disk only: skyline.ms takes no .html file), and, last, the
                          manifest <Product>.json there: that is the moment installed copies
                          and the install page start to see the new version
                        * tags the commit <Product>-<version> on GitHub (-GitHubTokenFile),
                          or <Product>-<version>-<short hash> when another commit has that tag
                        * keeps them as this build's own artifacts, which the release config
                          keeps permanently: the archive of every release
                      Each of the first two is skipped, and says so, until it is configured.

    A real release needs all of: a signed build of the default branch (or a -ReleaseBranch),
    that was not a personal build; and a release build that itself runs on such a branch and is
    not personal. The release config runs this script from the default branch only, because
    it holds the upload key and the GitHub token. -TestRelease makes a test release of any
    build, signed or not: the same checks, the files published to the test subfolder of
    -PublishTo instead, no Git tag, and nothing added to the archive. -SourceDir (a folder
    holding release-info.json and the installers) does the same without TeamCity, for testing
    this script before it is merged. -DryRun checks everything and writes nothing outside
    -WorkDir.

      -Mode Withdraw  takes a release back out of the download folder: -Version leaves the
                      manifest, which then names the newest release still listed as current,
                      and its files are deleted. -Commit says which, when the manifest lists
                      more than one release of that version. With -TestRelease, or from any build that
                      could not release, it acts on the test subfolder. The Git tag and the
                      archived artifacts stay.

    A release is the commit it was built from. The version alone does not say which release
    it is, because two commits built on one day share it, so both can be published: the
    first keeps the names the build gave its files, and each later one is published with the
    short commit hash after the version (Osprey-Setup-26.1.1.357-c00b1d0124.exe). Never
    replaces or renames a published file, and never moves a Git tag.

    The manifest <Product>.json is one file for every reader: the update check of installed
    copies (which read "version", and from the list the commit and file names of the current
    release; older copies read only "version"), the install page and the command-line update. The
    release composes it from the published one, so it lists every release still published:

      { "format": 1, "product": "Osprey", "version": "<the current release>",
        "commit": "<its commit>",
        "releases": [ { "version", "date", "commit",
                        "files": [ { "name", "kind": "installer" | "zip", "platform": "win-x64",
                                     "runtime": "none" (only when it needs .NET installed),
                                     "size", "sha256" } ] } ] }

    Newest first: by version, and among the releases of one version the one published last.
    File names are relative to the manifest's own folder. Readers ignore the
    properties they do not know; "format" rises only for a change an old reader cannot survive.

.PARAMETER Product
    The product name the files and the tag carry: Osprey-Setup-<version>.exe, tag Osprey-<version>.
    Release: the products this config releases, separated by commas (Skyline-daily,Skyline).
    A build of any other product (a test build under its own name) can only be a test release.

.PARAMETER InstallUrl
    Describe: the folder the build's installed copies get their updates from, when the build
    knows one. A release then publishes to that folder, which must be one of -PublishTo. A
    folder named test marks a test build, which can only be a test release.

.PARAMETER AllowOlder
    Release: replace the update manifest even though the published one names a newer version.
    Withdraw: withdraw the only release the manifest lists, which deletes the manifest.

.PARAMETER InstallerDir
    Describe: the folder holding the installers (.exe and .zip files).

.PARAMETER Version
    Describe: the version. Default: from the one <Product>-Setup-<version>.exe in -InstallerDir.
    Withdraw: the release to withdraw.

.PARAMETER Commit
    Describe: the full commit hash the installers were built from.
    Withdraw: the commit hash, or the start of it, of the release to withdraw, when the
    manifest lists more than one release of -Version.

.PARAMETER BuildId
    Release: the TeamCity build id (not the build number) of the build to release.

.PARAMETER BuildType
    Release: the id of the build config -BuildId must be a build of.

.PARAMETER SignCertFile
    Release: the public certificate (.crt) a release must be signed with.

.PARAMETER Branch
    Release: this build's branch (teamcity.build.branch), with -IsDefaultBranch
    (teamcity.build.branch.is_default).

.PARAMETER TestRelease
    Release: make a test release, whatever the build and the branch.

.PARAMETER ReleaseBranch
    Branch name patterns, besides the default branch, that releases are made from.

.PARAMETER PublishTo
    Release: where users download the product from; several folders, separated by commas, when
    the build records which one is its own (-InstallUrl). A WebDAV folder on skyline.ms
    (https://skyline.ms/_webdav/home/software/<product>/installers/@files/), written with the
    LabKey API key of -UploadKeyFile and read back without signing in; or a folder on disk.
    Empty, or a WebDAV folder with no key: nothing is published.

.PARAMETER UploadKeyFile
    Release: a file on this machine holding the LabKey API key that may write to -PublishTo.
    $env:RELEASE_UPLOAD_APIKEY, when set, is used instead.

.PARAMETER GitHubTokenFile
    Release: a file on this machine holding a GitHub token that may create tags in -GitHubRepo.
    $env:RELEASE_GITHUB_TOKEN, when set, is used instead.

.EXAMPLE
    pwsh -File scripts/misc/Publish-InstallerRelease.ps1 -Mode Describe -Product Osprey -InstallerDir pwiz_tools/Osprey/dist -Commit <hash>
    pwsh -File scripts/misc/Publish-InstallerRelease.ps1 -Mode Release -Product Osprey -SourceDir pwiz_tools/Osprey/dist -WorkDir <temp> -PublishTo <temp>
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [ValidateSet('Describe', 'Release', 'Withdraw')] [string]$Mode,
    [Parameter(Mandatory = $true)] [ValidatePattern('^[A-Za-z0-9-]+(,[A-Za-z0-9-]+)*$')] [string]$Product,
    [string]$InstallerDir,
    [string]$Version,
    [string]$Commit,
    [string]$InstallUrl,
    [string]$BuildId,
    [string]$BuildType,
    [string]$SourceDir,
    [string]$TeamCityUrl = 'https://teamcity.labkey.org',
    [string]$WorkDir,
    [string]$SignCertFile,
    [string]$Branch,
    [string]$IsDefaultBranch,
    [string[]]$ReleaseBranch = @(),
    [string]$PublishTo,
    [string]$UploadKeyFile,
    [string]$GitHubTokenFile,
    [string]$GitHubRepo = 'ProteoWizard/pwiz',
    [switch]$TestRelease,
    [switch]$AllowOlder,
    [switch]$DryRun,
    [switch]$TeamCity
)
$ErrorActionPreference = 'Stop'

$InfoName = 'release-info.json'

# A secret from its environment variable, or else from a file on this machine that only the
# account running this can read; $null when neither is there
function Get-Secret([string]$variable, [string]$file) {
    $value = [Environment]::GetEnvironmentVariable($variable)
    if (-not $value -and $file -and (Test-Path -LiteralPath $file -PathType Leaf)) { $value = Get-Content -Raw -LiteralPath $file }
    if ($value) { return $value.Trim() }
    return $null
}
$uploadKey = Get-Secret 'RELEASE_UPLOAD_APIKEY' $UploadKeyFile
$gitHubToken = Get-Secret 'RELEASE_GITHUB_TOKEN' $GitHubTokenFile

function Format-TcMessage([string]$s) {
    $s.Replace('|', '||').Replace("'", "|'").Replace("`n", '|n').Replace("`r", '|r').Replace('[', '|[').Replace(']', '|]')
}
function Fail([string]$message) {
    if ($TeamCity) { Write-Host "##teamcity[buildProblem description='$(Format-TcMessage $message)']" }
    Write-Host "FAILED: $message" -ForegroundColor Red
    exit 1
}
function Write-Skipped([string]$message) {
    if ($TeamCity) { Write-Host "##teamcity[message text='$(Format-TcMessage $message)' status='WARNING']" }
    Write-Host "Skipped: $message" -ForegroundColor Yellow
}
# A folder as it is compared: no trailing separator, LabKey's @files escaped
function Get-FolderKey([string]$folder) {
    $key = $folder.Trim().TrimEnd('/', '\')
    if ($key -match '^https://') { $key = $key.Replace('/@', '/%40') }
    $key
}
function Get-Sha256([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
# A release's file as the manifest lists it. This is the one place a file name is taken apart,
# so that no reader of the manifest has to: <Product>-[NoNetRuntime-][Setup-]<version>[-<platform>]
function Get-ManifestFile($file, [string]$folder, [string]$publishedName) {
    $entry = [ordered]@{
        name     = $publishedName
        kind     = if ($file.name -like '*.exe') { 'installer' } else { 'zip' }
        platform = if ($file.name -match '-((?:win|linux|osx)-(?:x64|arm64))\.[A-Za-z]+$') { $Matches[1] } else { 'win-x64' }
    }
    if ($file.name -match '-NoNetRuntime-') { $entry.runtime = 'none' }
    $entry.size = (Get-Item -LiteralPath (Join-Path $folder $file.name)).Length
    $entry.sha256 = $file.sha256
    $entry
}
function Get-FileListKey($files) { (@($files) | ForEach-Object { "$($_.name):$($_.sha256)" } | Sort-Object) -join '|' }
# What makes two listed releases the same release: the commit, which says exactly what was
# built. Only a release that records none (a local trial) goes by its version.
function Get-ReleaseKey($release) {
    if ("$($release.commit)" -match '^[0-9a-f]{40}$') { "$($release.commit)" } else { "version:$($release.version)" }
}
# The start of a commit hash as file names and tags carry it, as long as the programs show it
function Get-ShortCommit([string]$commit) { if ($commit -match '^[0-9a-f]{40}$') { $commit.Substring(0, 10) } else { $null } }
# Newest first: by version, and within one version in the order given
function Sort-Releases($releases) { @(@($releases) | Sort-Object -Stable { [version]$_.version } -Descending) }
function Test-ReleaseBranch([string]$branch, [bool]$isDefault) {
    if ($isDefault) { return $true }
    foreach ($pattern in $ReleaseBranch) { if ($branch -like $pattern) { return $true } }
    return $false
}
# The Authenticode signature of a file as release-info.json records it
function Get-SignatureRecord([string]$path) {
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    [ordered]@{
        status      = "$($signature.Status)"
        thumbprint  = if ($signature.SignerCertificate) { $signature.SignerCertificate.Thumbprint } else { $null }
        timestamped = [bool]$signature.TimeStamperCertificate
    }
}

# The folder to publish to, as it is written: sets $isUrl and, for a WebDAV folder, the credentials
function Initialize-PublishFolder([string]$folder) {
    $script:isUrl = $folder -match '^https://'
    # LabKey's @files folder, written escaped: a percent sign does not survive a TeamCity command line
    if ($script:isUrl) { $folder = Get-FolderKey $folder }
    $script:webDavAuth = @{}
    if ($script:isUrl -and $uploadKey) {
        $key = ConvertTo-SecureString $uploadKey -AsPlainText -Force
        $script:webDavAuth = @{ Authentication = 'Basic'; Credential = [pscredential]::new('apikey', $key) }
    }
    $folder
}
function Join-Target([string]$folder, [string]$name) {
    if ($isUrl) { $folder.TrimEnd('/') + '/' + [uri]::EscapeDataString($name) } else { Join-Path $folder $name }
}
function Invoke-WebDav([string]$method, [string]$url, [hashtable]$extra = @{}, [switch]$Anonymous) {
    $auth = if ($Anonymous) { @{} } else { $webDavAuth }
    Invoke-WebRequest -CustomMethod $method -Uri $url -SkipHttpErrorCheck -TimeoutSec 3600 @auth @extra
}
# The SHA-256 of a published file, or $null when there is none
function Get-TargetSha256([string]$target, [switch]$Anonymous) {
    if (-not $isUrl) { if (Test-Path -LiteralPath $target) { return Get-Sha256 $target } else { return $null } }
    $download = Join-Path $WorkDir '.published-copy'
    try {
        $response = Invoke-WebDav GET $target @{ OutFile = $download; PassThru = $true } -Anonymous:$Anonymous
        if ($response.StatusCode -eq 404) { return $null }
        if ($response.StatusCode -ne 200) { throw "GET $target answered $($response.StatusCode)$(if ($Anonymous) { ' without signing in' })" }
        return Get-Sha256 $download
    }
    finally { Remove-Item -LiteralPath $download -Force -ErrorAction SilentlyContinue }
}
# Whether a published file is there
function Test-Target([string]$target) {
    if (-not $isUrl) { return Test-Path -LiteralPath $target -PathType Leaf }
    # One byte of it, not HEAD: skyline.ms answers HEAD with 401 for a file a guest can GET
    $response = Invoke-WebDav GET $target @{ Headers = @{ Range = 'bytes=0-0' } }
    if ($response.StatusCode -eq 404) { return $false }
    # 416: there, and empty
    if ($response.StatusCode -notin 200, 206, 416) { throw "GET $target answered $($response.StatusCode)" }
    return $true
}
function Remove-Target([string]$target) {
    if (-not $isUrl) { if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force -Confirm:$false -ErrorAction Stop }; return }
    $response = Invoke-WebDav DELETE $target
    if ($response.StatusCode -notin 200, 204, 404) { throw "DELETE answered $($response.StatusCode)" }
}
# Written under a temporary name and renamed, so the folder never shows a partial file
# $placed gets the target as soon as it is this run's file, which is when a failure may remove it
function Publish-Target([string]$source, [string]$target, [string]$sha256, [System.Collections.Generic.List[string]]$placed) {
    $partial = "$target.partial"
    if ($isUrl) {
        $response = Invoke-WebDav PUT $partial @{ InFile = $source; ContentType = 'application/octet-stream' }
        if ($response.StatusCode -notin 200, 201, 204) { throw "PUT $partial answered $($response.StatusCode)" }
        $response = Invoke-WebDav MOVE $partial @{ Headers = @{ Destination = $target; Overwrite = 'F' } }
        if ($response.StatusCode -notin 201, 204) { throw "MOVE to $target answered $($response.StatusCode)" }
        $placed.Add($target)
        # Read back as a user gets it: without signing in
        if ((Get-TargetSha256 $target -Anonymous) -ne $sha256) { throw "$target, downloaded without signing in, is not the file that was uploaded" }
    }
    else {
        Copy-Item -LiteralPath $source -Destination $partial -Force
        if ((Get-Sha256 $partial) -ne $sha256) { throw "The copy $partial does not match the build's" }
        Move-Item -LiteralPath $partial -Destination $target
        $placed.Add($target)
    }
}
# What a WebDAV server said when it refused, as far as it fits in a message
function Get-WebDavAnswer($response) {
    $text = ("$($response.Content)" -replace '(?s)<(style|script|title)\b.*?</\1>', ' ' -replace '<[^>]+>', ' ' -replace '\s+', ' ').Trim()
    if ($text.Length -gt 200) { $text = $text.Substring(0, 200) }
    "$($response.StatusCode)$(if ($text) { " ($text)" })"
}
# Puts the checked temporary copy in the live file's place. One rename is best, since no reader
# ever sees the file missing or half written. A server that refuses it gets what FileSaver in
# CommonUtil does: the live file is renamed away, the new one renamed into place, and the old one
# put back if that fails. Writing over the live file is the last resort. The log says which way worked.
function Move-Replacement([string]$partial, [string]$target, [string]$source) {
    $tried = @()
    $response = Invoke-WebDav MOVE $partial @{ Headers = @{ Destination = $target; Overwrite = 'T' } }
    if ($response.StatusCode -in 201, 204) { return }
    $tried += "MOVE with overwrite answered $(Get-WebDavAnswer $response)"
    # When it cannot be told whether a live file is there, the rename that needs none is skipped
    $present = try { Test-Target $target } catch { $tried += $_.Exception.Message; $true }
    if (-not $present) {
        $response = Invoke-WebDav MOVE $partial @{ Headers = @{ Destination = $target; Overwrite = 'F' } }
        if ($response.StatusCode -in 201, 204) { Write-Host "    $($tried[-1]); renamed without overwrite instead"; return }
        $tried += "MOVE without overwrite answered $(Get-WebDavAnswer $response)"
    }
    else {
        $old = "$target.old"
        try { Remove-Target $old } catch { $tried += "removing an earlier $old failed: $($_.Exception.Message)" }
        $response = Invoke-WebDav MOVE $target @{ Headers = @{ Destination = $old; Overwrite = 'F' } }
        if ($response.StatusCode -in 201, 204) {
            $response = Invoke-WebDav MOVE $partial @{ Headers = @{ Destination = $target; Overwrite = 'F' } }
            if ($response.StatusCode -in 201, 204) {
                Write-Host "    $($tried[0]); renamed the earlier file away and the new one into place instead"
                try { Remove-Target $old } catch { Write-Host "    could not remove ${old}: $($_.Exception.Message)" }
                return
            }
            $tried += "MOVE into place answered $(Get-WebDavAnswer $response)"
            $response = Invoke-WebDav MOVE $old @{ Headers = @{ Destination = $target; Overwrite = 'F' } }
            if ($response.StatusCode -notin 201, 204) { $tried += "putting the earlier file back answered $(Get-WebDavAnswer $response): it is at $old" }
        }
        else { $tried += "renaming the earlier file away answered $(Get-WebDavAnswer $response)" }
    }
    # Written straight over the live file: a few kilobytes, so the time a reader could see less is
    # short. A write that leaves something else there is tried once more before giving up, and the
    # checked temporary copy stays until the caller has read the live file back.
    $sha256 = Get-Sha256 $source
    foreach ($attempt in 1, 2) {
        $response = Invoke-WebDav PUT $target @{ InFile = $source; ContentType = 'application/octet-stream' }
        if ($response.StatusCode -notin 200, 201, 204) { $tried += "PUT answered $(Get-WebDavAnswer $response)"; break }
        if ((Get-TargetSha256 $target) -eq $sha256) { Write-Host "    $($tried -join '; '); wrote over the file instead"; return }
        $tried += 'PUT left a file that is not the one sent'
    }
    throw ($tried -join '; ')
}
# Replaces a published file: uploaded whole under a temporary name and checked before it
# takes the live file's place, so nobody ever reads half a manifest
function Publish-Replacement([string]$source, [string]$target, [string]$sha256) {
    $partial = "$target.partial"
    if ($isUrl) {
        $response = Invoke-WebDav PUT $partial @{ InFile = $source; ContentType = 'application/octet-stream' }
        if ($response.StatusCode -notin 200, 201, 204) { throw "PUT $partial answered $($response.StatusCode)" }
        if ((Get-TargetSha256 $partial) -ne $sha256) { Remove-Target $partial; throw 'the uploaded copy is not the file that was sent' }
        Move-Replacement $partial $target $source
        if ((Get-TargetSha256 $target -Anonymous) -ne $sha256) { throw 'downloaded without signing in, it is not the file that was uploaded' }
        # Still there only when the file was written over instead of renamed
        try { Remove-Target $partial } catch { Write-Host "    could not remove ${partial}: $($_.Exception.Message)" }
    }
    else {
        Copy-Item -LiteralPath $source -Destination $partial -Force
        if ((Get-Sha256 $partial) -ne $sha256) { throw "the copy $partial does not match" }
        Move-Item -LiteralPath $partial -Destination $target -Force
    }
}

# ----- Describe -----
if ($Mode -eq 'Describe') {
    if (-not $InstallerDir) { Fail '-Mode Describe needs -InstallerDir' }
    if ($Product.Contains(',')) { Fail '-Mode Describe needs one -Product' }
    $InstallerDir = (Resolve-Path -LiteralPath $InstallerDir).Path
    if (-not $Version) {
        $setups = @(Get-ChildItem -LiteralPath $InstallerDir -Filter "$Product-Setup-*.exe" -File)
        if ($setups.Count -ne 1) { Fail "Expected one $Product-Setup-*.exe in $InstallerDir, found $($setups.Count)" }
        $Version = $setups[0].BaseName.Substring("$Product-Setup-".Length)
    }
    # This product's and version's files only: a folder built in more than once holds earlier ones too
    # <Product>-Setup-<version>.exe, <Product>-<version>.zip, with Skyline's NoNetRuntime- and Osprey's -<platform>
    $ownName = '^' + [regex]::Escape($Product) + '-(NoNetRuntime-)?(Setup-)?' + [regex]::Escape($Version) + '(-[A-Za-z0-9-]+)?\.(exe|zip)$'
    $found = @(Get-ChildItem -LiteralPath $InstallerDir -File | Sort-Object Name | Where-Object { $_.Name -match $ownName })
    if ($found.Count -eq 0) { Fail "No $Product $Version installers (.exe, .zip) in $InstallerDir" }
    $files = foreach ($file in $found) {
        $entry = [ordered]@{ name = $file.Name; sha256 = (Get-Sha256 $file.FullName) }
        # Only the Windows executables carry a signature; a ZIP's contents were checked by the installer test
        if ($file.Extension -eq '.exe') { $entry.signature = Get-SignatureRecord $file.FullName }
        $entry
    }
    $executables = @($files | Where-Object { $_.Contains('signature') })
    $signed = $executables.Count -gt 0 -and -not ($executables | Where-Object { $_.signature.status -ne 'Valid' })
    $info = [ordered]@{ product = $Product; version = $Version; commit = $Commit; signed = [bool]$signed; files = @($files) }
    # What a release replaces in the download folder, the manifest last
    $replaced = foreach ($name in "$Product.html", "$Product.json") {
        $path = Join-Path $InstallerDir $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { [ordered]@{ name = $name; sha256 = (Get-Sha256 $path) } }
    }
    $manifestPath = Join-Path $InstallerDir "$Product.json"
    if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
        $manifestVersion = (Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json).version
        if ($manifestVersion -ne $Version) { Fail "$manifestPath names version '$manifestVersion', not $Version" }
        $info.manifest = "$Product.json"
    }
    if ($replaced) { $info.replaced = @($replaced) }
    if ($InstallUrl) { $info.installUrl = $InstallUrl }
    $infoPath = Join-Path $InstallerDir $InfoName
    $info | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $infoPath -Encoding utf8
    Write-Host "$Product $Version ($(if ($signed) { 'signed' } else { 'NOT signed' })): $($files.Count) files recorded in $infoPath"
    $files | ForEach-Object { Write-Host "    $($_.name)  $($_.sha256)" }
    if ($TeamCity) { Write-Host "##teamcity[publishArtifacts '$(Format-TcMessage $infoPath)']" }
    exit 0
}

# What this release build is allowed to do
$thisIsReleaseBuild = $PSBoundParameters.ContainsKey('Branch') -and
    (Test-ReleaseBranch $Branch ($IsDefaultBranch -eq 'true')) -and $env:BUILD_IS_PERSONAL -ne 'true'

# ----- Withdraw -----
# Takes a published release back: out of the manifest first, so nothing points at its files
# while they are deleted. The Git tag and the archived artifacts of the release stay.
if ($Mode -eq 'Withdraw') {
    if ($Product.Contains(',')) { Fail '-Mode Withdraw needs one -Product' }
    if ($Version -notmatch '^\d+(\.\d+){1,3}$') { Fail '-Mode Withdraw needs -Version, the release to withdraw' }
    if ($Commit -and $Commit -notmatch '^[0-9a-f]{7,40}$') { Fail "-Commit '$Commit' is not a commit hash, or the start of one" }
    if (-not $PublishTo -or $PublishTo.Contains(',')) { Fail '-Mode Withdraw needs one -PublishTo folder' }
    if (-not $WorkDir) { $WorkDir = [IO.Path]::GetTempPath() }   # only for copies read back to check them
    New-Item -ItemType Directory -Path $WorkDir -Force | Out-Null
    $PublishTo = Initialize-PublishFolder $PublishTo
    if ($isUrl -and -not $uploadKey -and -not $DryRun) { Fail "No upload API key is configured: nothing can be withdrawn from $PublishTo" }
    $real = $thisIsReleaseBuild -and -not $TestRelease
    $targetDir = if ($real) { $PublishTo.TrimEnd('/', '\') } else { Join-Target $PublishTo 'test' }
    $manifestName = "$Product.json"
    $manifestTarget = Join-Target $targetDir $manifestName
    $temp = Join-Path ([IO.Path]::GetTempPath()) "withdraw-$PID-$manifestName"
    $published = $null
    try {
        if ($isUrl) {
            $response = Invoke-WebDav GET $manifestTarget @{ OutFile = $temp; PassThru = $true }
            if ($response.StatusCode -notin 200, 404) { throw "GET answered $($response.StatusCode)" }
            if ($response.StatusCode -eq 200) { $published = Get-Content -Raw -LiteralPath $temp | ConvertFrom-Json }
        }
        elseif (Test-Path -LiteralPath $manifestTarget -PathType Leaf) { $published = Get-Content -Raw -LiteralPath $manifestTarget | ConvertFrom-Json }
    }
    catch { Fail "Could not read ${manifestTarget}: $($_.Exception.Message)" }
    finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    $listed = @($published.releases | Where-Object { $_ })
    # Every listed release is written back, so each must be one this script can order
    $unreadable = @($listed | Where-Object { "$($_.version)" -notmatch '^\d+(\.\d+){1,3}$' } | ForEach-Object { "'$($_.version)'" })
    if ($unreadable.Count -gt 0) { Fail "$manifestTarget lists a release this script cannot order: $($unreadable -join ', '). Correct the manifest by hand first." }
    $withdrawn = @($listed | Where-Object { $_.version -eq $Version -and (-not $Commit -or "$($_.commit)".StartsWith($Commit)) })
    if ($withdrawn.Count -gt 1) {
        Fail "$manifestTarget lists $($withdrawn.Count) releases of ${Version}: pass -Commit to say which ($(($withdrawn | ForEach-Object { Get-ShortCommit "$($_.commit)" }) -join ', '))"
    }
    # The files of the releases that stay, whatever their names
    $kept = @($listed | Where-Object { $withdrawn -notcontains $_ } | ForEach-Object { $_.files } | ForEach-Object { "$($_.name)" })
    $inManifest = $withdrawn.Count -eq 1
    if ($inManifest) {
        $names = @($withdrawn[0].files | ForEach-Object { "$($_.name)" })
        foreach ($name in $names) {
            if ($name -notmatch '^[A-Za-z0-9._-]+$' -or -not $name.StartsWith("$Product-") -or -not $name.Contains($Version)) {
                Fail "$manifestTarget lists '$name' for $Version, which is not a file of that release"
            }
        }
    }
    else {
        # Already out of the manifest, as after a withdrawal whose deleting failed: what is
        # left of it goes by the names a build gives its files
        # and with -Commit also by the names a later release of the version is published
        # under, since which of the two it had is no longer recorded. Never a file of a
        # release that stays.
        $inNames = @($Version)
        if ($Commit.Length -ge 10) { $inNames += "$Version-$($Commit.Substring(0, 10))" }
        $candidates = foreach ($inName in $inNames) {
            "$Product-Setup-$inName.exe", "$Product-NoNetRuntime-Setup-$inName.exe", "$Product-$inName.zip",
            "$Product-NoNetRuntime-$inName.zip", "$Product-$inName-win-x64.zip", "$Product-$inName-linux-x64.zip",
            "$Product-NoNetRuntime-$inName-win-x64.zip"
        }
        try { $names = @($candidates | Where-Object { $_ -notin $kept -and (Test-Target (Join-Target $targetDir $_)) }) }
        catch { Fail "Could not look for files of $Product $Version in ${targetDir}: $($_.Exception.Message)" }
        if ($names.Count -eq 0) { Fail "$manifestTarget does not list a release $Version, and no file of it is in $targetDir" }
        # A manifest that names the version without listing a release of it, as one from
        # before releases were listed: deleting the files would leave it naming them
        if ("$($published.version)" -eq $Version -and @($listed | Where-Object { $_.version -eq $Version }).Count -eq 0) {
            Fail "$manifestTarget names $Version as the current release without listing it, so there is nothing to go back to. Release the version that replaces it first, or correct the manifest by hand."
        }
    }
    $remaining = @(Sort-Releases ($listed | Where-Object { $withdrawn -notcontains $_ }))
    # The current release stays current unless it is the one withdrawn, or the manifest named none that it lists
    $currentRelease = $remaining | Where-Object {
        if ($published.commit) { "$($_.commit)" -eq "$($published.commit)" } else { "$($_.version)" -eq "$($published.version)" }
    } | Select-Object -First 1
    if (-not $currentRelease -and $remaining.Count -gt 0) { $currentRelease = $remaining[0] }
    $current = "$($currentRelease.version)"
    if ($remaining.Count -eq 0) {
        # Releases published before the manifest listed them may still be in the folder, and
        # nothing would name one of them as current
        if ($inManifest -and -not $AllowOlder) {
            Fail "$Version is the only release $manifestTarget lists, so withdrawing it deletes the manifest: installed copies and the install page would then find no release. Release the version that replaces it first, or pass -AllowOlder to delete the manifest."
        }
        $current = $null
    }
    $where = if ($real) { $targetDir } else { "$targetDir (test releases)" }
    Write-Host "==> $(if ($DryRun) { 'dry run of withdrawing' } else { 'withdrawing' }) $Product $Version from $where" -ForegroundColor Cyan
    if ($DryRun) {
        if (-not $inManifest) { Write-Host "    $manifestName does not list ${Version}: only its leftover files would go" }
        elseif ($current) { Write-Host "    would replace $manifestName (version $current, $($remaining.Count) listed)" }
        else { Write-Host "    would delete $manifestName, which would list no release" }
        $names | ForEach-Object { Write-Host "    would delete $_" }
        exit 0
    }
    try {
        if (-not $inManifest) { Write-Host "    $manifestName does not list ${Version}: deleting its leftover files" }
        elseif ($current) {
            $manifest = [ordered]@{}
            foreach ($property in $published.PSObject.Properties) { $manifest[$property.Name] = $property.Value }
            $manifest.version = $current
            if ($manifest.Contains('commit') -or $currentRelease.commit) { $manifest.commit = "$($currentRelease.commit)" }
            $manifest.releases = $remaining
            $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $temp -Encoding utf8NoBOM
            Publish-Replacement $temp $manifestTarget (Get-Sha256 $temp)
            Write-Host "    replaced $manifestName (version $current, $($remaining.Count) listed)"
        }
        else {
            Remove-Target $manifestTarget
            Write-Host "    deleted $manifestName, which would list no release"
        }
    }
    catch { Fail "Could not update ${manifestTarget}: $($_.Exception.Message). Nothing was deleted." }
    finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    $failed = 0
    foreach ($name in $names) {
        try { Remove-Target (Join-Target $targetDir $name); Write-Host "    deleted $name" }
        catch { $failed++; Write-Host "    could not delete ${name}: $($_.Exception.Message)" -ForegroundColor Red }
    }
    if ($failed) { Fail "$Product $Version is out of $manifestName, but $failed of its files could not be deleted from $targetDir. Run this withdrawal again with the same arguments to delete them." }
    if ($TeamCity) { Write-Host "##teamcity[buildStatus text='$(Format-TcMessage "Withdrew $Product $Version$(if (-not $real) { ' (test release)' })")']" }
    Write-Host "Withdrew $Product $Version from $where" -ForegroundColor Green
    exit 0
}

# ----- Release -----
if (-not $WorkDir) { Fail '-Mode Release needs -WorkDir, an empty folder to gather the release in' }
if ([bool]$BuildId -eq [bool]$SourceDir) { Fail '-Mode Release needs one of -BuildId (a TeamCity build) or -SourceDir (a local folder)' }
# -WorkDir is emptied, so it must not be, or hold, the folder to release or the folder to publish to
$workFull = [IO.Path]::GetFullPath($WorkDir).TrimEnd('\', '/')
foreach ($other in @($SourceDir) + @($PublishTo -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ -notmatch '^https://' })) {
    if (-not $other) { continue }
    $otherFull = [IO.Path]::GetFullPath($other).TrimEnd('\', '/')
    if ("$otherFull\".StartsWith("$workFull\", [StringComparison]::OrdinalIgnoreCase)) { Fail "-WorkDir $WorkDir would be emptied, and it is or holds $other" }
}
if (Test-Path -LiteralPath $WorkDir) { Remove-Item -LiteralPath $WorkDir -Recurse -Force -Confirm:$false }
$WorkDir = (New-Item -ItemType Directory -Path $WorkDir -Force).FullName

# A release or a test release; -DryRun checks either the same way and only leaves out the writing
$real = $thisIsReleaseBuild -and $BuildId -and -not $TestRelease
$notReleasable = [System.Collections.Generic.List[string]]::new()

# The build's files, gathered in -WorkDir
if ($SourceDir) {
    $SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path
    $sourceName = $SourceDir
    $fetch = { param($name, $target) Copy-Item -LiteralPath (Join-Path $SourceDir $name) -Destination $target }
}
else {
    if ($BuildId -notmatch '^\d+$') { Fail "-BuildId '$BuildId' is not a TeamCity build id (a number)" }
    if (-not $BuildType) { Fail '-BuildId needs -BuildType, the build config it must be a build of' }
    $sourceName = "build $BuildId"
    # The build's own credentials when TeamCity provides them; otherwise as a guest
    $auth = @{}
    $root = "$TeamCityUrl/guestAuth/app/rest"
    if ($env:TEAMCITY_BUILD_PROPERTIES_FILE -and (Test-Path -LiteralPath $env:TEAMCITY_BUILD_PROPERTIES_FILE)) {
        $properties = @{}
        foreach ($line in Get-Content -LiteralPath $env:TEAMCITY_BUILD_PROPERTIES_FILE) {
            if ($line -match '^(teamcity\.auth\.(?:userId|password))=(.*)$') { $properties[$Matches[1]] = $Matches[2] -replace '\\(.)', '$1' }
        }
        if ($properties['teamcity.auth.userId'] -and $properties['teamcity.auth.password']) {
            $password = ConvertTo-SecureString $properties['teamcity.auth.password'] -AsPlainText -Force
            $auth = @{ Authentication = 'Basic'; Credential = [pscredential]::new($properties['teamcity.auth.userId'], $password) }
            $root = "$TeamCityUrl/httpAuth/app/rest"
        }
    }
    $buildQuery = "builds/id:${BuildId}?fields=id,number,status,state,personal,branchName,defaultBranch,buildType(id),revisions(revision(version))"
    try { $build = Invoke-RestMethod -Uri "$root/$buildQuery" -Headers @{ Accept = 'application/json' } -TimeoutSec 60 @auth }
    catch {
        # The build's credentials may not reach another config's builds; a guest may
        if ($auth.Count -eq 0) { Fail "Could not read build $BuildId from ${TeamCityUrl}: $($_.Exception.Message)" }
        Write-Host "    build $BuildId is not readable with this build's credentials ($($_.Exception.Message)); reading it as a guest"
        $auth = @{}
        $root = "$TeamCityUrl/guestAuth/app/rest"
        try { $build = Invoke-RestMethod -Uri "$root/$buildQuery" -Headers @{ Accept = 'application/json' } -TimeoutSec 60 }
        catch { Fail "Could not read build $BuildId from ${TeamCityUrl}: $($_.Exception.Message)" }
    }
    if ($build.buildType.id -ne $BuildType) { Fail "Build $BuildId is a $($build.buildType.id) build, not $BuildType" }
    if ($build.state -ne 'finished' -or $build.status -ne 'SUCCESS') { Fail "Build $BuildId is $($build.state) $($build.status), not a finished, successful build" }
    if (-not (Test-ReleaseBranch "$($build.branchName)" ([bool]$build.defaultBranch))) {
        $notReleasable.Add("it is of branch '$($build.branchName)', not a release branch")
    }
    if ($build.personal) { $notReleasable.Add('it was a personal build') }
    $fetch = { param($name, $target)
        Invoke-WebRequest -Uri "$root/builds/id:$BuildId/artifacts/content/$([uri]::EscapeDataString($name))" -OutFile $target -TimeoutSec 1800 @auth | Out-Null }
}
try { & $fetch $InfoName (Join-Path $WorkDir $InfoName) }
catch { Fail "No $InfoName in ${sourceName}: $($_.Exception.Message)" }
$info = Get-Content -Raw -LiteralPath (Join-Path $WorkDir $InfoName) | ConvertFrom-Json
if ($info.product -notmatch '^[A-Za-z0-9-]+$') { Fail "$sourceName's $InfoName names product '$($info.product)'" }
if ($info.product -notin ($Product -split ',')) { $notReleasable.Add("it is a build of $($info.product), not of $($Product -replace ',', ' or ')") }
if ($info.version -notmatch '^\d+(\.\d+){1,3}$') { Fail "$sourceName's $InfoName names version '$($info.version)'" }
if ($build -and $build.revisions.revision -and $info.commit -notin @($build.revisions.revision | ForEach-Object version)) {
    Fail "$sourceName's $InfoName names commit $($info.commit), which is not the commit TeamCity built"
}
if (-not $info.signed) { $notReleasable.Add('its installers are not signed') }
if ($info.commit -notmatch '^[0-9a-f]{40}$') { $notReleasable.Add("it records no commit ('$($info.commit)')") }
$tag = "$($info.product)-$($info.version)"
$shortCommit = Get-ShortCommit "$($info.commit)"

# The download folder: the one the build names as its own, which must be one this config
# publishes to; without that, the one folder this config has
$folders = @($PublishTo -split ',' | Where-Object { $_.Trim() } | ForEach-Object { Get-FolderKey $_ })
if ($folders.Count -eq 1 -and $folders[0] -notmatch '^https://') { $PublishTo = $folders[0] }   # a local trial: as given
elseif ($folders.Count -gt 0) {
    if ($info.installUrl) {
        $own = Get-FolderKey $info.installUrl
        if ($own -match '^(.+)[/\\]test$') {
            $own = $Matches[1]
            $notReleasable.Add('it is a test build, which gets its updates from a test folder')
        }
        if ($own -notin $folders) { Fail "$sourceName is published from $($info.installUrl), which is not a folder this config publishes to ($($folders -join ', '))" }
        $PublishTo = $own
    }
    elseif ($folders.Count -gt 1) { Fail "$sourceName's $InfoName does not say which of this config's folders it is published from" }
    else { $PublishTo = $folders[0] }
}

if ($real -and $notReleasable.Count -gt 0) {
    Fail "$sourceName cannot be released: $($notReleasable -join '; '). To try the release steps on it, make a test release."
}
$kind = if ($real) { 'RELEASE' } else { 'test release' }
if ($DryRun) { $kind = "dry run of a $kind" }
Write-Host "==> ${kind}: $tag from $sourceName, commit $($info.commit)" -ForegroundColor Cyan
if (-not $real) { $notReleasable | ForEach-Object { Write-Host "    not a release: $_" } }

# Each file is the one the build recorded, and signed as recorded: by the release certificate, timestamped
$expectedThumbprint = $null
if ($SignCertFile) {
    $expectedThumbprint = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path -LiteralPath $SignCertFile).Path).Thumbprint
}
elseif ($real) { Fail 'A release needs -SignCertFile, the certificate its installers must be signed with' }
# Only the product's download page and update manifest are ever replaced; any other name could
# be an installer that is already published
$manifestName = "$($info.product).json"
$replaced = @($info.replaced | Where-Object { $_ })
foreach ($file in $replaced) {
    if ($file.name -notin "$($info.product).html", $manifestName) { Fail "$sourceName's $InfoName asks to replace '$($file.name)', which is not this product's download page or update manifest" }
}
foreach ($file in @($info.files) + $replaced) {
    if ($file.name -notmatch '^[A-Za-z0-9._-]+$' -or $file.name -eq $InfoName) { Fail "$sourceName's $InfoName names a file '$($file.name)'" }
    if ($file.name -in "$($info.product).html", $manifestName -and $file -notin $replaced) { Fail "$sourceName's $InfoName lists '$($file.name)' as an installer" }
    $path = Join-Path $WorkDir $file.name
    try { & $fetch $file.name $path }
    catch { Fail "Could not get $($file.name) from ${sourceName}: $($_.Exception.Message)" }
    if ((Get-Sha256 $path) -ne $file.sha256) { Fail "$($file.name) from $sourceName is not the file the build recorded" }
    if (-not $file.signature) { Write-Host "    verified: $($file.name)"; continue }
    $signature = Get-SignatureRecord $path
    if ($info.signed) {
        if ($signature.status -ne 'Valid') { Fail "$($file.name): signature status $($signature.status)" }
        if (-not $signature.timestamped) { Fail "$($file.name): signed but not timestamped" }
        if ($expectedThumbprint -and $signature.thumbprint -ne $expectedThumbprint) {
            Fail "$($file.name): signed by certificate $($signature.thumbprint), not $expectedThumbprint"
        }
        Write-Host "    verified: $($file.name), signed and timestamped"
    }
    else { Write-Host "    verified: $($file.name), signature $($signature.status)" }
}

# The Git tag must be free, or already on this commit (a rerun). The version's own tag belongs
# to the first commit released with it; a later one is tagged with its short hash as well.
$gitHubHeaders = @{ Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28'; 'User-Agent' = 'pwiz-release' }
if ($gitHubToken) { $gitHubHeaders.Authorization = "Bearer $gitHubToken" }
function Get-TagCommit([string]$name) {
    try {
        $ref = Invoke-RestMethod -Uri "https://api.github.com/repos/$GitHubRepo/git/ref/tags/$name" -Headers $gitHubHeaders -TimeoutSec 60
        if ($ref.object.type -eq 'tag') { return (Invoke-RestMethod -Uri $ref.object.url -Headers $gitHubHeaders -TimeoutSec 60).object.sha }
        return $ref.object.sha
    }
    catch { if ($_.Exception.Response.StatusCode.value__ -ne 404) { Fail "Could not read tag $name of ${GitHubRepo}: $($_.Exception.Message)" } }
    return $null
}
$tagCommit = $null
if ($real) {
    $tagCommit = Get-TagCommit $tag
    if ($tagCommit -and $tagCommit -ne $info.commit) {
        Write-Host "    tag $tag is on commit $tagCommit, an earlier release of this version: this one is tagged $tag-$shortCommit"
        $tag = "$tag-$shortCommit"
        $tagCommit = Get-TagCommit $tag
        if ($tagCommit -and $tagCommit -ne $info.commit) { Fail "Tag $tag is already on commit $tagCommit, not $($info.commit)" }
    }
}

# The copy for users: -PublishTo, or its test subfolder for a test release. A WebDAV
# folder (https://) is written with the upload API key; anything else is
# a folder on disk.
$PublishTo = Initialize-PublishFolder $PublishTo
if (-not $PublishTo) { Write-Skipped "No -PublishTo folder is configured: $tag was not published for users" }
elseif ($isUrl -and -not $uploadKey) { Write-Skipped "No upload API key is configured: $tag was not uploaded to $PublishTo" }
else {
    $targetDir = if ($real) { $PublishTo.TrimEnd('/', '\') } else { Join-Target $PublishTo 'test' }
    if (-not $isUrl -and -not (Test-Path -LiteralPath $PublishTo -PathType Container)) {
        Fail "The folder $PublishTo is not reachable from $([Environment]::MachineName) as $([Environment]::UserName)"
    }
    # The download page is one name for every version, so a release replaces it, once the
    # installers it points at are in place
    $toReplace = foreach ($file in $replaced) {
        if ($file.name -eq $manifestName) { continue }   # composed below, not the build's copy
        $target = Join-Target $targetDir $file.name
        # skyline.ms takes no .html file over WebDAV, by any name-changing or writing request (403).
        # The page stays an artifact of the build; the install pages people use are wiki pages.
        if ($isUrl -and $file.name -like '*.html') {
            Write-Host "    not published to a WebDAV folder: $($file.name)"
            # What an earlier release left when it tried
            if (-not $DryRun) { try { Remove-Target "$target.partial" } catch { Write-Host "    could not remove $target.partial: $($_.Exception.Message)" } }
            continue
        }
        try { $existing = Get-TargetSha256 $target }
        catch { Fail "Could not check ${target}: $($_.Exception.Message)" }
        if ($existing -eq $file.sha256) { Write-Host "    already current: $($file.name)"; continue }
        $file
    }
    # The manifest: the published one with this release added, replaced last
    $manifestTarget = Join-Target $targetDir $manifestName
    $manifestPath = Join-Path $WorkDir $manifestName
    # The text of the published manifest, or $null when there is none
    function Get-PublishedManifestText {
        $download = Join-Path $WorkDir '.published-manifest'
        try {
            if ($isUrl) {
                $response = Invoke-WebDav GET $manifestTarget @{ OutFile = $download; PassThru = $true }
                if ($response.StatusCode -eq 200) { return Get-Content -Raw -LiteralPath $download }
                if ($response.StatusCode -ne 404) { throw "GET answered $($response.StatusCode)" }
            }
            elseif (Test-Path -LiteralPath $manifestTarget -PathType Leaf) { return Get-Content -Raw -LiteralPath $manifestTarget }
            return $null
        }
        finally { Remove-Item -LiteralPath $download -Force -ErrorAction SilentlyContinue }
    }
    try { $publishedText = Get-PublishedManifestText }
    catch { Fail "Could not read the published ${manifestTarget}: $($_.Exception.Message)" }
    $published = $null
    if ($publishedText) {
        try { $published = $publishedText | ConvertFrom-Json }
        catch { if (-not $AllowOlder) { Fail "$manifestTarget is not readable JSON ($($_.Exception.Message)). Replacing it, and losing its list of releases, needs -AllowOlder." } }
        if ($published -and -not $AllowOlder) {
            # A manifest that names no readable version cannot be shown to be older
            $liveVersion = "$($published.version)"
            if ($liveVersion -notmatch '^\d+(\.\d+){1,3}$') { Fail "$manifestTarget names version '$liveVersion', which cannot be compared with $($info.version). Replacing it needs -AllowOlder." }
            if ([version]$liveVersion -gt [version]$info.version) {
                Fail "$manifestTarget names version $liveVersion, newer than $($info.version). Going back to an earlier release needs -AllowOlder."
            }
        }
    }
    # A listed release this script cannot order would be lost from the list, its files left behind
    $unreadable = @($published.releases | Where-Object { $_ -and "$($_.version)" -notmatch '^\d+(\.\d+){1,3}$' } | ForEach-Object { "'$($_.version)'" })
    if ($unreadable.Count -gt 0) {
        if (-not $AllowOlder) { Fail "$manifestTarget lists a release this script cannot order: $($unreadable -join ', '). Dropping it from the list needs -AllowOlder." }
        Write-Skipped "$manifestTarget listed $($unreadable -join ', '), which this release drops from the list; its files stay in the folder"
    }
    $earlier = @($published.releases | Where-Object { $_ -and "$($_.version)" -match '^\d+(\.\d+){1,3}$' })
    # This release as it is already listed (a rerun), and the other releases of its version
    $key = Get-ReleaseKey $info
    $same = $earlier | Where-Object { (Get-ReleaseKey $_) -eq $key } | Select-Object -First 1
    $others = @($earlier | Where-Object { $_.version -eq $info.version -and (Get-ReleaseKey $_) -ne $key })
    # The name each file is published under: the build's, or with the short commit hash after
    # the version when the build's name belongs to another release of the version
    $toCopy = foreach ($file in $info.files) {
        $listedFile = $same.files | Where-Object { "$($_.sha256)" -eq $file.sha256 } | Select-Object -First 1
        if ($same -and -not $listedFile) {
            Fail "$manifestTarget already lists a release of commit $($info.commit), with other files than this build's $($file.name). Withdraw that release first to publish this build in its place."
        }
        $name = if ($listedFile) { "$($listedFile.name)" } else { $file.name }
        $target = Join-Target $targetDir $name
        try { $existing = Get-TargetSha256 $target }
        catch { Fail "Could not check ${target}: $($_.Exception.Message)" }
        # Not when this build's file is already there under the build's name, as after a
        # release that uploaded and then could not write the manifest
        if (-not $listedFile -and $existing -ne $file.sha256 -and ($others.Count -gt 0 -or $existing)) {
            if (-not $shortCommit) { Fail "$target belongs to another release of $($info.version), and this build records no commit to tell its files apart by" }
            $name = $file.name.Replace($info.version, "$($info.version)-$shortCommit")
            $target = Join-Target $targetDir $name
            try { $existing = Get-TargetSha256 $target }
            catch { Fail "Could not check ${target}: $($_.Exception.Message)" }
        }
        $file | Add-Member -NotePropertyName publishedName -NotePropertyValue $name -Force
        if (-not $existing) { $file; continue }
        if ($existing -eq $file.sha256) { Write-Host "    already there: $name"; continue }
        Fail "$target is a different file from this build's $($file.name), which is commit $($info.commit)"
    }
    # The tag is named as the files are, so that <Product>-<version> and the files of that
    # name are one commit even when the first release of the version was never tagged
    if ($real -and $shortCommit -and -not $tag.EndsWith("-$shortCommit") -and @($info.files | Where-Object { $_.publishedName -ne $_.name }).Count -gt 0) {
        $tag = "$tag-$shortCommit"
        $tagCommit = Get-TagCommit $tag
        if ($tagCommit -and $tagCommit -ne $info.commit) { Fail "Tag $tag is already on commit $tagCommit, not $($info.commit)" }
    }
    $entry = [ordered]@{
        version = $info.version
        date    = (Get-Date).ToString('yyyy-MM-dd')
        commit  = $info.commit
        files   = @($info.files | ForEach-Object { Get-ManifestFile $_ $WorkDir $_.publishedName })
    }
    # A rerun keeps the entry as it was published, with its date and its place in the list
    if ($same -and (Get-FileListKey $same.files) -eq (Get-FileListKey $entry.files)) { $entry = $same }
    # A rerun of a release that is no longer the current one of its version leaves the current one current
    $currentRelease = $entry
    if ($same -and -not $AllowOlder -and "$($published.version)" -eq $info.version -and $published.commit -and "$($published.commit)" -ne "$($info.commit)") {
        $listedCurrent = $earlier | Where-Object { "$($_.commit)" -eq "$($published.commit)" } | Select-Object -First 1
        if ($listedCurrent) { $currentRelease = $listedCurrent }
    }
    # The current release leads the releases of its version, also one gone back to
    $releases = @(if ($same -and $currentRelease -ne $entry) { Sort-Releases ($earlier | ForEach-Object { if ($_ -eq $same) { $entry } else { $_ } }) }
        else { Sort-Releases (@($entry) + ($earlier | Where-Object { $_ -ne $same })) })
    $manifest = [ordered]@{ format = 1; product = $info.product; version = "$($currentRelease.version)"; commit = "$($currentRelease.commit)"; releases = $releases }
    if ($published) { foreach ($property in $published.PSObject.Properties) { if (-not $manifest.Contains($property.Name)) { $manifest[$property.Name] = $property.Value } } }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    $manifestCurrent = $published -and ($published | ConvertTo-Json -Depth 8 -Compress) -eq ($manifest | ConvertTo-Json -Depth 8 -Compress)
    $manifestSummary = "$manifestName (version $($manifest.version)$(if ($manifest.commit) { " commit $(Get-ShortCommit $manifest.commit)" }), $($releases.Count) release$(if ($releases.Count -ne 1) { 's' }) listed)"
    if ($manifestCurrent) { Write-Host "    already current: $manifestSummary" }
    if ($DryRun) {
        $toCopy | ForEach-Object { Write-Host "    would publish to ${targetDir}: $($_.publishedName)" }
        $toReplace | ForEach-Object { Write-Host "    would replace in ${targetDir}: $($_.name)" }
        if (-not $manifestCurrent) { Write-Host "    would replace in ${targetDir}: $manifestSummary" }
    }
    else {
        # A failure removes what this run published, so a rerun is not blocked by its leftovers
        $published = [System.Collections.Generic.List[string]]::new()
        $current = $null
        try {
            if (-not $isUrl) { New-Item -ItemType Directory -Path $targetDir -Force | Out-Null }
            else {
                $response = Invoke-WebDav MKCOL $targetDir
                if ($response.StatusCode -notin 201, 405) { throw "MKCOL $targetDir answered $($response.StatusCode)" }
            }
            foreach ($file in $toCopy) {
                $current = Join-Target $targetDir $file.publishedName
                Publish-Target (Join-Path $WorkDir $file.name) $current $file.sha256 $published
                $current = $null
                Write-Host "    published to ${targetDir}: $($file.publishedName)"
            }
        }
        catch {
            $failure = $_.Exception.Message
            # Never the target itself unless this run placed it: another release may have, meanwhile
            foreach ($path in @($(if ($current) { "$current.partial" })) + $published) {
                if (-not $path) { continue }
                try { Remove-Target $path } catch { Write-Host "    could not remove ${path}: $($_.Exception.Message)" }
            }
            Fail "Publishing to $targetDir failed and was undone: $failure"
        }
        # The installers stay when this fails: they are this version's, and running the release again finishes it
        foreach ($file in $toReplace) {
            $target = Join-Target $targetDir $file.name
            try { Publish-Replacement (Join-Path $WorkDir $file.name) $target $file.sha256 }
            catch { Fail "Could not replace ${target}: $($_.Exception.Message). The installers are published; run the release again to finish it." }
            Write-Host "    replaced in ${targetDir}: $($file.name)"
        }
        if (-not $manifestCurrent) {
            # The manifest was composed before the installers were uploaded, which takes minutes.
            # Another release or a withdrawal since then would be undone by writing it now.
            try { $changed = (Get-PublishedManifestText) -ne $publishedText }
            catch { Fail "Could not read the published ${manifestTarget} again: $($_.Exception.Message). The installers are published; run the release again to finish it." }
            if ($changed) { Fail "$manifestTarget changed while this release was uploading. The installers are published; run the release again to add it to the manifest as it is now." }
            try { Publish-Replacement $manifestPath $manifestTarget (Get-Sha256 $manifestPath) }
            catch { Fail "Could not replace ${manifestTarget}: $($_.Exception.Message). The installers are published; run the release again to finish it." }
            Write-Host "    replaced in ${targetDir}: $manifestSummary"
        }
    }
}

# The Git tag
if (-not $real) { Write-Host "    no Git tag for a ${kind}: a release would tag $($info.commit) as $tag" }
elseif ($tagCommit) { Write-Host "    tag $tag is already on $($info.commit)" }
elseif ($DryRun) { Write-Host "    would tag $($info.commit) as $tag in $GitHubRepo" }
elseif (-not $gitHubToken) {
    Write-Skipped "No GitHub token is configured: tag commit $($info.commit) as $tag by hand (git tag $tag $($info.commit); git push origin $tag)"
}
else {
    $body = @{ ref = "refs/tags/$tag"; sha = $info.commit } | ConvertTo-Json
    try {
        Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$GitHubRepo/git/refs" -Headers $gitHubHeaders -Body $body -ContentType 'application/json' -TimeoutSec 60 | Out-Null
        Write-Host "    tagged $($info.commit) as $tag in $GitHubRepo"
    }
    # The installers are already published, so the release stands and is still archived
    catch { Write-Skipped "Could not tag $($info.commit) as $tag in $GitHubRepo ($($_.Exception.Message)): tag it by hand (git tag $tag $($info.commit); git push origin $tag)" }
}

# The archive: this build's own artifacts
if ($DryRun) { Write-Host "Dry run of a $(if ($real) { 'release' } else { 'test release' }): $tag was checked; nothing was copied, tagged or kept."; exit 0 }
if ($TeamCity) {
    # Only a release joins the archive; a test release keeps the record of what it checked
    Write-Host "##teamcity[publishArtifacts '$(Format-TcMessage $(if ($real) { "$WorkDir\*" } else { Join-Path $WorkDir $InfoName }))']"
    Write-Host "##teamcity[addBuildTag '$(Format-TcMessage $(if ($real) { $tag } else { "test-$tag" }))']"
    Write-Host "##teamcity[buildStatus text='$(Format-TcMessage "$(if ($real) { 'Released' } else { 'Test release of' }) $tag")']"
}
Write-Host "$(if ($real) { 'Released' } else { 'Test release of' }) ${tag}: $($info.files.Count) files in $WorkDir" -ForegroundColor Green
exit 0
