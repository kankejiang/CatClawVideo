; 猫爪影视 Windows 安装程序（Inno Setup 6/7）
; 用法: build-win-release.ps1 会先 publish，再调用本文件。
;       也可手工: ISCC.exe /DMyAppVersion=0.6.0 /DMyPublishDir=CatClawVideo.Win\bin\win-release\publish build-win-setup.iss
; 发布目录: WinUI 3 + Rust cdylib + libmpv 的自包含绿色目录。

#define MyAppName "猫爪影视"
#ifndef MyAppVersion
#define MyAppVersion "0.6.0"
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
; 新版起虚拟机运行时（QemuGuest）不再进主安装包，由用户在应用内按需下载到
; %LOCALAPPDATA%\CatClawVideo\runtime\QemuGuest；这里不删旧版留下的 {app}\QemuGuest，
; 以便旧用户升级后仍能识别为已安装（免去重新下载 350 MB）。
Type: filesandordirs; Name: "{app}\JavaBridge"

; ⚠ 旧 .NET MAUI 版（0.3.4 及更早）留下的 resources.pri 会被 WinUI 3 的资源加载优先读到，
;   覆盖升级后启动即崩：Microsoft.UI.Xaml.dll, 0xC000027B / STOWED_EXCEPTION_80004005。
;   必须在拷贝新文件前删掉。（干净安装 / 从 WinUI 版升级没有这个文件，不受影响。）
Type: files; Name: "{app}\resources.pri"

; 顺手回收旧 MAUI 时代的残留（约 150 MB）：旧程序集 / MAUI / OpenTK / Silk / FFmpeg / 图标等。
; 名单逐条按「当前 publish 里没有 → 只有旧版才有」核对过；QRCoder.dll 等新版也在用的不要列。
Type: files; Name: "{app}\CatClaw.Qemu.dll"
Type: files; Name: "{app}\CatClaw.Shared.Core.dll"
Type: files; Name: "{app}\CatClaw.Shared.Maui.dll"
Type: files; Name: "{app}\CatClaw.Shared.Maui.pri"
Type: files; Name: "{app}\CatClawVideo.Core.dll"
Type: files; Name: "{app}\CatClawVideo.Data.dll"
Type: files; Name: "{app}\CatClawVideo.Stream.dll"
Type: files; Name: "{app}\Microsoft.Maui.*"
Type: files; Name: "{app}\Microsoft.Graphics.Canvas*.dll"
Type: files; Name: "{app}\CommunityToolkit.Mvvm.dll"
Type: files; Name: "{app}\Acornima.dll"
Type: files; Name: "{app}\AngleSharp.dll"
Type: files; Name: "{app}\Jint.dll"
Type: files; Name: "{app}\zxing.dll"
Type: files; Name: "{app}\SQLite-net.dll"
Type: files; Name: "{app}\SQLitePCLRaw.*.dll"
Type: files; Name: "{app}\e_sqlite3.dll"
Type: files; Name: "{app}\Microsoft.DotNet.PlatformAbstractions.dll"
Type: files; Name: "{app}\Microsoft.Extensions.Configuration.dll"
Type: files; Name: "{app}\Microsoft.Extensions.DependencyInjection.dll"
Type: files; Name: "{app}\Microsoft.Extensions.DependencyModel.dll"
Type: files; Name: "{app}\Microsoft.Extensions.Logging.Debug.dll"
Type: files; Name: "{app}\Microsoft.Extensions.Logging.dll"
Type: files; Name: "{app}\Microsoft.IO.RecyclableMemoryStream.dll"
Type: files; Name: "{app}\mscordaccore_amd64_amd64_11.0.26.42628.dll"
Type: files; Name: "{app}\OpenTK.*.dll"
Type: files; Name: "{app}\Silk.NET.*.dll"
Type: files; Name: "{app}\FFmpegInteropX.*"
Type: files; Name: "{app}\av*.dll"
Type: files; Name: "{app}\sw*.dll"
Type: files; Name: "{app}\glfw3.dll"
Type: files; Name: "{app}\appicon*.png"
Type: files; Name: "{app}\appicon.ico"
Type: files; Name: "{app}\splash_*.png"
Type: files; Name: "{app}\ic_*.png"
Type: files; Name: "{app}\OpenSans-*.ttf"
Type: filesandordirs; Name: "{app}\BridgeApk"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
