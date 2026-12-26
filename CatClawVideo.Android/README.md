# 猫爪影视 · Kotlin/Compose 安卓版（CatClawVideo.Android）

> 从 MAUI 版（`CatClawVideo.Maui`）移植而来的原生安卓实现。目标是把点播主链路
> 用 Kotlin + Jetpack Compose 重写，砍掉桌面专用包袱，复用既有 Java 爬虫桩与原生库。

## 当前状态

**点播主链路已在真机（Xiaomi M2011K2C / Android 14 / arm64-v8a）上跑通：**

```
订阅解析 → 站点/分类 → 海报墙 → 详情（线路+剧集）→ 播放（含自动换线）
```

**系统兼容性**：`minSdk = 26`（Android 8.0 及以上，涵盖 Android 9 电视盒子），`targetSdk = 36`。
APK 按 CPU 架构分开打包——`arm64` flavor（`arm64-v8a`，64 位）与 `arm32` flavor
（`armeabi-v7a`，32 位）各一个独立包，不再输出双 ABI 通用包。很多电视盒子芯片是 64 位、
但系统跑的是 32 位，这类设备要装 `arm32` 包（装 `arm64` 会提示「安装包无效」）。
两个包都带 Node.js 猫源运行时：`libnode`、`libc++_shared` 与自研 `libcatclawnode` 桥接库都分别提供
`arm64-v8a` / `armeabi-v7a` 版本。

**加固爬虫包（FishGuard）也已跑通**：真实 csp_ 站点的分类/列表/详情接口都能返回数据。

实测记录（真机 logcat + 截图）：

| 环节 | 结果 |
|---|---|
| 裸 MacCMS 地址当订阅 | ✅ 自动识别成单站点（原版此处返回空表） |
| 子系统分类 | ✅ 40 个分类 |
| 列表 | ✅ 按分类拉取，封面正常加载 |
| 详情 | ✅ 2 条线路，剧集解析正确 |
| 播放 | ✅ 出画面、有声、进度推进（00:08 / 1:36:59） |
| 自动换线 | ✅ 坏线路（返回网页）自动跳到可用线路 |
| **FishGuard 加固包** | ✅ 分类 7-10 个、原生解密层正常启动 |

## 真机验证结果（111 站真实订阅）

用一份真实的 111 站订阅（全部 jar 爬虫）在真机跑全量扫描，前 30 站统计：

| 指标 | 数量 | 占比 |
|---|---|---|
| 分类 + 列表拿到 | 26 / 30 | 87% |
| **解出真实播放直链** | **15 / 30** | **50%** |
| 分类为空 | 4 | — |
| 列表全空 | 2 | — |

解出的直链来自真实 CDN，覆盖主要影视 CDN：

```
yun2.jiexicn.top                    m3u8.meilinvps.com
onvideo-safety.ssscdn.com           vip.dytt-live.com
b22-obs-...cmecloud.cn              yzzy.play-cdn8.com
apd-vlive.apdcdn.tc.qq.com（腾讯）   pcdn-qn-new.samtory.cn
qd-tjwq-person.tjtele.com           xfyvideochandi2.online
```

**这两个修复是「能拉列表但播不了」的根因**：

1. **代理端口注入错了类**。TVBox 的 `JarLoader.injectProxyPort` 注入宿主侧
   `com.github.catvod.Proxy`，但 jar 自带的是 `com.github.catvod.spider.Proxy`
   —— 只注入前者时 jar 内部静态端口仍是 0，`playerContent` 直接返回
   「本地代理准备中，请稍后重试」。修法是两个类都注入，并且
   `set()` / `setPort()` 两种方法 + 直接写静态 int 字段都试一遍。

2. **协议调用没有超时**。第三方 jar 会做网络请求，部分接口会无限等待
   （实测 csp_Bili 卡 4 分钟无返回，把整个扫描拖死）。对齐 TVBox 的
   `future.get(timeoutSeconds, SECONDS)`，每次调用包 FutureTask + 超时
   （订阅可声明 `timeout`，默认 20s）。

另外，**自检脚本自身也有两个错误假设**（它们曾让我误判「站点不可用」）：

- 用 `url.startsWith("http")` 筛「可播线路」是错的。spider 站点的剧集 id
  绝大多数是**加密 token**：`xxx++yyy++23`（Wogg）、`pgc@...`（Bili）、
  `swl61hz36dh++f561++...`（木偶）、`sy.eyJpZCI6...`（随缘）。
  真地址必须拿这个 id 再调 `playerContent` 才解得出来。
- `runSpider` 路径没启动本地代理，端口恒为 0。

## 参照 TVBox 源码修正的协议细节

本版在实现过程中拉取了 TVBox 原版源码
（`q215613905/TVBoxOSC` → `sourceCode-89ec1b7`，332 个 Java 文件）做对拍，
纠正了三个**凭猜测会写错**的调用参数：

| 方法 | 错误写法 | TVBox 实际 | 影响 |
|---|---|---|---|
| `homeContent(boolean)` | `false` | **`true`**（`SourceViewModel:281`） | 传 false 会跳过「加载完整分类+筛选器」分支 |
| `categoryContent(tid,pg,filter,ext)` | `filter=是否有筛选` | **恒 `true`**（`SourceViewModel:500`） | 该参数是「请求带筛选能力」，不是「本次是否筛选」 |
| `searchContent(key,quick,pg)` | 三参版传页码 | **只调两参版**（`:969/1081`） | 三参重写多为半成品，读不到 pg 就返空 |
| `playerContent(flag,id,vipFlags)` | 空列表 | 订阅顶层 `flags`（`ApiConfig.vipParseFlags`） | 网盘/VIP 源缺它返回空 |

另外补上了 `playerContent` 返回值规范化（对齐 `normalizePlayerResult`）：
`url` 可能是 JSON 数组、可能带 `video://`（需嗅探）/`proxy://`（本地代理）前缀。

### 封面地址的 header 后缀（`vod_pic`）

TVBox 的爬虫会把请求头直接粘在封面地址后面：

```
https://img3.doubanio.com/view/photo/s_ratio_poster/public/p2935109312.jpg
  @Referer=https://api.douban.com/
  @User-Agent=Mozilla/5.0 (Windows NT 10.0; Win64; x64) …Chrome/122.0.0.0 Safari/537.36
```

宿主必须把 `@Key=Value` 拆成真正的 HTTP 头（`CoverImage` 里的 `parseCoverSpec`）。
整串当 URL 去请求，豆瓣图床会返回 **418**，表现为整墙封面全是占位图。
只识别 `Referer/User-Agent/Cookie/Origin/Accept` 五种标记，避免误伤 URL 里合法的 `@`。

## 与 MAUI 版的关系

不是「翻译代码」，而是**按原版踩过的坑重写**。已移植并在注释中保留原本因果的部分：

### 1. 订阅解析（`data/subscription/`）
- **三重解密通道**：明文直读 → 图片尾部隐写（PNG `IEND` / JPEG `FFD9` 之后的 base64）
  → 饭太硬官方解密接口（`jiemi.php?url=`）
- **盐前缀形态**：隐写配置前可能粘着盐，且盐长不是 4 的倍数时按 4 字节对齐永远试不到，
  所以另用 JSON 的 base64 开头标志（`eyJ` = `{"`）定位
- **多仓递归**：顶层只有 `urls` 时先选线再取真配置
- **UA 必须是 `okhttp/4.x`**：否则防直连源 302 到 HTML 导航页
- **本地导入订阅**：源配置页「从本地导入订阅」走系统文件选择器（SAF），校验后按内容哈希复制到
  `files/subscriptions/local-<hash>.json`，地址记作 `file://…`（同样支持 `#line=N` 与启动恢复）；
  `SubscriptionDecoder.fetchLocal()` 从本地文件解码，兼容 UTF-16 BOM，不走需要 URL 的 `jiemi.php` 通道
- **本地猫源 / zip 智能识别**：同一个「从本地导入订阅 / 猫源」入口会先看 ZIP 内容：含 `index.js`
  的猫源包安全解压到 `files/node-runtime/local-bundles/<hash>`，地址记作 `catbundle://<hash>`，
  重启后由 `NodeCatRuntime` 直接读私有 bundle；普通 TVBox / 影视仓配置 zip 会自动抽出可解析的
  json / txt 配置，走普通本地订阅。解压有 zip-slip、总量 / 单文件上限与 `index.js.md5` 校验。

### 2. spider jar 运行时（`data/provider/SpiderJarRuntime.kt`）
原版 `DexSpiderRuntime` 51 KB 的核心约束逐条保留：
- 缓存校验不能只判存在（0 字节缓存会让 ART abort）→ 查 `PK` 头
- 剥伪装头（大量 spider 包伪装成 `.jpg`）
- dex 落盘后置只读（Android 10+ W^X 拒绝可写 dex）
- `DexClassLoader` 的 parent 必须是 App 自身 ClassLoader
- **三级锁**：站点级 → jar 级 → 实例级（多站点共用 jar 会写同一个 Init 静态单例）
- 调用顺序固定：`siteKey` → `initApi(SpiderApi)` → `init(Context, ext)`

### 2b. 加固包初始化（`data/provider/ProtectedJarDetector.kt`）
**这是让 107 个 csp_ 站点能用的关键**，参照 TVBox 原版 `ProtectedInitJar` 逐条移植：

- **加固包识别**：直接解析 dex 结构，判「存在 `com.github.catvod.spider.Init`」+
  「其方法调用了 `android.os.Process.killProcess`」+「白名单不含本应用包名」。
  全程纯字节解析，不执行任何 dex 代码。
- **专用初始化流程**（加固包必须走这条，普通 `Init.init(Context)` 不够）：
  1. 反射 `Init.get()` 拿单例
  2. 注入 Context —— **有个容易漏的细节**：Guard 系网盘源要弹对话框，
     jar 内部 `instanceof Activity` 判 UI 能力，所以优先绑 Activity；
     但字段声明类型若是 `android.app.Application`，绑 Activity 会抛
     `IllegalArgumentException`，必须按类型降级。
  3. 反射 `DexNative.getLoader(Context)` 拿 native 解密后的真实 `DexClassLoader`
  4. 把该 loader 写回 Init 实例的 DexClassLoader 字段
  5. 补调 `saveConfig()` / `replaceCloudDiskNames()` / `startGoProxy(Context)`
- **失败必须留痕**：loader 没绑上时下一阶段会 ART abort 且无 Java 异常可捕
  （MAUI 版 2026-09-19 真机闪退的根因），所以这里每步都记日志。

验证证据（真机 `files/` 目录）：运行后出现 `moyu/go_prepared_v3_so`、
`moyu/go_successful_v3_so`、`fishflight/active.stage`（内容 `fishcrypto_nreg_ok`）
—— 这些是加固包 **native 解密层与 Go 代理自己写出来的**，说明壳真的跑起来了。

### 2c. 本地代理服务器（`data/provider/LocalProxyServer.kt`）
对齐 TVBox `RemoteServer` 的 `/proxy` 语义：
- 爬虫返回 `http://127.0.0.1:<port>/proxy?do=xxx` 时由它承接
- 响应契约：`Object[]{ code:Int, mime:String, body:InputStream, headers:Map? }`
- 端口从 9978 起扫（让出 6677–6999 给 jar 自身服务）
- 只绑 `127.0.0.1`（本机爬虫回调，不需暴露局域网）

### 3. 播放（`ui/PlayerScreen.kt`）
- **双 UA 会导致 CDN 400**：header 里已有 UA 时不再补默认 UA
- **HLS 按内容判而非路径后缀**：`/proxy?do=m3u8&url=…` 后缀在 query 里
- **网页型地址先嗅探**（`PlayUrlSniffer`）：实测 `.../share/xxx` 返回 `text/html`，
  直接交给 ExoPlayer 就是 `ERROR_CODE_PARSING_CONTAINER_UNSUPPORTED`
- **坏线路自动跳下一条**：换线时按同名剧集下标找对应集
- **点全屏不重新起播**：详情页把已经解析好、正在播的 ExoPlayer 直接交接给全屏页
  （`PlayerHandoff`），不重跑 `playerContent`、不重建播放器、不重新缓冲；
  只有外挂字幕 / 软解这类改了解码链的情况才回退成重建 + seek 续播
- **详情页悬浮小窗**（`DetailScreen.kt` + `DetailMiniPlayer.kt`）：竖屏详情页的播放窗口是列表之上的常驻浮层，
  向上滑动浏览选集、窗口滚出超过一半时缩成右上角 16:9 小窗继续播放（不再随 LazyGrid 项被回收、
  跟着 release 断播）；滑回顶部自动放大回原位，点小窗回到顶部，把小窗拖走（位移 ≥ 72dp）则
  **停止并释放播放器（不是暂停）**。内嵌预览固定用 TextureView，保证圆角裁剪与浮层移动正常
- **横滑固定量程**：整屏宽度 = 1 分钟（`SeekFullWidthMs`），不随片长放大。
  按片长比例的写法在两小时的片子上划一下就是一两个小时，手指一抖就飞过头

## 复用的既有资产

| 资产 | 来源 | 说明 |
|---|---|---|
| Java 爬虫桩 10 个 | `CatClawVideo.Maui/Platforms/Android/` | `Spider`/`SpiderApi`/`SpiderDebug`/`App`/`AppManager`/`DexExporter` 等，已复制进 `app/src/main/java/com/` |
| `libxl_thunder_sdk.so`、`libxl_stat.so` | 同上 | 迅雷 P2P |
| `libp2p.so` | 同上 | 荐片 P2P |
| `thunder.jar` | `CatClawVideo.Maui/Jars/` | 迅雷 Java 层 |
| 启动图标 | `CatClawVideo.Maui/Platforms/Android/Resources/` | 5 个密度 |

## 砍掉的桌面专用部分

`armlayer` / `QEMU guest` / `JavaBridge`（桌面 Java 桥）/ Windows mpv 播放器 / WinUI 页面 ——
约 2.9 万行代码在安卓端完全不需要，本模块零依赖。

## 工程结构

```
CatClawVideo.Android/
├── app/src/main/java/com/catclaw/video/
│   ├── MainActivity.kt            # 入口 + 命令行自检钩子
│   ├── CatClawApp.kt              # Application + TVBox 兼容层注入
│   ├── SelfTest.kt                # 6 步链路自检（--es selftest <url>）
│   ├── app/AppContainer.kt        # 应用级状态容器（订阅恢复/站点选择/缓存）
│   ├── data/
│   │   ├── model/VodModels.kt     # 站点/分类/条目/线路/剧集/播放请求
│   │   ├── db/VideoDatabase.kt    # SQLite：订阅/历史/收藏（带索引与版本迁移）
│   │   ├── net/Http.kt            # OkHttp 客户端（TVBox UA + DoH）
│   │   ├── net/DohDns.kt          # DoH 解析器（只给取配置的请求用）
│   │   ├── subscription/          # 三重解密 + TVBox/影视仓配置解析
│   │   └── provider/              # MacCMS/MacCMS-XML/Spider 运行时/协议解析/嗅探
│   └── ui/
│       ├── theme/                 # 设计令牌（Color/Type/Shape/Dimens）+ 亮暗主题
│       ├── components/            # 组件库（按钮/芯片/卡片/输入/顶栏/底栏/弹层/状态）
│       ├── CatClawNavHost.kt      # 根导航 + 主图（三标签）
│       └── *Screen.kt             # 首页/搜索/详情/播放/我的/源配置
└── app/src/main/java/com/            # 复用的 Java 爬虫桩
```

## UI 设计规范

设计语言是「影院暗色优先」，所有取值集中在 `ui/theme/`，页面里不写死颜色与字号。

| 维度 | 规范 |
|---|---|
| 配色 | 背景 `#0B0D20` / 面板 `#14172B` / 悬浮 `#1D2138`；品牌蓝 `#4A9EFF`；评分暖金、收藏玫红只做点缀。亮色主题为冷灰白底 + 深蓝品牌色 |
| 字体 | 系统字族（换字体只改 `Type.kt` 的 `BrandFontFamily`）；display 28 / headline 22 / title 18·16·14 / body 15·14·13 / label 14·12·11 |
| 间距 | 只用 4 的倍数：4 / 8 / 12 / 16 / 24 / 32；页面左右统一 16 |
| 圆角 | 芯片胶囊；按钮/卡片 14；弹层 20；输入框 14 |
| 动效 | 按压 120ms、状态切换 220ms、入场 360ms；按压缩放到 0.97 |
| 断点 | Compact <600dp（3 列）/ Medium <900dp（5 列）/ Expanded（7 列）；表单类页面最大宽度 760dp |

**页面结构**：底部三标签（首页 / 搜索 / 我的）+ 全屏路由（详情 / 播放 / 源配置）。
首页 = 品牌与片源切换 + 继续观看 + 分类芯片 + 海报墙；详情 = 信息卡 + 线路 + 剧集网格；
播放 = 视频 + 渐变顶栏 + 选集弹层；我的 = 继续观看/收藏双标签；源配置 = 订阅表单 + 站点列表。

**组件与状态**：`components/` 下的按钮（主/次/幽灵/危险，含 loading 与禁用）、
选择芯片、分段标签、海报卡、继续观看卡、输入框、顶栏、底栏、底部弹层、
确认弹窗、骨架屏、空态、错误态、Snackbar。空态/加载态/错误态在六个页面都有独立实现，
不存在「白屏 + 一句话」。

### 直播页改版（ON AIR 直播台 · 手机 / 电视自适应）

`ui/LiveScreen.kt` 的直播页 UI 重做成「直播舞台 + 频道卡 / 三栏演播台」，播放页、
M3U/TVBox 解析、回看地址模板、EPG（`EpgApi` 按需加载）与「多线路合并」逻辑保持原样：

- **手机竖屏**：`LIVE CHANNELS` 眉标 + 统计 + 右侧「直播源 · N」配置按钮（只显示当前源 / 源数量，
  点开弹窗再选；不再放「直播」大标题与加号，也不再把多个源铺成胶囊）；16:10 频道 ident 舞台
  （频道主色渐变 + 大字 ghost + 扫光，正在播出 / 进度 / 接下来 / 收藏 / 点舞台或按钮起播）；
  搜索 + 只看收藏；带计数的分组胶囊；双列频道卡（竖屏平板 3 列 / 大平板 4 列）；底部导航沿用。
- **电视 / 宽横屏**：左频道栏（约 27%，220–320dp）+ 中 16:9 舞台 + 右「今日节目单」
  （约 20%，172–280dp，最近 2 档 + 正在播 + 后续 4 档）；超宽屏内容最大 1400dp 居中；
  点右侧节目单打开 7 天弹层、往期可回看；直播源按钮打开管理。
- **布局判定**（`ui/LiveVisuals.kt` 的 `liveLayoutMode(widthDp, heightDp, landscape)`，有单测）：
  竖屏一律单列滚动；横屏且 **宽 ≥ 780dp、高 ≥ 320dp** 才上三栏；更窄的 16:9 老手机横屏 /
  极窄盒子回退单列滚动，避免三栏中栏只剩 ~190dp 把舞台压爆。判断只看实际可用空间，
  不看「手机/电视」标签；旋转由 manifest `configChanges` 保留状态，`LocalConfiguration`
  变化时自动切布局。
- **小尺寸兜底**：舞台高度由可用宽度算（手机 16:10 / 电视 16:9），并在
  `maxHeight < 208dp` / `< 190dp` 时切紧凑 / 极小两档（台标 54→40→34dp、字号逐档回收）；
  固定高度的舞台内字体缩放上限 1.3×，其余区域跟随系统字号。
- **遥控 / 焦点**：可点元素统一 `focusRing`；电视端进入直播页、切源、关弹层后焦点落回当前
  频道行（`FocusRequester` + `LazyListState.scrollToItem`）；节目单弹层焦点落在「今天」日期胶囊，
  直播源弹层焦点落在第一行；方向键 / 确定键沿 Compose 焦点树走，不依赖触摸。
- **弹层**：节目单与直播源管理为自管 `Dialog`：手机竖屏底部抽屉（宽上限 680dp）、
  电视 / 宽横屏居中卡片（EPG 590dp、源 560dp）；`WindowInsets.safeDrawing + imePadding`，
  不被导航栏 / 输入法压住；7 天日期条、LIVE 高亮 + 进度、回看 / 已播 / 预告；
  非回看频道不显示回看按钮（旧版回看只对 catchupSource 非空的频道生效）。
- **空 / 加载 / 错误 / 无频道**：首次使用是完整空态（可直接粘贴地址添加）；加载用舞台骨架 /
  电视居中 loading；错误可重试 + 直播源管理；源没有频道时给出管理入口；删空所有源回到空态。
- **频道徽标**：不再把 M3U 的台标 URL 铺满预览区（旧版「巨大且糊」的根源）；统一用文字徽标
  （CCTV-1 / 湖南 / 黑龙江… 按频道名拆分 + 稳定主题色），清晰、不依赖外链图片。
- **文件**：`ui/LiveVisuals.kt`（纯逻辑，可单测）、`ui/LiveComponents.kt`（舞台 / 徽标 / 频道卡 /
  频道行 / 搜索 / 分组 / 空态）、`ui/LiveLayouts.kt`（手机 / 电视两套布局）、`ui/LiveSheets.kt`
  （节目单 / 直播源配置弹窗 / 空态）、`LiveScreen.kt`（状态与交互编排）、`ui/LiveSession.kt`
  （直播列表会话 / 源持久化 / 返回恢复，可单测）。
- **真机反馈修正（2026-12-17）**：
  - 手机与电视头部都去掉「直播」大标题和右上角 `+`；手机只留 `LIVE CHANNELS` + 统计 + 右侧
    「直播源」配置按钮（显示当前源 host，合并时显示「全部源 · N」）。**多源不再平铺胶囊**——
    点按钮弹出 `LiveSourceDialog`（标题改为「直播源配置」），可单选某个源、选「全部源（合并）」、
    删除或新增源；选完即关闭弹窗并切换。
  - 选中源与合并模式落 `Prefs.liveActiveUrl / liveMergeAll`：重启也恢复上次的源（不会回到第一个）；
    `ConfigBackup` 同步导出 / 恢复。没有该偏好的老用户仍回退第一个源。
  - 新增直播列表会话 `LiveSessionState`（由 `AppContainer.liveSession` 持有）：进直播播放页 / 切 Tab
    时把频道列表、源、合并模式、分组、搜索、只看收藏、选中频道、EPG、手机网格滚动位置收进会话；
    返回时直接恢复，`liveRequestKey` 命中缓存就**不再重拉 M3U / 不再出现加载骨架**，滚动位置也回到
    离开时；EPG 同样缓存，避免返回时闪「暂无节目单」。首次进入、外部改了来源（如导入备份）、
    手动重试才会重新加载；源列表本身仍走正常加载流程。
  - 相关：`LivePhoneHeader` 改签名；删除 `PhoneSourceStrip` / `LiveSourceChip`；TV 头部与
    `TvSourceButton` 同步去掉标题 / 加号并补「N 个源 · 点按配置」；`LivePhoneContent` 用
    `snapshotFlow` 上报滚动位置；新增 `LiveSessionTest` 10 项（源持久化 / 合并 / 返回缓存 /
    外部改源重置 / 请求键 / 源摘要 / 滚动位置）。
- **验证**：`./gradlew :app:testDebugUnitTest` 当前 80 用例全绿（其中直播列表页：`LiveVisualsTest` 16 项——
  布局形态 / 列宽 / 徽标 / EPG 窗口 / 日期条；`LiveSessionTest` 10 项——源持久化 / 返回缓存 / 滚动恢复；
  `LivePreviewTest` 7 项——预览交接判定 / 初始线路）；`./gradlew :app:assembleDebug` 通过。
  本机没有硬件加速模拟器，未做真机截图；Android Studio 打开
  `app/src/main/java/com/catclaw/video/ui/LivePreviews.kt` 可预览 7 个尺寸
  （手机 390×844 / 320×640 / 390×1300，电视 960×540 / 800×480 / 1280×720，横屏手机 853×394）。
- **设计原型**：`../prototype/live-redesign/index.html`（HTML 可交互 demo，含播放 / 节目单 /
  直播源 / 空态 / 键盘等演示，`selftest.py` 自动点测；仅作设计参照，不参与安卓构建）。
- **播放页**：直播的**播放页**单独设计一套 UI，不复用点播播放页；HTML demo 见
  `../prototype/live-player-redesign/`（194 项自动点测）；Android 落地见下一节。

### 直播列表舞台静音预览（2026-12-17 新增）

手机竖屏舞台与电视 / 横屏中栏舞台（共用 `LiveStage`）现在会对**当前选中频道**自动起一个**静音预览**，
不用进播放页就能看到正在播的直播内容；没有出画面前仍保持原来的频道 ident。点舞台 /「观看直播」
进入播放页时**复用同一个 ExoPlayer**，不重建播放器、不重新 prepare。

- **自动静音预览**：`AppContainer.livePreview`（`ui/LivePreview.kt` 的 `LivePreviewController`）为当前选中
  频道起一个独立 ExoPlayer：`volume = 0f`、`handleAudioFocus = false`（静音预览不抢其他 App 的音频焦点），
  `playWhenReady = true`。手机 / 电视 / 横屏共用 `LiveStage` 里的 `LivePreviewVideo` 视频层（强制
  TextureView，`useController = false`，不抢遥控器焦点 / 触摸，圆角由 PlayerView outline 裁剪）。切换选中
  频道会换预览；切 Tab / 离开列表 / 退到后台会暂停或释放，不残留后台播放。`AppContainer.livePreview`
  由 NavHost 之上的容器持有，做到列表 → 播放页的交接。
- **没有首帧前还是现在这个样子**：`ready` 来自 `Player.Listener.onRenderedFirstFrame()`；为 false 时，
  原 ident 背景、ghost 大字、台标 + 频道名 + 台号继续完整盖在视频层上；第一帧渲染后才隐藏 ident 与中部
  台标，露出实时画面，顶栏补频道名 + `静音预览` 角标（底栏「正在播出 / 进度 / 接下来」保留，顶部加一层
  压暗保证可读）。预览加载失败（`onPlayerError`）会回到 ident，不显示错误浮层；无预览 / @Preview 时仍是
  原 ident。`LiveStagePreview(player, ready)` 控制切换。
- **点进去直接开始播放，不重建播放器**：舞台点击 /「观看直播」→ `LiveScreen.playChannel()` 先
  `LivePreviewController.prepareHandoff(channel.url)`，`LivePlayerScreen` 首次组合时
  `takeForPlayer(url)` **接管同一个 ExoPlayer 实例**：移除预览监听、`volume = 1f`、恢复音频焦点、
  `playWhenReady = true`，只换 PlayerView 表面，**不重新 build / prepare**。只有同 URL 且预览未失败
  才交接；预览失败 / 回看 / 没有预览仍走原来的新建播放器 + prepare 路径。为配合交接：
  `LivePlayerScreen` 的 `LaunchedEffect` 不再清 `liveVideoSize`（改由 `DisposableEffect` 从 player 读，
  否则会把已交接播放器的分辨率清掉）；同名多线路频道初始线路改为跟随列表选中的 URL
  （`liveInitialSourceIndex`），确保舞台预览的源与播放页初始源一致；接管时还补查一次 `player.playerError`
  以覆盖「错误恰好发生在交接窗口」的情况。
- **范围与已知限制**：预览只服务直播列表舞台，点播 `PlayerScreen.kt` 未动。从播放页返回列表后列表状态
  照旧走 `LiveSessionState`（不重拉 M3U、不刷新），但舞台静音预览会重新起一个播放器（未做播放器反向
  回收）。在列表页退到后台会暂停预览、回前台恢复；从播放页返回后列表会话仍在。ExoPlayer 复用 / 静音转
  有声 / 首帧显示无法用 JVM 单测覆盖，**需真机走查**（清单见播放页章节末尾）。
- **文件**：新增 `ui/LivePreview.kt`（`LivePreviewController` / `buildLiveExoPlayer` /
  `LivePreviewVideo` / `LiveStagePreview` / `livePreviewHandoffEligible`）；改 `LiveScreen.kt`
  （起预览 / 交接 / dispose / ON_STOP 暂停恢复）、`LiveLayouts.kt`（`stagePreview` 透传）、
  `LiveComponents.kt`（`LiveStage` 视频层 / 首帧前后叠层 / 静音预览角标 / 通用点击层）、
  `LivePlayerScreen.kt`（接管播放器 / 初始线路 / 视频尺寸初始化）、`AppContainer.kt`（`livePreview`）；
  新增 `LivePreviewTest` 7 项（交接 gate：同源 / 异源 / 失败 / 错误 / 空 URL；初始线路跟随选中线路与回退）。
- **验证**：`./gradlew :app:testDebugUnitTest` **80 / 80 通过**（新增 `LivePreviewTest` 7 项）；
  `:app:compileDebugKotlin`、`:app:compileReleaseKotlin`、`:app:assembleDebug` 通过。**未实机走查**。

### 直播播放页改版（LIVE PLAYER · 已落地，独立于点播）

直播播放页从 `LiveScreen.kt` 拆出到 **`LivePlayerScreen.kt`**，不复用点播 `PlayerScreen.kt` 的控制层：
`PlayerView.useController = false`，控制层全部由 Compose 自绘；ExoPlayer 实例、HLS 直连、
同名多线路合并、EPG / 回看地址、超时换源、数字键与 CH+/CH−、切后台暂停均沿用原逻辑。
设计依据是已验收的 `../prototype/live-player-redesign/`（194 项 HTML 自测 / 26 张截图）。

- **手机竖屏 · 直播控制台**（不再一进播放页就强制横屏）：
  顶部 16:9 实时画面（返回 / 状态 pill / 全屏；底部暂停、线路、分辨率、频道水印；
  **视频控制层 4 秒自动收起，单击画面唤出 / 收起，双击画面暂停 / 继续**（暂停浮层不再吃单击）；
  直播没有可拖动进度、没有快进快退 / 上下集），下方可滚动控制台：`ON AIR · 分组 · CH 号` + 大标题 +
  收藏星；「正在播出 / 回看中」节目卡（**只读**进度条 + 起止 + 已播 % / 剩余分钟 / 接下来）；
  换台 / 节目单 / 线路 / 设置四格操作；同组频道横滑卡；今日节目单「接下来」3 行；信号 / 分辨率 /
  网速 / 直播源信息与「直播不支持拖动」脚注。直播态与回看态均有独立视觉。
  竖屏的视频控制层与横屏统一自动收起（4s；暂停 / 缓冲 / 错误 / 面板 / 数字输入时不收），
  下方直播控制台保持常驻。点右上角全屏 → `SENSOR_LANDSCAPE` 进全屏横屏；返回先退全屏回竖屏；
  离开播放页恢复系统方向。
- **电视 / 手机全屏横屏 · 直播叠加**：全屏画面 + 顶部频道信息（台标、频道名、状态 pill、CH / 分组 /
  线路、时钟 / 日期、分辨率、网速、收藏、设置）；左右「上一台 / 下一台」；底部正在播出 / 接下来 +
  只读进度 + 4 个主操作（频道列表、节目单、线路、暂停）；换台 HUD（1.7s）、数字键输入卡（2.5s 生效）、
  暂停 / 缓冲 / 错误浮层；控制栏约 4s 自动收起（竖屏视频控制层同样收起；暂停、缓冲、错误、面板打开、
  数字输入时不收），点画面 / 任意键重新唤出，**双击画面暂停 / 继续**。收起后只留视频画面，
  **不再显示常驻右下角频道水印**（真机反馈：收起后到底还挂着内容，要求一起隐藏）；频道徽标 / 频道名
  仍在控制层展开时的底栏里。
  手机横屏用同一套叠加并收紧尺寸（约 20:9）。
- **回看**：节目单往期行点「回看」→ 同页进入「回看中」（pill 变「回看」、隐藏进度条、显示
  「今天/昨天 HH:mm — HH:mm」+「回看节目 · 已播完」+「回到直播 →」）；切台 / 切线路 / 回直播
  都会清空回看态（错误态「重试」保留当前回看地址重试）；节目单里点正在播出的一行 = 回到直播；`回看` 只在当前线路
  `catchupSource` 非空且节目已播完时出现，回看地址仍由 `buildReplayUrl` 生成。
- **面板（频道 / 节目单 / 播放设置）**：一套内容两种形态 —— 手机竖屏底部 sheet、电视 / 手机横屏右侧抽屉
  （466dp；宽度不足用 420dp）。顶部 **三个可聚焦 tab**，遥控器 `Enter` 呼出频道列表后可切到节目单 /
  设置；频道含搜索、分组胶囊、当前 `ON AIR`、收藏星；节目单 7 天日期条 + 正在播出进度 + 回看 / 已播 /
  预告 + 加载 / 空 / 重新加载；设置含线路单选、显示时钟 / 网速 / 分辨率、缓冲超时 5–30s 循环，
  以及「暂停 / 继续直播」「收藏当前频道」「回到直播」—— 纯方向键 + 确定键即可完成所有关键动作。
  面板内 `INFO / GUIDE` 可直接切到节目单、`MENU` 切到播放设置（不抢搜索框的文字输入）。
  面板打开时 `TvKeyRouter` 让出按键给 Compose 焦点（进入即聚焦当前频道行 / 正在播出节目 / 第一条线路），
  返回逐层：关面板 → （手机全屏）退全屏 → 离开播放页；错误态也让出焦点给「重试 / 切换线路 / 上一个频道」。
- **键位**（横屏 / 电视；竖屏触摸：单击控制层、双击暂停）：`↑↓` 换台（沿用分组内 + 上下反转 / 跨组偏好）、
  `←→` 切线、`Enter` 频道列表（暂停时为继续）、`INFO / GUIDE / E` 节目单、`MENU / M / S` 设置、
  `媒体播放键 / 空格` 暂停继续、`F` 收藏、`0–9` 数字直达（2.5s）、`CH+ / CH− / PageUp / PageDown` 换台。
- **异常与容错**：缓冲浮层显示线路与真实超时秒数；超时先切同频道线路，线路用完再换台
  （`sourceTries` 保留在重建播放器之后仍生效）；错误浮层给出错误码 + 重试 / 切换线路 / 上一个频道；
  单线路频道切线提示「只有 1 条线路」；抢救性重试会重建 ExoPlayer。`ON_STOP` 暂停并显示「已暂停」。
- **偏好**：收藏、线路、时钟 / 网速 / 分辨率、超时秒数都与全局「设置 → 直播」共用 `Prefs`；
  新的直播播放页**默认开启**时钟 / 网速 / 分辨率（`live.showTime / showSpeed / showResolution` 默认值
  由 false 改为 true；显式保存过 false 的用户保持关闭）。
- **文件**：`ui/LivePlayerModels.kt`（纯逻辑 + UI 状态 / 回调，可单测）、`ui/LivePlayerUi.kt`（竖屏控制台 +
  横屏叠加 + 状态浮层 / HUD / 只读进度）、`ui/LivePlayerPanels.kt`（三 tab 面板）、
  `ui/LivePlayerScreen.kt`（ExoPlayer / EPG / 回看 / 方向 / 焦点 / 键位编排；从 `LiveScreen.kt` 迁出）、
  `ui/LivePreview.kt`（列表静音预览控制器 / 播放器交接）、
  `ui/LivePlayerPreviews.kt`（**16 个 @Preview**：竖屏 5 态、TV 9 态、手机横屏 2 态）、
  `ui/LivePlayerVisualsTest.kt`（19 项单测）。`LiveScreen.kt` 里旧版播放页、旧 `EpgDialog` /
  `LiveChannelListDialog` / 旧时钟网速工具已删除；点播 `PlayerScreen.kt` 未改动。
- **与 HTML 原型的差异**（有意为之）：真实 ExoPlayer 画面 / 真实 EPG / 真实线路与码率替代演示数据与
  自绘场景；不保留「模拟缓冲 / 模拟播放失败」按钮；频道 / 节目单 / 设置统一成一个三 tab 面板
  （频道抽屉放右侧，便于 tab 间不换边）；设置里多了播放控制；数字键沿用旧版 2.5s（原型演示为 1.3s）；
  暂停 / 收藏 / 回看等需要真实播放器状态，不做本地假状态；手机竖屏采用沉浸式，不画假状态栏；
  **竖屏点画面改为唤出 / 收起控制层、双击暂停（原型为点画面暂停）；列表舞台增加静音预览与进入播放页
  复用播放器（原型无）；收起后不再保留右下角常驻频道水印（原型 `tv-idle` 有）**。
- **验证**：`./gradlew :app:testDebugUnitTest` **80 / 80 通过**（`LivePlayerVisualsTest` 19 项：
  多线路合并、节目卡（直播 / 边界 / 加载 / 空 / 回看）、只读进度文案、后续节目、线路 / 频道号、
  分辨率 / 网速、状态 pill 优先级、超时循环、面板标题、状态派生；`LivePreviewTest` 7 项：
  预览交接判定 / 同名线路初始线路）；`:app:compileDebugKotlin`、
  `:app:compileReleaseKotlin`、`:app:assembleDebug` 通过。debug APK：
  `app/build/outputs/apk/debug/app-debug.apk`。
- **未实机验证**：本机仍没有可用的硬件加速模拟器 / 真机，以上只有编译 + JVM 单测 + 静态走查 +
  @Preview（未渲染截图）。建议真机重点走查：竖屏进入是否保持竖屏、点全屏 / 返回 / 退全屏后的方向与
  沉浸恢复；电视纯遥控器在三个 tab / 频道行 / EPG 行 / 设置行间的焦点与滚动；回看 → 回到直播；
  双线路超时换线 → 用完换台；错误态焦点；收藏与三项叠加开关重启后保留；切后台再回前台显示已暂停；
  **竖屏视频控制层 4s 自动收起 / 单击唤出 / 双击暂停、收起后无任何常驻水印、暂停浮层双击或按钮继续；列表舞台静音预览首帧
  前后切换、切换频道预览、进入播放页是否复用同一 ExoPlayer（应直接出声、无重新 loading / 重建，
  且初始线路为列表所选同名线路）、预览失败回退 ident、回看不交接、返回列表后预览重新建立；**
  刘海 / 手势条 / 800×480 与 1080p 电视字号。

## 构建

```powershell
cd CatClawVideo.Android
./gradlew :app:assembleDebug          # 两个 ABI 的调试包都产出
./gradlew :app:assembleRelease        # 两个 ABI 的发布包都产出
./gradlew :app:assembleArm64Release   # 只打 64 位（arm64-v8a）
./gradlew :app:assembleArm32Release   # 只打 32 位（armeabi-v7a）
./gradlew :app:testArm64DebugUnitTest # 纯 JVM 单测
# 或直接用已解压的 gradle（本机 ~/.gradle 里已有 9.8.0）
```

要求：JDK 21、Android SDK（`compileSdk = 37` + `compileSdkMinor = 2`）、
Gradle 9.8、AGP 9.4.1。

Release 输出：`app/build/outputs/apk/arm64/release/app-arm64-release.apk`（64 位）与
`app/build/outputs/apk/arm32/release/app-arm32-release.apk`（32 位）。

> **注意**：`compileSdkMinor` 不能省。本机 SDK 平台目录是 `android-37.0` / `android-37.2`
> 这种带小版本的形式，只写 `compileSdk = 37` 会让 AGP 去找不存在的 `android-37` 并报
> `javax.xml.bind.UnmarshalException`。

## 自检

```powershell
adb shell am start -n com.catclaw.video.debug/com.catclaw.video.MainActivity \
  --es selftest "https://cj.lziapi.com/api.php/provide/vod/"
adb logcat -s CatClawSelfTest
```

输出六步结果：订阅拉取 → 配置解析 → 分类 → 列表 → 详情 → 播放地址。

## 已有功能

| 模块 | 状态 | 说明 |
|---|---|---|
| 订阅解析 | ✅ | TVBox / 影视仓 / 猫爪源，含多仓递归与三重解密 |
| 多仓选线 | ✅ | 探测到 `urls` 先让用户选线，选中结果以 `#line=N` 持久化 |
| 订阅管理 | ✅ | 源配置页列出历史订阅，可切换/移除（当前项标记）；支持从本地文件导入订阅 / 猫源 zip 并智能识别 |
| MacCMS 片源 | ✅ | JSON + XML 双协议 |
| spider jar | ✅ | 含 FishGuard 加固包初始化 |
| 首页海报墙 | ✅ | 分类切换 + 分页滚动加载 |
| 分类筛选器 | ✅ | 顶栏漏斗入口 + 分组芯片弹层，按分类记忆筛选条件 |
| 搜索 | ✅ | 跨源聚合，标题精确优先，边搜边出结果 |
| 详情 | ✅ | 线路切换 + 剧集网格 + 收藏 + 续播定位 |
| 演职员 / 演员资料 | ✅ | 源 `vod_actor` / `vod_director` / `vod_writer` 优先；缺失时豆瓣公开接口补真实演员头像、角色与导演；点击演员弹出影人资料和代表作品 |
| 选集分页 | ✅ | 详情页每页 20 集，页码 + 上一页 / 下一页，不再一次性平铺全部剧集 |
| 遥控器 / D-pad | ✅ | 播放器控制条、进度条、演职员横向列表、选集网格、演员资料弹窗和底部弹层均可聚焦；选集上下自动滚动，弹层打开即聚焦首个可操作项并支持返回关闭 |
| 播放 | ✅ | Media3 ExoPlayer，header 透传 / HLS / 自动换线 / 选集弹层 |
| 继续观看 / 收藏 | ✅ | 进度条 + 一键续播 |
| 弹幕 | ✅ | 订阅 `danmaku` 模板 → XML/弹弹play JSON，按帧渲染 |

## 测试

纯 JVM 单元测试（`./gradlew :app:testArm64DebugUnitTest`），**151 个用例全绿**（节选）：

```
ParserTest > 31 tests, 31 passed
LiveVisualsTest > 16 tests, 16 passed（直播页布局形态 / 列宽 / 徽标 / EPG 窗口 / 日期条）
LiveSessionTest > 10 tests, 10 passed（选中源持久化 / 合并 / 返回缓存 / 外部改源 / 滚动恢复）
LivePreviewTest > 7 tests, 7 passed（列表预览交接 gate / 同名多线路初始线路）
LivePlayerVisualsTest > 19 tests, 19 passed（新版直播播放页：节目卡 / 回看 / 线路 / 叠加 / 状态）
LocalCatBundleTest > 8 tests, 8 passed（本地猫源 zip 解压 / MD5 校验 / 路径穿越 / TVBox zip 配置识别 / 流式导入与低内存限制）
```

覆盖的回归点包括：三重解密（含盐前缀非 4 倍数形态）、多仓展开、裸 MacCMS 自动识别、
相对 jar 路径解析、filters 反推分类（含混合形态）、`vod_score` 字符串容错、
`header` 双重编码、`video://` 嗅探标记、弹幕乱序排序、裸 `&` 修复。

后半段用例是**真实抓包夹具**：`cj.lziapi.com` 的实际响应、`csp_FishCloud` 的
`{"class":[],"filters":{...}}`、`csp_PianDan` 的 `msearch:` 占位符、
`csp_Wogg` 的空列表响应 —— 都是从真机 logcat 抄下来的原始形态。

**这些测试抓出了 4 个真实 bug**：
1. 隐写提取用了 `android.util.Base64` —— 纯逻辑不该依赖 Android 运行时，改 `java.util.Base64`
2. 弹幕 XML 解析恒返回 0 条 —— `XmlPullParser` 是 Android API，单测环境被 stub
   （`Method newInstance not mocked`），改 DOM 解析
3. `filters` 全为空数组时分类推导漏判 —— 实测 FishCloud 返回 `{"1":[],"2":[]}` 形态
4. **混合形态丢分类** —— `{"1":[...],"26":[]}` 里 `26` 会静默丢失。原因是先判
   「能解析出筛选器的分类非空就返回」，跳过了对空数组键的处理。
   第 3、4 点是同一个测试先失败两次才收敛到正确实现。

第 2 点同样影响 `MacCmsXml`（也用了 XmlPullParser），已一并改为 DOM。


按约定，第一版只做点播主链路。以下留待后续：

- 直播（`Live` 模块：EPG、时移回看）
- WebDAV 网络媒体库
- 下载 / BT（迅雷 .so 已在包里，引擎封装未接）
- 投屏（DLNA）/ 串流（`CatClawVideo.Stream`）/ 遥控
- JS 脚本爬虫（drpy2 / Jint 等价物）
- 磁力播放
- 弹幕**搜索 UI**（现在是按订阅模板自动拉，不能手动换源/搜索）

## 已知问题

1. **扫描 30/111 站后被系统杀进程**：全量扫描耗时太长，Android 会回收后台进程。
   分数批跑可绕过（改 `sites.take(n)` 分段）。
2. **`PlayUrlSniffer` 是静态正则嗅探**，不执行页面 JS；对动态渲染的播放页无效
   （原版有 WebView 嗅探链，本版未移植）。
3. **应用内更新未移植**（MAUI 版有 GitHub release 检查 + APK 安装引导）。
4. **弹幕对部分订阅无效**：若订阅的 `danmaku` 指向 TVBox 内置服务
   （如 `127.0.0.1:5266/danmu/webhtv`），本机没有该服务，弹幕会为空。
   需要用户自配弹弹play 兼容服务。
