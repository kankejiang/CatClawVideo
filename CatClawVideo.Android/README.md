# 猫爪影视 · Kotlin/Compose 安卓版（CatClawVideo.Android）

> 从 MAUI 版（`CatClawVideo.Maui`）移植而来的原生安卓实现。目标是把点播主链路
> 用 Kotlin + Jetpack Compose 重写，砍掉桌面专用包袱，复用既有 Java 爬虫桩与原生库。

## 当前状态

**主链路已在真机（Xiaomi M2011K2C / Android 14 / arm64-v8a）上跑通：**

```
订阅解析 → 站点/分类 → 海报墙 → 详情（线路+剧集）→ 播放（含自动换线）
```

实测记录（真机 logcat + 截图）：

| 环节 | 结果 |
|---|---|
| 裸 MacCMS 地址当订阅 | ✅ 自动识别成单站点（原版此处返回空表） |
| 子系统分类 | ✅ 40 个分类 |
| 列表 | ✅ 按分类拉取，封面正常加载 |
| 详情 | ✅ 2 条线路，剧集解析正确 |
| 播放 | ✅ 出画面、有声、进度推进（00:08 / 1:36:59） |
| 自动换线 | ✅ 坏线路（返回网页）自动跳到可用线路 |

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

### 3. 播放（`ui/PlayerScreen.kt`）
- **双 UA 会导致 CDN 400**：header 里已有 UA 时不再补默认 UA
- **HLS 按内容判而非路径后缀**：`/proxy?do=m3u8&url=…` 后缀在 query 里
- **网页型地址先嗅探**（`PlayUrlSniffer`）：实测 `.../share/xxx` 返回 `text/html`，
  直接交给 ExoPlayer 就是 `ERROR_CODE_PARSING_CONTAINER_UNSUPPORTED`
- **坏线路自动跳下一条**：换线时按同名剧集下标找对应集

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
│   └── ui/                        # Compose 页面（首页/搜索/详情/播放/源配置）
└── app/src/main/java/com/            # 复用的 Java 爬虫桩
```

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

## 尚未移植

按约定，第一版只做点播主链路。以下留待后续：

- 直播（`Live` 模块：EPG、时移回看）
- WebDAV 网络媒体库
- 下载 / BT（迅雷 .so 已在包里，引擎封装未接）
- 投屏（DLNA）/ 串流（`CatClawVideo.Stream`）/ 遥控
- 弹幕（站点 `danmaku` 字段 + 弹弹play）
- JS 脚本爬虫（drpy2 / Jint 等价物）
- 搜索历史、收藏页、播放历史页的 UI（数据层已就绪）
- 磁力播放

## 已知问题

1. **`triedSourceIndexes` 在换线后不会重置**：同一部片重试时可能误判「都试过了」。
2. **首页只有单页**：列表未接分页滚动加载。
3. **`PlayUrlSniffer` 是静态正则嗅探**，不执行页面 JS；对动态渲染的播放页无效
   （原版有 WebView 嗅探链，本版未移植）。
4. **无剧集级进度记忆 UI**：`play_history` 已写入，但没有「继续观看」入口。
5. **首页标题与站点名重复占两行**，小屏上略显拥挤。
