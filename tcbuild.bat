@echo off
setlocal enabledelayedexpansion

REM # ------------------------------------------------------------------------
REM # tcbuild.bat — single TeamCity entry point for pwiz-sharp.
REM #
REM # Replaces the historical three-step TC config (Restore .NET / .NET msbuild
REM # / Test .NET) with one Command Line step. Internally calls build.bat
REM # (which does restore + build + test against Pwiz.sln with TC progress
REM # markers + TRX logger output) and adds TC-specific post-build hygiene
REM # checks mirroring scripts/misc/tcbuild.bat:
REM #
REM #   1. Ensure-DotnetSdk.ps1 (fails if no SDK matches global.json; logs
REM #      which SDK got picked).
REM #   2. build.bat (dotnet restore + build + test).
REM #   3. git ls-files --deleted: catches builds that delete tracked files
REM #      (e.g. a misbehaving clean target).
REM #   4. git status --porcelain: catches builds that produce stray files
REM #      not covered by .gitignore.
REM #
REM # Usage:
REM #   tcbuild.bat [Debug|Release] [--i-agree-to-the-vendor-licenses]
REM #               [--require-vendor-support] [--automated]
REM #
REM # Args are forwarded verbatim to build.bat, plus --with-vendor-sdks; see that
REM # script for flag
REM # semantics. TC should pass --i-agree-to-the-vendor-licenses
REM # --require-vendor-support --automated for the standard CI run.
REM #
REM # dotCover: TeamCity's coverage wrapping only attaches to the built-in
REM # .NET runner, not Command Line steps, so build.bat invokes
REM # `dotnet-dotCover dotnet -- test` itself when TEAMCITY_VERSION is set
REM # (auto-enabled equivalent of --coverage). The snapshot drops at
REM # pwiz-sharp\TestResults\coverage.dcvr and is announced via
REM # ##teamcity[importData type='dotNetCoverage'] for TC's dotCover build
REM # feature to ingest into the report UI.
REM # ------------------------------------------------------------------------

set SCRIPT_DIR=%~dp0
set SCRIPT_DIR=%SCRIPT_DIR:~0,-1%
pushd "%SCRIPT_DIR%"

set EXIT=0
set ERROR_TEXT=

REM # Checks for an SDK matching global.json and logs which one resolved. Never installs on
REM # an agent; a missing SDK fails here with the command to run.
echo ##teamcity[progressMessage 'Ensure-DotnetSdk.ps1 (resolves via global.json)']
pwsh -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%\scripts\Ensure-DotnetSdk.ps1" -NoInstall
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set ERROR_TEXT=No .NET SDK matching global.json - see the message above & goto error)

REM # Bootstrap Inno Setup on the agent so build.bat can produce Setup.exe and
REM # Installer.Tests can drive it end-to-end. Ensure-InnoSetup.ps1 is
REM # idempotent and handles the full cascade itself:
REM #   - ISCC.exe already discoverable -> no-op
REM #   - winget present -> winget install JRSoftware.InnoSetup
REM #   - winget missing -> install winget via the Microsoft.WinGet.Client
REM #     PowerShell module (Repair-WinGetPackageManager), then install Inno
REM #     Setup via winget.
REM # If any step fails, the script exits non-zero. We log a TC warning and
REM # continue — build.bat handles the missing-ISCC case by skipping the
REM # installer build, which a no-vendor build never does anyway, and the
REM # installer check after build.bat fails a vendor build that ends up with
REM # no installers.
echo ##teamcity[progressMessage 'Ensure-InnoSetup.ps1 ^(idempotent; bootstraps winget if missing^)']
pwsh -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%\scripts\installer\Ensure-InnoSetup.ps1"
if ERRORLEVEL 1 (
    echo ##teamcity[message text='Ensure-InnoSetup.ps1 failed; a vendor build will fail its installer check' status='WARNING']
)

REM # Clean before build: the agent checkout is persistent (TC cleans only
REM # NON_IGNORED_ONLY, so gitignored bin/obj survive between builds), and this
REM # is what makes every CI build a from-scratch compile rather than an
REM # incremental one. clean.bat wipes everything build.bat produces (bin, obj,
REM # TestResults, installer outputs, cmake build trees) but keeps the two
REM # caches (.NET runtime download, extracted vendor SDK DLLs).
REM #
REM # Not --all, deliberately. Both caches are content-addressed (vendor
REM # archives by SHA-256 via the pins table, the runtime by a fixed versioned
REM # URL), so neither can drift commit-to-commit. Measured, --all would add
REM # ~2s for the vendor re-extract plus a ~56 MB runtime re-download from
REM # aka.ms — putting an external endpoint on the critical path of every
REM # build for no freshness gain. Use --all on a nightly if a periodic
REM # paranoia reset is wanted.
echo ##teamcity[progressMessage 'clean.bat']
call "%SCRIPT_DIR%\clean.bat"
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=clean.bat failed" & goto error)

REM # Directories the tree used to have tracked files in (pwiz-sharp/ before the C++
REM # retirement, installer/ and pwiz/src|test before the relayout, the removed
REM # BullseyeSharp submodule). A persistent agent checkout that built those revisions
REM # still carries their gitignored outputs or the submodule's working tree, which the
REM # current .gitignore no longer covers, and the hygiene check at the end would report
REM # them as files the build left behind. Only a directory with no tracked files is
REM # swept, so this is a no-op on a fresh checkout and harmless on any branch.
for %%d in (pwiz-sharp installer pwiz\src pwiz\test pwiz_tools\Skyline\Executables\BullseyeSharp) do (
    if exist "%SCRIPT_DIR%\%%d" (
        git -C "%SCRIPT_DIR%" ls-files --error-unmatch "%%d" >nul 2>&1 || (
            echo ##teamcity[message text='Removing stale untracked directory %%d left by an earlier layout']
            rmdir /s /q "%SCRIPT_DIR%\%%d"
        )
    )
)

REM # Build-warnings check and ReSharper inspection. tcinspect.ps1 pre-builds what build.bat
REM # builds, with the same properties, logging every restore and build warning, then runs
REM # inspectcode over Pwiz.sln. Running first is the point: it is then the build's one
REM # from-scratch compile, and build.bat's build is incremental on top of it. A warning or an
REM # inspection finding turns its own GitHub status, "Core code inspection", red; the script
REM # always exits 0 and leaves this build's status alone, so build.bat and the tests run and
REM # pass or fail on their own. Vendor builds only - see tcinspect.ps1 for why. The flags it
REM # needs are the subset of %* that change build.bat's MSBUILD_PROPS.
set IAGREE=0
set INSPECT_ARGS=
for %%A in (%*) do (
    if /i "%%~A"=="--i-agree-to-the-vendor-licenses" (set "IAGREE=1" & set "INSPECT_ARGS=!INSPECT_ARGS! -IAgreeToVendorLicenses")
    if /i "%%~A"=="--automated" set "INSPECT_ARGS=!INSPECT_ARGS! -AutomatedBuild"
    if /i "%%~A"=="--without-mascot" set "INSPECT_ARGS=!INSPECT_ARGS! -WithoutMascot"
    if /i "%%~A"=="Debug" set "INSPECT_ARGS=!INSPECT_ARGS! -Configuration Debug"
)
if %IAGREE%==1 (
    echo ##teamcity[progressMessage 'tcinspect.ps1%INSPECT_ARGS% ^(build warnings, ReSharper inspection^)']
    pwsh -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%\tcinspect.ps1"%INSPECT_ARGS%
)

REM # --with-vendor-sdks is added here rather than left to the caller: the
REM # vendor-bundled installer is a CI deliverable (the wine container installs
REM # it, and it is the only variant that needs no network at run time), while a
REM # developer running build.bat by hand should not pay ~30 s and ~26 MB for it.
REM # Appending after %* is safe — build.bat parses flags in any order, and the
REM # flag is inert unless --i-agree-to-the-vendor-licenses was also passed.
echo ##teamcity[progressMessage 'build.bat %* --with-vendor-sdks']
call "%SCRIPT_DIR%\build.bat" %* --with-vendor-sdks
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=build.bat failed" & goto error)

REM # Every installer, on every branch. build.bat only warns when Inno Setup is missing,
REM # so a developer without it can still build, but a vendor build here is the one
REM # whose installers get published - Core Windows x86_64 uploads them to the download
REM # page and the container installs one - and a partial set would replace a working
REM # download list. The names carry the version build.ps1 wrote, so leftovers from an
REM # earlier build cannot pass (clean.bat removes them above anyway). IAGREE was parsed
REM # for the build-warnings check above.
if %IAGREE%==1 (
    call :check_installers
    if !EXIT! NEQ 0 goto error
)

REM # ------------------------------------------------------------------------
REM # MsData.NativeAot end-to-end (Native AOT publish + C++ CTest).
REM #
REM # The managed shim is unit-tested via pwiz\test\MsData.NativeAot.Tests inside
REM # build.bat above. THIS section additionally verifies the AOT compile +
REM # the native ABI surface by:
REM #   1. dotnet publish the shim for win-x64 (Native AOT -> pwiz_msdata.dll).
REM #   2. cmake configure + build of examples\cpp-aot-reader against the
REM #      AOT-published .lib.
REM #   3. run-tests.ps1 runs CTest, captures JUnit XML, and emits
REM #      ##teamcity[importData type='junit'] so each CTest case shows up as
REM #      its own test in TC's Tests tab.
REM #
REM # Requirements on the TC agent:
REM #   - vswhere.exe (ships with VS Installer; the AOT linker discovery uses it)
REM #   - cmake on PATH (VS-bundled or installed; run-tests.ps1 falls back to
REM #     the VS-bundled location automatically)
REM #
REM # The AOT publish is Release-only regardless of build.bat's config — the
REM # point is to validate the AOT toolchain + ABI, not to test that AOT works
REM # in Debug (which it doesn't optimize and would just slow the build).
REM #
REM # Tooling discovery: a stock TC agent has Visual Studio installed but no
REM # MSVC dev env initialized on PATH — neither link.exe (needed by ILC for
REM # the AOT native-compile step) nor cmake.exe (needed by the C++ build)
REM # resolve. We fix that by:
REM #   1. Locating VS via vswhere (the well-known Installer-dir path).
REM #   2. Calling VsDevCmd.bat -arch=amd64 to set up the MSVC env (link.exe,
REM #      Windows SDK, INCLUDE / LIB, etc.). Equivalent to the old
REM #      vcvarsall.bat amd64 — VsDevCmd is the VS 2017+ replacement.
REM #   3. Prepending the VS-bundled cmake bin to PATH (VsDevCmd doesn't add
REM #      cmake on its own; it lives under the IDE's CommonExtensions tree).
REM # ------------------------------------------------------------------------
REM # NOTE on quoting: every `set ERROR_TEXT=...` below uses the `set "VAR=value"`
REM # quoted form. This is the only batch idiom that's safe inside a parens-
REM # delimited if-block when the value (a) contains literal parens, e.g. from
REM # expanding a path under `C:\Program Files (x86)\...`, or (b) might contain
REM # them via %ERRORLEVEL%-style state we don't fully control. Without the
REM # quotes, batch's parser closes the if-block at the FIRST `)` it sees inside
REM # the value, mid-token. That's how this section's previous revision blew
REM # up on the TC agent with "\Microsoft was unexpected at this time" — the
REM # `(x86)` substring inside VSWHERE_EXE expansion ate the outer if-block.
set "VSWHERE_DIR=C:\Program Files (x86)\Microsoft Visual Studio\Installer"
set "VSWHERE_EXE=%VSWHERE_DIR%\vswhere.exe"
if not exist "%VSWHERE_EXE%" (
    set "ERROR_TEXT=vswhere.exe not found - Visual Studio Installer dir missing"
    set EXIT=1
    goto error
)

REM # vswhere returns the VS installationPath on stdout; capture it.
set "VS_INSTALL="
for /f "usebackq tokens=*" %%i in (`"%VSWHERE_EXE%" -latest -property installationPath`) do set "VS_INSTALL=%%i"
if not defined VS_INSTALL (
    set "ERROR_TEXT=vswhere returned no Visual Studio installation"
    set EXIT=1
    goto error
)

REM # Put vswhere on PATH BEFORE calling VsDevCmd — VsDevCmd's own internal
REM # initialization invokes vswhere and prints a warning if it can't find it.
REM # The warning isn't fatal (the env still gets set up), but it makes the TC
REM # log look like something failed. ILC's Microsoft.NETCore.Native.targets
REM # also calls vswhere directly, so the PATH entry stays useful afterward.
set "PATH=%VSWHERE_DIR%;%PATH%"

echo ##teamcity[progressMessage 'VsDevCmd init ^(MSVC env + link.exe for AOT^)']
call "%VS_INSTALL%\Common7\Tools\VsDevCmd.bat" -arch=amd64 -no_logo
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=VsDevCmd init failed" & goto error)

REM # VsDevCmd doesn't add the VS-bundled cmake (lives under the IDE tree, not
REM # the MSVC tools tree). Prepend it now so the `cmake` invocations below
REM # resolve. Agents that have a system-wide cmake on PATH already work
REM # transparently — this is the fallback for the typical "VS installed but
REM # cmake not separately installed" agent layout.
set "PATH=%VS_INSTALL%\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin;%PATH%"

echo ##teamcity[progressMessage 'dotnet publish MsData.NativeAot ^(win-x64 Native AOT^)']
dotnet publish "%SCRIPT_DIR%\pwiz\utility\bindings\NativeAot\MsData.NativeAot.csproj" -c Release -r win-x64 --verbosity minimal -nologo
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=Native AOT publish failed" & goto error)

echo ##teamcity[progressMessage 'cmake configure ^(examples\cpp-aot-reader^)']
cmake -S "%SCRIPT_DIR%\examples\cpp-aot-reader" -B "%SCRIPT_DIR%\examples\cpp-aot-reader\build" -DPWIZ_SHARP_ROOT="%SCRIPT_DIR%"
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=cmake configure failed" & goto error)

echo ##teamcity[progressMessage 'cmake --build ^(examples\cpp-aot-reader^)']
cmake --build "%SCRIPT_DIR%\examples\cpp-aot-reader\build" --config Release
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=cmake build failed" & goto error)

echo ##teamcity[progressMessage 'run-tests.ps1 ^(CTest + TC JUnit import^)']
pwsh -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%\examples\cpp-aot-reader\run-tests.ps1" -Config Release
set EXIT=%ERRORLEVEL%
if %EXIT% NEQ 0 (set "ERROR_TEXT=CTest failed" & goto error)

REM # Post-build hygiene checks (mirror scripts/misc/tcbuild.bat).
REM # Run from repo root so git sees the full working tree, not just pwiz-sharp/.
pushd "%SCRIPT_DIR%"

echo ##teamcity[progressMessage 'git ls-files --deleted (build should not delete tracked files)']
git ls-files --deleted >"%TEMP%\tcbuild-deleted.txt"
for /f %%A in ("%TEMP%\tcbuild-deleted.txt") do set DELETED_SIZE=%%~zA
if not "%DELETED_SIZE%"=="0" (
    echo ##teamcity[message text='Build deleted tracked files' status='ERROR']
    type "%TEMP%\tcbuild-deleted.txt"
    set EXIT=1
    set ERROR_TEXT=Build deleted tracked files
    popd
    goto error
)

echo ##teamcity[progressMessage 'git status --porcelain (build should not leave untracked files)']
git status --porcelain >"%TEMP%\tcbuild-dirty.txt"
for /f %%A in ("%TEMP%\tcbuild-dirty.txt") do set DIRTY_SIZE=%%~zA
if not "%DIRTY_SIZE%"=="0" (
    echo ##teamcity[message text='Build left uncommitted changes - extend .gitignore' status='ERROR']
    type "%TEMP%\tcbuild-dirty.txt"
    set EXIT=1
    set ERROR_TEXT=Build produced files not in .gitignore
    popd
    goto error
)

popd
popd
exit /b 0

:check_installers
set "PKG_DIR=%SCRIPT_DIR%\scripts\installer\build"
if not exist "%PKG_DIR%\installer-version.txt" (
    set EXIT=1
    set "ERROR_TEXT=No installers were built: scripts\installer\build\installer-version.txt is missing"
    goto :eof
)
set /p PKG_VERSION=<"%PKG_DIR%\installer-version.txt"
for %%N in (ProteoWizard-Setup ProteoWizard-NoNetRuntime-Setup ProteoWizard-WithVendorSdks-Setup) do (
    if not exist "%PKG_DIR%\%%N-%PKG_VERSION%.exe" (
        set EXIT=1
        set "ERROR_TEXT=Installer %%N-%PKG_VERSION%.exe was not built"
    )
)
goto :eof

:error
echo ##teamcity[message text='%ERROR_TEXT%' status='ERROR']
popd
exit /b %EXIT%
