@setlocal
echo on
if "%1" == "final" (
    set EXPORTARGS=--overrideAll
) else if "%1" == "incremental" (
    set EXPORTARGS=
) else (
    echo Usage %~nx0 final^|incremental
    set ERRORLEVEL=1
    goto end
)

call %~dp0SetVariables.bat
if %ERRORLEVEL% neq 0 (
    goto end
)

set LASTVERSIONDB=%PWIZ_ROOT%\pwiz_tools\Skyline\Translation\LastReleaseResources.db
if not exist %LASTVERSIONDB% (
    echo %LASTVERSIONDB% does not exist
    set ERRORLEVEL=1
    goto end
)
REM Osprey is not in LastReleaseResources.db yet, so importLastVersion would revert its
REM translations to English. Remove this exclusion once Osprey is part of the baseline.
set EXTRA_EXCLUDE=pwiz_tools\Osprey
pushd %PWIZ_ROOT%
call %~dp0MakeResourcesDb.bat %WORKDIR%\CurrentRelease.db
popd
pushd %WORKDIR%
REM Russian (ru), German (de), French (fr) and Spanish (es) are not in LastReleaseResources.db
REM yet either. Leaving them off --language keeps importLastVersion from reverting those drafts:
REM their .resx files are left as they are. Add each here once a release puts it in the baseline.
%RESORGANIZER% importLastVersion --db CurrentRelease.db %LASTVERSIONDB% --output MergedResources.db --language ja zh-Hans
if %ERRORLEVEL% neq 0 (
    goto error
)
%RESORGANIZER% exportResx %EXPORTARGS% --db MergedResources.db MergedResxFiles.zip
if %ERRORLEVEL% neq 0 (
    goto error
)
popd
pushd %PWIZ_ROOT%
libraries\7za.exe x -y %WORKDIR%\MergedResxFiles.zip
if %ERRORLEVEL% neq 0 (
    goto error
)
popd

echo SUCCESS
goto end
:error
echo ERROR
:end
