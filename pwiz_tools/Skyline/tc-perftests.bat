@echo off
setlocal

REM # ------------------------------------------------------------------------
REM # tc-perftests.bat -- TeamCity entry point for the Skyline net8 perf +
REM # tutorial test suites.
REM #
REM # The per-commit build (tcbuild.bat) builds and stages TestPerf and
REM # TestTutorial but leaves their tests out of its run, because they download
REM # large vendor datasets and run for a long time. This is the separate
REM # configuration that runs them, as tcbuild.bat's scope note says: it builds
REM # the net8 SDK Skyline tree + TestPerf + TestTutorial, stages them, and runs
REM # both suites through the Skyline TestRunner harness (the functional/perf UI
REM # tests are written for it; `dotnet test` can't run them) with perftests=on.
REM #
REM # Usage:
REM #   tc-perftests.bat [Debug|Release] [--i-agree-to-the-vendor-licenses]
REM #                    [--require-vendor-support] [--automated] [--parallel]
REM #
REM # Flags (same semantics as build.bat):
REM #   --i-agree-to-the-vendor-licenses
REM #       Link the real vendor readers (-p:IAgreeToVendorLicenses=true). Perf and
REM #       tutorial tests import vendor .raw/.wiff/.d data, so this is effectively
REM #       REQUIRED -- without it the vendor-format tests fail to open their inputs.
REM #   --require-vendor-support  Fail unless vendor support is enabled.
REM #   --automated  Tag InformationalVersion "(automated build)".
REM #   --parallel   Spread tests across Docker workers (parallelmode=server).
REM #       Tests marked NoParallelTesting still run one at a time on the host. On
REM #       the MacCoss agents this script turns it on itself (see below).
REM #
REM # Environment:
REM #   SKYLINE_TEST_WORKERS   parallel worker count (1 host + N-1 Docker); default 5.
REM #   SKYLINE_TEST_PARALLEL  set to 1 to prefer the parallel Docker run (= --parallel).
REM #   SKYLINE_PERF_LANGUAGE  UI language for the run; default en.
REM #   SKYLINE_TEST_ARGS      if set, skip the two standard suites and run a single
REM #                          TestRunner with these args instead (still perftests=on),
REM #                          e.g. test=TestSciexPrmCeOptimization.
REM #   SKYLINE_KEEP_DOWNLOADS keep downloaded test data in SKYLINE_DOWNLOAD_PATH for the
REM #                          next run: 1 keeps the zips, 2 keeps the zips and their
REM #                          persistent extractions. On TeamCity the tests otherwise
REM #                          delete both after each test, which suits a single-run
REM #                          cloud VM but costs a long-lived agent ~30 min of
REM #                          downloads per run.
REM #
REM # Scope:
REM #   Builds Skyline.csproj + TestPerf.csproj + TestTutorial.csproj +
REM #   TestRunner.csproj (plus best-effort native Hardklor.exe, needed by the
REM #   feature-detection perf tests), stages Skyline + TestRunner + TestPerf +
REM #   TestTutorial into bin\staging\<Config>, and runs:
REM #     (a) TestPerf.dll     perftests=on   (all perf tests)
REM #     (b) TestTutorial.dll perftests=on   (all tutorial tests)
REM #   Both suites always run so one red suite doesn't hide the other; the build
REM #   ends red if either had a failure. Each is filtered to its own DLL so the
REM #   TestFunctional/TestUtil DLLs copied alongside as dependencies don't run.
REM # ------------------------------------------------------------------------

set SCRIPT_DIR=%~dp0
set SCRIPT_DIR=%SCRIPT_DIR:~0,-1%
REM # Long-running perf/tutorial tests that TeamCity skips (needs too much time/disk for the
REM # PR perf agent). Lives next to this script; TestRunner reads it via skip=@file.
set SKIPLIST=%SCRIPT_DIR%\tc-perftests-skiplist.txt
pushd "%SCRIPT_DIR%"

set EXIT=0
set CONFIG=Release
set IAGREE=0
set REQUIRE_VENDOR=0
set AUTOMATED=0
set SEQUENTIAL=1
set ERROR_TEXT=

if "%SKYLINE_TEST_PARALLEL%"=="1" set SEQUENTIAL=0
REM # The MacCoss lab's own agents (TCA1, TCA26-1, TCA26-2), which all run as maccoss-teamcity,
REM # run the tests across Docker workers, as tcbuild.bat does; the AWS agents stay sequential.
REM # Perf and tutorial tests need far more memory per worker than the functional tests, so
REM # they run with 5 workers (4 Docker containers) unless SKYLINE_TEST_WORKERS is set, not
REM # with the per-commit suite's env.PARALLEL_WORKER_COUNT.
if /i "%USERNAME%"=="maccoss-teamcity" set SEQUENTIAL=0
if not defined SKYLINE_TEST_WORKERS set SKYLINE_TEST_WORKERS=5
if not defined SKYLINE_PERF_LANGUAGE set SKYLINE_PERF_LANGUAGE=en

REM # Parse args. First non-flag arg is the configuration (Debug|Release).
:parseargs
if "%~1"=="" goto endparse
if /i "%~1"=="--i-agree-to-the-vendor-licenses" (set IAGREE=1) else ^
if /i "%~1"=="--require-vendor-support" (set REQUIRE_VENDOR=1) else ^
if /i "%~1"=="--automated" (set AUTOMATED=1) else ^
if /i "%~1"=="--parallel" (set SEQUENTIAL=0) else ^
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

if %REQUIRE_VENDOR%==1 if %IAGREE%==0 (
    set EXIT=2
    set ERROR_TEXT=--require-vendor-support set but --i-agree-to-the-vendor-licenses was not passed; refusing to run a stripped artifact.
    goto error
)

REM # x64, as build.bat builds it, so the perf and tutorial tests run against the same binaries
REM # as the per-commit tests and the shipped build, not an AnyCPU copy under bin\<Config>.
set MSBUILD_PROPS=-p:Configuration=%CONFIG% -p:Platform=x64
if %IAGREE%==1 set MSBUILD_PROPS=%MSBUILD_PROPS% -p:IAgreeToVendorLicenses=true
if %AUTOMATED%==1 set MSBUILD_PROPS=%MSBUILD_PROPS% -p:AutomatedBuild=true

if %IAGREE%==1 (
    echo ##teamcity[message text='Vendor support: ENABLED']
) else (
    echo ##teamcity[message text='Vendor support: DISABLED ^(no --i-agree-to-the-vendor-licenses^); perf/tutorial vendor-format tests will FAIL to open their inputs' status='WARNING']
)

REM # Skyline.csproj pulls in every ProjectReference (BiblioSpec, CommonMsData,
REM # ProteomeDb, ProteowizardWrapper, ZedGraph, the pwiz-sharp vendor + BiblioSpec
REM # tool projects, ...). TestPerf/TestTutorial add the two suites (and copy
REM # TestUtil/TestFunctional into their own output). TestRunner is the harness.
REM # SkylineBuild.proj builds them in one MSBuild session, the way build.bat builds
REM # the full set; its Perf set is this list.
set BUILD_TARGET=SkylineBuild.proj

echo ##teamcity[progressMessage 'dotnet --version']
dotnet --version
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set ERROR_TEXT=dotnet not on PATH & goto error)

REM # Native Hardklor.exe (C++): the feature-detection perf tests shell out to it.
REM # Same VS-MSBuild-via-vswhere build as build.bat, but BEST EFFORT here -- if the
REM # agent has no C++ tools, warn and keep going (only the feature-detection perf
REM # tests need it) rather than failing the whole perf/tutorial run.
call :build_hardklor
if %EXIT% NEQ 0 (
    echo ##teamcity[message text='Native Hardklor build skipped/failed; feature-detection perf tests will fail. %ERROR_TEXT%' status='WARNING']
    set EXIT=0
    set ERROR_TEXT=
)

REM # Restore and build in one dotnet build. No -f - see SkylineBuild.proj.
echo ##teamcity[progressMessage 'dotnet build %BUILD_TARGET% (%CONFIG%)']
dotnet build "%BUILD_TARGET%" -nologo %MSBUILD_PROPS% -p:SkylineBuildSet=Perf
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=dotnet build %BUILD_TARGET% failed" & goto error)

REM # ------------------------------------------------------------------------
REM # Stage step. Merge Skyline + TestRunner + TestPerf + TestTutorial into one
REM # bin\staging\<Config> (the single-bin layout TestRunner + the Docker
REM # workers assume). ONE project per call, because the first call also bundles
REM # the portable .NET runtime (for the Docker workers under --parallel) and the
REM # rest pass -NoRuntime to skip re-staging it. A comma-joined -Projects list
REM # would stage correctly too - `-File` binds it as a single string and the
REM # stager splits on commas - but it could not make that per-call distinction.
REM # ------------------------------------------------------------------------
set STAGE_PROJECTS=Skyline TestRunner TestPerf TestTutorial
set STAGE_FIRST=1
for %%P in (%STAGE_PROJECTS%) do call :stage_one "%%P"
if %EXIT% NEQ 0 goto error

set STAGE_DIR=%SCRIPT_DIR%\bin\staging\%CONFIG%
set TC_TEST_RESULTS=%SCRIPT_DIR%\TestResults
if exist "%TC_TEST_RESULTS%" rmdir /s /q "%TC_TEST_RESULTS%"
mkdir "%TC_TEST_RESULTS%"

pushd "%STAGE_DIR%"

REM # Full-suite run mode: host-sequential by default, Docker workers with --parallel.
if %SEQUENTIAL%==1 (
    set RUNNER_MODE=parallelmode=off
) else (
    set RUNNER_MODE=parallelmode=server workercount=%SKYLINE_TEST_WORKERS%
)
set TC_DECORATION=
if defined TEAMCITY_VERSION set TC_DECORATION=teamcitytestdecoration=on
REM # Report the setting as-is and let the tests interpret it: 1 keeps the downloaded zips, 2 also
REM # keeps their extractions. One-line if, not a ( ) block, so an odd value can't break parsing.
if defined SKYLINE_KEEP_DOWNLOADS echo ##teamcity[message text='SKYLINE_KEEP_DOWNLOADS=%SKYLINE_KEEP_DOWNLOADS%: 1 keeps downloaded test data zips for the next run, 2 also keeps their extractions']

REM # Escape hatch: run a single custom TestRunner (still perftests=on) instead of
REM # the two standard suites. e.g. SKYLINE_TEST_ARGS=test=TestSciexPrmCeOptimization.
if defined SKYLINE_TEST_ARGS goto custom_run

set TESTS_FAILED=0
set FAILED_SUITES=

echo ##teamcity[progressMessage 'TestRunner perf suite ^(TestPerf, perftests=on^)']
call :run_tests %RUNNER_MODE% loop=1 language=%SKYLINE_PERF_LANGUAGE% offscreen=on perftests=on test=TestPerf.dll skip=@%SKIPLIST% log=TestPerf.log results="%TC_TEST_RESULTS%" %TC_DECORATION%
if %EXIT% NEQ 0 (set TESTS_FAILED=1 & set "FAILED_SUITES=%FAILED_SUITES% TestPerf")

REM # pass0=on adds the French-locale run (Pass 0: French number format, mzML, no vendor
REM # readers, no internet) that TestRunner auto-skips for perf tests, so it applies only here
REM # on the tutorial suite -- matching net472, which runs the tutorials in en (Pass 2) + fr
REM # (Pass 0). Perf tests still run English-only above.
echo ##teamcity[progressMessage 'TestRunner tutorial suite ^(TestTutorial, perftests=on, Pass0 fr + Pass2 en^)']
call :run_tests %RUNNER_MODE% loop=1 language=%SKYLINE_PERF_LANGUAGE% offscreen=on perftests=on pass0=on runsmallmoleculeversions=on test=TestTutorial.dll skip=@%SKIPLIST% log=TestTutorial.log results="%TC_TEST_RESULTS%" %TC_DECORATION%
if %EXIT% NEQ 0 (set TESTS_FAILED=1 & set "FAILED_SUITES=%FAILED_SUITES% TestTutorial")

popd
if %TESTS_FAILED% NEQ 0 (set EXIT=1 & set "ERROR_TEXT=TestRunner reported failures in:%FAILED_SUITES%" & goto error)
goto tests_done

:custom_run
set RUNNER_ARGS=loop=1 language=%SKYLINE_PERF_LANGUAGE% offscreen=on perftests=on results="%TC_TEST_RESULTS%" %TC_DECORATION% %SKYLINE_TEST_ARGS%
echo ##teamcity[progressMessage 'TestRunner ^(custom SKYLINE_TEST_ARGS^)']
call :run_tests %RUNNER_MODE% %RUNNER_ARGS%
popd
if %EXIT% NEQ 0 (set "ERROR_TEXT=TestRunner reported test failures" & goto error)

:tests_done
popd
exit /b 0

REM # Stage one project into %STAGE_DIR%. The first call (STAGE_FIRST=1) bundles the
REM # portable .NET runtime; the rest pass -NoRuntime to skip re-staging it.
:stage_one
if "%STAGE_FIRST%"=="1" (
    echo ##teamcity[progressMessage 'Stage-Tests.ps1 %~1 ^(+runtime^)']
    pwsh -NoProfile -File "%SCRIPT_DIR%\Stage-Tests.ps1" -Configuration %CONFIG% -Projects "%~1"
    set STAGE_FIRST=0
) else (
    echo ##teamcity[progressMessage 'Stage-Tests.ps1 %~1']
    pwsh -NoProfile -File "%SCRIPT_DIR%\Stage-Tests.ps1" -Configuration %CONFIG% -Projects "%~1" -NoRuntime
)
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=Stage-Tests.ps1 %~1 failed")
goto :eof

REM # Run one TestRunner pass from the staging dir (cwd is already %STAGE_DIR%).
REM # All args are forwarded verbatim via %*; sets EXIT to the runner's result.
:run_tests
echo "%STAGE_DIR%\TestRunner.exe" %*
"%STAGE_DIR%\TestRunner.exe" %*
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
"%HK_MSBUILD%" "%SCRIPT_DIR%\Executables\Hardklor\Hardklor.vcxproj" -p:Configuration=%CONFIG% -p:Platform=x64 -m -nologo -v:minimal
if errorlevel 1 (set EXIT=1 & set "ERROR_TEXT=MSBuild Hardklor.vcxproj failed")
goto :eof

:error
echo ##teamcity[message text='%ERROR_TEXT%' status='ERROR']
popd
exit /b %EXIT%
