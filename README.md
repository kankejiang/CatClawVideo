<img src="assets/ic_brand.png" width="180" alt="CatClawVideo" align="right" />

<div align="center">

# 猫爪影视 CatClawVideo

_Windows：WinUI 3 + Rust 原生播放器 · Android：Kotlin / Compose_

> 一只会找片的猫爪喵 —— 本地、私域、订阅源，都给你安排好啦 🐾

[![Release](https://img.shields.io/github/v/release/kankejiang/CatClawVideo)](https://github.com/kankejiang/CatClawVideo/releases/latest)
[![License](https://img.shields.io/github/license/kankejiang/CatClawVideo)](./LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Android-blue)](https://github.com/kankejiang/CatClawVideo/releases/latest)
[![QQ 交流群](https://img.shields.io/badge/QQ%E7%BE%A4-855383639-blue)](https://qm.qq.com/q/Fhu3IEzqa4)

</div>

---

## 两个平台，两套原生实现

MAUI 版已移除。Windows 与 Android 现在各自原生实现，不再共享跨平台运行时：

| 平台 | 技术栈 | 状态 |
|---|---|---|
| Windows | WinUI 3（C#）+ Rust 核心（`cdylib`，同进程 C ABI）+ libmpv | 竖切 MVP 已跑通 |
| Android | Kotlin + Jetpack Compose + Media3 ExoPlayer | 独立工程，见 [CatClawVideo.Android/README.md](CatClawVideo.Android/README.md) |

## Windows 功能（首期竖切）

- **源配置**：添加猫爪源文件 / 本地路径 / HTTP 地址 / MacCMS 接口 / TVBox 明文订阅。
- **首页**：源切换、分类 chips、海报墙。
- **详情**：封面、元信息、简介、线路切换、剧集。
- **播放**：libmpv（Rust FFI）直接渲染到 WinUI 窗口里的原生 HWND；暂停 / 进度 / 音量 / 返回。
- **历史**：`%LOCALAPPDATA%\CatClawVideo\history.json`，播放中每 15 秒落盘。
- **源支持**：猫爪源 v1、MacCMS V10 JSON、TVBox 明文订阅里的 `type=1` 站点，以及 `type=3` 的 `spider`/站点级 `jar`（运行时下载、MD5 校验、dex2jar 转换后交给 JavaBridge）。

当前未实现：MacCMS XML、TVBox 加密订阅（非 spider 的加密 JSON）、猫爪 v2 web 规则、磁力/BT、网页嗅探、下载、投屏、直播、收藏与设置页。

## 架构

```
CatClawVideo.Win (WinUI 3)
   │  P/Invoke：catclaw_call(handle, method, jsonArgs)
   ▼
catclaw_core.dll (Rust, cdylib)
   ├─ providers：catclaw / maccms / tvbox
   ├─ http：ureq + native-tls（Windows SChannel）
   ├─ store：sources.json / history.json
   └─ player：libloading 加载 mpv-2.dll，wid 嵌入
   ▼
mpv-2.dll（libmpv，gpu-next / d3d11 / hwdec auto-safe）
```

所有业务调用走一个 JSON 信封：

```json
{ "ok": true, "data": ... }
{ "ok": false, "error": { "code": "core_error", "message": "..." } }
```

Rust 侧导出：`catclaw_create` / `catclaw_call` / `catclaw_free_string` / `catclaw_destroy` / `catclaw_version`。

### mpv 画面为什么挂在顶层窗口并保持置顶

WinUI 3 的 XAML 内容装在一个 `Microsoft.UI.Content.DesktopChildSiteBridge` 子窗口里。把 mpv 宿主直接挂进这层内容桥，画面能出来，但窗口激活、被遮挡或置顶时会触发原生死锁：UI 线程卡在 WinUI 消息循环里，连 `SetWindowPos` 都不返回。

最终方案是：mpv 宿主仍是顶层窗口的子 HWND，但每次布局变化都用 `SetWindowPos(HWND_TOP)` 把它压到内容桥之上。视频区之外的控件栏仍由 XAML 绘制，缩放窗口和切换前台都验证过。

## 快速开始

```powershell
# 1. 编译 Rust 后端（必须走这个批处理，见下方“构建说明”）
.\tools\build-rust.bat

# 2. 编译并运行 WinUI
.\build-win.ps1 -Run

# Release + 安装包
.\build-win-release.ps1
```

首次使用：打开「源配置」确认 y456y 订阅，回「首页」加载片库，点海报进详情，点「正片」播放。

> 本项目仅为播放器壳，不内置任何片源，也不提供、不存储、不上传任何影视内容。所有源均由用户自行配置，用户需对所添加的源及观看内容承担全部责任。本项目与 TVBox / 影视仓及其他第三方源无隶属关系。

## 构建说明

### 环境要求

- .NET SDK **11.0.100**（见 [global.json](global.json)）
- Rust **1.100+**（MSVC toolchain）
- Visual Studio / Build Tools：MSVC x64 + Windows SDK **10.0.26100**
- WinAppSDK **2.7.0**、`Microsoft.Windows.SDK.BuildTools 10.0.28000.2957`（随 NuGet 还原）
- 打包另需 Inno Setup 7（`ISCC.exe`）

### 为什么必须用 `tools\build-rust.bat`

本机 VS18 只带 `VC\Tools\MSVC\<ver>\lib\onecore\x64`，没有常规 `lib\x64`，也没有完整的 C 头文件。批处理会：

1. 调 `VsDevCmd.bat -arch=x64 -host_arch=x64` 进入开发者环境；
2. 把 `onecore\x64` 追加进 `LIB`，解决 `msvcrt.lib` / `kernel32.lib`；
3. 用 `cargo build --release` 产出 `backend\target\release\catclaw_core.dll`。

Rust 依赖也刻意避开了需要 C 编译器的 crate：HTTP 用 `ureq` + `native-tls`（SChannel），存储用 JSON 文件而不是 SQLite。

`build-win.ps1` 已经封装上述步骤；直接 `dotnet build` 前请确认 `catclaw_core.dll` 已存在，csproj 会在 Build 后把它复制到输出目录。

### 发布与安装包

`build-win-release.ps1` 会：

1. 编译 Rust release；
2. `dotnet publish` 到 `CatClawVideo.Win\bin\win-release\publish`（self-contained，含 `mpv-2.dll` 与 `catclaw_core.dll`）；
3. 调 Inno Setup 生成 `release\windows\catclaw.video-<版本>-Setup.exe`。

版本号读 `CatClawVideo.Win.csproj` 的 `<Version>`。

## 项目结构

| 目录 | 说明 |
|---|---|
| `backend/` | Rust workspace，crate `catclaw-core`（`cdylib`） |
| `CatClawVideo.Win/` | WinUI 3 前端：页面、`CoreClient` P/Invoke、`MpvHost` |
| `CatClawVideo.Android/` | 独立原生 Android 工程（Kotlin/Gradle），本次未改动 |
| `native/mpv-2.dll` | libmpv 运行时（115.4 MB） |
| `assets/` | 品牌图与应用图标 |
| `tools/build-rust.bat` | Rust 构建入口（VS 环境 + LIB） |
| `CatClawVideo.Core` / `Data` / `Stream` / `JavaBridge` | 旧 MAUI 时代 C# 库，仍在磁盘但不在解决方案内，不参与 Windows 构建 |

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

Windows 端在「源配置」里粘贴本地路径、`file://` 或 HTTP 地址即可添加。

## Thanks

- [猫爪音乐 CatClawMusic](https://github.com/kankejiang/CatClawMusic) 同作者的播放器，UI 与工程实践一路互相喂招
- TVBox / 影视仓生态的订阅协议，让「源」这件事有了通用语言
- [libmpv](https://github.com/mpv-player/mpv) 提供播放内核
- 最重要的，还是屏幕前的你~

---

## License

[MIT](LICENSE) © 2026 kankejiang
