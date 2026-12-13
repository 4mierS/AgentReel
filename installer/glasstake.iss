; Glasstake setup: a per-user install (no admin) of Studio, the MCP server and the glasstake command line, built with
; Inno Setup 6 from a self-contained publish (the .NET runtime is inside). See docs/progress/I1.md for why.
;
; Build with installer\build.ps1 (it publishes and passes the defines below), or by hand:
;   ISCC.exe /DAppVersion=0.1.0 /DSourceDir=<publish folder> /DOutputDir=<folder> installer\glasstake.iss
;
; Uninstalling removes only the program folder, the Start menu entry and the PATH entry. Recordings, shot lists and
; settings (%LOCALAPPDATA%\Glasstake, %APPDATA%\Glasstake) and the Claude configuration stay as they are.

#ifndef AppVersion
  #error AppVersion is not defined. Pass /DAppVersion=<version from Directory.Build.props>.
#endif
#ifndef SourceDir
  #error SourceDir is not defined. Pass /DSourceDir=<self-contained publish folder>.
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

[Setup]
; Never change the AppId: upgrades and the uninstall entry are found by it.
AppId={{29E98D81-6387-4173-90FB-1CCD2402E815}
AppName=Glasstake
AppVersion={#AppVersion}
AppVerName=Glasstake {#AppVersion}
AppPublisher=Glasstake
AppCopyright=Copyright © 2026 Amir
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Glasstake
VersionInfoDescription=Glasstake Setup
; Per user, no admin prompt: {autopf} is %LOCALAPPDATA%\Programs here.
PrivilegesRequired=lowest
DefaultDirName={autopf}\Glasstake
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 2004 (Windows.Graphics.Capture as the app uses it).
MinVersion=10.0.19041
ChangesEnvironment=yes
; Claude may be running the MCP server from this folder: offer to close it instead of failing on a locked file.
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\Glasstake.Studio.exe
UninstallDisplayName=Glasstake
OutputDir={#OutputDir}
OutputBaseFilename=Glasstake-Setup-{#AppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupLogging=yes
ShowLanguageDialog=auto
; Signing (not set up): add SignTool=<name> and SignedUninstaller=yes, see docs/progress/I1.md.

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
en.AddToPath=Add the glasstake command line to PATH (for scripts and CI)
de.AddToPath=Kommandozeile glasstake zum PATH hinzufügen (für Skripte und CI)
en.ConnectClaude=Connect Glasstake to Claude (Claude Code and Claude Desktop)
de.ConnectClaude=Glasstake mit Claude verbinden (Claude Code und Claude Desktop)
en.LaunchStudio=Open Glasstake Studio
de.LaunchStudio=Glasstake Studio öffnen

[Tasks]
Name: "addtopath"; Description: "{cm:AddToPath}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Glasstake"; Filename: "{app}\Glasstake.Studio.exe"; WorkingDir: "{app}"; Comment: "Glasstake Studio"

[Run]
Filename: "{app}\Glasstake.Studio.exe"; Parameters: "connect"; Description: "{cm:ConnectClaude}"; Flags: postinstall skipifsilent waituntilterminated
Filename: "{app}\Glasstake.Studio.exe"; Description: "{cm:LaunchStudio}"; Flags: postinstall skipifsilent nowait unchecked

[Code]
const
  EnvironmentKey = 'Environment';

{ The user's PATH (HKCU\Environment), with ';' around every entry so whole entries can be found. }
function PathIndex(Paths, Dir: string): Integer;
begin
  Result := Pos(';' + Uppercase(RemoveBackslashUnlessRoot(Dir)) + ';', ';' + Uppercase(Paths) + ';');
end;

procedure AddToPath(Dir: string);
var
  Paths: string;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Paths) then
    Paths := '';

  if PathIndex(Paths, Dir) > 0 then
    exit;

  if (Paths <> '') and (Copy(Paths, Length(Paths), 1) <> ';') then
    Paths := Paths + ';';

  RegWriteExpandStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Paths + Dir);
end;

procedure RemoveFromPath(Dir: string);
var
  Paths: string;
  Index: Integer;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Paths) then
    exit;

  Index := PathIndex(Paths, Dir);
  if Index = 0 then
    exit;

  { Remove ';<dir>' from ';<paths>;', then the added ';' again. }
  Paths := ';' + Paths + ';';
  Delete(Paths, Index, Length(RemoveBackslashUnlessRoot(Dir)) + 1);
  Paths := Copy(Paths, 2, Length(Paths) - 2);

  RegWriteExpandStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Paths);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    AddToPath(ExpandConstant('{app}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RemoveFromPath(ExpandConstant('{app}'));
end;
