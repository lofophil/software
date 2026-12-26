; Installer of OmniDeck, for Inno Setup 6 or later. Packaged with 7.1.1.
;
;   iscc /DSourceDir=<publish folder> /DOutputDir=<folder for the result> OmniDeck.iss
;
; SourceDir is the result of
;   dotnet publish src\OmniDeck.App -c Release -r win-x64 --self-contained true -o <publish folder>
; Both can be left out: then ..\publish and ..\dist are used. Relative folders count from this file.

#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif

[Setup]
; The AppId connects updates and the uninstaller with an existing installation. Never change it.
AppId={{053F1488-A7AD-478C-A449-8A30217D85FC}
AppName=OmniDeck
AppVersion={#AppVersion}
AppVerName=OmniDeck {#AppVersion}
VersionInfoVersion={#AppVersion}
UninstallDisplayName=OmniDeck
UninstallDisplayIcon={app}\OmniDeck.exe
SetupIconFile=..\src\OmniDeck.App\Themes\OmniDeck.ico

; For the current user only: no administrator rights, nothing outside the user's own folders.
PrivilegesRequired=lowest
DefaultDirName={autopf}\OmniDeck
DisableProgramGroupPage=yes
MinVersion=10.0.17763
#if Ver >= 0x06030000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
#endif

; Same name as InstalledCopy.MutexName. Setup and the uninstaller ask to close OmniDeck first.
AppMutex=OmniDeck-installed-running
CloseApplications=yes
RestartApplications=no

OutputDir={#OutputDir}
OutputBaseFilename=OmniDeck-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=auto

[Languages]
Name: "zh"; MessagesFile: "compiler:Default.isl,Chinese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
zh.DeleteData=是否同时删除 OmniDeck 的数据？%n%n其中有各平台的登录状态、工作空间、收藏、AI 密钥和设置，删除后无法恢复。%n%n选择“否”会保留，重新安装后可以继续使用。
en.DeleteData=Delete the data of OmniDeck as well?%n%nIt contains the sign-ins for all sites, workspaces, saved items, AI keys and settings, and cannot be recovered.%n%nChoose No to keep it. It is used again after a new installation.
zh.DataLeft=有些数据文件正被使用，没能删除。请稍后手动删除这个文件夹：%n%n%1
en.DataLeft=Some data files are in use and could not be deleted. Please delete this folder later:%n%n%1
zh.PortableFolder=这个文件夹里是便携版 OmniDeck。请返回并选择另一个文件夹。
en.PortableFolder=This folder contains a portable copy of OmniDeck. Please go back and choose another folder.
zh.DataFolder=这个文件夹用来保存 OmniDeck 的数据。请返回并选择另一个文件夹。
en.DataFolder=This folder is where OmniDeck keeps its data. Please go back and choose another folder.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; portable.txt and Data belong to a portable copy. With them the installed program would use the wrong data folder.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "\portable.txt,\Data\*,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\OmniDeck"; Filename: "{app}\OmniDeck.exe"
Name: "{autodesktop}\OmniDeck"; Filename: "{app}\OmniDeck.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OmniDeck.exe"; Description: "{cm:LaunchProgram,OmniDeck}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DeleteData: Boolean;

{ Same folder as DataPaths.Resolve in the program. }
function DataFolder: String;
begin
  Result := ExpandConstant('{localappdata}\OmniDeck');
end;

{ Also reached by a silent installation, unlike a check on the page where the folder is chosen. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Target: String;
begin
  Result := '';
  Target := AddBackslash(Lowercase(ExpandConstant('{app}')));
  if FileExists(Target + 'portable.txt') then
    Result := CustomMessage('PortableFolder')
  else if Pos(AddBackslash(Lowercase(DataFolder)), Target) = 1 then
    Result := CustomMessage('DataFolder');
end;

procedure RemoveData;
var
  Attempt: Integer;
begin
  { The browser processes of the program can hold files for a few seconds after it was closed. }
  for Attempt := 1 to 10 do
  begin
    DelTree(DataFolder, True, True, True);
    if not DirExists(DataFolder) then
      Exit;
    Sleep(500);
  end;
  MsgBox(FmtMessage(CustomMessage('DataLeft'), [DataFolder]), mbInformation, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    DeleteData := False;
    { A silent uninstallation never asks and never deletes. Otherwise No is the default button. }
    if not UninstallSilent then
      if DirExists(DataFolder) then
        DeleteData := MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  end;
  if CurUninstallStep = usPostUninstall then
    if DeleteData then
      RemoveData;
end;
