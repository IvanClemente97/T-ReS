; Inno Setup installer definition for T-ReS Multi-Sim.
#define MyAppName "T-ReS Multi-Sim"
#ifndef MyAppVersion
 #define MyAppVersion "0.1.0"
#endif
#define MyAppPublisher "T-ReS"
#define MyAppExeName "TReS-MS.exe"
[Setup]
AppId={{B1E62B8D-2F10-4F29-8A64-1A1C1F90A5D1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; Per-user install: settings and tracks already live in %LOCALAPPDATA%, so no
; administrator rights are needed to install or update the application.
DefaultDirName={localappdata}\Programs\T-ReS Multi-Sim
DefaultGroupName={#MyAppName}
OutputDir=..\artifacts
OutputBaseFilename=T-ReS-MS-Setup-{#MyAppVersion}-win-x64
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
PrivilegesRequired=lowest
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
[Tasks]
Name: "desktopicon"; Description: "Crear acceso directo en el escritorio"; GroupDescription: "Accesos directos:"
[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Iniciar {#MyAppName}"; Flags: postinstall nowait skipifsilent
