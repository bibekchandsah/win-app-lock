; Inno Setup Script for AppLock
; Download Inno Setup from: https://jrsoftware.org/isdl.php
;
; The setup asks for administrator rights one time at the start. It then installs
; the app, the virtual camera files and (when the task is ticked) the Face Lock
; files and service. No PowerShell window and no second elevation prompt.

#define MyAppName "AppLock"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "Bibek Chand Sah"
#define MyAppURL "https://github.com/bibekchandsah/win-app-lock"
#define MyAppExeName "AppLock.exe"
#define FaceClsid "{{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"

[Setup]
AppId={{D37F29B8-9A74-4F3D-BA39-2A5F899D5F01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir=.\installer-output
OutputBaseFilename=AppLock-Setup-v{#MyAppVersion}
SetupIconFile=.\src\AppLock\icons\icon.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64
ArchitecturesAllowed=x64
; One elevation for the whole setup: files in Program Files, Face Lock service and tiles.
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startupicon"; Description: "Start AppLock automatically when Windows starts"; GroupDescription: "Startup Options:"
Name: "facelock"; Description: "Install face sign-in at the Windows lock screen (experimental)"; GroupDescription: "Face sign-in:"

[Files]
; All self-contained published files, including the virtual camera files.
Source: "publish\x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Face Lock tools go next to the app: {app}\FaceLock is C:\Program Files\AppLock\FaceLock.
Source: "spike\facelock-credprov\dist\*"; DestDir: "{app}\FaceLock"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs; Tasks: facelock

[Dirs]
; Created with the normal ProgramData rights: SYSTEM writes faces, users read them.
Name: "{commonappdata}\AppLock\FaceLock"; Tasks: facelock

[Registry]
; The lock-screen provider, registered only when the Face Lock task is ticked.
Root: HKLM; Subkey: "SOFTWARE\Classes\CLSID\{#FaceClsid}"; ValueType: string; ValueData: "AppLock Face Unlock provider"; Flags: uninsdeletekey; Tasks: facelock
Root: HKLM; Subkey: "SOFTWARE\Classes\CLSID\{#FaceClsid}\InprocServer32"; ValueType: string; ValueData: "{app}\FaceLock\AppLock.FaceSpikeProvider.dll"; Flags: uninsdeletevalue; Tasks: facelock
Root: HKLM; Subkey: "SOFTWARE\Classes\CLSID\{#FaceClsid}\InprocServer32"; ValueName: "ThreadingModel"; ValueType: string; ValueData: "Apartment"; Flags: uninsdeletevalue; Tasks: facelock
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{#FaceClsid}"; ValueType: string; ValueData: "AppLock Face Unlock"; Flags: uninsdeletekey; Tasks: facelock

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{userstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startupicon

[Run]
; runasoriginaluser: the app must not run as administrator.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallDelete]
Type: filesandordirs; Name: "{app}\FaceLock"
Type: filesandordirs; Name: "{commonappdata}\AppLock\FaceLock"
Type: filesandordirs; Name: "C:\Users\Public\AppLock"

[Code]
const
  FaceService = 'AppLockFaceUnlock';

procedure InstallFaceLockService();
var
  ResultCode: Integer;
  DataDir: string;
  ServiceExe: string;
begin
  DataDir := ExpandConstant('{commonappdata}\AppLock\FaceLock');
  ForceDirectories(DataDir);

  if not FileExists(DataDir + '\policy.json') then
    SaveStringToFile(DataDir + '\policy.json',
      '{"failuresBeforeTileDisabled":10,"matchThreshold":0.72,"failuresBeforeCooldown":5,"cooldownSeconds":15}', False);
  SaveStringToFile(DataDir + '\armed.flag', 'armed', False);

  ServiceExe := ExpandConstant('{app}\FaceLock\AppLock.FaceSpikeService.exe');
  if not FileExists(ServiceExe) then
  begin
    MsgBox('The Face Lock service file is missing in the setup. Face Lock was not installed.', mbError, MB_OK);
    exit;
  end;

  if RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\' + FaceService) then
    Exec('sc.exe', 'config ' + FaceService + ' start= auto', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
  begin
    Exec('sc.exe', 'create ' + FaceService + ' binPath= "' + ServiceExe + '" start= auto',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('sc.exe', 'description ' + FaceService + ' "AppLock face sign-in at the Windows lock screen"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  Exec('sc.exe', 'start ' + FaceService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('facelock') then
    InstallFaceLockService();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exec('sc.exe', 'stop ' + FaceService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('sc.exe', 'delete ' + FaceService, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
