#define AppVersion "2026.11.03.01"
[Setup]
AppId={{583BB60B-66A2-4605-9DE2-5D75E7725B18}
AppName=WBTunes
AppVersion={#AppVersion}
AppPublisher=WBTunes
DefaultDirName={autopf}\WBTunes
UsePreviousAppDir=no
DefaultGroupName=WBTunes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=WBTunes-{#AppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\WBTunes.Desktop\Assets\WBTunes.ico
UninstallDisplayIcon={app}\WBTunes.exe
CloseApplications=yes
[Files]
Source: "..\artifacts\WBTunes-2026.11.03.01-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{autoprograms}\WBTunes"; Filename: "{app}\WBTunes.exe"
Name: "{autodesktop}\WBTunes"; Filename: "{app}\WBTunes.exe"; Tasks: desktopicon
[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked
[Run]
Filename: "{app}\WBTunes.exe"; Description: "Launch WBTunes"; Flags: nowait postinstall skipifsilent
