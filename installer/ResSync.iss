; ResSync installer / updater (Inno Setup 6.3+)
;
; The same installer is used for the first installation and for every update: it has a fixed
; AppId, so running a newer build upgrades the existing installation in place, keeps the user's
; profiles (%AppData%\ResSync) and closes the running app first.
;
; Build with installer\build-installer.ps1 (also used by the GitHub workflow), or manually:
;   ISCC.exe /DAppVersion=2026.1.1.1 /DSourceDir=<publish folder> installer\ResSync.iss

#ifndef AppVersion
  #define AppVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName     "ResSync"
#define AppExeName  "ResSync.exe"
#define AppUrl      "https://github.com/leonardobordin/ResSync"

[Setup]
; Never change this GUID: it is how newer installers recognise (and replace) an existing install.
AppId={{8B7F7A4E-3C1D-4E55-9A6B-5D2E1F0C9A47}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Leonardo Silva Bordin
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
AppCopyright=Copyright (c) 2026 Leonardo Silva Bordin
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

; Per-user install by default (no UAC prompt, so silent updates just work).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousTasks=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; Close a running ResSync before replacing its files (it restores display/power settings on exit).
CloseApplications=yes
RestartApplications=no

OutputDir={#OutputDir}
OutputBaseFilename=ResSync-Setup
SetupIconFile=..\ResolutionManager\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
LicenseFile=..\LICENSE
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

#ifndef NoRun
[Run]
; Interactive install: offer to open the app on the last page.
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Silent install (in-app update): start the new version automatically.
Filename: "{app}\{#AppExeName}"; Flags: nowait runasoriginaluser; Check: WizardSilent

#endif

[Code]
const
  RunKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValueName = 'ResSync';

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunValue: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { The app registers itself here when "Iniciar com o Windows" is on. Only remove the entry if
      it points into the folder being uninstalled (it may belong to another copy of ResSync). }
    if RegQueryStringValue(HKCU, RunKeyPath, RunValueName, RunValue) then
      if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(RunValue)) > 0 then
        RegDeleteValue(HKCU, RunKeyPath, RunValueName);
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    if not UninstallSilent then
    begin
      if MsgBox('Deseja remover também os perfis e configurações do ResSync?' + #13#10 +
                'Remove / Also remove your ResSync profiles and settings?',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(ExpandConstant('{userappdata}\ResSync'), True, True, True);
    end;
  end;
end;
