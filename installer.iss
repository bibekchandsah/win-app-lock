; Inno Setup Script for AppLock
; Download Inno Setup from: https://jrsoftware.org/isdl.php

#define MyAppName "AppLock"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "Bibek Chand Sah"
#define MyAppURL "https://github.com/bibekchandsah/win-app-lock"
#define MyAppExeName "AppLock.exe"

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
PrivilegesRequired=lowest
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startupicon"; Description: "Start AppLock automatically when Windows starts"; GroupDescription: "Startup Options:"
Name: "facelock"; Description: "Install face sign-in at the Windows lock screen (experimental, asks for administrator rights)"; GroupDescription: "Face sign-in:"

[Files]
; All self-contained published files
Source: "publish\x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Face Lock files, copied to a temporary folder and installed with administrator rights
Source: "spike\facelock-credprov\dist\*"; DestDir: "{tmp}\facelock\payload"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "installer-facelock.ps1"; DestDir: "{tmp}\facelock"; Flags: ignoreversion
Source: "installer-facelock.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{userstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startupicon

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{tmp}\facelock\installer-facelock.ps1"" -Payload ""{tmp}\facelock\payload"""; StatusMsg: "Installing Face Lock files..."; Flags: waituntilterminated runhidden; Tasks: facelock
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\installer-facelock.ps1"" -Uninstall"; Flags: waituntilterminated runhidden; RunOnceId: "RemoveFaceLock"
