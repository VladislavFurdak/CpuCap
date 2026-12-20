; CPU Cap installer (Inno Setup 6.7+).
; Built by build.ps1, which passes the version and the folder with the published app.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef AppSource
  #define AppSource "..\build\app"
#endif

#define AppName "CPU Cap"
#define AppAuthor "Vladyslav Furdak"
#define AppExe "CpuCap.exe"
#define AppMutexName "CpuCap.SingleInstance"

[Setup]
AppId={{8F3C2A71-5B9E-4D3A-9C1E-2A7B6D4E9F10}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppAuthor}
AppCopyright=Copyright (c) 2027 {#AppAuthor}. All rights reserved.
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
VersionInfoCompany={#AppAuthor}
VersionInfoCopyright=Copyright (c) 2027 {#AppAuthor}. All rights reserved.
; The license terms ("as is", personal non-commercial use only): the user has to accept them before installing
LicenseFile=..\LICENSE.txt
; Per-user install (no administrator rights): %LOCALAPPDATA%\Programs\CPU Cap
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=CpuCap-Setup-{#AppVersion}
SetupIconFile=..\assets\cpucap.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern dynamic
WizardSmallImageFile=..\assets\wizard-small-55.png,..\assets\wizard-small-83.png,..\assets\wizard-small-110.png,..\assets\wizard-small-138.png
WizardImageFile=..\assets\wizard-large-164.png,..\assets\wizard-large-246.png,..\assets\wizard-large-328.png
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809 or newer (needed for the "GPU Engine" counters and .NET 10)
MinVersion=10.0.17763
; The running copy is closed by [Code] below, without the "close applications" page
CloseApplications=no
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
en.AutostartTask=Start CPU Cap when I sign in to Windows
en.ExtraTasks=Additional options:

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:ExtraTasks}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The same autostart value that the "Start with Windows" menu item toggles
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "CPU Cap"; ValueData: """{app}\{#AppExe}"" --autostart"; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "CPU Cap"; Flags: deletevalue; Tasks: not autostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Settings and the log
Type: filesandordirs; Name: "{localappdata}\CPU Cap"

[Code]
{ Closes a running copy of CPU Cap: politely first (CpuCap.exe --exit), then by force. }
procedure StopRunningApp();
var
  ExePath: String;
  ResultCode, Attempt: Integer;
begin
  ExePath := ExpandConstant('{app}\{#AppExe}');
  if FileExists(ExePath) then
    Exec(ExePath, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  Attempt := 0;
  while CheckForMutexes('{#AppMutexName}') and (Attempt < 3) do
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(500);
    Attempt := Attempt + 1;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningApp();
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    StopRunningApp();

  if CurUninstallStep = usPostUninstall then
  begin
    { Autostart may have been turned on from the app's menu rather than by the installer - remove it either way. }
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CPU Cap');
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'CPU Cap');
  end;
end;
