; OmniPilot 安装程序。先发布，再编译（在代码根目录）：
;   dotnet publish src/OmniPilot.App/OmniPilot.App.csproj -c Release -r win-x64 -o <发布文件夹>
;   iscc installer/OmniPilot.iss /DSource=<发布文件夹的完整路径> /O<输出文件夹的完整路径>
; 按当前用户安装，不需要管理员权限，不改系统设置。软件第一次运行时自己登记开机启动，可以在设置中关闭。

#ifndef Source
  #error 请用 /DSource 指定发布文件夹
#endif
#define Name "OmniPilot"
#define Exe "OmniPilot.exe"
#define Version "1.1.1"
#define Guid "6E2B0C5D-3A47-4F19-9C68-2D51B7E0A934"

[Setup]
; 以后的版本不能改，否则会当作另一个软件安装
AppId={{{#Guid}}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher={#Name}
VersionInfoVersion={#Version}
DefaultDirName={localappdata}\Programs\{#Name}
DisableDirPage=auto
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
LicenseFile=LICENSE.txt
SetupIconFile=..\src\OmniPilot.App\Assets\OmniPilot.ico
UninstallDisplayIcon={app}\{#Exe}
UninstallDisplayName={#Name}
OutputBaseFilename=OmniPilot-{#Version}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; 不用 AppMutex：它会在 [Code] 请软件退出之前就提示用户。改由下面的 PrepareToInstall 和 InitializeUninstall 处理
CloseApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "zh"; MessagesFile: "compiler:Default.isl,zh.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
en.StillRunning=OmniPilot is still running. Right-click its icon in the taskbar notification area, choose Exit, then try again.
zh.StillRunning=OmniPilot 仍在运行。请右键点任务栏右侧的 OmniPilot 图标，选“退出”，然后再试一次。
en.KeepData=Your settings, history and saved API keys are kept.%n%nSettings and history are in the folder %1. API keys are in Windows Credential Manager under names starting with OmniPilot/.
zh.KeepData=设置、历史和已保存的 API 密钥会保留。%n%n设置和历史在文件夹 %1 中，API 密钥在 Windows 凭据管理器中，名称以 OmniPilot/ 开头。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; 更新时删除旧版本的程序文件，避免新旧文件混在一起。用户数据不在这里
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"

[UninstallDelete]
; 微软商店版 Codex 的程序副本，不是用户数据。设置和历史保留
Type: filesandordirs; Name: "{localappdata}\{#Name}\programs\codex-store"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Excludes: "*.pdb,portable.flag,\Data\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "installed.flag"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Exe}"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\{#Exe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

{ 请正在运行的 OmniPilot 正常退出，不强制结束。没有在运行或已经退出时返回 True。
  互斥的名称和 SingleInstance.cs 一致。 }
function AskToExit(const Dir: String): Boolean;
var
  Code: Integer;
begin
  if (Dir <> '') and FileExists(Dir + '\{#Exe}') and CheckForMutexes('Local\{#Name}') then
    Exec(Dir + '\{#Exe}', '--exit', Dir, SW_HIDE, ewWaitUntilTerminated, Code);
  Result := not CheckForMutexes('Local\{#Name}');
end;

function InstalledDir(): String;
begin
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + '{' + '{#Guid}' + '}_is1', 'InstallLocation', Result) then
    Result := '';
  Result := RemoveBackslashUnlessRoot(Result);
end;

{ 复制文件前调用，静默安装时也会调用。返回的文字不为空时，安装停在这里并显示它。 }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not AskToExit(InstalledDir()) then
    Result := CustomMessage('StillRunning');
end;

function InitializeUninstall(): Boolean;
begin
  Result := AskToExit(ExpandConstant('{app}'));
  if not Result then
    SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Command: String;
begin
  { 只删除指向这个文件夹的开机启动项 }
  if (Step = usUninstall) and RegQueryStringValue(HKCU, RunKey, '{#Name}', Command) then
    if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Command)) > 0 then
      RegDeleteValue(HKCU, RunKey, '{#Name}');
  if (Step = usPostUninstall) and not UninstallSilent() then
    MsgBox(FmtMessage(CustomMessage('KeepData'), [ExpandConstant('{localappdata}\{#Name}')]), mbInformation, MB_OK);
end;
