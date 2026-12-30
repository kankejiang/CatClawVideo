<img src="assets/ic_brand.png" width="180" alt="CatClawVideo" align="right" />

<div align="center">

# 猫爪影视 CatClawVideo

_Windows：WinUI 3 + Rust + libmpv · Android：Kotlin / Compose + Media3_

> 一只会找片的猫爪喵 —— 订阅源、片库、直播、弹幕与跨源找回都给你安排好啦 🐾

[![Release](https://img.shields.io/github/v/release/kankejiang/CatClawVideo)](https://github.com/kankejiang/CatClawVideo/releases/latest)
[![License](https://img.shields.io/github/license/kankejiang/CatClawVideo)](./LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Android-blue)](https://github.com/kankejiang/CatClawVideo/releases/latest)
[![Changelog](https://img.shields.io/badge/%E6%9B%B4%E6%96%B0%E6%97%A5%E5%BF%97-CHANGELOG-orange)](./CHANGELOG.md)
[![QQ 交流群](https://img.shields.io/badge/QQ%E7%BE%A4-855383639-blue)](https://qm.qq.com/q/Fhu3IEzqa4)

</div>

---

**猫爪影视（CatClawVideo）是一个双端原生的影视聚合播放器壳**：Windows 与 Android 各自独立实现、同版本线发布（当前 `0.6.1`），不共享跨平台运行时。它不内置任何片源，由你自行添加 TVBox / 影视仓订阅、MacCMS 接口或猫爪源；内置播放器、弹幕、字幕、直播与 EPG，并带「跨源找回」——收藏失效后自动在当前订阅里找回同名影片，连播放进度一起搬过去。

> 本项目仅为播放器壳，不内置任何片源，也不提供、不存储、不上传任何影视内容。所有源均由用户自行配置，用户需对所添加的源及观看内容承担全部责任。本项目与 TVBox / 影视仓及其他第三方源无隶属关系。

## 下载安装

- **[最新发布（GitHub Releases）](https://github.com/kankejiang/CatClawVideo/releases/latest)**：每个版本同时附 Windows 安装包与 Android APK（64 位 / 32 位分开下载），更新说明见 [CHANGELOG.md](CHANGELOG.md)。
- **Windows**（`catclaw.video-<版本>-Setup.exe`，主安装包不再内置虚拟机运行时）：Windows 10 1809 及以上 x64。首次启动会在向导里让你选运行方案：**轻量方案**（桌面 JVM + dex2jar，安装即用、不能解析 ftyguard 加固源）或**虚拟机方案**（Android 13 ART，兼容加固源；运行时即 [CatClaw.Qemu](https://github.com/kankejiang/CatClaw.Qemu) Release `vm-assets-v2` 的 `qemu-guest-win64.zip`（265.8 MB，解压后约 350 MB），在向导或「设置 → 运行方案」里按需下载，也可从本地 zip 安装；下载会自动经 gh-proxy / ghfast / ghproxy 镜像测速择优加速，失败自动换源）。建议安装 [WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)（Win11 自带）用于 H5 播放页嗅探；虚拟机方案下开启 Windows 可选功能「Windows 虚拟机监控程序平台」（WHPX）可显著加速，不可用时自动回退 TCG 软件模拟（较慢）。
- **Android**（按 CPU 架构分开下载：`CatClawVideo-Android-v<版本>-arm64-v8a-release.apk` 64 位约 65 MB、`CatClawVideo-Android-v<版本>-armeabi-v7a-release.apk` 32 位约 63 MB）：Android 8.0 及以上（`minSdk 26`）；64 位手机 / 电视装 `arm64-v8a` 包，32 位电视盒子装 `armeabi-v7a` 包。两个包都带 Node.js 猫源运行时。

首次使用：打开「源配置」添加订阅 / MacCMS 接口 / 猫爪源 → 等待片库加载 → 点海报进详情页（内嵌小窗自动起播）→ 点「全屏」进入全屏播放。点播只有**影片详情页**和**全屏播放页**两种形态；首页「继续观看」与「播放正片」都会先进详情页再自动起播。

## 能力一览

Windows 与 Android 的功能大体对齐，差异项在下表中单独标出。

### 片源与解析

| 能力 | Windows | Android |
|---|---|---|
| TVBox / 影视仓订阅（明文、多仓选线、Basic 认证） | ✅ | ✅ |
| 加密 / 伪装订阅（`sun.json` AES 信封、图片隐写等） | ✅ | ✅ |
| MacCMS 接口 | JSON | JSON + XML |
| 猫爪源 v1（本地路径 / `file://` / HTTP JSON） | ✅ | ✅ |
| 猫源 bundle（`index.js.md5`，内置 Node 24 运行时，多猫源共存） | ✅ | ✅ |
| `type=3` spider jar、加固壳（FishGuard 等） | 双方案：轻量（桌面 JVM + dex2jar，普通 jar 源）；虚拟机（Android 13 ART / QEMU + WHPX，`libndk_translation` 跑 ARM64 加固壳；运行时按需下载） | 进程内 `DexClassLoader` |
| 内置快映（`csp_AppFox`）/ 马猴（`csp_App3Q`） | ✅ | ✅ |
| Python / JS 脚本源 | — | Chaquopy 3.11 / QuickJS |
| 网页播放页嗅探（`parse type=0` / `video://`） | 离屏 WebView2 监听媒体请求 | 静态正则嗅探（不执行 JS） |

### 点播与播放

| 能力 | Windows | Android |
|---|---|---|
| 首页海报墙、分类筛选、分页片库 | ✅ | ✅ |
| 跨源聚合搜索、搜索历史、豆瓣热词、站点筛选 | ✅ | ✅ |
| 详情页：线路 / 选集、演职员、影片信息、相关推荐 | ✅ | ✅（线路 + 剧集网格） |
| 详情内嵌小窗预览 ↔ 全屏播放器交接（不重新解析） | libmpv 同会话重绑 | ExoPlayer 同一实例接管 |
| 自动换线 / 超时重试 / 记忆播放位置 / 自动连播 | ✅ | ✅ |
| 弹幕（订阅模板、自定义接口、内置弹弹play 镜像） | ✅ | ✅ |
| 在线字幕搜索（assrt 约定）、字幕字号 / 延迟 | ✅ | ✅ |
| 倍速、画面比例、硬解 | libmpv `gpu-next` / D3D11 / `hwdec=auto-safe` | Media3 硬解 |
| 点播全屏快捷键、截图、音量细调 | ✅（Space 播放暂停 · ←→ ±5s · ↑↓ 音量 · S 截图，详见设置页） | — |
| 双击画面进出全屏、拖入本地视频 / URL 直接起播 | ✅ | — |
| 继续观看 / 历史 / 收藏 | ✅（首页「水车五牌」继续观看） | ✅ |
| **跨源找回 A–E**：别名持久化、进度迁移、自动兜底开关 | ✅ | ✅ |
| 云盘扫码登录 / 站点设置卡片（`Spider.action`） | WinUI 对话框宿主 | 原生系统对话框 |

### 直播与周边

| 能力 | Windows | Android |
|---|---|---|
| 直播源（TVBox 文本源 / M3U）、分组 / 收藏 / 搜索 | ✅ | ✅ |
| EPG 今日节目单、回看 | 节目单 | 节目单 + 回看 + 列表静音预览 |
| 本地文件播放 | ✅ | ✅ |
| 诊断日志 / 自检、配置备份与恢复 | ✅ | ✅ |
| 演职员信息 / 演员资料弹窗 | ✅（豆瓣公开接口补头像/角色/导演） | ✅（豆瓣公开接口补头像/角色/导演） |
| 遥控器 / D-pad 操作 | ✅ | ✅（详情页播放器、进度条、演职员与选集网格已适配） |
| 检查更新、关于页、开源许可、打赏 | ✅ | ✅ |
| 主题 / 缓存清理 / 打开数据目录 | ✅（放映厅 / 全黑 / 暖褐 / 浅色四套色板） | ✅（跟随系统 / 浅色 / 深色 + 主题色） |
| 局域网扫码推送订阅（手机 ↔ 电视同 Wi-Fi） | — | ✅ |
| 从本地文件导入订阅 | 输入框粘贴本地 JSON 路径 | 系统文件选择器导入（校验后复制到私有目录，支持 TVBox 配置 / 猫源 zip 智能识别） |
| DLNA 投屏 | — | ✅ |

**目前都还没有**：TMDB 资料、WebDAV、画中画、下载 / 磁力 / BT、数据目录迁移 UI。Windows 端另无 DLNA 投屏与 Python 源执行。

## 架构

```
CatClawVideo.exe（WinUI 3 · .NET 11 · Windows App SDK 2.7）
   │  P/Invoke：catclaw_call(handle, method, jsonArgs)
   ▼
catclaw_core.dll（Rust cdylib，同进程）
   ├─ providers：catclaw / maccms / tvbox
   ├─ http（ureq + native-tls）、store（sources.json / history.json）
   └─ player：加载 mpv-2.dll，wid 嵌入
         ▼
     mpv-2.dll（libmpv：vo=gpu-next · gpu-api=d3d11 · hwdec=auto-safe）

CatClawVideo.Win 同时承载：
   ├─ 猫源 bundle    → node.exe 24（Tools\node\catclaw-bootstrap.js，本地 HTTP JSON 路由）
   ├─ 网页嗅探        → 离屏 WebView2（监听媒体请求）
   ├─ 弹幕 / 字幕 / 直播 EPG / 跨源找回 / 配置备份
   └─ spider jar 与加固壳
         ▼
     catclaw-art-host.exe（Rust）→ QEMU（WHPX 或 TCG）→ x86_64 Android 13 ART guest
         · libndk_translation 跑 ARM64 加固壳 .so；TVBox dex / bridge 在真 ART 里运行
         · 1 主 + 2 副 ART 桥（TCP JSON 行协议）↔ JavaBridge（宿主 JRE + bridge.jar，Guard 解密 / UI 事件）
```

- **双运行方案**：首次启动向导里选择 —— 轻量方案只启动 JavaBridge 宿主 JVM（dex2jar 产物直接跑）；虚拟机方案才在遇到加固源时按需拉起 `catclaw-art-host.exe` + 已下载的 QemuGuest 运行时（默认装在 `%LOCALAPPDATA%\CatClawVideo\runtime\QemuGuest`，旧版本随包的 `QemuGuest/` 仍兼容识别，开发环境可用 `CATCLAW_ART_RUNTIME` 指向仓库里的 `QemuGuest/`）。选定虚拟机方案且运行时已安装时，**应用启动即在后台预热虚拟机（即使还没添加订阅）**，向导/设置里切到虚拟机方案或运行时装好后也会立刻预热，后续导入/解析源不再等冷启动；切回轻量会立刻停掉 QEMU 释放内存。
- **WHPX / TCG 自适应**（虚拟机方案）：启动前用 `WinHvPlatform.dll` 的 `WHvGetCapability` 探测；可用走 WHPX（默认 8 GB / 4 vCPU / 3 桥，Ryzen 5 5600 实测冷启到 3 桥就绪约 11 秒，见 [docs/ART-VM-性能优化.md](docs/ART-VM-性能优化.md)），不可用或启动失败自动回退 TCG（3 GB / 2 vCPU / 1 桥，等待上限 180 秒）。`CATCLAW_ART_ACCEL=whpx|tcg` 可强制指定，`CATCLAW_ART_MEM_MB` 改内存，`CATCLAW_ART_VERBOSE=1` 开 guest 串口日志。
- **JSON 信封**：所有 `catclaw_core` 调用都走 `{ "ok": true, "data": ... }` / `{ "ok": false, "error": { "code", "message" } }`；Rust 导出 `catclaw_create` / `catclaw_call` / `catclaw_free_string` / `catclaw_destroy` / `catclaw_version`。
- **Android 端**不走虚拟化：Kotlin + Compose + Media3 ExoPlayer，`DexClassLoader` 进程内跑 jar 源（含加固包初始化流程），Chaquopy Python 3.11 与 QuickJS 跑脚本源，OkHttp + Media3 播放。详见 [CatClawVideo.Android/README.md](CatClawVideo.Android/README.md)。

### mpv 画面为什么挂在顶层窗口并保持置顶

WinUI 3 的 XAML 内容装在一个 `Microsoft.UI.Content.DesktopChildSiteBridge` 子窗口里。把 mpv 宿主直接挂进这层内容桥，画面能出来，但窗口激活、被遮挡或置顶时会触发原生死锁：UI 线程卡在 WinUI 消息循环里，连 `SetWindowPos` 都不返回。

最终方案：mpv 宿主仍是顶层窗口的子 HWND，但每次布局变化都用 `SetWindowPos(HWND_TOP)` 把它压到内容桥之上；视频区之外的控件栏仍由 XAML 绘制，缩放窗口和切换前台都验证过。

## 从源码构建

### 先取大件资产（克隆后必做）

仓库**不含**以下大件，直接克隆无法构建完整安装包：

| 资产 | 大小 | 获取方式 |
|---|---|---|
| `native/mpv-2.dll` | 115.4 MB | `pwsh tools/fetch-assets.ps1`（取自本仓库 Release `assets-v1`，SHA-256 校验） |
| `QemuGuest/`（QEMU + 内核 + slim2 initrd） | 155 个文件 / 345.9 MB | 同上：脚本转调兄弟仓库 `CatClaw.Qemu` 的 `tools/fetch-assets.ps1`，从 `vm-assets-v2` 解压 `qemu-guest-win64.zip`。需要把 [CatClaw.Qemu](https://github.com/kankejiang/CatClaw.Qemu) 克隆到同级目录，或手动下载该 zip 解到 `QemuGuest/`。不再打进主安装包；应用内按需下载直接取 CatClaw.Qemu 的 `vm-assets-v2/qemu-guest-win64.zip`（带镜像加速） |
| `JavaBridge/jre/`（宿主 JRE） | 60.9 MB | **不入 git，`fetch-assets.ps1` 也不含**。需自备一份 Windows x64 JRE（`bin\java.exe` 布局）放到 `JavaBridge/jre/`；只跑 MacCMS / 猫源 / 猫爪源时不依赖它，`type=3` jar 源的 `dex2jar` 转换与 Release 打包需要 |

`JavaBridge/` 其余内容（`bridge.jar`、`vendor/`、源码等）在仓库内。0.5.1 发布目录实测 **842.1 MB / 935 个文件**：QemuGuest 345.9 MB、mpv-2.dll 115.4 MB、Node 24 89.8 MB、JavaBridge 85.1 MB，其余为 .NET / WinAppSDK 自包含文件与程序本体；Inno Setup 安装包约 417 MB。拆分虚拟机运行时为可选下载后，主安装包不再包含 QemuGuest；虚拟机方案运行时直接取自 CatClaw.Qemu 的 Release，无需本仓库另行打包上传。

### Windows

环境要求：

- .NET SDK **11.0.100**（见 [global.json](global.json)）
- Rust **1.100+**（MSVC toolchain）
- Visual Studio / Build Tools：MSVC x64 + Windows SDK **10.0.26100**
- WinAppSDK **2.7.0**、`Microsoft.Windows.SDK.BuildTools 10.0.28000.2957`（NuGet 还原）
- 打包另需 Inno Setup 7（`ISCC.exe`）

```powershell
# 1. 取大件资产（首次）
pwsh tools/fetch-assets.ps1

# 2. 编译 Rust ART 宿主（catclaw-art-host.exe）
.\tools\build-art-host.bat

# 3. Debug 构建（内部会调 tools\build-rust.bat 编 catclaw-core）+ 直接启动
.\build-win.ps1 -Run

# Release 构建 + Inno Setup 安装包 → release\windows\catclaw.video-<版本>-Setup.exe
# 虚拟机运行时不再随包（应用内按需从 CatClaw.Qemu Release 下载）
.\build-win-release.ps1 -NoPause
```

`tools\build-rust.bat` 会进入 `VsDevCmd.bat -arch=x64` 开发者环境并把 `onecore\x64` 追加进 `LIB`，解决 `msvcrt.lib` / `kernel32.lib`；直接 `cargo build` 会找不到这些库。Rust 依赖也刻意避开了需要 C 编译器的 crate：HTTP 用 `ureq` + `native-tls`（SChannel），存储用 JSON 文件而非 SQLite。版本号读 `CatClawVideo.Win.csproj` 的 `<Version>`，`build-win.ps1` 支持 `-Release` / `-Run`。

### Android

要求 JDK 21、Android SDK（`compileSdk = 37`，`compileSdkMinor = 2`）、Gradle 9.8、AGP 9.4.1；Python 3.11 供 Chaquopy 打包脚本源。

```powershell
cd CatClawVideo.Android
./gradlew :app:assembleDebug          # 调试包（arm64 / arm32 各一个）
./gradlew :app:testArm64DebugUnitTest # 纯 JVM 单测（arm32 同理）
./gradlew :app:assembleRelease        # 发布包（arm64 / arm32 各一个，签名见 SIGNING.md）
./gradlew :app:assembleArm64Release   # 只打 64 位（arm64-v8a）
./gradlew :app:assembleArm32Release   # 只打 32 位（armeabi-v7a）
```

Release 输出在 `app/build/outputs/apk/arm64/release/app-arm64-release.apk` 与
`app/build/outputs/apk/arm32/release/app-arm32-release.apk`，不再生成双 ABI 通用包。

## 项目结构

| 目录 | 说明 |
|---|---|
| `backend/catclaw-core` | Rust 核心（`cdylib`）：providers / http / store / player |
| `backend/art-host` | Rust ART 宿主 `catclaw-art-host.exe`：QEMU 启动、WHPX/TCG 判定、多桥协议 |
| `CatClawVideo.Win/` | WinUI 3 前端：页面（首页 / 片库 / 搜索 / 详情 / 全屏 / 直播 / 本地 / 设置 / 诊断 / 关于）、服务层（`TvBoxRuntime`、`NodeCatRuntime`、`WebSniffer`、`DanmakuService`、`SubtitleService`、`LiveService`、`MpvHost` 等） |
| `CatClawVideo.Android/` | 独立原生 Android 工程（Kotlin / Compose / Media3 / Chaquopy / QuickJS） |
| `JavaBridge/` | `bridge.jar`、`vendor/` 与 UI 事件桥（Guard 解密 / 对话框上行）；宿主 JRE（`jre/`）与 `qemu-src/` 不入 git |
| `QemuGuest/` | QEMU 运行时与 slim2 initrd（**不入 git**，由 `tools/fetch-assets.ps1` 获取；仅 `PROVENANCE.md` 在仓库） |
| `native/mpv-2.dll` | libmpv 运行时（115.4 MB，**不入 git**，同上） |
| `CatClawVideo.Win/Tools/node/` | 内置 Node 24（猫源 bundle 运行时） |
| `docs/` | 架构、ART 性能、guest 瘦身与 FishGuard 排障文档（见下） |
| `tools/` | `fetch-assets.ps1`、`build-rust.bat`、`build-art-host.bat` 与各类探针脚本 |
| `assets/` | 品牌图与应用图标 |
| `CatClawVideo.Core` / `Data` / `Stream` | 旧 MAUI 时代 C# 库，不在解决方案内，不参与构建 |

### 文档

| 文档 | 内容 |
|---|---|
| [CHANGELOG.md](CHANGELOG.md) | 逐版本改动与验证记录——**最新、最权威**，与代码不一致时以此为准 |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | 整体架构说明（部分章节停在 0.3.x，多桥等现状以 CHANGELOG 为准） |
| [docs/ART-VM-性能优化.md](docs/ART-VM-性能优化.md) | ART guest 冷启与内存基准、slim initrd 优化记录 |
| [docs/PLAN-20261129-art-guest-slimming.md](docs/PLAN-20261129-art-guest-slimming.md) | 现行 guest 架构与瘦身方案 |
| [docs/FishGuard-播放问题交接.md](docs/FishGuard-播放问题交接.md) | 加固壳排障链路 |
| [CatClawVideo.Android/README.md](CatClawVideo.Android/README.md) | Android 端移植细节（测试数等数字偏旧） |
| [SIGNING.md](SIGNING.md) | Android 签名说明 |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | 第三方组件许可 |

## 猫爪源协议（CatClaw Source v1）

本地 JSON 源文件格式如下：

```json
{
  "magic": "catclaw-source",
  "version": 1,
  "name": "源名称",
  "categories": [ { "id": "demo", "name": "分类" } ],
  "items": [
    {
      "id": "v001",
      "title": "片名",
      "category": "demo",
      "cover": "https://.../poster.jpg",
      "sources": [
        {
          "name": "线路名",
          "episodes": [ { "name": "正片", "url": "https://.../master.m3u8" } ]
        }
      ]
    }
  ]
}
```

在「源配置」里粘贴本地路径、`file://` 或 HTTP 地址即可添加。

## 数据与隐私

- 观看记录、历史、收藏、订阅快照、偏好全部落在本机数据目录（Windows：`%LOCALAPPDATA%\CatClawVideo`；Android：应用私有目录），不上传。
- 设置页可查看 / 打开数据目录、清理海报 / 弹幕 / 字幕缓存、导出与恢复配置备份。
- Android 端检查更新会请求 GitHub Releases（直连失败回退 gh-proxy / ghfast / ghproxy 镜像），按 Release 声明的大小与 SHA-256 校验 APK 后才交给系统安装器。

## Thanks

- [猫爪音乐 CatClawMusic](https://github.com/kankejiang/CatClawMusic) 同作者的播放器，UI 与工程实践一路互相喂招
- TVBox / 影视仓生态的订阅协议，让「源」这件事有了通用语言
- [libmpv](https://github.com/mpv-player/mpv) 提供播放内核，[QEMU](https://www.qemu.org/) 与 Android ART 提供 jar 源运行环境
- 最重要的，还是屏幕前的你~

---

## License

[MIT](LICENSE) © 2026 kankejiang
