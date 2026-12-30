[Code]
(* -----------------------------------------------------------------------------
  Adding a folder to the PATH and taking it off again, for an installer with a
  task that offers it. A product script calls EnvAddPath from CurStepChanged at
  ssPostInstall and EnvRemovePath from CurUninstallStepChanged at usUninstall
  (before the uninstaller's WM_SETTINGCHANGE broadcast), and sets
  ChangesEnvironment=yes so that Setup broadcasts the change too.

  Per-user installs edit HKCU\Environment, per-machine installs the system
  environment key. Values are REG_EXPAND_SZ, read unexpanded and written back
  unexpanded so existing %VAR% entries survive. Entries are compared without a
  trailing backslash and case-insensitively.
----------------------------------------------------------------------------- *)

function EnvRootKey(): Integer;
begin
  if IsAdminInstallMode then
    Result := HKEY_LOCAL_MACHINE
  else
    Result := HKEY_CURRENT_USER;
end;

function EnvSubKey(): String;
begin
  if IsAdminInstallMode then
    Result := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
  else
    Result := 'Environment';
end;

function EnvPathWithout(const Paths, Dir: String): String;
var
  Rest, Entry: String;
  P: Integer;
begin
  Result := '';
  Rest := Paths;
  while Rest <> '' do
  begin
    P := Pos(';', Rest);
    if P = 0 then
    begin
      Entry := Rest;
      Rest := '';
    end
    else
    begin
      Entry := Copy(Rest, 1, P - 1);
      Delete(Rest, 1, P);
    end;
    if (Entry <> '') and (CompareText(RemoveBackslash(Entry), RemoveBackslash(Dir)) <> 0) then
    begin
      if Result <> '' then
        Result := Result + ';';
      Result := Result + Entry;
    end;
  end;
end;

procedure EnvAddPath(const Dir: String);
var
  Paths: String;
begin
  if not RegQueryStringValue(EnvRootKey(), EnvSubKey(), 'Path', Paths) then
    Paths := '';
  Paths := EnvPathWithout(Paths, Dir);
  if Paths <> '' then
    Paths := Paths + ';';
  Paths := Paths + Dir;
  if RegWriteExpandStringValue(EnvRootKey(), EnvSubKey(), 'Path', Paths) then
    Log('Added to PATH: ' + Dir)
  else
    Log('Failed to add to PATH: ' + Dir);
end;

procedure EnvRemovePath(const Dir: String);
var
  Paths, Trimmed: String;
begin
  if not RegQueryStringValue(EnvRootKey(), EnvSubKey(), 'Path', Paths) then
    Exit;
  Trimmed := EnvPathWithout(Paths, Dir);
  if Trimmed = Paths then
    Exit;
  if RegWriteExpandStringValue(EnvRootKey(), EnvSubKey(), 'Path', Trimmed) then
    Log('Removed from PATH: ' + Dir)
  else
    Log('Failed to remove from PATH: ' + Dir);
end;
