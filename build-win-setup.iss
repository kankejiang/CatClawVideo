; 猫爪影视 Windows 安装程序脚本（Inno Setup 6.3+/7）
; 用法: "C:\Users\lvjin\InnoSetup\ISCC.exe" build-win-setup.iss
;       或  .\build-win-release.ps1  （一键：publish + 编译安装包）
; 打包源: CatClawVideo.Maui\bin\Release\net11.0-windows10.0.26100.0\win-x64\publish（self-contained 绿色目录发布）
; 运行库: installer\vcrt\*.dll（VC++ 2015-2022 x64 的 6 个运行时 DLL，共 1.6MB）——
;       随包的文件里有 8 个原生 DLL 依赖它（FFmpeg 系 + FFmpegInteropX）。
;       ★ 2026-11-04 改动：以前是把 25.6MB 的 vc_redist.x64.exe 塞进安装包、装时再跑一遍；
;       现在改为**应用本地部署**（app-local）—— 同样合法（微软允许随应用分发这些运行时 DLL），
;       但安装包直接省下 ~24MB。Win10+ 的 UCRT（api-ms-win-crt-*）由系统提供，无需随包。
#define MyAppName "猫爪影视"
#ifndef MyAppVersion
#define MyAppVersion "0.3.1"
#endif
#ifndef MyPublishDir
#define MyPublishDir "CatClawVideo.Maui\bin\Release\net11.0-windows10.0.26100.0\win-x64\publish"
#endif
; ★ 2026-11-12：随包 Android 运行环境（模拟器 + 系统镜像 + adb）**整块移除**。
;   原来这里有 MyAndroidSdk 定义与 MyBundleRuntime 开关，把 emulator\（裁剪后 207MB）、
;   platform-tools\adb 三件套、system-images\android-36\google_apis_playstore\x86_64\
;   打进 {app}\AndroidSdk。模拟器路线退役后这些件不再需要，也不再向 ISCC 传
;   /DMyAndroidSdk 与 /DMyBundleRuntime（build-win-release.ps1 侧同步删掉了校验块）。
#define MyAppPublisher "CatClawVideo"
#define MyAppExeName "CatClawVideo.Maui.exe"
#define MyAppId "7A4E1D93-6B25-4F08-9C71-CatClawVideoWin"
[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppVerName={#MyAppName} {#MyAppVersion}
DefaultDirName={autopf}\CatClawVideo
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=CatClawVideo.Maui\Resources\AppIcon\appicon.ico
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
; ★ Excludes 里的后四项是 2026-09-22 用 A/B 实测挑出来的（同一 publish 目录重压对比）：
;   · *.lib —— 链接期文件，运行时完全不用（9 个 / 1.4MB 原始）
;   · onnxruntime.dll + DirectML.dll + Microsoft.ML.OnnxRuntime.dll + Microsoft.Windows.AI.*
;     —— Windows App SDK 的 **Windows AI 组件**，随包带入但本 App 代码里零引用
;     （grep onnx|DirectML|Windows.AI 无命中）。共 25 个文件 / 43.3MB 原始。
;   实测收益：安装包 251.3MB → 238.0MB，**省 13.3MB（5.3%）**。
;   ⚠ 另测过再排掉 ThunderRuntime 的 libgtk-3-0/libaom/libSvtAv1Enc-4/libjxl（`-nographic` 看似不用），
;     只再多省 7.9MB，而它们在 QEMU 的导入表里、被加载期硬要求，收益不抵风险 ⇒ **不排**。
; ★ 瘦身批次 2（2026-10-13）：OpenTK.*.dll + Silk.NET.*.dll 是 **libmpv 后端**（GL 上下文 +
;   D3D11 互操作）的独占依赖，而 mpv-2.dll 自 0.2.5 起已不随包 ⇒ MpvBackendAvailable() 恒为
;   false，SetSourceWithDetectionAsync 里的 `MpvBackendAvailable() && (...)`
;   短路求值永远不会走到 DolbyVisionDetector/ActivateMpv。
;   取证：运行中的宿主进程模块表里**没有**任何 OpenTK/Silk.NET/mpv 条目。原始约 40MB。
; ★ 瘦身批次 3（2026-11-04）：mpv-2.dll（115.4MB，压缩后 32.4MB）**不随包**。
;   原因（实测）：安装包一直排除 OpenTK.*/Silk.NET.*（mpv 的 GL↔D3D11 互操作必需），
;   于是干净安装环境里 mpv 根本激活不了 —— 把 7 个绑定 DLL 挪走再跑，日志里一条 [mpv] 都没有、
;   全部回落 FFmpeg/MF。也就是说这 115MB 一直白打；而 mpv 现在唯一独有的能力只剩杜比视界
;   tone-map（插帧/超分已于 2026-10-19 整线移除）。
;   ⇒ 若要恢复 mpv：把本行 Excludes 里的 mpv-2.dll、OpenTK.*.dll、Silk.NET.*.dll 三段删掉重打包
;     （安装包 +36MB 左右）。
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml,*.lib,onnxruntime.dll,DirectML.dll,Microsoft.ML.OnnxRuntime.dll,Microsoft.Windows.AI.*,OpenTK.*.dll,Silk.NET.*.dll,mpv-2.dll"
; ★ 瘦身批次 1（2026-09-29，在 csproj 侧 Content Remove，不占本文件 Excludes）：
;   QemuGuest\qemu-system-x86_64.exe（24.3MB）——x86 mini guest 实验专用，三件套校验
;   本就过不了（x86guest\ 内核+initrd 未随包），运行时安全回落宿主 JRE 桥。
;   实测：publish 目录 778.7→754.4MB（-24.3MB 全额兑现）；但**安装包只 374.3→373.1MB（-1.2MB）**——
;   根因：SolidCompression=yes 下 x86 引擎与 aarch64 引擎同源构建、内容高度重合，
;   solid LZMA 已把相似数据去重，删掉第二份的增量收益天然小。
;   ⇒ 教训：solid 压缩下，批次裁剪要优先挑「不与随包其它内容相似」的文件才有实际收益。
;   （同日撤销：x86 mini guest 转正，引擎与 x86guest\ 恢复随包 +310MB——本条留作教训存档。）
; VC++ 2015-2022 运行库（x64，应用本地部署）：只带被依赖的 6 个 DLL（1.6MB），
; 与 vc_redist 装出来的文件同源；Windows 加载器优先取应用目录，故不需要再跑 25MB 的安装器。
Source: "installer\vcrt\*.dll"; DestDir: "{app}"; Flags: ignoreversion

; ═══════════════════════════════════════════════════════════════════════════
; Android 运行环境（模拟器 + 系统镜像 + adb）—— 2026-11-12 **整块移除**
;
; 移除理由：用户定「完全移除虚拟机方案和代码」。jar 爬虫改走本机 JRE 桥（JavaBridge）
;   + 轻量 ARM 层，不再需要 emulator.exe / adb / AVD / libndk_translation 镜像。
; 一并作废的旧知识（留档，别照着复活）：
;   · 目录与 Android SDK 同构（emulator.exe 把自己上一级当 SDK 根，AVD 的 image.sysdir.1
;     相对它解析）—— 2026-10-12 junction 复刻实测 76s 开机；
;   · system.img 与 VerifiedBootParams.textproto 是强耦合的一对（vbmeta digest），
;     只换其一 ⇒ init 报 "vbmeta digest error isn't allowed"；
;   · 模拟器目录 663MB → 207MB 的裁剪清单（lib64\qt\*、qemu-system-x86_64.exe、
;     libvulkan_lvp.dll、lib64\gles_angle\*），靠进程模块表取证、81s boot_completed=1；
;   · 首运下载走 Services/RuntimeProvisioner.cs（GitHub releases tag android-runtime-v1）。
; 老用户磁盘上的残留由下面 [InstallDelete] 回收。
; ═══════════════════════════════════════════════════════════════════════════
[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
[Run]
; 运行库已随包（应用本地），这里只留「安装完成后启动」。
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行 {#MyAppName}(&R)"; Flags: nowait postinstall skipifsilent
; 老版本把 mpv 播放内核（116MB）和它的 GL/D3D11 绑定装进了 {app}；现在都不随包了，
; 升级时顺手删掉，老用户磁盘能回收约 160MB（不删也不影响功能，只是白占）。
[InstallDelete]
Type: files; Name: "{app}\mpv-2.dll"
Type: files; Name: "{app}\OpenTK.*.dll"
Type: files; Name: "{app}\Silk.NET.*.dll"
; ★ 2026-11-12：原来这里是**整目录**删 {app}\QemuGuest（ART guest 退役时回收 525MB）。
;   现在必须收窄：轻量 ARM 层的 system 传输用 qemu-system-aarch64.exe，它**不是静态单体**，
;   依赖 QemuGuest\ 里那套共享 DLL（csproj 已按 QemuGuest\*.dll 随包，约 120MB；
;   不带 DLL 时实测退出码 0xC0000135、串口零字节）。整目录删会把新传输的依赖一起删掉。
;   ⇒ 只回收真正退役的 ART guest 载荷，**保留 DLL**。
Type: filesandordirs; Name: "{app}\QemuGuest\x86guest"
Type: files; Name: "{app}\QemuGuest\qemu-system-x86_64.exe"
; Android 模拟器路线移除（2026-11-12）：回收老版本随包/首运下载的模拟器环境。
;   {app}\AndroidSdk 是随包那份（裁剪后 207MB），
;   {localappdata}\CatClawVideo\AndroidSdk 是 RuntimeProvisioner 首运下载解压的那份。
Type: filesandordirs; Name: "{app}\AndroidSdk"
Type: filesandordirs; Name: "{localappdata}\CatClawVideo\AndroidSdk"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
; AVD 家目录（%LOCALAPPDATA%\CatClawVideo\avd）：模拟器在里面生成 ram.img /
; userdata-qemu.img / cache.img，冷启后约 3.2GB，纯 scratch。模拟器路线已移除，
; 这条留着是为了把**老用户**机器上那 3.2GB 收回来（新装不会再产生）。
; 应用自身的配置与登录态在 %APPDATA%\CatClawVideo，**不动**。
Type: filesandordirs; Name: "{localappdata}\CatClawVideo\avd"

; VC 运行库改为应用本地部署（见 [Files]），这里不再需要检测/安装。
