#ifndef AppVersion
  #error AppVersion must be supplied by build-installer.ps1
#endif
#ifndef PayloadRoot
  #error PayloadRoot must be supplied by build-installer.ps1
#endif
[Setup]
AppId={{583BB60B-66A2-4605-9DE2-5D75E7725B18}
AppName=WBTunes
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=WBTunes
DefaultDirName={autopf}\WarmButter\WBTunes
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
[InstallDelete]
; Releases before the WarmButter folder installed to Program Files\WBTunes. Remove that copy when upgrading.
Type: filesandordirs; Name: "{autopf}\WBTunes"
[Files]
Source: "{#PayloadRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{autoprograms}\WBTunes"; Filename: "{app}\WBTunes.exe"
Name: "{autodesktop}\WBTunes"; Filename: "{app}\WBTunes.exe"; Tasks: desktopicon
[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked
[Run]
Filename: "{app}\WBTunes.exe"; Description: "Launch WBTunes"; Flags: nowait postinstall skipifsilent
