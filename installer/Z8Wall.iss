; Z8Wall installer script for Inno Setup 6+
; Build the portable app first:  powershell -ExecutionPolicy Bypass -File scripts\Publish.ps1
; Then compile this script with ISCC.exe (Inno Setup compiler) to produce Z8Wall-1.0.0-Setup.exe.

#define MyAppName "Z8Wall"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Zyo Studio"
#define MyAppExeName "Z8Wall.exe"

[Setup]
AppId={{6E0D7E52-6B83-4B5E-9E1F-7A6D8C93B0F4}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\Zyo Studio\Z8Wall
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\release
OutputBaseFilename=Z8Wall-{#MyAppVersion}-Setup
SetupIconFile=..\Assets\Brand\z8wall.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.17763

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
Source: "..\release\Z8Wall\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Z8Wall registers its own per-user startup entry (path-aware for portable moves).
; Clean it up during uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Z8Wall"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
