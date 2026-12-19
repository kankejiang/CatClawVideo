; 猫爪影视 Windows 安装程序（Inno Setup 6/7）
; 用法: build-win-release.ps1 会先 publish，再调用本文件。
;       也可手工: ISCC.exe /DMyAppVersion=0.3.8 /DMyPublishDir=CatClawVideo.Win\bin\win-release\publish build-win-setup.iss
; 发布目录: WinUI 3 + Rust cdylib + libmpv 的自包含绿色目录。

#define MyAppName "猫爪影视"
#ifndef MyAppVersion
#define MyAppVersion "0.3.8"
#endif
#ifndef MyPublishDir
#define MyPublishDir "CatClawVideo.Win\bin\win-release\publish"
#endif
#define MyAppPublisher "CatClawVideo"
#define MyAppExeName "CatClawVideo.exe"

[Setup]
AppId={{7A4E1D93-6B25-4F08-9C71-CatClawVideoWin}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppVerName={#MyAppName} {#MyAppVersion}
DefaultDirName={autopf}\CatClawVideo
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=assets\appicon.ico
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=release\windows
OutputBaseFilename=catclaw.video-{#MyAppVersion}-Setup
LicenseFile=LICENSE
PrivilegesRequired=admin

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式(&D)"; GroupDescription: "附加图标:"; Flags: unchecked

[Files]
; WinUI 3 / WinAppSDK / .NET 自包含运行时 / Rust catclaw_core.dll / libmpv mpv-2.dll 全在发布目录里。
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml,*.bak,*.pre-*"
; VC++ 2015-2022 x64 运行库（应用本地部署，mpv-2.dll 与部分原生依赖需要）。
Source: "installer\vcrt\*.dll"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行 {#MyAppName}(&R)"; Flags: nowait postinstall skipifsilent

[InstallDelete]
; 从旧 MAUI 版升级时清掉旧入口；用户数据在 %LOCALAPPDATA%\CatClawVideo，不在这里。
Type: files; Name: "{app}\CatClawVideo.Maui.*"
Type: filesandordirs; Name: "{app}\QemuGuest"
Type: filesandordirs; Name: "{app}\JavaBridge"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
