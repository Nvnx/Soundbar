; Soundbar-Setup.exe, built by build.ps1 with Inno Setup 6:
;   ISCC.exe /DAppVersion=1.0.1 installer.iss
; It installs the single-file Soundbar.exe from dist\ for the current user only, so it never asks
; for admin rights. The app's own updater runs it with /VERYSILENT, and it starts Soundbar again
; when it is done.

#ifndef AppVersion
  #error Pass the version: ISCC.exe /DAppVersion=1.2.3 installer.iss
#endif

[Setup]
; Never change AppId: it is how a new version finds the one it replaces
AppId={{CDEABB7C-68E2-4048-BB8A-8C3A1BC8A837}
AppName=Soundbar
AppVersion={#AppVersion}
AppVerName=Soundbar {#AppVersion}
AppPublisher=Nvnx
AppPublisherURL=https://github.com/Nvnx/Soundbar
AppSupportURL=https://github.com/Nvnx/Soundbar
AppUpdatesURL=https://github.com/Nvnx/Soundbar/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Soundbar
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=Soundbar-Setup
SetupIconFile=Assets\Soundbar.ico
UninstallDisplayIcon={app}\Soundbar.exe
UninstallDisplayName=Soundbar
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Soundbar is closed in PrepareToInstall below; the restart manager would only ask again
CloseApplications=no

[Tasks]
Name: "startup"; Description: "Start Soundbar when I sign in"

[Files]
Source: "dist\Soundbar.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Soundbar"; Filename: "{app}\Soundbar.exe"

[Registry]
; The same Run entry the app's own "Start with Windows" writes. Only on a fresh install, so an
; update leaves it however the user has set it since.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "Soundbar"; ValueData: """{app}\Soundbar.exe"""; Tasks: startup; Check: IsFreshInstall

[Run]
Filename: "{app}\Soundbar.exe"; Description: "Start Soundbar"; Flags: nowait postinstall skipifsilent
; An update from inside the app is silent: start the new version straight away
Filename: "{app}\Soundbar.exe"; Flags: nowait; Check: WizardSilent

[Code]
const
  InstanceMutex      = 'Local\Soundbar.SingleInstance';
  ExitEvent          = 'Local\Soundbar.Exit';
  EVENT_MODIFY_STATE = $0002;

var
  FreshInstall: Boolean;

function OpenEvent(dwDesiredAccess: DWORD; bInheritHandle: BOOL; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function InitializeSetup(): Boolean;
begin
  // Read before this setup writes its own entry
  FreshInstall := not RegKeyExists(HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{CDEABB7C-68E2-4048-BB8A-8C3A1BC8A837}_is1');
  Result := True;
end;

function IsFreshInstall(): Boolean;
begin
  Result := FreshInstall;
end;

{ Asks a running Soundbar to exit the way its tray Exit does. A copy too old to listen for that,
  or one that does not go within ten seconds, is ended. }
procedure CloseSoundbar();
var
  Handle: THandle;
  Tries, Code: Integer;
begin
  if not CheckForMutexes(InstanceMutex) then Exit;

  Handle := OpenEvent(EVENT_MODIFY_STATE, False, ExitEvent);
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
  end;

  Tries := 0;
  while CheckForMutexes(InstanceMutex) and (Tries < 40) do
  begin
    Sleep(250);
    Tries := Tries + 1;
  end;

  if CheckForMutexes(InstanceMutex) then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Soundbar.exe', '', SW_HIDE,
         ewWaitUntilTerminated, Code);
    Sleep(800);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseSoundbar();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseSoundbar();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  // The Run entry, whether the setup or the app wrote it, but only while it is this copy's
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Soundbar', Command) then
      if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Command)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Soundbar');
end;
