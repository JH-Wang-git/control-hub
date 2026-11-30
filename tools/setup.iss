; ControlHub 安装包脚本（Inno Setup 6）
; 编译：ISCC.exe /O"<输出目录>" setup.iss

#define AppName "ControlHub"
#define AppVer "2.15"
#define AppExe "ControlHub.exe"

[Setup]
AppId={{8F3C2A71-5D64-4B0E-9E77-2C1A9F4B7D31}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer}
AppPublisher=WJH
AppPublisherURL=https://github.com/JH-Wang-git/control-hub
AppSupportURL=https://github.com/JH-Wang-git/control-hub
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputBaseFilename=ControlHub-Setup-{#AppVer}
SetupIconFile=..\app\ControlHub.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} {#AppVer}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
VersionInfoVersion=2.15.0.0
VersionInfoDescription=ControlHub 安装程序
VersionInfoProductName={#AppName}
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "cn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："
Name: "autostart"; Description: "开机自动启动（登录后最小化到托盘）"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "..\app\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\app\ControlHub.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\app\ControlHub.staticwebassets.endpoints.json"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "..\app\wwwroot\*"; DestDir: "{app}\wwwroot"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\ControlHub.ico"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\ControlHub.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ControlHub"; ValueData: """{app}\{#AppExe}"""; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Environment"; ValueType: string; ValueName: "CONTROLHUB_HOME"; ValueData: "{localappdata}\ControlHub"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "立即启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden skipifdoesntexist; RunOnceId: "KillApp"

[Dirs]
Name: "{localappdata}\ControlHub"

[Code]
function InitializeSetup(): Boolean;
begin
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
end;
