[Code]
(* The private .NET runtime's ownership of {app}\dotnet, shared by the ProteoWizard and Skyline
   installers (#include from anywhere; it opens its own [Code] section).

   build.ps1 puts a marker file, private-runtime.txt, in the runtime folder of the
   private-runtime stage (common\PrivateDotNetRuntime.ps1). A dotnet folder holding it is ours,
   and the including script's [InstallDelete] removes it before every install, so an upgrade
   leaves no older runtime behind. (No line here may start with a [section] tag: Inno reads
   those before it reads Pascal comments.)

   A dotnet folder without it belongs to someone else, and the install refuses the folder
   before copying anything. Copying the private runtime into it would mark it as ours, so the
   next install would delete it, foreign files and all; and every variant's executables look
   in {app}\dotnet first, so they would run on whatever runtime it holds.

   Defines PrepareToInstall, so an including script must not define its own. *)

function IsOurPrivateRuntime(): Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\dotnet\private-runtime.txt'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  runtimeDir: String;
begin
  Result := '';
  runtimeDir := ExpandConstant('{app}\dotnet');
  if DirExists(runtimeDir) and not IsOurPrivateRuntime() then
    Result := 'Setup cannot install into ' + ExpandConstant('{app}') +
      ' because it already has a dotnet folder that Setup did not create (' + runtimeDir +
      '). Choose a different folder, or move that dotnet folder away first.';
end;
