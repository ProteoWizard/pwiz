; -----------------------------------------------------------------------------
; Inno Setup script for Osprey (Windows x64).
;
; Built by ..\package.ps1 -Setup, which dotnet-publishes a self-contained win-x64
; Osprey into a staging folder and then invokes ISCC with:
;   /DStagingDir=<self-contained win-x64 publish folder>
;   /DMyAppVersion=<YEAR.ORDINAL.BRANCH.DOY>       (Get-OspreyVersion)
;   /DOutputDir=..., /DOutputBaseFilename=Osprey-Setup-<version>
;   /DNoNetRuntime                                 (with the stage that has no runtime)
;
; The default payload is self-contained (its own .NET runtime), so unlike the
; ProteoWizard-Sharp installer there is no runtime prerequisite. The NoNetRuntime
; variant (Osprey-NoNetRuntime-Setup-<version>.exe) is compiled from a publish
; without the runtime and refuses to install unless .NET 10 is installed, as
; Skyline's NoNetRuntime installer does.
;
; What the installer does, mirroring ProteoWizard-Sharp minus its Explorer
; context-menu verbs (Osprey is a command-line tool):
;   - Ask "for me" (per-user, no admin) or "for everyone" (per-machine, admin)
;   - Ask for a standard install (replaced in place by newer versions) or a
;     version-specific one (kept beside other versions, never replaced); see
;     scripts\installer\common\InstallType.iss
;   - Install to %LOCALAPPDATA%\Programs\Osprey\ or %ProgramFiles%\Osprey\
;     (plus " <version>" for a version-specific install)
;   - Optionally put the install directory on the user's or the system PATH so
;     `osprey` resolves in any shell (what the retired WiX .msi always did)
;   - Optionally add Start Menu shortcuts: a command prompt with Osprey on the
;     PATH and the command-line documentation
;   - Standard uninstall via Programs and Features, which also takes the
;     directory back off the PATH
; -----------------------------------------------------------------------------

#define MyAppName "Osprey"
#ifndef MyAppVersion
  #define MyAppVersion "0.0.0.0"
#endif
#define MyAppPublisher "MacCoss Lab, University of Washington"
#define MyAppURL "https://github.com/ProteoWizard/pwiz/tree/master/pwiz_tools/Osprey"
; The stable AppId (not the retired .msi's UpgradeCode: an Inno install and an MSI
; are unrelated records). A standard install is keyed on exactly this, a
; version-specific install on "<this>_<version>".
#define AppBaseId "{8C03D3FA-EA86-4678-B6C4-E356E7EF1D68}"

#ifndef StagingDir
  #error StagingDir must be passed (/DStagingDir=<publish folder>); see package.ps1
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "Osprey-Setup-" + MyAppVersion
#endif

[Setup]
AppId={code:InstallTypeAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
VersionInfoVersion={#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
UninstallDisplayName={code:InstallTypeDisplayName}
UninstallDisplayIcon={app}\Osprey.exe
; The installer's own icon: the one Osprey.exe carries (Osprey.csproj ApplicationIcon).
SetupIconFile=..\Osprey\Osprey.ico
; See InstallType.iss for why these three are what they are.
DisableDirPage=no
UsePreviousLanguage=no
UsePreviousPrivileges=no
DisableProgramGroupPage=yes
#ifdef SignSetup
; package.ps1 -Sign defines the "ospreysign" tool on the ISCC command line
; (/Sospreysign=...); Inno then signs the uninstaller and the Setup.exe with it.
SignTool=ospreysign
SignedUninstaller=yes
#endif
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Setup broadcasts WM_SETTINGCHANGE after the PATH edits in [Code], so open
; shells that re-read the environment (and new ones) see the change.
ChangesEnvironment=yes
CloseApplications=yes
RestartApplications=no
AlwaysRestart=no
RestartIfNeededByRun=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addtopath";  Description: "Add Osprey to the PATH, in place of any other installed Osprey (so ""osprey"" works in any command prompt)"; \
    GroupDescription: "Command line:"
Name: "startmenu";  Description: "Add &Start Menu shortcuts (Osprey command prompt, documentation)"; \
    GroupDescription: "Start Menu shortcuts:"

[Files]
; The whole self-contained publish tree, as staged by package.ps1 (Osprey.exe,
; the runtime, Documentation\, README.md, LICENSE - the license ships but is not
; a wizard page, matching the ProteoWizard-Sharp installer).
Source: "{#StagingDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; {group} already carries the version for a version-specific install.
; The quoted `set ""PATH=...""` form keeps the trailing space before && out of the
; last PATH entry. WorkingDir stays a literal %USERPROFILE% (Setup only expands
; {...} constants) so the shell resolves it for whoever launches the shortcut,
; not the account that ran a per-machine install.
Name: "{group}\Osprey Command Prompt"; Filename: "{cmd}"; \
    Parameters: "/k set ""PATH={app};%PATH%""&& osprey --help"; \
    WorkingDir: "%USERPROFILE%"; IconFilename: "{app}\Osprey.exe"; Tasks: startmenu; \
    Comment: "Command prompt with Osprey {#MyAppVersion} on the PATH"
Name: "{group}\Osprey Documentation"; Filename: "{app}\Documentation\CommandLine.html"; \
    Tasks: startmenu; Comment: "Osprey command-line reference"

; NoNetRuntime: stop with a download link when .NET is missing. Osprey is a console
; program, so the base runtime is enough; the Desktop Runtime brings it too.
#ifdef NoNetRuntime
#define DotNetMajor "10"
#define DotNetSharedFramework "Microsoft.NETCore.App"
#define DotNetRuntimeName "Runtime"
#define ProductDisplayName MyAppName
#include "..\..\..\scripts\installer\common\DotNetDesktopRuntime.iss"
#endif

[Registry]
; Where the standard install lives, for tools that want to find Osprey without
; walking the PATH (the retired .msi wrote the same value under HKLM).
; Version-specific installs deliberately do not claim it.
Root: HKA; Subkey: "Software\University of Washington\Osprey"; \
    ValueType: string; ValueName: "InstallPath"; ValueData: "{app}"; \
    Flags: uninsdeletevalue uninsdeletekeyifempty; Check: not IsVersionedInstall

; The PATH edits the "addtopath" task makes; see the file for how.
#include "..\..\..\scripts\installer\common\EnvPath.iss"

[Code]
{ Takes every other installed Osprey, standard or version-specific, off the PATH this
  install edits, so that the one being added is the "osprey" a command prompt finds:
  EnvAddPath adds to the end, where an older entry would otherwise stay in front. Only
  the installs registered where this one is (per-user or per-machine) are found, and
  only that PATH is edited; a per-machine entry stays ahead of any per-user one. }
procedure RemoveOtherInstallsFromPath();
var
  UninstallKey, Dir: String;
  Names: TArrayOfString;
  I: Integer;
begin
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall';
  if not RegGetSubkeyNames(HKA, UninstallKey, Names) then
    Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if (Pos(Uppercase('{#AppBaseId}'), Uppercase(Names[I])) = 1) and
       RegQueryStringValue(HKA, UninstallKey + '\' + Names[I], 'Inno Setup: App Path', Dir) and
       (Dir <> '') then
      EnvRemovePath(Dir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
  begin
    RemoveOtherInstallsFromPath();
    EnvAddPath(ExpandConstant('{app}'));
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { Unconditional: removing an entry that was never added is a no-op, and the
    uninstaller has no record of which tasks the install selected. usUninstall
    rather than usPostUninstall, so the edit precedes the uninstaller's
    WM_SETTINGCHANGE broadcast. }
  if CurUninstallStep = usUninstall then
    EnvRemovePath(ExpandConstant('{app}'));
end;

#include "..\..\..\scripts\installer\common\LegacyMsi.iss"
{ The first Osprey packaging was a per-machine WiX .msi into the same
  %ProgramFiles%\Osprey folder (UpgradeCode from the retired Osprey.wxs); refuse
  a per-machine install over it. }
<event('InitializeSetup')>
function LegacyMsiInitializeSetup(): Boolean;
begin
  Result := True;
  if IsAdminInstallMode then
    Result := LegacyMsiAbortIfInstalled('Osprey', ['{7B0D9C2A-4E6F-4A1B-8C3D-2F5E6A7B8C9D}']);
end;

{ Standard / version-specific wizard page and the AppId, directory, group and
  display-name code the [Setup] section routes through. }
#include "..\..\..\scripts\installer\common\InstallType.iss"
