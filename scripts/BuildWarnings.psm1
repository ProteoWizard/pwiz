<#
.SYNOPSIS
    The post-build warning check shared by tcinspect.ps1 (pwiz-sharp, Core Windows) and
    pwiz_tools/Skyline/tcinspect.ps1 (Skyline).

.DESCRIPTION
    The Directory.Build.props files do not promote warnings to errors, because a promoted warning
    stops the build before any test runs - including one the commit did not cause, such as a NuGet
    advisory published overnight. Instead each tcinspect.ps1 pre-builds with the warnings-only file
    logger from Get-BuildWarningsLoggerArgs, before the build step builds on top of it
    incrementally, reads the log back with Write-BuildWarnings, and reports the verdict in its own
    GitHub commit status through Publish-GitHubStatus. Warnings turn that one check red; the
    TeamCity build and its own status are unaffected. Publish-BuildWarningInspections also lists
    each warning on the TeamCity build's Code Inspection tab, which does not fail the build either.

    The rest is reporting both scripts share: Get-BuildWarningVerdict words the warnings for the
    status description, Write-InspectionBuildStatus repeats a red verdict on the green build's
    status text, Get-BuildWarningsLogUrl points the status at the published warnings log, and
    Invoke-InspectCode runs inspectcode with its out-of-solution reference notes summed up.
#>

Set-StrictMode -Version Latest

# TeamCity service message values escape these six.
function Format-TcValue([string] $text) {
    if ([string]::IsNullOrEmpty($text)) { return '' }
    return $text.Replace('|', '||').Replace("'", "|'").Replace("`n", '|n').Replace("`r", '|r').Replace('[', '|[').Replace(']', '|]')
}

# A second, warnings-only file logger next to the console one, for every restore and build that
# writes to the same log - hence 'append'. The logger creates the file on its first build,
# warnings or not.
function Get-BuildWarningsLoggerArgs([string] $LogPath) {
    return @('-fl9', "-flp9:warningsonly;logfile=$LogPath;append;verbosity=minimal")
}

# file(line,column): warning CODE: message [project] - MSBuild's form for every warning, with
# the location, the line and the project each optional.
$script:WarningPattern = '^\s*(?<file>.+?)(?:\((?<line>\d+)(?:,\d+)*\))?\s*:\s*warning\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(?:\s+\[(?<project>[^\[\]]+)\])?\s*$'

# The NuGet audit codes for a package with a known vulnerability, low to critical. NU1900 (audit
# data could not be fetched) and NU1905 (audit source) are not among them: updating a package
# does not clear those.
$script:AdvisoryCodes = @('NU1901', 'NU1902', 'NU1903', 'NU1904')

# The distinct warnings in $LogPath, as Write-BuildWarnings counts them.
function Get-UniqueWarningLines([string] $LogPath) {
    return @(Get-Content -LiteralPath $LogPath |
             Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
             ForEach-Object { ($_ -replace '\s+\[[^\]]+\]\s*$', '').Trim() } |
             Sort-Object -Unique)
}

# The warnings Write-BuildWarnings counts, grouped by code and, for a NuGet vulnerability
# advisory, by package as well, most frequent first. Each group has Code, Package ('log4net
# 3.4.0', or $null when the warning is not an advisory), Count, and IsAdvisory. A line that is
# not in MSBuild's warning form is grouped under the code '?'. With no log it returns nothing.
function Get-BuildWarningGroups {
    param([Parameter(Mandatory)] [string] $LogPath)
    if (-not (Test-Path $LogPath)) { return @() }
    $groups = [ordered]@{}
    foreach ($warning in Get-UniqueWarningLines $LogPath) {
        $code = '?'
        $package = $null
        if ($warning -match $script:WarningPattern) {
            $code = $Matches['code'].ToUpperInvariant()
            if ($script:AdvisoryCodes -contains $code -and
                $Matches['message'] -match "^Package '(?<name>[^']+)' (?<version>\S+) ") {
                $package = "$($Matches['name']) $($Matches['version'])"
            }
        }
        $key = "$code|$package"
        if (-not $groups.Contains($key)) {
            $groups[$key] = [pscustomobject]@{
                Code = $code; Package = $package; Count = 0; IsAdvisory = ($null -ne $package)
            }
        }
        $groups[$key].Count++
    }
    return @($groups.Values | Sort-Object -Property Count -Descending)
}

# '1 build warning', '80 build warnings'.
function Format-Count([int] $Count, [string] $Noun) {
    if ($Count -eq 1) { return "1 $Noun" }
    return "$Count ${Noun}s"
}

# The build-warnings part of an inspection status for the $Count warnings in $LogPath, with the
# largest groups from Get-BuildWarningGroups: '80 build warnings (NU1902: log4net 3.4.0 x80)'. At
# most three groups are named, since GitHub cuts a status description at 140 characters; the
# build log lists every warning. Hint is how to clear them when every one is a NuGet vulnerability
# advisory - published against a package already in use, with no change to the code, and often
# fixed on master first - and $null otherwise.
function Get-BuildWarningVerdict {
    param(
        [Parameter(Mandatory)] [string] $LogPath,
        [Parameter(Mandatory)] [int] $Count
    )
    $groups = @(Get-BuildWarningGroups -LogPath $LogPath)
    $shown = @($groups | Select-Object -First 3 | ForEach-Object {
        if ($_.Package) { "$($_.Code): $($_.Package) x$($_.Count)" } else { "$($_.Code) x$($_.Count)" }
    })
    if ($groups.Count -gt 3) { $shown += "$($groups.Count - 3) more" }
    $text = Format-Count $Count 'build warning'
    if ($shown.Count -gt 0) { $text += " ($($shown -join ', '))" }
    $hint = $null
    if ($groups.Count -gt 0 -and @($groups | Where-Object { -not $_.IsAdvisory }).Count -eq 0) {
        $hint = 'update the package, or merge master if it is already updated there'
    }
    return [pscustomobject]@{ Text = $text; Hint = $hint }
}

# An inspection's GitHub status can go red while the TeamCity build that ran it stays green, so a
# reader following the status link lands on a passing build. Appending the reason to the build's
# status text says why on the TeamCity overview without failing the build. TeamCity fills
# {build.status.text} in when the build finishes, so test counts and failures still lead.
function Write-InspectionBuildStatus {
    param(
        [Parameter(Mandatory)] [string] $Context,
        [Parameter(Mandatory)] [string] $State,
        [Parameter(Mandatory)] [string] $Summary
    )
    if ($State -ne 'failure' -and $State -ne 'error') { return }
    $label = if ($State -eq 'failure') { 'failed' } else { 'error' }
    Write-Host "##teamcity[buildStatus text='{build.status.text}; $(Format-TcValue "$Context $label`: $Summary")']"
}

# Where a published build-warnings log can be downloaded, worked out from the build's overview
# URL (https://server/buildConfiguration/<type>/<id>?guest=1, as INSPECTION_TARGET_URL gives it)
# and the path it was published to. A URL in any other form is returned unchanged.
function Get-BuildWarningsLogUrl {
    param(
        [string] $BuildUrl,
        [Parameter(Mandatory)] [string] $ArtifactPath
    )
    if ($BuildUrl -match '^(?<server>https?://[^/]+)/buildConfiguration/(?<type>[^/?]+)/(?<id>\d+)/?(?<query>\?.*)?$') {
        return "$($Matches['server'])/repository/download/$($Matches['type'])/$($Matches['id']):id/$ArtifactPath$($Matches['query'])"
    }
    return $BuildUrl
}

# Runs 'dotnet jb inspectcode' from the current directory and returns its exit code. inspectcode
# notes every out-of-solution project reference it resolves through the referenced project's
# output assembly - once per referencing project and again on each project model load, about 700
# lines on stderr for Skyline.sln, which TeamCity shows as errors. A pre-build makes that fallback
# the intended outcome, so those lines are counted and summed up in one line; every other line
# passes through, stderr to stderr. Before PowerShell 7.2 a stderr line redirected into the
# pipeline obeys $ErrorActionPreference, and under 'Stop' the first one would end the run, so the
# call runs under 'Continue'.
function Invoke-InspectCode {
    param([Parameter(Mandatory)] [string[]] $Arguments)
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    $fallbackProjects = @{}
    $fallbackMessages = 0
    & dotnet jb inspectcode @Arguments 2>&1 | ForEach-Object {
        $line = "$_"
        if ($line -match "Referenced project '(?<name>[^']+)' not found in the solution, switched to output assembly") {
            $fallbackProjects[$Matches['name']] = $true
            $fallbackMessages++
        } elseif ($_ -is [System.Management.Automation.ErrorRecord]) {
            [Console]::Error.WriteLine($line)
        } else {
            Write-Host $line
        }
    }
    $exitCode = $LASTEXITCODE
    if ($fallbackMessages -gt 0) {
        Write-Host ("inspectcode resolved {0} outside the solution through their output assemblies ({1}): {2}" -f
                    (Format-Count $fallbackProjects.Count 'project'), (Format-Count $fallbackMessages 'message'),
                    (($fallbackProjects.Keys | Sort-Object) -join ', '))
    }
    return $exitCode
}

# Prints the warnings in $LogPath and returns their count, or $null when there is no log - no
# build ran under the logger, so there is no evidence either way. Restore warnings are logged
# twice - by the restore and again when the build replays them - and a source file shared between
# projects warns once per project, so each line is compared without the trailing ' [project]' a
# compiler warning carries.
function Write-BuildWarnings {
    param(
        [Parameter(Mandatory)] [string] $LogPath,
        [Parameter(Mandatory)] [string] $ArtifactDir
    )
    if (-not (Test-Path $LogPath)) {
        Write-Host "##teamcity[message text='No build warnings log at $(Format-TcValue $LogPath); build warnings were not checked' status='WARNING']"
        return $null
    }
    $warnings = @(Get-UniqueWarningLines $LogPath)
    Write-Host ("##teamcity[publishArtifacts '{0} => {1}']" -f (Format-TcValue $LogPath), $ArtifactDir)
    if ($warnings.Count -eq 0) {
        Write-Host 'No build warnings.'
        return 0
    }
    Write-Host ''
    Write-Host "$($warnings.Count) build warning(s); fix them, or demote one with NoWarn and a comment saying why:"
    foreach ($warning in $warnings) { Write-Host "  $warning" }
    return $warnings.Count
}

# Reports each warning in $LogPath as a TeamCity inspection, so the build's Code Inspection tab
# lists them; otherwise they can be read only in the build log. An inspection does not fail the
# build, which a buildProblem would. TeamCity files an inspection under a path relative to the
# checkout, so a warning raised in a file outside it - MSB3270 points at the SDK's
# Microsoft.Common.CurrentVersion.targets - is filed under the project that raised it, with the
# original location kept in the message. Not for a build that also imports a ReSharper report,
# whose inspections already fill that tab.
function Publish-BuildWarningInspections {
    param(
        [Parameter(Mandatory)] [string] $LogPath,
        [string] $RepoRoot = (Split-Path -Parent $PSScriptRoot)
    )
    if (-not (Test-Path $LogPath)) { return }
    $root = [System.IO.Path]::GetFullPath($RepoRoot).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    # A checkout-relative path with forward slashes, or $null for a path outside the checkout.
    function Get-CheckoutPath([string] $path) {
        if ([string]::IsNullOrWhiteSpace($path)) { return $null }
        try { $full = [System.IO.Path]::GetFullPath($path.Trim()) } catch { return $null }
        if (-not $full.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) { return $null }
        return $full.Substring($root.Length).Replace('\', '/')
    }

    $pattern = $script:WarningPattern
    $declaredTypes = @{}
    $reported = @{}
    foreach ($entry in Get-Content -LiteralPath $LogPath) {
        if ($entry -notmatch $pattern) { continue }
        $code = $Matches['code'].ToUpperInvariant()
        $message = $Matches['message']
        $line = $Matches['line']
        $file = Get-CheckoutPath $Matches['file']
        if ($null -eq $file) {
            $file = Get-CheckoutPath $Matches['project']
            $location = $Matches['file'].Trim()
            if ($line) { $location += "($line)" }
            $message = "$message ($location)"
            $line = $null
        }
        if ($null -eq $file) { $file = $Matches['file'].Trim() }

        # The same warning arrives once per project that compiles a shared file, and a restore
        # warning twice.
        $key = "$code|$file|$line|$message"
        if ($reported.ContainsKey($key)) { continue }
        $reported[$key] = $true

        if (-not $declaredTypes.ContainsKey($code)) {
            $declaredTypes[$code] = $true
            Write-Host ("##teamcity[inspectionType id='{0}' name='{0}' category='Build warnings' description='Compiler, restore or MSBuild warning {0}']" -f (Format-TcValue $code))
        }
        $lineAttribute = if ($line) { " line='$line'" } else { '' }
        Write-Host ("##teamcity[inspection typeId='{0}' message='{1}' file='{2}'{3} SEVERITY='WARNING']" -f
            (Format-TcValue $code), (Format-TcValue $message), (Format-TcValue $file), $lineAttribute)
    }
}

# Posts a GitHub commit status. Never throws and never retries: a status that fails to post is
# worth a warning in the log, not a failed build. The token is a TeamCity credentialsJSON value,
# so it is never echoed. Without a token or commit - a developer running a tcinspect.ps1 locally -
# it says so and posts nothing.
function Publish-GitHubStatus {
    param(
        [Parameter(Mandatory)] [ValidateSet('pending', 'success', 'failure', 'error')] [string] $State,
        [Parameter(Mandatory)] [string] $Description,
        [Parameter(Mandatory)] [string] $Context,
        [string] $CommitSha,
        [string] $TargetUrl,
        [string] $Repository = 'ProteoWizard/pwiz'
    )
    # GitHub truncates a commit status description at 140 characters; cut it here, where the
    # tail can still be read in the build log.
    if ($Description.Length -gt 140) { $Description = $Description.Substring(0, 137) + '...' }
    $missing = @()
    if ([string]::IsNullOrEmpty($env:GITHUB_STATUS_TOKEN)) { $missing += 'GITHUB_STATUS_TOKEN' }
    if ([string]::IsNullOrEmpty($CommitSha)) { $missing += 'BUILD_VCS_NUMBER' }
    if ($missing.Count -gt 0) {
        Write-Host "  (not posting '$State' to '$Context': $($missing -join ' and ') $(if ($missing.Count -gt 1) { 'are' } else { 'is' }) empty)"
        return
    }
    $body = @{ state = $State; context = $Context; description = $Description }
    if (-not [string]::IsNullOrEmpty($TargetUrl)) { $body['target_url'] = $TargetUrl }
    try {
        Invoke-RestMethod -Method Post -ContentType 'application/json' `
            -Uri "https://api.github.com/repos/$Repository/statuses/$CommitSha" `
            -Headers @{ Authorization = "Bearer $env:GITHUB_STATUS_TOKEN" } `
            -Body ($body | ConvertTo-Json -Compress) | Out-Null
        Write-Host "  posted '$State' to GitHub status '$Context' on $CommitSha"
    } catch {
        Write-Host "##teamcity[message text='Could not post the $(Format-TcValue $Context) status: $(Format-TcValue $_.Exception.Message)' status='WARNING']"
    }
}

Export-ModuleMember -Function Format-TcValue, Format-Count, Get-BuildWarningsLoggerArgs, Write-BuildWarnings,
    Get-BuildWarningGroups, Get-BuildWarningVerdict, Get-BuildWarningsLogUrl, Write-InspectionBuildStatus,
    Invoke-InspectCode, Publish-BuildWarningInspections, Publish-GitHubStatus
