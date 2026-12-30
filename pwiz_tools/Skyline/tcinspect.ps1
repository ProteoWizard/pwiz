<#
.SYNOPSIS
    Run ReSharper code inspection over Skyline.sln and report it as its own GitHub status.

.DESCRIPTION
    This is the in-build replacement for the standalone "Skyline Code Inspection" TeamCity
    config. Inspection findings get their OWN GitHub commit status and never fail the build
    that runs the tests, so this script ALWAYS exits 0 and reports its verdict by posting the
    status itself.

    Posting from here rather than from a following TeamCity step is what lets the inspection
    sit anywhere in the build - including inside tcbuild.bat - and still have the status appear
    the moment it finishes, instead of whenever the enclosing step happens to end. It also
    means a 'pending' status can go up front, so the check shows on the PR while the inspection
    is still running. scripts/misc/smartBuildTrigger.py posts commit statuses the same way,
    with a token handed to it by TeamCity.

    Exiting 0 on a genuine failure would be dishonest, so a crashed or missing inspection is
    reported as state 'error' rather than quietly passing. The only outcome that reports
    'success' is a run that completed and found nothing at or above -Severity.

    The same status enforces the warning-free build. The Directory.Build.props files do not
    promote warnings to errors, because a promoted warning stops the build before any test runs -
    including one the commit did not cause, such as a NuGet advisory published overnight. Instead
    the pre-build below logs every restore and build warning, and any warning makes the status a
    failure just as an inspection finding does, leaving the build itself green. A TeamCity
    buildProblem would not do: it fails this step, and TeamCity then skips tcbuild.bat and every
    test, which is the outcome all of this exists to avoid. In the per-commit configuration this pre-build is
    the first compile after clean.bat, and build.bat builds on top of it incrementally, so this is
    the one place every compiler warning is emitted; an up-to-date project re-emits none.

    The report and the warnings log are written outside the checkout by default. tcbuild.bat
    fails the build when 'git status --porcelain' is non-empty at the end.

    The ReSharper command line tool is pinned in .config/dotnet-tools.json rather than taken
    from the TeamCity agent's bundled copy, so a developer running this locally and the CI
    agent analyze with the same version. The bundled agent tool trails by a release or two,
    which matters here: Skyline targets net10.0-windows, and only 2025.3 and later resolve
    net10.0 projects.

.EXAMPLE
    pwsh -File .\tcinspect.ps1

.EXAMPLE
    pwsh -File .\tcinspect.ps1 -Severity ERROR -UseExistingReport
#>
[CmdletBinding()]
param(
    [string] $Solution = (Join-Path $PSScriptRoot 'Skyline.sln'),
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [string] $Platform = 'x64',
    # Build with AutomatedBuild=true, as build.bat --automated does. TeamCity passes this so the
    # inspection's build matches the one build.bat then builds on top of - AutomatedBuild
    # changes every assembly's version stamp, so leaving it out forces a full rebuild.
    [switch] $AutomatedBuild,
    # Minimal severity to report, matching the -e=WARNING the standalone config has always used.
    [ValidateSet('INFO', 'HINT', 'SUGGESTION', 'WARNING', 'ERROR')] [string] $Severity = 'WARNING',
    [string] $ReportPath = (Join-Path ([System.IO.Path]::GetTempPath()) 'skyline-inspectcode/inspectcode_report.xml'),
    # Built before inspectcode loads the solution, and built with the SAME Platform the
    # inspection runs under. ReSharper resolves a project reference pointing outside the
    # solution through the referenced project's output assembly, and it evaluates that project
    # with the properties given here: under Platform=x64 it looks in bin\x64\Release, which on
    # a cold agent is empty, so every pwiz-sharp type goes unresolved and the project model
    # keeps that state for the whole run. Measured on this tree with the x64 outputs deleted:
    # 442 unresolved references, and the same 65 errors and 2347 warnings build #285 reported.
    # Building x64 first clears them. Building AnyCPU instead fixes nothing - it fills
    # bin\Release, which is not where the inspection looks (build #298).
    #
    # Skyline.csproj is the hub - ProteowizardWrapper and its fifteen, Bruker.PrmScheduling,
    # and the tool projects all hang off it - and a csproj build passes Platform down the whole
    # reference graph. The rest are build.bat's other BUILD_TARGET projects plus SkylineTester,
    # which it builds for the distro zips. They are listed because build.bat builds on top of
    # this pre-build: a project it compiles first here has its warnings logged, while one left to
    # inspectcode's own solution build would be compiled with no warnings log, and build.bat would
    # then find it up to date and emit none. Keep this list in step with build.bat's.
    #
    # The last three are SkylineTester's DistroZipPrereq items, which nothing above references:
    # SkylineTester builds them only for build.bat's DistroZips step, so without them here the
    # nightly pair is compiled by inspectcode (they are in Skyline.sln) and BlibToMs2 by the zip
    # step, both with no warnings log. Keep them in step with SkylineTester.csproj's list.
    [string[]] $PreBuild = (@(
        'Skyline.csproj'
        'CommonTest\CommonTest.csproj'
        'Test\Test.csproj'
        'TestData\TestData.csproj'
        'TestFunctional\TestFunctional.csproj'
        'TestConnected\TestConnected.csproj'
        'TestTutorial\TestTutorial.csproj'
        'TestPerf\TestPerf.csproj'
        'TestRunner\TestRunner.csproj'
        'SkylineTester\SkylineTester.csproj'
        'SkylineNightly\SkylineNightly.csproj'
        'SkylineNightlyShim\SkylineNightlyShim.csproj'
        '..\BiblioSpec\src\BlibToMs2\BlibToMs2.csproj'
    ) | ForEach-Object { Join-Path $PSScriptRoot $_ }),
    # Every warning the pre-build logs, restore (NuGet audit) included. With -UseExistingReport
    # the log a previous run left here is read instead.
    [string] $BuildWarningsPath = (Join-Path ([System.IO.Path]::GetTempPath()) 'skyline-inspectcode/build-warnings.log'),
    # Empty by default: with the references resolved there is nothing left for an exclusion of
    # the ported sandbox to hide.
    [string[]] $Exclude = @(),
    # Parse a report a previous run left behind instead of running inspectcode again. The
    # inspection takes several minutes; this is how you iterate on the reporting.
    [switch] $UseExistingReport,

    # GitHub reporting. These come from TeamCity; with no token the script just prints its
    # verdict, which is what a developer running it locally wants.
    [string] $CommitSha = $env:BUILD_VCS_NUMBER,
    [string] $StatusContext = 'Skyline code inspection',
    [string] $TargetUrl = $env:INSPECTION_TARGET_URL,
    [string] $Repository = 'ProteoWizard/pwiz'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# PowerShell 7.4 and later turn a native command's non-zero exit into a terminating error when
# $ErrorActionPreference is 'Stop'. That would take inspectcode's "I found problems" exit code
# and turn it into a failed build step, which is the one thing this script must never do.
$PSNativeCommandUseErrorActionPreference = $false

# Format-TcValue, Publish-GitHubStatus and the build-warnings check, shared with the pwiz-sharp
# tcinspect.ps1. Loaded before anything that reports, since every report goes through it; if it
# cannot load there is no way to post a verdict, and the step must still not fail the build.
try {
    Import-Module (Join-Path $PSScriptRoot '..\..\scripts\BuildWarnings.psm1') -Force
} catch {
    Write-Host "##teamcity[message text='Could not load scripts/BuildWarnings.psm1; code inspection did not run' status='WARNING']"
    exit 0
}

function Send-GitHubStatus([string] $state, [string] $description) {
    Publish-GitHubStatus -State $state -Description $description -Context $StatusContext `
                         -CommitSha $CommitSha -TargetUrl $TargetUrl -Repository $Repository
}

# The single exit point. Every path lands here, and every path exits 0: this step must never be
# the reason the Skyline build goes red.
function Complete-Inspection([string] $state, [string] $summary) {
    # GitHub truncates a commit status description at 140 characters; a tool's exception text
    # runs well past that, so cut it here where the tail can still be read in the build log.
    if ($summary.Length -gt 140) { $summary = $summary.Substring(0, 137) + '...' }
    Write-Host "Code inspection: $state - $summary"
    # The build stays green while this status goes red, so a reader following the GitHub link
    # lands on a passing build. Appending the reason to the build's status text says why on the
    # TeamCity overview without failing the build. TeamCity fills {build.status.text} in when the
    # build finishes, so test counts and failures still appear ahead of it.
    if ($state -eq 'failure' -or $state -eq 'error') {
        $label = if ($state -eq 'failure') { 'failed' } else { 'error' }
        Write-Host "##teamcity[buildStatus text='{build.status.text}; $(Format-TcValue "$StatusContext $label`: $summary")']"
    }
    Send-GitHubStatus $state $summary
    exit 0
}

# Where the published build-warnings log can be downloaded, worked out from TargetUrl, the build's
# overview page (https://server/buildConfiguration/<type>/<id>?guest=1). A URL in any other form
# is returned unchanged.
function Get-BuildWarningsLogUrl([string] $buildUrl, [string] $artifactPath) {
    if ($buildUrl -match '^(?<server>https?://[^/]+)/buildConfiguration/(?<type>[^/?]+)/(?<id>\d+)/?(?<query>\?.*)?$') {
        return "$($Matches['server'])/repository/download/$($Matches['type'])/$($Matches['id']):id/$artifactPath$($Matches['query'])"
    }
    return $buildUrl
}

# 'NU1902: log4net 3.4.0 x80, CS0618 x3', at most three groups, for a description GitHub cuts at
# 140 characters; the build log lists every warning.
function Format-WarningGroups([object[]] $groups) {
    $shown = @($groups | Select-Object -First 3 | ForEach-Object {
        if ($_.Package) { "$($_.Code): $($_.Package) x$($_.Count)" } else { "$($_.Code) x$($_.Count)" }
    })
    if ($groups.Count -gt 3) { $shown += "$($groups.Count - 3) more" }
    return $shown -join ', '
}

try {
    $Solution = [System.IO.Path]::GetFullPath($Solution)
    $ReportPath = [System.IO.Path]::GetFullPath($ReportPath)
    $BuildWarningsPath = [System.IO.Path]::GetFullPath($BuildWarningsPath)

    foreach ($outputDir in @((Split-Path -Parent $ReportPath), (Split-Path -Parent $BuildWarningsPath))) {
        if ($outputDir -and -not (Test-Path $outputDir)) {
            New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
        }
    }

    $failedPreBuilds = @()
    if (-not $UseExistingReport) {
        if (Test-Path $ReportPath) { Remove-Item $ReportPath -Force }
        if (Test-Path $BuildWarningsPath) { Remove-Item $BuildWarningsPath -Force }

        # Up front, so the check appears on the PR straight away rather than minutes in.
        Send-GitHubStatus 'pending' 'Running ReSharper inspection'

        Write-Host "##teamcity[progressMessage 'Restoring the ReSharper command line tool']"
        # 'dotnet jb' below resolves the tool manifest by walking up from the CURRENT directory,
        # and the manifest is under pwiz_tools/Skyline while CI runs this from the checkout root.
        # Both calls therefore run from the script's own directory.
        Push-Location $PSScriptRoot
        try {
            & dotnet tool restore
            if ($LASTEXITCODE -ne 0) {
                Complete-Inspection 'error' "dotnet tool restore failed with code $LASTEXITCODE; inspection did not run"
            }

            # Shared by the pre-build and inspectcode's own solution build, and kept in step with
            # build.bat's MSBUILD_PROPS: build.bat builds this same x64 tree afterwards, and any
            # property that differs turns that incremental build into a full one.
            $buildProperties = [ordered]@{
                Configuration = $Configuration
                Platform = $Platform
                IAgreeToVendorLicenses = 'true'
            }
            if ($AutomatedBuild) { $buildProperties.AutomatedBuild = 'true' }

            $warningsLogger = Get-BuildWarningsLoggerArgs $BuildWarningsPath
            foreach ($project in @($PreBuild | Where-Object { -not [string]::IsNullOrEmpty($_) })) {
                $projectName = Split-Path -Leaf $project
                Write-Host "##teamcity[progressMessage 'Building $projectName for the inspection']"
                Write-Host "##teamcity[blockOpened name='pre-build $projectName']"
                & dotnet build $project @($buildProperties.GetEnumerator() | ForEach-Object { "-p:$($_.Key)=$($_.Value)" }) @warningsLogger
                $preBuildExit = $LASTEXITCODE
                Write-Host "##teamcity[blockClosed name='pre-build $projectName']"
                # Not fatal, and not silent: the inspection still runs, it just reports every
                # out-of-solution type as unresolved. Saying so here is what tells that apart
                # from a real finding when the error count comes back high. It does decide the
                # verdict, though: a failed compile stops the projects that depend on the failed
                # one, inspectcode then compiles those without the warnings logger, and build.bat
                # finds them up to date - so their warnings were never checked.
                if ($preBuildExit -ne 0) {
                    Write-Host "##teamcity[message text='Pre-build of $(Format-TcValue $project) failed with code $preBuildExit; out-of-solution references will not resolve' status='WARNING']"
                    $failedPreBuilds += $projectName
                }
            }

            Write-Host "##teamcity[progressMessage 'inspectcode over Skyline.sln']"
            # inspectcode prints a line per file inspected - thousands of them. Fold them so
            # the build log stays readable, but keep them: when a project fails to load, its
            # error is in there and nowhere else.
            Write-Host "##teamcity[blockOpened name='inspectcode']"
            # --no-swea matches the standalone config: solution-wide analysis roughly doubles the
            # runtime, and its findings are largely the ones Skyline.sln.DotSettings silences.
            # inspectcode builds the solution itself (--build is its default). --no-build is not
            # an option even when the tree is already built: Skyline.csproj removes
            # ProtocolBuffers\GeneratedCode\** at evaluation and re-injects it inside the
            # GenerateProtobufCode target, so skipping the build loses every generated type.
            $inspectArgs = @(
                $Solution
                "-o=$ReportPath"
                '-f=Xml'
                '--no-swea'
                "-e=$Severity"
                "--properties:$(($buildProperties.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ';')"
            )
            if ($Exclude.Count -gt 0) { $inspectArgs += "--exclude=$($Exclude -join ';')" }
            # inspectcode notes every out-of-solution project reference it resolves through the
            # output assembly the pre-build made - once per referencing project and again on each
            # project model load, about 700 lines on stderr that TeamCity shows as errors. That
            # fallback is the intended outcome, so those lines are counted and summed up in one
            # line; every other line passes through, stderr to stderr. Before PowerShell 7.2, a
            # stderr line redirected into the pipeline obeys $ErrorActionPreference, and under
            # 'Stop' the first one would end the inspection, so the call runs under 'Continue'.
            $fallbackProjects = @{}
            $fallbackMessages = 0
            & { $ErrorActionPreference = 'Continue'; & dotnet jb inspectcode @inspectArgs 2>&1 } | ForEach-Object {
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
            $inspectExit = $LASTEXITCODE
            if ($fallbackMessages -gt 0) {
                Write-Host ("inspectcode resolved {0} projects outside the solution through their output assemblies ({1} messages): {2}" -f
                            $fallbackProjects.Count, $fallbackMessages, (($fallbackProjects.Keys | Sort-Object) -join ', '))
            }
            Write-Host "##teamcity[blockClosed name='inspectcode']"
        } finally {
            Pop-Location
        }

        if ($inspectExit -ne 0) {
            Complete-Inspection 'error' "inspectcode exited with code $inspectExit"
        }
    }

    if (-not (Test-Path $ReportPath)) {
        Complete-Inspection 'error' 'inspectcode produced no report'
    }

    # Keep TeamCity's Inspections tab populated exactly as the standalone config populated it,
    # and keep the raw report downloadable - the tab summarises, the XML is what you diff.
    Write-Host ("##teamcity[importData type='ReSharperInspectCode' path='{0}']" -f (Format-TcValue $ReportPath))
    Write-Host ("##teamcity[publishArtifacts '{0} =>.teamcity/skyline-inspectcode']" -f (Format-TcValue $ReportPath))

    [xml] $report = Get-Content -LiteralPath $ReportPath -Raw

    # Severity lives on the IssueType definition; an individual Issue may override it.
    $severityOfType = @{}
    foreach ($issueType in $report.SelectNodes('//IssueTypes/IssueType')) {
        $severityOfType[$issueType.GetAttribute('Id')] = $issueType.GetAttribute('Severity')
    }

    $issues = @($report.SelectNodes('//Issues/Project/Issue'))
    $bySeverity = @{}
    $byType = @{}
    foreach ($issue in $issues) {
        $typeId = $issue.GetAttribute('TypeId')
        $issueSeverity = $issue.GetAttribute('Severity')
        if ([string]::IsNullOrEmpty($issueSeverity)) { $issueSeverity = $severityOfType[$typeId] }
        if ([string]::IsNullOrEmpty($issueSeverity)) { $issueSeverity = 'UNKNOWN' }
        if (-not $bySeverity.ContainsKey($issueSeverity)) { $bySeverity[$issueSeverity] = 0 }
        if (-not $byType.ContainsKey($typeId)) { $byType[$typeId] = 0 }
        $bySeverity[$issueSeverity]++
        $byType[$typeId]++
    }

    $total = $issues.Count
    if ($total -gt 0) {
        Write-Host ''
        Write-Host "$total inspection finding(s) at $Severity or above, most frequent first:"
        foreach ($entry in ($byType.GetEnumerator() | Sort-Object -Property Value -Descending | Select-Object -First 25)) {
            Write-Host ("  {0,5}  {1} [{2}]" -f $entry.Value, $entry.Key, $severityOfType[$entry.Key])
        }
        Write-Host ''
        # Enough individual findings to act on without opening the Inspections tab.
        foreach ($issue in ($issues | Select-Object -First 100)) {
            Write-Host ("  {0}({1}): {2} - {3}" -f $issue.GetAttribute('File'), $issue.GetAttribute('Line'),
                                                   $issue.GetAttribute('TypeId'), $issue.GetAttribute('Message'))
        }
        if ($total -gt 100) { Write-Host "  ... and $($total - 100) more; see the Inspections tab" }
    }

    $artifactDir = '.teamcity/skyline-inspectcode'
    $buildWarningCount = Write-BuildWarnings -LogPath $BuildWarningsPath -ArtifactDir $artifactDir

    $verdict = @()
    $hint = $null
    # No log after a pre-build means no evidence the build is warning-free, so it cannot pass.
    # -UseExistingReport may have no log to read, which only matters to whoever is iterating.
    if ($null -eq $buildWarningCount -and -not $UseExistingReport) { $verdict += 'build warnings not checked' }
    if ($buildWarningCount -gt 0) {
        $warningGroups = @(Get-BuildWarningGroups -LogPath $BuildWarningsPath)
        $verdict += "$buildWarningCount build warnings ($(Format-WarningGroups $warningGroups))"
        # A NuGet advisory arrives with no change to the code - it is published against a
        # package already in use - and is often fixed on master first, so say both ways out.
        if (@($warningGroups | Where-Object { -not $_.IsAdvisory }).Count -eq 0) {
            $hint = 'update the package, or merge master if it is already updated there'
        }
        # The warnings are what the reader needs; the build overview shows none of them.
        $TargetUrl = Get-BuildWarningsLogUrl $TargetUrl "$artifactDir/$(Split-Path -Leaf $BuildWarningsPath)"
    }
    if ($total -gt 0) {
        $counts = ($bySeverity.GetEnumerator() | Sort-Object -Property Key |
                   ForEach-Object { "$($_.Value) $($_.Key.ToLowerInvariant())" }) -join ', '
        $verdict += "$total inspection issues ($counts)"
    } elseif ($verdict.Count -gt 0) {
        # Said outright, so a red status that is only build warnings reads as that at a glance.
        $verdict += '0 inspection issues'
    }
    # Last, where the 140-character cut takes it first.
    if ($hint) { $verdict += $hint }

    # Ahead of the rest of the verdict: GitHub cuts the description at 140 characters.
    if ($failedPreBuilds.Count -gt 0) {
        $verdict = @("pre-build of $($failedPreBuilds -join ', ') failed; build warnings not fully checked") + $verdict
        Complete-Inspection 'error' ($verdict -join '; ')
    }
    if ($verdict.Count -eq 0) {
        Complete-Inspection 'success' "No build warnings and no inspection issues at $Severity or above"
    }
    Complete-Inspection 'failure' ($verdict -join '; ')
} catch {
    # Anything unforeseen still has to leave a verdict behind rather than a failed build step.
    Complete-Inspection 'error' "code inspection threw: $($_.Exception.Message)"
}
