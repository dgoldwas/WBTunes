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
DefaultGroupName=WarmButter
UsePreviousGroup=no
DisableProgramGroupPage=yes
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
; Earlier releases put the Start menu shortcut at the top level; it now lives in the WarmButter folder.
Type: files; Name: "{autoprograms}\WBTunes.lnk"
; Releases up to 2026.12.01.01 were self-contained and installed the whole .NET runtime beside WBTunes.exe. WBTunes now
; runs on the shared .NET 8 Desktop Runtime in C:\Program Files\dotnet (see [Code]), so remove that copy when upgrading.
; This runs just before the new files are copied: every top-level DLL is removed and the new release puts back its own
; (only the top level: tools\ keeps its FFmpeg until the new copy replaces it). WBTunes keeps no user data in {app};
; the library and settings live in Music\WBTunes and %LOCALAPPDATA%.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\createdump.exe"
; The runtime's WPF and Windows Forms resource translations, one folder per language.
Type: filesandordirs; Name: "{app}\cs"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\ja"
Type: filesandordirs; Name: "{app}\ko"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\pt-BR"
Type: filesandordirs; Name: "{app}\ru"
Type: filesandordirs; Name: "{app}\tr"
Type: filesandordirs; Name: "{app}\zh-Hans"
Type: filesandordirs; Name: "{app}\zh-Hant"
; The documentation is installed again in full, so files dropped from docs\ don't linger.
Type: filesandordirs; Name: "{app}\docs"
[Files]
; Framework-dependent: WBTunes.exe starts on the machine-wide .NET 8 Desktop Runtime, which [Code] installs first when
; it is missing. tools\ holds WBTunes' own LGPL FFmpeg build.
Source: "{#PayloadRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\WBTunes"; Filename: "{app}\WBTunes.exe"
Name: "{autodesktop}\WBTunes"; Filename: "{app}\WBTunes.exe"; Tasks: desktopicon
[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked
[Run]
; The DLNA media server (off until chosen in Preferences) answers players on private networks: HTTP on TCP and SSDP discovery on UDP 1900.
; Each rule is removed first so an upgrade doesn't add a second copy.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""WBTunes media server"""; Flags: runhidden waituntilterminated; StatusMsg: "Allowing the DLNA media server through Windows Firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""WBTunes media server"" dir=in action=allow program=""{app}\WBTunes.exe"" protocol=TCP profile=private enable=yes"; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""WBTunes media server"" dir=in action=allow program=""{app}\WBTunes.exe"" protocol=UDP localport=1900 profile=private enable=yes"; Flags: runhidden waituntilterminated
; Repair the original user's shortcuts on both silent and interactive installs.
; A normal startup also covers Setup launched from an already elevated process.
Filename: "{app}\WBTunes.exe"; Parameters: "--repair-legacy-install"; Flags: runasoriginaluser runhidden waituntilterminated
Filename: "{app}\WBTunes.exe"; Description: "Launch WBTunes"; Flags: nowait postinstall skipifsilent
[UninstallDelete]
; Shared with other Warm Butter apps, so it goes only once the last one is uninstalled.
Type: dirifempty; Name: "{group}"
[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""WBTunes media server"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveDlnaFirewallRule"
[Code]
// The Microsoft .NET 8 Desktop Runtime, shared by every installed Warm Butter .NET app.
// This section is the same in each of their installers.
const
  DotNetRuntimeUrl = 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe';
  DotNetRuntimeFile = 'windowsdesktop-runtime-8-win-x64.exe';
  DotNetRuntimeHelp = 'https://dotnet.microsoft.com/download/dotnet/8.0';

var
  DotNetProgressPage: TOutputProgressWizardPage;

function IsDotNetDesktopRuntime8Installed: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  begin
    try
      repeat
        if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if (DotNetProgressPage <> nil) and (ProgressMax > 0) then
    DotNetProgressPage.SetProgress(Integer(Progress div 1024), Integer(ProgressMax div 1024));
  Result := True;
end;

procedure InitializeWizard;
begin
  DotNetProgressPage := CreateOutputProgressPage('Installing the Microsoft .NET 8 Desktop Runtime',
    'WBTunes needs it to run. It is shared with other apps and installed once.');
end;

function DotNetRuntimeMissingMessage(const Reason: String): String;
begin
  Result := 'WBTunes needs the Microsoft .NET 8 Desktop Runtime, which could not be installed (' + Reason + '). ' +
    'Download it from ' + DotNetRuntimeHelp + ' (".NET Desktop Runtime", Windows x64), install it, then run this Setup again.';
end;

function InstallDotNetDesktopRuntime8(var NeedsRestart: Boolean): String;
var
  Installer: String;
  ResultCode: Integer;
begin
  Result := '';
  try
    DownloadTemporaryFile(DotNetRuntimeUrl, DotNetRuntimeFile, '', @OnDownloadProgress);
  except
    Result := DotNetRuntimeMissingMessage('the download failed: ' + GetExceptionMessage);
  end;
  if Result <> '' then Exit;
  Installer := ExpandConstant('{tmp}\' + DotNetRuntimeFile);
  DotNetProgressPage.SetText('Installing the .NET 8 Desktop Runtime...', '');
  DotNetProgressPage.SetProgress(0, 0);
  if not Exec(Installer, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := DotNetRuntimeMissingMessage('its installer could not be started: ' + SysErrorMessage(ResultCode))
  // 1638: a newer 8.x is already installed. 3010: installed, but Windows needs a restart to finish.
  else if ResultCode = 3010 then
    NeedsRestart := True
  else if (ResultCode <> 0) and (ResultCode <> 1638) then
    Result := DotNetRuntimeMissingMessage('its installer exited with code ' + IntToStr(ResultCode));
  if (Result = '') and not IsDotNetDesktopRuntime8Installed then
    Result := DotNetRuntimeMissingMessage('it is still missing after its installer finished');
end;

// Runs before any file is installed. A non-empty result stops Setup with that message, so WBTunes is never
// installed without a runtime to start it. Works in /SILENT and /VERYSILENT too (WBTunes' updater uses /SILENT).
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if IsDotNetDesktopRuntime8Installed then Exit;
  DotNetProgressPage.SetText('Downloading the .NET 8 Desktop Runtime from Microsoft...', '');
  DotNetProgressPage.SetProgress(0, 0);
  DotNetProgressPage.Show;
  try
    Result := InstallDotNetDesktopRuntime8(NeedsRestart);
  finally
    DotNetProgressPage.Hide;
  end;
end;
