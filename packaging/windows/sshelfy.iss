; Windows installer for sshelfy (Inno Setup 6). It installs the single-file sshelfy.exe for the current user, so no
; administrator rights are needed, and the in-app update can still replace the exe in place later.
;
; Built by the release workflow:
;   iscc /DAppVersion=1.2.0 /DSourceExe=path\to\sshelfy.exe /O<output folder> packaging\windows\sshelfy.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define Root AddBackslash(SourcePath) + "..\.."
#ifndef SourceExe
  #define SourceExe Root + "\artifacts\publish\sshelfy.exe"
#endif

[Setup]
; Never change the AppId: Windows finds an installed sshelfy by it, and the app updates the version shown under
; Installed apps through it (InstalledCopy.cs).
AppId={{F02DA107-B724-4FC7-A399-FF2504476D4D}
AppName=sshelfy
AppVersion={#AppVersion}
AppVerName=sshelfy {#AppVersion}
AppPublisher=The sshelfy contributors
AppPublisherURL=https://github.com/sshelfy/sshelfy
AppSupportURL=https://github.com/sshelfy/sshelfy/issues
AppUpdatesURL=https://github.com/sshelfy/sshelfy/releases
AppCopyright=Copyright (c) 2026 The sshelfy contributors
VersionInfoVersion={#AppVersion}
; Per user: %LOCALAPPDATA%\Programs\sshelfy and the user's Start menu.
PrivilegesRequired=lowest
DefaultDirName={autopf}\sshelfy
DisableProgramGroupPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
SetupIconFile={#Root}\src\Sshelfy.App\Assets\sshelfy.ico
UninstallDisplayIcon={app}\sshelfy.exe
UninstallDisplayName=sshelfy
OutputBaseFilename=sshelfy-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
; A running sshelfy is closed before its exe is replaced.
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Root}\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#Root}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\sshelfy"; Filename: "{app}\sshelfy.exe"
Name: "{autodesktop}\sshelfy"; Filename: "{app}\sshelfy.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\sshelfy.exe"; Description: "{cm:LaunchProgram,sshelfy}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Left behind by an in-app update (UpdateInstaller.cs). Hosts, keys and settings live in %APPDATA%\sshelfy and stay.
Type: files; Name: "{app}\sshelfy.exe.old"
Type: files; Name: "{app}\sshelfy.exe.download"

[Code]
// sshelfy can open ssh:// links (Settings); the registration goes with the program, but only when it points here.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if (CurUninstallStep = usUninstall)
    and RegQueryStringValue(HKCU, 'Software\Classes\ssh\shell\open\command', '', Command)
    and (Pos(Lowercase(ExpandConstant('"{app}\sshelfy.exe"')), Lowercase(Command)) > 0) then
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\ssh');
end;
