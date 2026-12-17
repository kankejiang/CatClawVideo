# 猫爪影视 · Kotlin/Compose 安卓版（CatClawVideo.Android）

> 从 MAUI 版（`CatClawVideo.Maui`）移植而来的原生安卓实现。目标是把点播主链路
> 用 Kotlin + Jetpack Compose 重写，砍掉桌面专用包袱，复用既有 Java 爬虫桩与原生库。

## 当前状态

**点播主链路已在真机（Xiaomi M2011K2C / Android 14 / arm64-v8a）上跑通：**

```
订阅解析 → 站点/分类 → 海报墙 → 详情（线路+剧集）→ 播放（含自动换线）
```

**系统兼容性**：`minSdk = 26`（Android 8.0 及以上，涵盖 Android 9 电视盒子），`targetSdk = 36`。
APK 是双 ABI 通用包（`arm64-v8a` + `armeabi-v7a`）——很多电视盒子芯片是 64 位、但系统跑的是
32 位，只打 `arm64-v8a` 会装不上（提示「安装包无效」）。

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

## 构建

```powershell
cd CatClawVideo.Android
./gradlew :app:assembleDebug
# 或直接用已解压的 gradle（本机 ~/.gradle 里已有 9.8.0）
```

要求：JDK 21、Android SDK（`compileSdk = 37` + `compileSdkMinor = 2`）、
Gradle 9.8、AGP 9.4.1。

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
| 订阅管理 | ✅ | 源配置页列出历史订阅，可切换/移除（当前项标记） |
| MacCMS 片源 | ✅ | JSON + XML 双协议 |
| spider jar | ✅ | 含 FishGuard 加固包初始化 |
| 首页海报墙 | ✅ | 分类切换 + 分页滚动加载 |
| 分类筛选器 | ✅ | 顶栏漏斗入口 + 分组芯片弹层，按分类记忆筛选条件 |
| 搜索 | ✅ | 跨源聚合，标题精确优先，边搜边出结果 |
| 详情 | ✅ | 线路切换 + 剧集网格 + 收藏 + 续播定位 |
| 播放 | ✅ | Media3 ExoPlayer，header 透传 / HLS / 自动换线 / 选集弹层 |
| 继续观看 / 收藏 | ✅ | 进度条 + 一键续播 |
| 弹幕 | ✅ | 订阅 `danmaku` 模板 → XML/弹弹play JSON，按帧渲染 |

## 测试

纯 JVM 单元测试（`./gradlew :app:testDebugUnitTest`），**27 个用例全绿**：

```
ParserTest > 22 tests, 22 passed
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
