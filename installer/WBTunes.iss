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
AppPublisher=Warm Butter Design
AppPublisherURL=https://warmbutter.com
AppSupportURL=https://github.com/dgoldwas/WBTunes/issues
AppCopyright=Copyright (c) 2026 Warm Butter Design. MIT License.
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
; The DLNA media server (off until chosen in Preferences) answers players on private networks: HTTP on TCP and SSDP discovery on UDP 1900.
; Each rule is removed first so an upgrade doesn't add a second copy.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""WBTunes media server"""; Flags: runhidden waituntilterminated; StatusMsg: "Allowing the DLNA media server through Windows Firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""WBTunes media server"" dir=in action=allow program=""{app}\WBTunes.exe"" protocol=TCP profile=private enable=yes"; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""WBTunes media server"" dir=in action=allow program=""{app}\WBTunes.exe"" protocol=UDP localport=1900 profile=private enable=yes"; Flags: runhidden waituntilterminated
Filename: "{app}\WBTunes.exe"; Description: "Launch WBTunes"; Flags: nowait postinstall skipifsilent
[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""WBTunes media server"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveDlnaFirewallRule"
