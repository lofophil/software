; Inno Setup script for 字幕显示器 (Subtitle Display)
; Build with:  .build.ps1 -Release            (64-bit, default)
;              .build.ps1 -Release -Arch x86  (32-bit)

#define AppName "字幕显示器"
#define AppNameEn "Subtitle Display"
#define AppVersion "1.3.1"
#define AppExe "SubtitleDisplay.exe"

#ifndef Arch
  #define Arch "x64"
#endif
#if (Arch != "x64") && (Arch != "x86")
  #error "Arch must be x64 or x86"
#endif
#if Arch == "x86"

  #define SetupSuffix "-x86"
  #define TitleSuffixZh " (32位)"
  #define TitleSuffixEn " (32-bit)"
#else

  #define SetupSuffix ""
  #define TitleSuffixZh ""
  #define TitleSuffixEn ""
#endif

[Setup]
#if Arch == "x86"
; separate id: the 32-bit and 64-bit versions are installed / uninstalled independently
AppId={{3C1E9A47-7B2D-4E8F-A5C6-1D9B0F2E7A34}
#else
AppId={{8F6B7C2E-4A1D-4C5B-9E3F-2B7D1A6C9E10}
#endif
AppName={cm:AppTitle}
AppVersion={#AppVersion}
AppVerName={cm:AppTitle} {#AppVersion}
AppPublisher={#AppNameEn}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppNameEn}
VersionInfoDescription={#AppNameEn} {#AppVersion}{#TitleSuffixEn} Setup
DefaultDirName={autopf}\SubtitleDisplay
DefaultGroupName={cm:AppTitle}
DisableProgramGroupPage=yes
OutputDir=..\tools
OutputBaseFilename=SubtitleDisplay-Setup-{#AppVersion}{#SetupSuffix}
#ifdef BuildManifest
OutputManifestFile={#BuildManifest}
#endif
SetupIconFile=..\src\SubtitleDisplay\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} ({#AppNameEn}){#TitleSuffixZh}
Compression=lzma2/max
SolidCompression=yes
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
; (32-bit build: runs on 32-bit and 64-bit Windows; on 64-bit it installs to "Program Files (x86)")
PrivilegesRequired=admin
MinVersion=10.0.17763
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UsePreviousTasks=no

[Languages]
Name: "chs"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
chs.StopLegacy=需要关闭此目录中正在运行的旧版字幕显示器。是否继续？
en.StopLegacy=Close the older Subtitle Display running in this folder and continue?
chs.StopError=请从托盘退出本目录中的字幕显示器后重试。
en.StopError=Exit Subtitle Display in this directory from the tray and retry.
chs.AppTitle=字幕显示器{#TitleSuffixZh}
en.AppTitle=Subtitle Display{#TitleSuffixEn}
chs.UninstallTitle=卸载 字幕显示器{#TitleSuffixZh}
en.UninstallTitle=Uninstall Subtitle Display{#TitleSuffixEn}
chs.AutoStartTask=开机时自动启动（在右下角托盘运行）
en.AutoStartTask=Start with Windows (runs in the notification area)
chs.WebView2Msg=正在安装 Microsoft WebView2 运行库（读取 Sunflower 实时字幕需要）…
en.WebView2Msg=Installing the Microsoft WebView2 runtime (needed for Sunflower live captions)…

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:AutoStartTask}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Microsoft's WebView2 runtime installer (small online bootstrapper), only used when the PC does not have it yet
Source: "..\buildtools\downloads\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: not IsWebView2Installed

[Icons]
Name: "{group}\{cm:AppTitle}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallTitle}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{cm:AppTitle}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[INI]
; interface language chosen in the installer = the program's default language on first start
Filename: "{app}\defaults.ini"; Section: "UI"; Key: "Language"; String: "{language}"; Flags: uninsdeletesection

[UninstallDelete]
Type: files; Name: "{app}\defaults.ini"

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "{cm:WebView2Msg}"; Flags: waituntilterminated; Check: not IsWebView2Installed
; start-with-Windows is stored for the signed-in user (not the admin account used to install)
Filename: "{app}\{#AppExe}"; Parameters: "--set-autostart on"; Flags: runasoriginaluser runhidden waituntilterminated; Tasks: autostart
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{cm:AppTitle}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "KillApp"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""SubtitleDisplay OBS Output"" program=""{app}\{#AppExe}"" dir=in protocol=TCP profile=private remoteip=localsubnet"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveObs"
Filename: "{app}\{#AppExe}"; Parameters: "--set-autostart off"; Flags: runhidden waituntilterminated; RunOnceId: "AutoStartOff"

[Code]
function IsWebView2Installed: Boolean;
var
  V: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0') then Result := True
  else if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0') then Result := True
  else if RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0') then Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code, i: Integer;
  Path, Version: String;
  Locator, Services, Processes, Proc: Variant;
begin
  Result := '';
  Path := ExpandConstant('{app}\{#AppExe}');
  if not FileExists(Path) then exit;
  if GetVersionNumbersString(Path, Version) and (Copy(Version, 1, 4) <> '1.2.') and (Copy(Version, 1, 4) <> '1.1.') and (Copy(Version, 1, 4) <> '1.0.') then begin
    if not Exec(Path, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code) then
      Result := CustomMessage('StopError');
    Sleep(1500);
    exit;
  end;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('.', 'root\CIMV2');
    Processes := Services.ExecQuery('SELECT ExecutablePath, ProcessId FROM Win32_Process WHERE Name="SubtitleDisplay.exe"');
    for i := 0 to Processes.Count - 1 do begin
      Proc := Processes.ItemIndex(i);
      if CompareText(Proc.ExecutablePath, Path) = 0 then begin
        if SuppressibleMsgBox(CustomMessage('StopLegacy'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then begin
          Result := CustomMessage('StopError');
          exit;
        end;
        if Proc.Terminate(0) <> 0 then Result := CustomMessage('StopError');
      end;
    end;
  except
    Result := CustomMessage('StopError');
  end;
end;
