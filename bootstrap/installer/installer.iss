#define AppIcon "..\..\assets\launcher-vi.ico"
; Launcher VI 安装器（Inno Setup 6）
; 构造：ISCC.exe /DAppFiles=<发布目录> /DOutputDir=<输出目录> /DAppVersion=0.1.0-alpha.1 installer.iss

#ifndef AppVersion
  #define AppVersion "0.1.0-alpha.1"
#endif
#ifndef AppFiles
  #define AppFiles "..\..\.preview\publish\alpha1"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\.preview\publish\setup"
#endif
#ifndef PrereqExe
  #define PrereqExe "..\..\.preview\publish\prereq\LauncherVI.Prereq.exe"
#endif

[Setup]
AppId={{8E4A1D2C-5F3B-4C7E-9A16-2B0D7C41E5A9}
AppName=Launcher VI
AppVersion={#AppVersion}
AppVerName=Launcher VI {#AppVersion}
AppPublisher=ramirinko
AppPublisherURL=https://vi.ramirinko.top
AppSupportURL=https://vi.ramirinko.top
DefaultDirName={localappdata}\LauncherVI\app
DefaultGroupName=Launcher VI
DisableProgramGroupPage=yes
; 每用户安装，不需要管理员；目录可改
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=LauncherVI-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\LauncherVI.exe
UninstallDisplayName=Launcher VI
SetupIconFile={#AppIcon}
DisableWelcomePage=no
CloseApplications=yes
RestartApplications=no
VersionInfoVersion=0.1.0.1
VersionInfoProductName=Launcher VI
VersionInfoDescription=Launcher VI 安装程序

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "在桌面创建快捷方式"; GroupDescription: "附加图标"

[Files]
Source: "{#AppFiles}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PrereqExe}"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\Launcher VI"; Filename: "{app}\LauncherVI.exe"; WorkingDir: "{app}"
Name: "{group}\卸载 Launcher VI"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Launcher VI"; Filename: "{app}\LauncherVI.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; 先补运行时（缺什么装什么），再拉起启动器
Filename: "{tmp}\LauncherVI.Prereq.exe"; Parameters: "--quiet"; StatusMsg: "正在检查并补齐运行环境…"; Flags: waituntilterminated runhidden
Filename: "{app}\LauncherVI.exe"; Description: "{cm:LaunchProgram,Launcher VI}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
// 安装前把「已有安装」的情况说清楚：覆盖升级而不是并行装两份。
function InitializeSetup(): Boolean;
var
  existing: String;
begin
  Result := True;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E4A1D2C-5F3B-4C7E-9A16-2B0D7C41E5A9}_is1', 'InstallLocation', existing) then
  begin
    if MsgBox('检测到已安装的 Launcher VI：' + #13#10 + existing + #13#10#13#10 +
              '继续会覆盖安装（配置与缓存保留）。要继续吗？', mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
  end;
end;

// 卸载时问一句要不要连数据一起删（默认不删）。
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  dataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    dataDir := ExpandConstant('{localappdata}\LauncherVI');
    if DirExists(dataDir) then
    begin
      if MsgBox('要把启动器的配置、缓存和着色器索引一起删掉吗？' + #13#10 + dataDir,
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(dataDir, True, True, True);
    end;
  end;
end;

; 说明：安装器只负责「装文件 + 选目录 + 快捷方式 + 卸载项」；
; 运行时依赖由 [Run] 里的 LauncherVI.Prereq.exe 补齐（缺什么装什么，多连接下载）。
; 之前的自研 WinForms 引导器（bootstrap/Boot）已被这条链路取代并删除。
