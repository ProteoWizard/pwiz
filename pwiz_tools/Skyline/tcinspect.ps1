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

    In the per-commit configuration the two halves run apart. The pre-build is the build step
    before tcbuild.bat (-PreBuildOnly), because everything after it builds on it. inspectcode
    then takes five minutes on a tree that is already built, and nothing waits on its result, so
    build.bat --background-inspection starts it (-StartInBackground) once the build is staged and
    the tests can begin, and collects it (-WaitForBackground) when they are done.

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

    # The two halves, so that inspectcode can run alongside the tests (see .DESCRIPTION):
    # -PreBuildOnly compiles and logs warnings, then exits without a verdict; -InspectOnly runs
    # inspectcode on the tree that compile left and reports the verdict for both.
    [switch] $PreBuildOnly,
    [switch] $InspectOnly,
    # Launch -InspectOnly as a separate process with its output in -BackgroundLogPath, and return
    # at once; -WaitForBackground waits for that process and copies its output into this log,
    # which is when TeamCity sees its importData and publishArtifacts messages.
    [switch] $StartInBackground,
    [switch] $WaitForBackground,
    [string] $BackgroundLogPath = (Join-Path ([System.IO.Path]::GetTempPath()) 'skyline-inspectcode/background.log'),
    # The pre-builds that failed, handed from -PreBuildOnly to -InspectOnly, whose verdict
    # depends on them.
    [string] $FailedPreBuildsPath = (Join-Path ([System.IO.Path]::GetTempPath()) 'skyline-inspectcode/failed-prebuilds.txt'),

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
    Send-GitHubStatus $state $summary
    exit 0
}

$backgroundPidPath = "$BackgroundLogPath.pid"
if ($StartInBackground) {
    try {
        $logDir = Split-Path -Parent ([System.IO.Path]::GetFullPath($BackgroundLogPath))
        if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
        # Start-Process joins these with spaces, so every value is quoted here
        $childArgs = @('-NoProfile', '-File', "`"$PSCommandPath`"", '-InspectOnly',
                       '-Configuration', $Configuration, '-Platform', $Platform, '-Severity', $Severity,
                       '-ReportPath', "`"$ReportPath`"", '-BuildWarningsPath', "`"$BuildWarningsPath`"",
                       '-FailedPreBuildsPath', "`"$FailedPreBuildsPath`"")
        if ($AutomatedBuild) { $childArgs += '-AutomatedBuild' }
        $child = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList $childArgs -NoNewWindow -PassThru `
                               -RedirectStandardOutput $BackgroundLogPath -RedirectStandardError "$BackgroundLogPath.err"
        Set-Content -LiteralPath $backgroundPidPath -Value $child.Id
        Write-Host "Code inspection running in the background (process $($child.Id)), output in $BackgroundLogPath"
    } catch {
        # Never the reason the build fails: the verdict just has to come from somewhere
        Write-Host "##teamcity[message text='Could not start the code inspection in the background: $(Format-TcValue $_.Exception.Message)' status='WARNING']"
        Complete-Inspection 'error' "could not start the code inspection: $($_.Exception.Message)"
    }
    exit 0
}

if ($WaitForBackground) {
    if (-not (Test-Path -LiteralPath $backgroundPidPath)) {
        Write-Host 'No background code inspection to wait for.'
        exit 0
    }
    $childId = [int](Get-Content -LiteralPath $backgroundPidPath -Raw)
    Remove-Item -LiteralPath $backgroundPidPath -Force
    Write-Host "##teamcity[progressMessage 'Waiting for the background code inspection']"
    $child = Get-Process -Id $childId -ErrorAction SilentlyContinue
    if ($child) {
        # Far beyond the five minutes it takes, so that only a hung inspectcode gets here
        $child | Wait-Process -Timeout 3600 -ErrorAction SilentlyContinue
        if (-not $child.HasExited) {
            $child | Stop-Process -Force -ErrorAction SilentlyContinue
            Write-Host "##teamcity[message text='The background code inspection did not finish within an hour and was stopped' status='WARNING']"
            Send-GitHubStatus 'error' 'code inspection did not finish within an hour'
        }
    }
    # Its output only now, all at once: the build log reads in order, and TeamCity acts on its
    # importData and publishArtifacts messages as they appear here
    Write-Host "##teamcity[blockOpened name='code inspection']"
    foreach ($log in @($BackgroundLogPath, "$BackgroundLogPath.err")) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | ForEach-Object { Write-Host $_ } }
    }
    Write-Host "##teamcity[blockClosed name='code inspection']"
    exit 0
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

    $FailedPreBuildsPath = [System.IO.Path]::GetFullPath($FailedPreBuildsPath)
    $failedPreBuilds = @()
    if (-not $UseExistingReport) {
        if (Test-Path $ReportPath) { Remove-Item $ReportPath -Force }
        if (-not $InspectOnly) {
            if (Test-Path $BuildWarningsPath) { Remove-Item $BuildWarningsPath -Force }
            if (Test-Path $FailedPreBuildsPath) { Remove-Item $FailedPreBuildsPath -Force }
        }

        # Up front, so the check appears on the PR straight away rather than minutes in.
        Send-GitHubStatus 'pending' 'Running ReSharper inspection'

        # 'dotnet jb' below resolves the tool manifest by walking up from the CURRENT directory,
        # and the manifest is under pwiz_tools/Skyline while CI runs this from the checkout root.
        # Both calls therefore run from the script's own directory.
        Push-Location $PSScriptRoot
        try {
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
            $projectsToPreBuild = if ($InspectOnly) { @() } else { @($PreBuild | Where-Object { -not [string]::IsNullOrEmpty($_) }) }
            foreach ($project in $projectsToPreBuild) {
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

            if ($InspectOnly) {
                # The verdict counts the pre-build -PreBuildOnly ran; no record of one means none ran
                if (Test-Path $FailedPreBuildsPath) {
                    $failedPreBuilds = @(Get-Content -LiteralPath $FailedPreBuildsPath | Where-Object { $_ })
                }
            } else {
                Set-Content -LiteralPath $FailedPreBuildsPath -Value $failedPreBuilds
            }
            if ($PreBuildOnly) {
                # No verdict yet: -InspectOnly gives it, for the pre-build and the inspection together
                Write-Host "Pre-build done$(if ($failedPreBuilds.Count -gt 0) { "; failed: $($failedPreBuilds -join ', ')" })."
                exit 0
            }

            Write-Host "##teamcity[progressMessage 'Restoring the ReSharper command line tool']"
            & dotnet tool restore
            if ($LASTEXITCODE -ne 0) {
                Complete-Inspection 'error' "dotnet tool restore failed with code $LASTEXITCODE; inspection did not run"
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
            & dotnet jb inspectcode @inspectArgs
            $inspectExit = $LASTEXITCODE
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

    $buildWarningCount = Write-BuildWarnings -LogPath $BuildWarningsPath -ArtifactDir '.teamcity/skyline-inspectcode'

    $verdict = @()
    # No log after a pre-build means no evidence the build is warning-free, so it cannot pass.
    # -UseExistingReport may have no log to read, which only matters to whoever is iterating.
    if ($null -eq $buildWarningCount -and -not $UseExistingReport) { $verdict += 'build warnings not checked' }
    if ($buildWarningCount -gt 0) { $verdict += "$buildWarningCount build warnings" }
    if ($total -gt 0) {
        $counts = ($bySeverity.GetEnumerator() | Sort-Object -Property Key |
                   ForEach-Object { "$($_.Value) $($_.Key.ToLowerInvariant())" }) -join ', '
        $verdict += "$total inspections ($counts)"
    }

    # Ahead of the rest of the verdict: GitHub cuts the description at 140 characters.
    if ($failedPreBuilds.Count -gt 0) {
        $verdict = @("pre-build of $($failedPreBuilds -join ', ') failed; build warnings not fully checked") + $verdict
        Complete-Inspection 'error' ($verdict -join '; ')
    }
    if ($verdict.Count -eq 0) {
        Complete-Inspection 'success' "No build warnings and no inspections at $Severity or above"
    }
    Complete-Inspection 'failure' ($verdict -join '; ')
} catch {
    # Anything unforeseen still has to leave a verdict behind rather than a failed build step.
    Complete-Inspection 'error' "code inspection threw: $($_.Exception.Message)"
}
