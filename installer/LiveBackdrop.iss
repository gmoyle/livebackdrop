; The Windows installer (Inno Setup 6). Built by CI from the published app:
;   iscc /DSourceDir=<dist\LiveBackdrop> [/DAppVersion=1.2.3] installer\LiveBackdrop.iss
; Installs for the current user, without administrator rights, into a folder the
; app can write to, because the app updates itself in place (see Updater.cs).
; /DSuffix=.Test makes a copy that installs beside a real one, for trying it out.

#ifndef SourceDir
  #error Pass /DSourceDir=<folder holding LiveBackdrop.exe>
#endif
#ifndef Suffix
  #define Suffix ""
#endif
#define FileVersion GetVersionNumbersString(AddBackslash(SourceDir) + "LiveBackdrop.exe")
#ifndef AppVersion
  #define AppVersion Copy(FileVersion, 1, RPos(".", FileVersion) - 1)
#endif

[Setup]
; Never change AppId: it's how a new installer finds the old install. Updater.cs uses it too.
AppId=LiveBackdrop{#Suffix}
AppName=LiveBackdrop{#Suffix}
AppVersion={#AppVersion}
AppPublisher=LiveBackdrop
AppPublisherURL=https://github.com/gmoyle/livebackdrop
UninstallDisplayName=LiveBackdrop{#Suffix}
UninstallDisplayIcon={app}\LiveBackdrop.exe
VersionInfoVersion={#FileVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\LiveBackdrop{#Suffix}
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; Asks for LiveBackdrop to be closed first (the mutex is Program.cs's). Meeting apps
; holding the camera driver are left alone: PrepareToInstall moves the driver aside.
AppMutex=Local\LiveBackdrop.SingleInstance{#Suffix}
CloseApplications=no
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputBaseFilename=LiveBackdrop-win-x64-setup

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\LiveBackdrop{#Suffix}"; Filename: "{app}\LiveBackdrop.exe"
Name: "{autodesktop}\LiveBackdrop{#Suffix}"; Filename: "{app}\LiveBackdrop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LiveBackdrop.exe"; Description: "{cm:LaunchProgram,LiveBackdrop}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunName = 'LiveBackdrop{#Suffix}';
  DriverKey = 'CLSID\{60CA7BC7-8057-4CE2-A1DB-F2B5A288E79A}\InprocServer32';

{ Windows lets a loaded DLL be renamed but not replaced. The app deletes *.lbold when it next starts. }
procedure MoveAside(Path: String);
var
  Aside: String;
  I: Integer;
begin
  if not FileExists(Path) then Exit;
  Aside := Path + '.lbold';
  I := 1;
  while FileExists(Aside) do
  begin
    Aside := Path + '.lbold' + IntToStr(I);
    I := I + 1;
  end;
  RenameFile(Path, Aside);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  MoveAside(ExpandConstant('{app}\LiveBackdropCam64.dll'));
  MoveAside(ExpandConstant('{app}\LiveBackdropCam32.dll'));
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { Someone moving from the zip who starts it at sign-in should get this copy from now on. }
  if (CurStep = ssPostInstall) and RegValueExists(HKCU, RunKey, RunName) then
    RegWriteStringValue(HKCU, RunKey, RunName, ExpandConstant('"{app}\LiveBackdrop.exe" --minimized'));
end;

function IsOurs(Path: String): Boolean;
begin
  Result := Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Path)) > 0;
end;

procedure RemoveDriver;
var
  Path, Cmd: String;
  Code: Integer;
begin
  { Only when Windows uses this copy's driver; another copy's is left alone. Removing it needs an administrator. }
  if not (RegQueryStringValue(HKCR64, DriverKey, '', Path) and IsOurs(Path)) then Exit;
  Cmd := ExpandConstant('/c ""{win}\System32\regsvr32.exe" /s /u "{app}\LiveBackdropCam64.dll"'
    + ' & "{win}\SysWOW64\regsvr32.exe" /s /u "{app}\LiveBackdropCam32.dll""');
  if not ShellExec('runas', ExpandConstant('{win}\System32\cmd.exe'), Cmd, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Log('The camera driver was not removed: ' + SysErrorMessage(Code));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RemoveDriver;
    if RegQueryStringValue(HKCU, RunKey, RunName, Value) and IsOurs(Value) then
      RegDeleteValue(HKCU, RunKey, RunName);
  end;
  { Files that in-app updates added aren't in the uninstaller's list. Only ever clears our own default folder. }
  if (CurUninstallStep = usPostUninstall)
     and (CompareText(ExpandConstant('{app}'), ExpandConstant('{localappdata}\Programs\LiveBackdrop{#Suffix}')) = 0) then
    DelTree(ExpandConstant('{app}'), True, True, True);
end;
