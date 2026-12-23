@echo off
REM # enabledelayedexpansion so the zip-target accumulator (!ZIPS!) and the in-block
REM # !EXIT! checks read current values rather than parse-time ones. Matches
REM # tcbuild.bat, which already sets it. No other '!' usage in this file.
setlocal enabledelayedexpansion

REM # ------------------------------------------------------------------------
REM # Skyline build + test entry point. TeamCity calls this from tcbuild.bat;
REM # runs locally too. Builds the net8 SDK-style Skyline tree, stages the test
REM # binaries, and runs the standard TeamCity per-commit check -- the full English
REM # suite PLUS three extra modes (French pass0 build check over
REM # CommonTest+Test+TestData; the localized ja/zh import tests; a pass1 functional
REM # subset) -- through the Skyline TestRunner harness the functional tests are
REM # written for (per-test form lifecycle, requeue-on-flake), rather than
REM # `dotnet test`, which can't run the functional (UI) tests. See the test step
REM # below for the exact commands and the SKYLINE_TEST_ARGS escape hatch.
REM #
REM # Usage:
REM #   build.bat [Debug|Release] [--i-agree-to-the-vendor-licenses]
REM #             [--require-vendor-support] [--automated] [--official] [--parallel] [--no-tests]
REM #             [--build-only] [--with-tutorial-perf] [--no-warnings-as-errors]
REM #             [--background-inspection]
REM #
REM # Flags:
REM #   --i-agree-to-the-vendor-licenses
REM #       Acknowledge the vendor SDK EULAs (-p:IAgreeToVendorLicenses=true) so
REM #       the referenced pwiz-sharp vendor projects link the real readers.
REM #       TeamCity passes this for CI; without it the vendor readers build in
REM #       their no-vendor-support mode.
REM #   --require-vendor-support
REM #       Fail if vendor support isn't enabled (guards against silently shipping
REM #       a stripped, no-vendor artifact).
REM #   --automated
REM #       Tag InformationalVersion "(automated build)" (-p:AutomatedBuild=true).
REM #   --official
REM #       A release build: InformationalVersion carries neither "(developer build)" nor
REM #       "(automated build)" (-p:OfficialBuild=true). The installer build
REM #       (Executables\Installer\build.ps1 -Official) must be given the same.
REM #   --no-tests
REM #       Build and stage, and produce any requested distro zips, but do not RUN
REM #       the test suite. For callers that drive their own testing afterwards:
REM #       SkylineTester's build step does this, because it then runs the tests
REM #       itself under its own duration budget and per-test requeue logic. It
REM #       needs the staged directory to exist, so staging is NOT skipped here.
REM #   --parallel
REM #       Run the tests in parallel across Docker workers (TestRunner
REM #       parallelmode=server) instead of the default host-only sequential run.
REM #       Needs Docker Desktop in Windows-container mode + the always_up_runner
REM #       image. Much faster for the full functional suite. Also settable via
REM #       SKYLINE_TEST_PARALLEL=1.
REM #   --background-inspection
REM #       Run tcinspect.ps1's inspectcode half alongside the tests: started once the
REM #       build is staged, collected before this script ends. The per-commit TeamCity
REM #       configuration passes it, after running tcinspect.ps1 -PreBuildOnly as the
REM #       step before. Never fails the build; the inspection reports its own status.
REM #   --build-only
REM #       Compile only: skip staging, the distro zips and the whole test step.
REM #       This is what the top-level bs.bat gives a developer - the same projects
REM #       and properties TeamCity builds, without the staging copy or the hour of
REM #       tests that follows. Implies --no-tests.
REM #   --with-tutorial-perf
REM #       Include the tutorial and perf tests in the run. Tutorial tests already run
REM #       by default, so this adds perftests=on to the full-suite pass (only that pass:
REM #       the ja/zh import pass selects by regex and would pick up perf tests in two
REM #       more languages). TestTutorial and TestPerf are built either way.
REM #   --skip-tutorial-tests
REM #       Build and stage TestTutorial as usual, so it still ships in SkylineTester.zip,
REM #       but leave its tests out of every TestRunner pass (skip=TestTutorial.dll).
REM #       tcbuild.bat passes this unless it is given --with-tutorial-perf.
REM #   --skip-connected-tests
REM #       Same for TestConnected (skip=TestConnected.dll). tcbuild.bat always passes
REM #       it: the TestConnected config runs those tests on bt209's staged build, and
REM #       only when the smart trigger sees a remote-API change.
REM #   --no-warnings-as-errors
REM #       Leave warnings as warnings (-p:PwizWarningsAsErrors=false), as TeamCity
REM #       builds do. A developer build otherwise promotes them to errors - see the
REM #       root Directory.Build.props. SkylineTester's nightly passes this, so a
REM #       warning cannot stop a nightly from building and running its tests.
REM #
REM # Distro zips:
REM #   Pass the artifact name as a bare argument -- SkylineTester.zip,
REM #   SkylineNightly.zip, BiblioSpec.zip, SkylineTesterWithTestData.zip -- in any
REM #   combination, e.g.
REM #       build.bat Release BiblioSpec.zip SkylineNightly.zip
REM #   The names are collected and handed to the DistroZips target in
REM #   SkylineTester.csproj, which is where the work lives (a target cannot be
REM #   NAMED for the artifact: MSBuild rejects '.' in target names, MSB5016).
REM #   Zips land in bin\staging\<Config> and are produced after staging but
REM #   BEFORE the test run, so obtaining one does not require a full test pass.
REM #   SkylineTester.zip / SkylineNightly.zip feed the in-house nightly scheme;
REM #   BiblioSpec.zip is the public download linked from the BiblioSpec support
REM #   page (it carries BlibToMs2, which the Skyline distro does not).
REM #
REM # Environment:
REM #   SKYLINE_TEST_WORKERS   parallel worker count (1 host + N-1 Docker); default 8.
REM #   SKYLINE_TEST_PARALLEL  set to 1 to prefer the parallel Docker run (same as --parallel).
REM #   SKYLINE_TEST_ARGS      extra args appended verbatim to the TestRunner
REM #                          command (e.g. test=Foo,Bar for a smoke run).
REM #
REM # Scope:
REM #   Builds + tests Skyline.csproj and every test project - CommonTest, Test,
REM #   TestData, TestFunctional, TestConnected, TestTutorial and TestPerf - plus the
REM #   TestRunner harness. All of them are built and staged so SkylineTester.zip
REM #   carries every test DLL. TestConnected's network-service tests self-skip when
REM #   their credentials aren't configured, and TestPerf's tests only run with
REM #   perftests=on, which only --with-tutorial-perf sets. --skip-tutorial-tests and
REM #   --skip-connected-tests keep those suites out of the run without leaving them
REM #   out of the build.
REM #
REM # NOTE: dotCover coverage (--coverage) is temporarily removed while the
REM #   TestRunner path beds in; re-add it as a separate step once proven in CI.
REM # ------------------------------------------------------------------------

set SCRIPT_DIR=%~dp0
set SCRIPT_DIR=%SCRIPT_DIR:~0,-1%
pushd "%SCRIPT_DIR%"

set EXIT=0
set CONFIG=Release
set IAGREE=0
set REQUIRE_VENDOR=0
set AUTOMATED=0
set OFFICIAL=0
set NOTESTS=0
set SEQUENTIAL=1
set BUILDONLY=0
set WITHTUTORIALPERF=0
set WARNINGSASERRORS=1
set BGINSPECT=0
set INSPECTION_STARTED=0
set TEST_SKIP=
set SKIP_DLLS=
set PERF_TESTS=
set ERROR_TEXT=
set ZIPS=

if "%SKYLINE_TEST_PARALLEL%"=="1" set SEQUENTIAL=0
if not defined SKYLINE_TEST_WORKERS set SKYLINE_TEST_WORKERS=8

REM # Parse args. First non-flag arg is the configuration (Debug|Release).
REM # NOTE: the if-chain below is ONE statement joined by `else ^` line continuations.
REM # Do not insert comments or blank lines between its lines -- a `^` continuation
REM # swallows the next line whatever it is, so a REM in the middle silently truncates
REM # the chain and every later flag starts reporting "Unrecognized argument".
REM #
REM # The `%~x1`==".zip" arm treats any bare *.zip argument as an MSBuild target name
REM # in SkylineTester.csproj (SkylineTester.zip, BiblioSpec.zip, ...), accumulating
REM # them for a single -p:DistroZips. The separator is the ESCAPED semicolon %%3B:
REM # MSBuild's -p: switch treats BOTH ';' and ',' as separators between properties,
REM # so either raw character makes it read the second zip as a nameless property and
REM # fail with MSB1006. It un-escapes %%3B back to ';' inside the value, which is
REM # then what the target's item Include splits on. %~x1 is the argument's
REM # extension, so no per-zip case is needed.
:parseargs
if "%~1"=="" goto endparse
if /i "%~1"=="--i-agree-to-the-vendor-licenses" (set IAGREE=1) else ^
if /i "%~1"=="--require-vendor-support" (set REQUIRE_VENDOR=1) else ^
if /i "%~1"=="--automated" (set AUTOMATED=1) else ^
if /i "%~1"=="--official" (set OFFICIAL=1) else ^
if /i "%~1"=="--no-tests" (set NOTESTS=1) else ^
if /i "%~1"=="--parallel" (set SEQUENTIAL=0) else ^
if /i "%~1"=="--build-only" (set BUILDONLY=1) else ^
if /i "%~1"=="--with-tutorial-perf" (set WITHTUTORIALPERF=1) else ^
if /i "%~1"=="--no-warnings-as-errors" (set WARNINGSASERRORS=0) else ^
if /i "%~1"=="--background-inspection" (set BGINSPECT=1) else ^
if /i "%~1"=="--skip-tutorial-tests" (set "SKIP_DLLS=!SKIP_DLLS!,TestTutorial.dll") else ^
if /i "%~1"=="--skip-connected-tests" (set "SKIP_DLLS=!SKIP_DLLS!,TestConnected.dll") else ^
if /i "%~1"=="--coverage" (echo ##teamcity[message text='--coverage is temporarily disabled in build.bat; ignoring' status='WARNING']) else ^
if /i "%~x1"==".zip" (set ZIPS=!ZIPS!%%3B%~1) else ^
if /i "%~1"=="Debug" (set CONFIG=Debug) else ^
if /i "%~1"=="Release" (set CONFIG=Release) else (
    echo Unrecognized argument: %~1 1>&2
    set EXIT=2
    set ERROR_TEXT=Unrecognized argument: %~1
    goto error
)
shift
goto parseargs
:endparse

REM # One skip= for every suite left out of the run: TestRunner reads a single skip
REM # argument, and a .dll entry in its list expands to every test in that DLL.
if defined SKIP_DLLS set "TEST_SKIP=skip=!SKIP_DLLS:~1!"

REM # --build-only is the stronger of the two: it stops before staging, so it can
REM # never reach the test step. Stating the implication keeps that true even if the
REM # exits below are ever reordered.
if %BUILDONLY%==1 set NOTESTS=1

REM # Perf tests only reach the full-suite pass; see --with-tutorial-perf above.
if %WITHTUTORIALPERF%==1 set PERF_TESTS=perftests=on

REM # A zip is produced after staging, which --build-only skips, so the two together are
REM # contradictory. Say so rather than exiting 0 having quietly built no zip - that silent
REM # drop is the defect this flag was split out to fix, and the top-level b.bat injects
REM # --build-only, so "bs.bat SkylineTester.zip" lands here. Use --no-tests for a zip.
if %BUILDONLY%==1 if defined ZIPS (
    set EXIT=2
    set "ERROR_TEXT=--build-only skips the zip step, so %ZIPS:~3% cannot be produced. Use --no-tests instead, which stages and zips without running the tests."
    goto error
)

if %REQUIRE_VENDOR%==1 if %IAGREE%==0 (
    set EXIT=2
    set ERROR_TEXT=--require-vendor-support set but --i-agree-to-the-vendor-licenses was not passed; refusing to build a stripped artifact.
    goto error
)

REM # x64, the platform Visual Studio and the code inspection build Skyline.sln with (the
REM # solution defines no Any CPU). Building the same layout lets build.bat pick up where the
REM # inspection step left off instead of building a second copy under bin\<Config>, and it
REM # matches the x64-only vendor readers. Keep these properties in step with tcinspect.ps1's:
REM # any difference - AutomatedBuild changes every assembly's version stamp - turns that
REM # reuse into a full rebuild.
set MSBUILD_PROPS=-p:Configuration=%CONFIG% -p:Platform=x64
if %IAGREE%==1 set MSBUILD_PROPS=%MSBUILD_PROPS% -p:IAgreeToVendorLicenses=true
if %AUTOMATED%==1 set MSBUILD_PROPS=%MSBUILD_PROPS% -p:AutomatedBuild=true
if %OFFICIAL%==1 set MSBUILD_PROPS=%MSBUILD_PROPS% -p:OfficialBuild=true
if %WARNINGSASERRORS%==0 set MSBUILD_PROPS=%MSBUILD_PROPS% -p:PwizWarningsAsErrors=false

if %IAGREE%==1 (
    echo ##teamcity[message text='Vendor support: ENABLED']
) else (
    echo ##teamcity[message text='Vendor support: DISABLED ^(no --i-agree-to-the-vendor-licenses^); building core only']
)

REM # Build target: SkylineBuild.proj builds Skyline.csproj, which pulls in every
REM # ProjectReference (BiblioSpec, CommonMsData, ProteomeDb, ProteowizardWrapper, ZedGraph,
REM # the pwiz-sharp vendor + BiblioSpec tool projects, ...), every test project, and
REM # TestRunner, the harness that stages + runs them - all in one MSBuild session.
REM # Every test project is built, so SkylineTester.zip carries every test DLL and a
REM # nightly can select tutorial and perf tests at run time. Leaving one out does not
REM # fail anything - TestRunner's stager only logs "Skipping TestTutorial - no output ...
REM # (build it first)" - so a smaller set there silently drops those tests from every
REM # consumer of the staged build. Keeping them out of a test RUN is --skip-tutorial-tests
REM # (and perftests, for TestPerf), not a smaller build.
set BUILD_TARGET=SkylineBuild.proj

echo ##teamcity[progressMessage 'dotnet --version']
dotnet --version
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set ERROR_TEXT=dotnet not on PATH & goto error)

REM # ------------------------------------------------------------------------
REM # ProteoWizard version banner. SkylineNightly scrapes the run log for
REM # "ProteoWizard 3.0.<revision>.<hash> ..." to fill the revision and git_hash it posts
REM # to skyline.ms. The bjam build printed it; this build does not run bjam, so emit it
REM # here or LabKey rejects every posted run (it parses revision as an integer, and the
REM # GetRevision() fallback in Nightly.cs yields "unknownDate.<hash>").
REM #
REM # The scrape needs the line at column 0, and MSBuild indents Message output, so the
REM # target writes the line to a file and we emit it with `type`. obj\ is gitignored, so
REM # an interrupted build leaves nothing behind in `git status`.
REM #
REM # Delete the file FIRST and check the exit code. A build killed between the write and
REM # the del leaves the file behind; without both guards a later run whose msbuild failed
REM # would `type` the PREVIOUS commit's banner, and SkylineNightly would post that stale
REM # revision and hash as this run's - silently wrong data, which is the failure class this
REM # whole block exists to remove.
REM #
REM # Skipped for --build-only: nothing scrapes a developer compile, and the step costs an
REM # SDK MSBuild start plus three git subprocesses.
REM # ------------------------------------------------------------------------
set PWIZ_BANNER_FILE=%SCRIPT_DIR%\obj\pwiz-version-banner.txt
if %BUILDONLY%==0 (
    if not exist obj mkdir obj
    if exist "%PWIZ_BANNER_FILE%" del "%PWIZ_BANNER_FILE%"
    dotnet msbuild SkylineVersion.targets -t:PrintPwizVersionBanner -nologo -v:q -p:PwizVersionBannerFile="%PWIZ_BANNER_FILE%"
    if !ERRORLEVEL! NEQ 0 (
        echo ##teamcity[message text='Version banner generation failed; SkylineNightly cannot scrape a revision from this log' status='WARNING']
    )
    if exist "%PWIZ_BANNER_FILE%" (
        type "%PWIZ_BANNER_FILE%"
        del "%PWIZ_BANNER_FILE%"
    ) else (
        echo ##teamcity[message text='No version banner was produced; SkylineNightly cannot scrape a revision from this log' status='WARNING']
    )
)

REM # ------------------------------------------------------------------------
REM # Submodules: Hardklor, MSToolkit and DocumentConverter live under this
REM # directory as git submodules. Update them before building, or a pull that
REM # moves a submodule pointer builds stale sources and a fresh clone has none.
REM # ------------------------------------------------------------------------
echo ##teamcity[progressMessage 'git submodule update']
git submodule update --init --recursive
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set ERROR_TEXT=git submodule update failed & goto error)

REM # ------------------------------------------------------------------------
REM # Native Hardklor.exe (C++). `dotnet build` (the .NET SDK MSBuild) cannot
REM # build a C++ vcxproj, so build it here with VS MSBuild (located via
REM # vswhere). The vcxproj is x64, static, self-extracts its bundled zlib/expat
REM # sources, and drops Hardklor.exe under Executables\Hardklor\bin\x64\%CONFIG%.
REM # Skyline.csproj deploys that exe next to Skyline via a Content include so the
REM # Hardklor/Bullseye feature-detection pipeline can shell out to it.
REM # ------------------------------------------------------------------------
call :build_hardklor
if %EXIT% NEQ 0 goto error

REM # Restore and build in one dotnet build: SkylineBuild.proj restores its projects as one
REM # graph first, then builds them. No -f here, unlike :build_one - see SkylineBuild.proj.
echo ##teamcity[progressMessage 'dotnet build %BUILD_TARGET% (%CONFIG%)']
dotnet build "%BUILD_TARGET%" -nologo %MSBUILD_PROPS%
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=dotnet build %BUILD_TARGET% failed" & goto error)

REM # --build-only stops here, before staging and before the distro zips. Only this
REM # flag may exit at this point: --no-tests still has to stage, because the caller
REM # that passes it (SkylineTester) runs the staged tests itself afterwards. This
REM # exit used to test NOTESTS, which shadowed the --no-tests exit further down and
REM # left the nightly with no staged directory to run - and no zip when one was
REM # asked for, since the zips are produced after staging too.
REM # Note we have NOT pushd'd STAGE_DIR yet, so this needs its own exit path rather
REM # than :tests_done, which pops it.
if %BUILDONLY%==1 (
    echo Build succeeded; skipping staging and tests ^(--build-only^).
    goto build_only_done
)

REM # ------------------------------------------------------------------------
REM # Test step
REM #
REM # Stage every project's net8 output into one bin\staging\<Config> (the
REM # single-bin layout TestRunner + the Docker workers assume) plus a bundled
REM # portable .NET 8 runtime for the workers, then run the staged TestRunner
REM # (the harness the functional UI tests are written for; `dotnet test` can't
REM # run them). The test commands themselves follow below.
REM # ------------------------------------------------------------------------
echo ##teamcity[progressMessage 'Stage-Tests.ps1 (%CONFIG%)']
pwsh -NoProfile -File "%SCRIPT_DIR%\Stage-Tests.ps1" -Configuration %CONFIG%
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set ERROR_TEXT=Stage-Tests.ps1 failed & goto error)

set STAGE_DIR=%SCRIPT_DIR%\bin\staging\%CONFIG%

REM # ------------------------------------------------------------------------
REM # Distro zips (--SkylineTester.zip / --SkylineNightly.zip / --BiblioSpec.zip /
REM # --SkylineTesterWithTestData.zip). Port of the Jamfile's create_skyline_zips
REM # rule (Jamfile.jam:362-381), which ran `SkylineTester.exe <name>.zip` once per
REM # zip. SkylineTester's Program.cs:81 still routes a lone .zip argument to
REM # CreateZipInstallerWindow.CreateZipFile, so the mechanism is unchanged; only
REM # the build-step wiring was lost in the net8 port.
REM #
REM # SkylineTester is NOT in BUILD_TARGET (it is a dev/CI tool, not part of the
REM # product or the test suites), so build and stage it on demand here. It has to
REM # RUN from the staging dir: CreateZipFile takes its own assembly location as the
REM # working directory, adds member files by bare name from there, and walks parent
REM # directories looking for Skyline.sln - all three hold for bin\staging\<cfg>.
REM # ------------------------------------------------------------------------
if not defined ZIPS goto skipzips

REM # SkylineTester is not in BUILD_TARGET, so the restore above skipped it;
REM # :build_one passes --no-restore, which needs an assets file to already exist.
call :restore_one "%SCRIPT_DIR%\SkylineTester\SkylineTester.csproj"
if %EXIT% NEQ 0 (set "ERROR_TEXT=dotnet restore SkylineTester.csproj failed" & goto error)

call :build_one "%SCRIPT_DIR%\SkylineTester\SkylineTester.csproj"
if %EXIT% NEQ 0 (set "ERROR_TEXT=dotnet build SkylineTester.csproj failed" & goto error)

echo ##teamcity[progressMessage 'Stage-Tests.ps1 SkylineTester (%CONFIG%)']
pwsh -NoProfile -File "%SCRIPT_DIR%\Stage-Tests.ps1" -Configuration %CONFIG% -Projects SkylineTester
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=staging SkylineTester failed" & goto error)

echo ##teamcity[progressMessage 'DistroZips: %ZIPS:~3%']
dotnet build "%SCRIPT_DIR%\SkylineTester\SkylineTester.csproj" -f net10.0-windows --no-restore -nologo %MSBUILD_PROPS% -t:DistroZips -p:DistroZips=%ZIPS:~3%
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=zip target(s) %ZIPS:~3% failed" & goto error)

:skipzips

REM # --no-tests: build + stage (+ zips), no test run. Jumps before the STAGE_DIR pushd below so
REM # the single popd at :tests_done still balances the pushd at the top of the script.
REM # Also leaves any existing TestResults alone, since we are not producing new ones.
if %NOTESTS%==1 (
    echo Build and staging succeeded; skipping the test run ^(--no-tests^).
    goto tests_done
)

REM # The inspection starts only now: inspectcode builds the solution itself, and on a tree
REM # that is built and staged that build changes nothing the tests run from.
if %BGINSPECT%==1 call :start_inspection

set TC_TEST_RESULTS=%SCRIPT_DIR%\TestResults
if exist "%TC_TEST_RESULTS%" rmdir /s /q "%TC_TEST_RESULTS%"
mkdir "%TC_TEST_RESULTS%"

REM # TeamCity per-commit check: the existing full English suite PLUS the three
REM # extra modes the old net472 SkylineWindows config ran, so the net8 build runs
REM # a SUPERSET of what it did before (not a subset):
REM #   (a) full suite  -- normal English pass over every staged test DLL.
REM #   (b) pass0 build check over CommonTest + Test + TestData (French culture,
REM #       small-molecule versions on).
REM #   (c) localized import tests (~\.TestImport) under Japanese + Chinese.
REM #   (d) pass1 functional subset (instrument info, QC traces, TIC chromatogram,
REM #       DIA search), logged to TestPass1Subset.log.
REM # The extra modes use offscreen=0 (the TC agents have an interactive desktop).
REM # Every mode always runs (the compile already succeeded to get here) even if an
REM # earlier one has failing tests -- we want the full picture every commit, not a
REM # report that stops at the first red mode. Each reports its own results via
REM # teamcitytestdecoration; TESTS_FAILED accumulates so the build still ends red
REM # if any mode had a failure.
REM #
REM # SKYLINE_TEST_ARGS escape hatch: if set, skip all of the above and run a single
REM # TestRunner with those args instead (local smoke runs), honoring --parallel.
REM # e.g. SKYLINE_TEST_ARGS=test=Foo,Bar.
pushd "%STAGE_DIR%"

if defined SKYLINE_TEST_ARGS goto custom_run

REM # Full-suite run mode: host-sequential by default, Docker workers with --parallel.
if %SEQUENTIAL%==1 (
    set RUNNER_MODE=parallelmode=off
) else (
    set RUNNER_MODE=parallelmode=server workercount=%SKYLINE_TEST_WORKERS%
)
set TC_DECORATION=
if defined TEAMCITY_VERSION set TC_DECORATION=teamcitytestdecoration=on

set TESTS_FAILED=0
set FAILED_PASSES=

echo ##teamcity[progressMessage 'TestRunner full suite ^(English^)']
call :run_tests %RUNNER_MODE% loop=1 language=en offscreen=on runsmallmoleculeversions=on results="%TC_TEST_RESULTS%" %TC_DECORATION% %PERF_TESTS%
if %EXIT% NEQ 0 (set TESTS_FAILED=1 & set "FAILED_PASSES=%FAILED_PASSES% full-suite")

echo ##teamcity[progressMessage 'TestRunner pass0 build check ^(CommonTest, Test, TestUI, TestData^)']
call :run_tests buildcheck=1 test=CommonTest.dll,Test.dll,TestUI.dll,TestData.dll offscreen=0 pass0=on pass2=off teamcitytestdecoration=1 runsmallmoleculeversions=on
if %EXIT% NEQ 0 (set TESTS_FAILED=1 & set "FAILED_PASSES=%FAILED_PASSES% pass0-buildcheck")

echo ##teamcity[progressMessage 'TestRunner localized import tests ^(ja, zh^)']
call :run_tests test=~\.TestImport offscreen=0 teamcitytestdecoration=1 runsmallmoleculeversions=on language=ja,zh loop=1
if %EXIT% NEQ 0 (set TESTS_FAILED=1 & set "FAILED_PASSES=%FAILED_PASSES% import-ja-zh")

echo ##teamcity[progressMessage 'TestRunner pass1 functional subset']
call :run_tests log=TestPass1Subset.log buildcheck=1 pass1=on pass2=off test=TestInstrumentInfo,TestQcTraces,TestTicChromatogram,TestDiaSearchFixedWindows offscreen=0 teamcitytestdecoration=1 runsmallmoleculeversions=on
if %EXIT% NEQ 0 (set TESTS_FAILED=1 & set "FAILED_PASSES=%FAILED_PASSES% pass1-subset")

popd
if %TESTS_FAILED% NEQ 0 (set EXIT=1 & set "ERROR_TEXT=TestRunner reported failures in:%FAILED_PASSES%" & goto error)
goto tests_done

:custom_run
set RUNNER_ARGS=loop=1 language=en offscreen=on results="%TC_TEST_RESULTS%" %SKYLINE_TEST_ARGS% %PERF_TESTS%
if defined TEAMCITY_VERSION set RUNNER_ARGS=%RUNNER_ARGS% teamcitytestdecoration=on
if %SEQUENTIAL%==1 (
    set RUNNER_MODE=parallelmode=off
    echo ##teamcity[progressMessage 'TestRunner ^(custom, host sequential^)']
) else (
    set RUNNER_MODE=parallelmode=server workercount=%SKYLINE_TEST_WORKERS%
    echo ##teamcity[progressMessage 'TestRunner ^(custom, parallel %SKYLINE_TEST_WORKERS% workers^)']
)
echo "%STAGE_DIR%\TestRunner.exe" %RUNNER_MODE% %RUNNER_ARGS% %TEST_SKIP%
"%STAGE_DIR%\TestRunner.exe" %RUNNER_MODE% %RUNNER_ARGS% %TEST_SKIP%
set EXIT=%ERRORLEVEL%
popd
if %EXIT% NEQ 0 (set "ERROR_TEXT=TestRunner reported test failures" & goto error)

:tests_done
call :finish_inspection
popd
exit /b 0

:build_only_done
popd
exit /b 0

:restore_one
echo ##teamcity[progressMessage 'dotnet restore %~1']
dotnet restore "%~1" %MSBUILD_PROPS%
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=dotnet restore %~1 failed")
goto :eof

:build_one
echo ##teamcity[progressMessage 'dotnet build %~1 (%CONFIG%)']
dotnet build "%~1" -f net10.0-windows --no-restore -nologo %MSBUILD_PROPS%
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=dotnet build %~1 failed")
goto :eof

REM # Start tcinspect.ps1's inspectcode half in the background (--background-inspection).
:start_inspection
set INSPECT_ARGS=-Configuration %CONFIG%
if %AUTOMATED%==1 set INSPECT_ARGS=%INSPECT_ARGS% -AutomatedBuild
pwsh -NoProfile -File "%SCRIPT_DIR%\tcinspect.ps1" -StartInBackground %INSPECT_ARGS%
set INSPECTION_STARTED=1
goto :eof

REM # Collect the background inspection, or, when the build failed before it could start, run
REM # it here, so that its GitHub status is never left pending. Leaves EXIT alone.
:finish_inspection
if not "%BGINSPECT%"=="1" goto :eof
set INSPECT_ARGS=-Configuration %CONFIG%
if %AUTOMATED%==1 set INSPECT_ARGS=%INSPECT_ARGS% -AutomatedBuild
if "%INSPECTION_STARTED%"=="1" (
    pwsh -NoProfile -File "%SCRIPT_DIR%\tcinspect.ps1" -WaitForBackground
) else (
    pwsh -NoProfile -File "%SCRIPT_DIR%\tcinspect.ps1" -InspectOnly %INSPECT_ARGS%
)
goto :eof

REM # Run one TestRunner pass from the staging dir (cwd is already %STAGE_DIR%).
REM # All args are forwarded verbatim via %*; sets EXIT to the runner's result.
:run_tests
echo "%STAGE_DIR%\TestRunner.exe" %* %TEST_SKIP%
"%STAGE_DIR%\TestRunner.exe" %* %TEST_SKIP%
if errorlevel 1 (set EXIT=1) else (set EXIT=0)
goto :eof

:build_hardklor
echo ##teamcity[progressMessage 'MSBuild Hardklor.vcxproj (%CONFIG%^|x64)']
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" (set EXIT=1 & set "ERROR_TEXT=vswhere.exe not found; Visual Studio with C++ tools is required to build native Hardklor.exe" & goto :eof)
set "VSINSTALL="
for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSINSTALL=%%i"
if not defined VSINSTALL (set EXIT=1 & set "ERROR_TEXT=No Visual Studio install with C++ tools (VC.Tools.x86.x64) found for native Hardklor build" & goto :eof)
set "HK_MSBUILD=%VSINSTALL%\MSBuild\Current\Bin\amd64\MSBuild.exe"
if not exist "%HK_MSBUILD%" set "HK_MSBUILD=%VSINSTALL%\MSBuild\Current\Bin\MSBuild.exe"
if not exist "%HK_MSBUILD%" (set EXIT=1 & set "ERROR_TEXT=VS MSBuild.exe not found under %VSINSTALL%" & goto :eof)
REM # -nodeReuse:false matters more than it looks. This is VS MSBuild.exe; every .NET project
REM # below is built by the SDK's own MSBuild. Left to reuse nodes, this step parks worker
REM # processes that the later dotnet builds connect to, and a node from one MSBuild version
REM # evaluating a project for another mis-evaluates items: the SDK's default "**/*.resx" glob
REM # reaches GenerateResource unexpanded and Skyline.csproj dies with MSB3552 when it is built
REM # as a project reference. It fails inside this script every time and passes standalone,
REM # because standalone runs only hit it when a stale node happens to be alive - one was found
REM # on this machine 6.9 days old. The nodes also outlive the build, so a CI agent accumulates
REM # them across runs.
"%HK_MSBUILD%" "%SCRIPT_DIR%\Executables\Hardklor\Hardklor.vcxproj" -p:Configuration=%CONFIG% -p:Platform=x64 -m -nologo -v:minimal -nodeReuse:false
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=MSBuild Hardklor.vcxproj failed")
goto :eof

:error
echo ##teamcity[message text='%ERROR_TEXT%' status='ERROR']
call :finish_inspection
popd
exit /b %EXIT%
