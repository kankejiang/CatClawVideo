# 猫爪影视 Windows 端架构（0.3.6）

> ⚠️ 本文档部分章节停留在 0.3.6（描述轻量方案 / QEMU 多桥 ART）。0.6.5 起 Windows 统一使用 Tinydroid 运行时，0.6.6 起支持本地 Python 脚本源与追更提醒。最新行为以 [CHANGELOG.md](../CHANGELOG.md) 与当前代码为准。
>
> 目标：把 Android 端（TVBox 移植参考实现）里的能力在 WinUI 3 端对齐。
> 本文只写**当前实现**，不写计划；未实现的功能单独列在 §9。

## 1. 分层

```
┌──────────────────────────────────────────────────────────────┐
│ CatClawVideo.Win（WinUI 3 壳）                                │
│  Pages: Home / Detail / Search / Live / Library / LocalFiles  │
│         / Diagnostic / Settings / SourceConfig / Player       │
│  Services: AppPrefs, TvBoxRuntime, RealCatalogService,         │
│            ParseResolver, PlaybackStore, DanmakuService,       │
│            SubtitleService, LiveService, ConfigBackupService   │
└───────────┬───────────────────────────────┬──────────────────┘
            │ P/Invoke (catclaw_call)       │ TCP JSON 行协议
            ▼                               ▼
┌───────────────────────────┐   ┌───────────────────────────────┐
│ backend/catclaw-core      │   │ 桥：catclaw-art-host.exe (Rust)│
│  - player.rs  libmpv FFI  │   │  → QEMU x86_64 + ART guest     │
│  - store.rs   历史/收藏    │   │  → bridge.Server (Java)        │
│  - api.rs     方法分发     │   │  多桥：1 主 + 2 副（默认 3）    │
└───────────────────────────┘   └───────────────────────────────┘
```

- **Win 层不直接解析爬虫**：所有 TVBox type=3 站点都交给 ART guest 里的 jar。
- **Rust core 只做两件事**：mpv 播放内核 + 本地持久化（历史/收藏/源列表）。
- **UI 状态**（主题、倍速、弹幕开关…）不进 Rust，走 `prefs.json`。

## 2. 桥与多通道

`art-host` 启动时输出三行握手：

```
PORT=<主桥宿主端口>
TUNNELS=proxy=<p>;goproxy=<p>
SIDEBRIDGES=<副桥端口,逗号分隔>
```

`TvBoxRuntime.EnsureArtAsync` 逐行读、逐条连，得到 `_channels`：

| 结构 | 说明 |
| --- | --- |
| `BridgeChannel` | 一条桥的连接/写锁/pending 表 |
| `_channelBinding` | 站点 key → 通道下标（首次分配后**永久固定**） |
| `channelKey = "ch{n}|{site}"` | `_loaded` 缓存按通道隔离：同一站点在不同桥是不同实例 |
| `_channelLoadGate` | 每条桥一把 load 锁；不同桥可并行 load |

**为什么要固定绑定**：每条桥是独立 ART 虚拟机，spider 实例只存在于当初 load 的那条桥。
按 `hash % count` 分配会因通道数从 1 变 3 而让同一站点落到不同桥，表现为 `site not loaded`。

### 副桥当前状态（重要，别被「通道数=3」误导）

宿主侧一切正常：`SIDEBRIDGES=19644,19648` 输出、hostfwd 配置、端口监听都对，
guest 也打印了 `[init] 已拉起 3 个桥：端口 19600..19602`。

但 **guest 侧只有主桥能真正服务**。实测直连 guest 内 19601/19602 与经 hostfwd 的
19644/19648，都是「连上后被对端强制关闭」。guest 日志给出了原因：

```
[guardctrl] 退出: java.net.BindException: bind failed: EADDRINUSE (Address already in use)
[proppreload] 拦下 vfork：桥进程 fork 会打死 ART（guest 陪葬）
```

三个桥进程同时启动时争抢同一个 `guardctrl` 端口，第二个起即 `EADDRINUSE` 退出；
`proppreload` 又拦下了它的 fork，于是副桥永远完成不了初始化。**这是 QemuGuest init 的
既有缺陷，不在 WinUI 侧。**

WinUI 侧的应对（已实现，保证功能不受影响）：

| 机制 | 行为 |
| --- | --- |
| 通道数就绪后才置 `_artReady` | 避免站点在副桥出现前就被绑死到 ch0 |
| 绑定不看 `Ready` 过滤 | 否则副桥刚 Add 时读到 `Ready=false`，池只剩主桥 |
| `writefile` 与 `load` 钉同一通道 | 每条 guest 的 `/data/cache` 不共享，跨通道写必然失败 |
| 副桥失败先重试 2 次再回退主桥 | 副桥会在建连后立刻断连；回退后站点重新绑定主桥，功能不中断 |

日志里能看到完整过程：
`通道绑定 site=风云 共3条(就绪1) cursor=1 → ch1` → `通道 ch1 第 1/2 次失败，重试` →
`通道 ch1 不可用，回退主桥并重新绑定` → `OK(ART) site=风云`。

**结论**：多桥调度代码已正确，但当前 ART guest 实际只有 1 条可用通道，因此
「聚合搜索真正并行」在这台机器上拿不到收益。等 guest 侧 `guardctrl` 端口冲突修好后，
无需改 WinUI 代码即可生效。

### 修 guest 侧要多长的路（留给下一期）

根因在 guest init 脚本：三个桥进程都用同一个 `guardport`（来自 cmdline）当 `guardctrl` 端口。
`artifacts/init_deployed.sh` 与 `init-from-initrd.sh` 是**已部署副本**；真正的构建模板是
`JavaBridge/qemu-src/art/init.tmpl.sh`，而它**还没有多桥逻辑**（只有单桥 `$PORT`）。

2026-12-03 实际动手试过一轮，把链路和卡点都打通到了「只差一步」：

**已完成的部分（代码已提交，向后兼容）**
- `GuardCtrl` 端口可配置（`setPort()`，默认仍是 18090）；
- `GuestMain` 读环境变量 `CATCLAW_GUARD_PORT`（缺省 18090，行为不变）；
- guest `/init` 给每个桥注入 `CATCLAW_GUARD_PORT=$((18090 + i))`；
- `JavaBridge/qemu-src/tools/repack_x86_initrd.sh`：只替换 initrd 里的 `/init` 与 `/gb.dex`
  （避免跑几十 GB 的 `mk_x86_initrd.sh`），带备份与抽验；
- `JavaBridge/qemu-src/tools/patch_gb_dex_bridge_only.py`：尝试不依赖 TVBox apk 重建 gb.dex。

**卡点：gb.dex 无法只替换少数类**
`gb.dex` 里有大量 d8 脱糖**合成**的类（`$$ExternalSyntheticLambda*`、`-IA` 等），
bridge.jar 里没有对应 `.class` 文件 —— 它们只能由 d8 整体重打生成。
而完整重建 `build_gb_dex.py` 需要 TVBox apk（本机没有，路径 `D:\Code\sourceCode-***`）。

实测「只带 bridge/* + 旧类」重打出来的 gb.dex（344KB / 251 类）会让 guest 桥起不来：
`UnsatisfiedLinkError: dlopen failed: ... is for EM_AARCH64 instead of EM_X86_64`
（`DexNative` 的 so 解析走偏）。已回滚，功能未受影响。

**下一期的正确做法**：拿到 TVBox apk 后跑
`JavaBridge/qemu-src/tools/build_gb_dex.py`（完整重建）→
`repack_x86_initrd.sh`（换 init + gb.dex）→ 重打包。init 与 Java 侧的改动已经就位，不用再改。

#### 2026-12-03 追加：已修掉一个真 bug（宿主桥抢端口）

排查中发现 `guardctrl` 的 `EADDRINUSE` 有两个来源，其中一个是**宿主侧**：

宿主 JRE 桥（`bridge.Server`）会无条件执行 `GuardCtrl.start()`，把**宿主机的 18090**
绑走。而 guest 里的桥也要绑 18090（不同网络命名空间，但 slirp 让它们看起来同源），
于是 guest 的主桥拿不到端口。

`Server.java` 的注释本来就写着「仅 spider guest 用」「桌面直跑模式该端口被占用时
静默失败不影响主流程」—— 说明宿主桥根本不需要它。修法是加环境判别：

```java
if (Art.onArt()) {            // 只有真 ART guest 才启动
    try { bridge.GuardCtrl.start(); } catch (Throwable ig) { }
}
```

实测确认：宿主桥进程仍在（Guard 解密走本地 Java 实现，功能正常），
但启动后 **18090 变为空闲**，不再和 guest 抢。

另一半（guest 内部 3 个桥互相抢）仍未解决 —— 那部分要靠上面说的 gb.dex 完整重建。
日志统计能看出这是重启竞态：`[guardctrl] 18090 就绪` 成功 20 次、
`EADDRINUSE` 200 次。为此 `GuardCtrl.start()` 也加了 `setReuseAddress(true)` +
5 次指数退避重试（对宿主与 guest 都生效，等 gb.dex 重建后即可用上）。

## 3. 数据流（首页 / 分类 / 搜索）

```
HomePage
  └─ RealCatalogService.LoadHomeAsync(siteKey, categoryId, filters, page)
       ├─ TvBoxConfigService.LoadAsync()         订阅（缓存快照 + 选中站点）
       ├─ TvBoxRuntime.LoadSiteAsync(site)       load（按通道串行）
       ├─ call homeContent(true)
       │    ├─ class[] → 分类 chips
       │    └─ filters[type_id] → FilterGroupDto（多维筛选）
       └─ call categoryContent(id, page, true, filters)   ← 第 3 参恒 true
            └─ list[] + page/pagecount/limit → CategoryPageDto
```

- **筛选**：`filters[type_id]` 是 `{key,name,value:[{n,v}]}`；HomePage 每组渲染一行 chip，
  点「全部」即从 map 里删除该 key。换分类/换站点会清空条件（旧条件在新分类里没有语义）。
- **分页**：`page/pagecount` 双保险 —— 页码不再前进或返回空页就判定到底。
  追加走 `CatalogStore.Append`（按 id 去重），不重建筛选条。
- **聚合搜索**：`TvBoxRuntime.SearchAllAsync` 在宿主侧并发「load → searchContent」，
  逐站回调；SearchPage 流式追加，并把结果 `CatalogStore.Register` 进详情页可查的映射。

## 4. 播放链路

```
Playback 请求
  ├─ playerContent(flag, url, vipFlags)
  │     └─ {url, parse, jx, header, danmaku}
  ├─ ParseResolver.NeedsParse(url, parse, jx)
  │     ├─ 直链 → 直接用
  │     └─ 网页地址 → 按订阅 parses 规则解析
  │           ├─ type=1 JSON 接口（GET→POST 兜底，兼容 data/result 嵌套）
  │           ├─ type=0 WebView 嗅探（WebSniffer，见下）
  │           └─ 全部失败 → 明确原因回给 UI（绝不把网页喂 mpv）
  ├─ player.create(hwnd) + player.load(url, headers, start)
  ├─ 续播：history.list 命中同站同片同线路同集 → start=上次位置
  └─ 每 10 秒 / 切集 / 退出 → history.save
```

### 网页嗅探（`parse type=0`）

网页型线路的播放地址是一个 H5 播放页，真实媒体流是页面里的 JS 播放时才去请求的，
静态抓 HTML 拿不到。`Services/WebSniffer.cs` 用**离屏 WebView2** 打开页面并监听它的
网络请求，抓到第一个媒体请求（m3u8/mp4/flv/ts/mpd…）就把地址与请求头交回播放器。

三个必须遵守的点（都实测踩过）：

| 点 | 说明 |
| --- | --- |
| `AddWebResourceRequestedFilter("*", All)` | **不注册过滤器，`WebResourceRequested` 根本不会触发**。漏这步时 fixture 日志明明有 `/media/index.m3u8` 请求，事件一次都没来 |
| UI 线程 marshal | WebView2 只能在 UI 线程创建/操作，而调用方常在 `ConfigureAwait(false)` 之后的线程池线程；初始化/导航/清理都走 `DispatcherQueue` |
| 1×1 透明宿主 | WebView2 需要 `XamlRoot`，挂个 `Opacity=0 / IsHitTestVisible=false` 的宿主到主窗口内容上，用完立刻拆 |

请求头收敛：剥掉 `sec-*`/`Accept-Encoding`/`Range`/`Host` 等浏览器内部头；
`Referer` 强制用播放页本身（很多 CDN 校验它必须等于播放页），`User-Agent` 用 WebView2 的。

降级：无 WebView2 运行时、非 http(s) 地址、窗口未就绪都给可读原因，不抛异常。
JSON 接口全失败且订阅里有嗅探规则时，最后再试一次嗅探（很多订阅两种规则都给了）。

诊断页的「网页嗅探」按钮是这个链路的排障入口：贴一条播放页地址就能看到抓到的直链与请求头。

### mpv 能力（`backend/catclaw-core/src/player.rs`）

| 方法 | mpv 实现 |
| --- | --- |
| `player.set` / `set-many` | `set_property`（speed、aid、sid、sub-delay、sub-scale、hwdec…） |
| `player.tracks` | `track-list/count` + `track-list/N/xxx` 子属性（不用 NODE 格式，FFI 面最小） |
| `player.sub-add` | `sub-add <url> [select\|auto] <title> <lang>` |
| `player.sub-remove` | `sub-remove <id>`（关弹幕只摘自己那条） |
| `player.osd` | `show-text <text> <ms>` |
| `player.screenshot` | `screenshot-to-file <path> video` |
| `player.load(start)` | 先写文件级选项 `start` 再 `loadfile` |

**画面比例**：`fit`→`panscan=0, aspect-override=no`；`fill`→`panscan=1`；
`16:9`/`4:3`/`original` → `aspect-override`。

**自动连播**：`state.eof` 触发 3 秒倒计时（暂停/切集可打断）。
**自动换线**：首帧 20 秒无进展或解析失败 → 轮换线路，最多 3 次，UI 显示「正在换线 N/3」。

## 5. 持久化

| 数据 | 位置 | 写入方 |
| --- | --- | --- |
| 用户偏好 | `%LOCALAPPDATA%\CatClawVideo\prefs.json` | `AppPrefs`（原子替换 tmp→rename） |
| 播放历史 | `…\history.json` | Rust `store.rs`（`history.*`） |
| 收藏 | `…\favorites.json` | Rust `store.rs`（`favorites.*`） |
| 订阅快照 | `…\sources\*.json` | `TvBoxConfigService` |
| 选中/活动源 | `selected-site.txt` / `active-source.txt` | `TvBoxConfigService` |
| 弹幕/字幕/海报缓存 | `…\danmaku` `…\subtitles` `…\posters` | 各 Service |
| 备份 | `…\backups\*.zip` | `ConfigBackupService` |

`prefs.json` 读失败一律回落默认值，写入失败不中断当前操作；数值字段统一在 `Clamp` 里夹回区间。

## 6. 直播

```
LivePage
  ├─ LiveService.LoadAsync()
  │    ├─ prefs.LiveApiUrl（TXT / M3U / 本地路径 / 直接粘贴）
  │    ├─ 否则读订阅快照的 lives[]，取第一条文本源（跳过 spider 型）
  │    └─ 解析：TXT（分组,#genre# / 频道,url#备用）或 M3U（#EXTINF / #EXTGRP / #EXTVLCOPT）
  ├─ EPG：LiveService.LoadEpgAsync(XMLTV) → 当前/下一个/进度 + 后续节目
  └─ 播放：PlayerRequest.IsLive=true
       ├─ 隐藏进度条、显示 LIVE 徽标
       ├─ 不写播放历史
       └─ 15 秒无画面只提示，不杀播放（直播没有时间轴，看门狗不适用）
```

频道收藏存 `prefs.LiveFavorites`（`分组|频道名`）。

## 7. 弹幕与字幕

**为什么走 ASS 而不是 XAML 覆盖层**：mpv 是置顶子 HWND，XAML 覆盖层会被压在下面。

```
DanmakuService.BuildAssForAsync
  ① playerContent.danmaku 钩子（若返回弹幕内容）
  ② 自定义接口（prefs.DanmakuApi，支持 {name}/{episode}）
  ③ 订阅顶层 danmaku 模板（本地回环地址会被跳过）
  ④ 内置弹弹play 镜像（两段式：search/episodes → comment/{id}）
  → 解析 bilibili XML 或 dandanplay JSON（comments[].p/m 同构）
  → 生成 ASS（滚动/顶部/底部 + 轨道避让，只受 DanmakuFontSize/Opacity/Seconds 影响）
  → player.sub-add <ass> auto 弹幕 chi
  → 挂 secondary-sid（有对白字幕）或 sid（没有对白字幕）
```

**为什么必须显式选轨**：mpv 同一时刻只渲染**一条主字幕**（`sid`）。
只 `sub-add` 的话，轨会出现在 `track-list` 里（字幕菜单能看到「弹幕 · 外挂」），
但画面上什么都没有。所以：

| 情形 | 处理 |
| --- | --- |
| 影片自带对白字幕 | 弹幕挂 `secondary-sid`，两者同时显示 |
| 没有对白字幕 | 弹幕直接当 `sid` |
| 关闭弹幕 | 先 `secondary-sid=no`，再 `sub-remove <id>`（不能只用 `sub-visibility=no`，那会把对白字幕一起关掉） |

### 长片分片

一部剧的弹幕可达数万条，整份 ASS 会让文件很大、mpv 每次 seek 都要重解析整条字幕轨。
按 `DanmakuService.ChunkSeconds = 600` 分片：

- 下载到的原始 cue 缓存在内存（`CueCache`，最多 4 部），切分片**不重新拉接口**；
- 每个分片生成独立 ASS（`<key>-c<N>.ass`），只含 `[起点-滚动时长, 起点+600s]` 的 cue；
- ASS 时间轴相对分片起点归零（ASS 的 Start 是相对字幕轨起点的）；
- 播放器每 tick 检查 `floor(position / 600)`，跨段就摘旧轨挂新轨。

## 7.1 无公网时的验证办法

弹幕源/EPG 常见被墙或限区域。`tools/danmaku-fixture.ps1` 起一个本地
弹弹play 兼容接口（返回 `comments[].p/m`），把 `prefs.danmakuApi` 指过去即可验证
「取数 → 解析 → ASS → sub-add → 渲染」整条链路；EPG 同理，`prefs.liveEpgUrl`
填本地 XMLTV 文件路径就能跑（`LiveService.FetchTextAsync` 支持本机路径）。

字幕：`SubtitleService` 按片名搜 assrt、只自动使用直链字幕（`.srt/.ass/.vtt`），
RAR 包明确提示手动挂载；本地挂载始终可用。

## 8. 诊断与备份

- **诊断页**读三处日志：`tvbox\bridge.log`（Java 桥 stderr）、`tvbox\load-errors.log`
  （每次 load/call 的结果）、`tvbox\art-bridge.log`（ART 宿主 stderr）、`ui-host.log`。
- **环境自检**：Rust 核心 / mpv / ART 通道数 / WHPX / 订阅 / 外网 / 直播源。
- **流探测**：Range 请求取前 8KB，打印状态码、Content-Type、长度与前 160 字节；
  返回 0 字节时直接指出「壳流没挂上」。
- **备份**：`root/{prefs.json, selected-site.txt, active-source.txt, history.json,
  favorites.json, sources/*.json}` + `manifest.json` 打 zip；恢复前把旧文件挪到
  `backups/restore-undo-*`，并做目录穿越校验。

## 9. 已补齐能力说明

- **磁力 / BT**：Windows 使用 MonoTorrent `ClientEngine` 流式播放（`Services/MagnetEngine.cs`，本地 HTTP Range 端点交给 mpv）；Android 使用内置迅雷 `ThunderBridge`（`VodRepository.resolveMagnet`）。
- **离线下载**：Windows `OfflineDownloadService` 支持直链断点续传与 HLS 分片本地化，详情页「下载」入队、我的页查看；Android `OfflineDownloadManager` 支持直链 Range 续传与 HLS 分片，播放页「下载」入队、设置页管理。
- **直播回看 / 多日节目单 / spider 直播源**：Windows `LiveCatchup` + `LiveService`，Android `Live` 模块已具备。
- **DLNA 投屏 / 手机遥控 / 推送**：Windows `DlnaCastService` 与 `RemotePushServer`（设置页显示地址与二维码），Android 已有 `DlnaCast` / `PushServer`。
- **Python 运行时**：Windows 随包内置 CPython 3.12 embeddable（`PythonBridge/python`），Android Chaquopy 3.11。
- **TMDB / WebDAV / 数据迁移**：双端可选 TMDB API Key 资料补全；双端 WebDAV 配置备份/恢复；Windows 设置页数据包导出/导入。

> 0.6.7 周期还补齐了 MacCMS XML、缓存 TTL+LRU、日志轮转、追更节流与数据目录导出迁移。

## 10. 构建

```
.\build-win.ps1 -Release          # Rust(catclaw-core) + WinUI
tools\build-rust.bat              # 只编 Rust（自动进 VS 环境，不写死 MSVC 版本）
.\build-win-release.ps1           # 出安装包
```

注意（都踩过）：

- `tools\build-rust.bat` 必须保持 ASCII —— cmd.exe 按 OEM 代码页解析 .bat，
  GBK 尾字节里可能出现 `&`/`|`，会把注释行切成命令。
- `*.ps1` 必须带 UTF-8 BOM —— 无 BOM 时 PowerShell 5.1 按 GBK 解析，中文被拆成非法 token。
- 构建脚本里调用原生命令要包 `Invoke-Native`：PS 5.1 会把 cargo / dotnet / ISCC
  写到 stderr 的正常进度当成 NativeCommandError，配合 `$ErrorActionPreference="Stop"` 直接终止脚本。

## 11. 自检

```
CatClawVideo.exe --selftest        # 退出码 0=全通过，报告写到 %LOCALAPPDATA%\CatClawVideo\selftest.txt
```

覆盖**纯逻辑**：解析规则判定 + **解析接口 HTTP 链路（进程内 HttpListener fixture）**、
直播 TXT/M3U 解析、XMLTV 节目单、弹幕 XML/JSON 解析、ASS 生成、备份打包、
偏好夹取、**历史/收藏读写往返（用 `__selftest__` 标记并自清理）**。
需要 UI / 网络的真机部分不在此列，不假装通过。
自检必须在线程池上跑（服务里的异步捕获 UI 同步上下文，UI 线程上 `.GetResult()` 会自锁）。

当前 71 项，全部通过。

## 12. 真机验证清单（0.3.6 已实测）

| 能力 | 证据 |
| --- | --- |
| 多桥 | 宿主输出 3 个通道、guest `已拉起 3 个桥`；但副桥因 guest `guardctrl` 端口冲突不可用，WinUI 侧回退主桥（详见 §2） |
| 多维筛选 | 风云\|多线·电影 7 组筛选；点「国产剧」后 `categoryContent ["2","1",true,{"type":"2"}]` |
| 分页 | 滚到底触发 `categoryContent [...,"2",true,{}]` |
| 跨站搜索 | 「遮天」49 部结果 / 4 站无结果；结果可点开详情 |
| 解析规则 | 网页线路给出「订阅里没有 parses 解析规则」，不再喂 mpv |
| 网页嗅探 | 诊断页对 `tools/sniff-fixture.ps1` 的本地 H5 页嗅探到 `…/media/index.m3u8?token=fixture`，Referer/UA 正确 |
| 自动换线 | 失败后连续 4 次 playerContent（原线 + 3 条备线） |
| 播放 | mux 测试流 1920×1080 H264；立播·代考风暴 1920×824 |
| 倍速/比例/音轨/字幕 | 属性写入 + 字幕轨菜单（含「弹幕 · 外挂」） |
| 自动连播 | 片尾 → 3 秒 → 第 2 集（时长 53:51 → 48:23） |
| 记忆播放位置 | history 21.98s/3231.66s → 首页卡 00:42/53:51 → 点进去从 00:42 续播 |
| 直播 | 订阅 lives → 112 频道 / 6 分组；CCTV1 实播 1280×720 H264，状态栏 LIVE · PLAYING |
| 直播 OSD | mpv show-text 弹「频道 · 分组 · 分辨率 · 格式 · 码率」，进台一次 + 每 30 秒续一次 |
| EPG | 本地 XMLTV → 节目单·直播中 / 正在播出 / 接下来 / 节目列表 |
| 弹幕 | 本地 fixture → 6 条 → ASS → 画面出现滚动弹幕；关掉立即消失 |
| 弹幕分片 | 长片按 600s 分段（`<key>-c0.ass`），跨段摘旧轨挂新轨；实测生成 6 条/段 |
| 我的 | 收藏重启后仍在；历史可续看/删除 |
| 本地文件 | 扫描 3 个视频（忽略 .txt、含子目录） |
| 诊断 | 7 项自检 + 日志尾部 + 流探测（HTTP 206 / audio/mpegurl / 前 752 字节） |
| 备份恢复 | 导出 8 项；改成 warm 后恢复 → 主题回 theater + restore-undo 目录 |
| 设置 | 主题/启动页重启后生效；每项即时落盘 |


