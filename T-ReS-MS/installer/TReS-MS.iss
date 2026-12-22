; Inno Setup installer definition for T-ReS Multi-Sim.
; Version rule (Ivan, 2026-12-21): every generated software is version
; 0.2.0. Do not bump the version in builds or installer.

#define MyAppName "T-ReS Multi-Sim"

#ifndef MyAppVersion

 #define MyAppVersion "0.2.0"

#endif

#define MyAppPublisher "T-ReS"

#define MyAppExeName "TReS-MS.exe"

[Setup]

; AppId is the identity of the installation: keeping it (and the default
; folder below) unchanged across versions is what makes a new installer
; upgrade the previous version in place instead of installing a second copy
; with a duplicate entry in Windows Apps. Never change it.

AppId={{B1E62B8D-2F10-4F29-8A64-1A1C1F90A5D1}

AppName={#MyAppName}

AppVersion={#MyAppVersion}

AppPublisher={#MyAppPublisher}

UninstallDisplayName={#MyAppName}

; Per-user install: settings and tracks already live in %LOCALAPPDATA%, so no
; administrator rights are needed to install or update the application.

DefaultDirName={localappdata}\Programs\T-ReS Multi-Sim

DefaultGroupName={#MyAppName}

; On upgrade, reuse the folder, Start-menu group and task choices of the
; previous installation and skip those wizard pages, so installing a new
; version over the old one needs no decisions. (These are Inno's defaults;
; they are spelled out so a future edit does not break upgrades by accident.)

UsePreviousAppDir=yes

UsePreviousGroup=yes

UsePreviousTasks=yes

DisableDirPage=auto

DisableProgramGroupPage=auto

; If T-ReS MS is running, close it through the Windows Restart Manager
; before replacing its files, instead of failing on locked files or asking
; for a reboot. The app does not create a mutex on purpose: AppMutex would
; abort the setup while the app is open rather than closing it cleanly.
; RestartApplications stays off because the [Run] entry below already offers
; to launch the updated version; restarting both would open it twice.
; The history sidecar (history\node.exe) is an .exe under {app}, so the
; same filter closes it too; no orphan Node process survives an upgrade.

CloseApplications=yes

CloseApplicationsFilter=*.exe,*.dll

RestartApplications=no

OutputDir=..\artifacts

OutputBaseFilename=T-ReS-MS-Setup-{#MyAppVersion}-win-x64

ArchitecturesInstallIn64BitMode=x64compatible

ArchitecturesAllowed=x64compatible

PrivilegesRequired=lowest

Compression=lzma2

SolidCompression=yes

WizardStyle=modern

UninstallDisplayIcon={app}\{#MyAppExeName}

; Logo T-Rex elegido por Ivan: icono del instalador. El .ico se genera al
; compilar/publicar la app (Assets\app.ico.b64 -> app.ico), así que hay que
; publicar antes de ejecutar ISCC, como ya hace el workflow de CI.
SetupIconFile=..\src\TReS.App\Assets\app.ico

[InstallDelete]

; Clean upgrade: remove everything the previous version left in the program
; folder before copying the new files, so obsolete executables, libraries or
; subfolders from an older build cannot linger and mix with the new version.
; This is scoped to {app} only: user data (settings.json, tracks\ and the
; history database history.db) lives in %LOCALAPPDATA%\T-ReS-MS, outside
; {app}, and is never touched here, so configuration, track calibrations
; and saved sessions survive every update and uninstall. Nothing user-owned
; should be stored inside the program folder.

Type: filesandordirs; Name: "{app}\*"

[Files]

Source: "..\publish\win-x64\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]

Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"

Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]

Name: "desktopicon"; Description: "Crear acceso directo en el escritorio"; GroupDescription: "Accesos directos:"

[Run]

Filename: "{app}\{#MyAppExeName}"; Description: "Iniciar {#MyAppName}"; Flags: postinstall nowait skipifsilent
