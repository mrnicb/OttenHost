; OttenHost Inno Setup 6 Script (Per-User Installation for UAC-free Auto-Updates)
#define MyAppName "OttenHost"
#ifndef MyAppVersion
  #define MyAppVersion "0.4.4"
#endif
#define MyAppPublisher "OttenHost"
#define MyAppExeName "OttenHost.exe"

[Setup]
AppId={{8D7E52E4-4C94-4A75-A2E7-4F7D3B91B6E2}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\OttenHost
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
; Per-User install so GitHub Auto-Updater can replace OttenHost.exe without UAC elevation
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\publish\installer
OutputBaseFilename=OttenHost-Setup
SetupIconFile=..\src\OttenHost.App\Assets\OttenHost.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
WizardImageFile=assets\wizard-sidebar.bmp
WizardSmallImageFile=assets\wizard-small.bmp
WizardImageStretch=yes
AppMutex=Local\OttenHost_SingleInstance_Mutex
CloseApplications=yes
CloseApplicationsFilter=OttenHost.exe

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "OttenHost beim Windows-Start automatisch minimiert im System-Tray starten"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\win-x64\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "OttenHost"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Clean up self-updater backup artifacts while preserving %LocalAppData%\OttenHost user server profiles/configs
Type: files; Name: "{app}\OttenHost.exe.old"
Type: files; Name: "{app}\*.tmp"
