# 站点推送（局域网扫码换源）

电视 / 盒子拿遥控器输入订阅地址很费劲。本功能对齐 TVBox「电视出码、手机扫码」的流程：

1. 在电视端打开 **源配置 → 手机扫码推送订阅**（或在 **设置 → 站点推送**）。
2. 手机与电视连接同一个 Wi-Fi，用相机或浏览器扫码，打开 `http://<电视局域网 IP>:<端口>/push?tab=source`。
3. 手机粘贴 TVBox / 影视仓的订阅地址（单仓、多仓、MacCMS 接口均可），可选填名称。
4. 多仓订阅会在网页列出线路，点选后由电视端用与本地输入相同的 `AppContainer.loadSubscription` 加载。
5. 加载成功后，电视端站点列表、首页分类和当前片源立即更新。

## 页面设计

网页与静态资源完全打进 APK（`app/src/main/assets/push/`），离线可用，不请求任何外部 CDN：

- `index.html`：站点推送 / 遥控推片 / 搜索片名 / 直播与接口四个标签。
- `push.css`：暖白极简风格 —— 单一暖橙强调色、平面表单卡片、细线分隔、固定顶栏四标签，去掉背景光效和装饰性大图，适配 320px 手机、平板和桌面。
- `push.js`：表单校验、加载/错误/多仓选线/成功状态、剪贴板粘贴降级提示、每 4 秒同步电视状态与当前播放。

设计预览图见仓库根目录的 [docs/mockups/site-push](../../docs/mockups/site-push/)。

## 新增接口

| 接口 | 用途 |
|---|---|
| `GET /push?tab=source` | 站点推送网页；`tab` 也支持 `video` / `search` / `config` |
| `POST /api/subscription` | 表单字段 `url`、可选 `name`、`line`（多仓线路下标，从 0 开始）。返回 JSON；多仓先返回 `code=choose_line` 和线路列表，选定后重新提交 |
| `GET /api/status` | 当前订阅名称、站点数、可用站点数、当前启用站点等状态（不返回订阅地址） |

原有 TVBox 兼容接口保持不变并继续可用：

- `GET /push/<URL 编码或 b64: 地址>`
- `POST /action`：`do=push|search|api|setting|liveApi|danmuApi|refresh`
- `GET/POST /api/push`、`GET/POST /api/search`、`GET /media`

## 扫码地址

二维码内容由 `PushWebRules.sourcePageUrl` 生成，形如 `http://192.168.1.10:19978/push?tab=source`。
`PushServer.localIpv4()` 优先选择 `wlan*` / `eth*` 地址，避开移动数据网卡 `rmnet*`、VPN `tun*` 等手机通常访问不到的地址。

## 校验

- `app/src/test/java/com/catclaw/video/ui/components/SitePickerTest.kt`：站点选择弹层的初始落点。
- `app/src/test/java/com/catclaw/video/data/push/PushWebRulesTest.kt`：地址校验、二维码 URL、线路参数与网卡优先级。
- `app/src/test/java/com/catclaw/video/data/push/PushServerHttpTest.kt`：在回环地址启动真实 NanoHTTPD，覆盖网页 POST、状态 / 媒体 JSON、多仓选线、失败返回与 TVBox 旧接口。
- 网页端到端回归：Playwright + Edge，覆盖手机 320 / 390px、平板 820px、桌面 1440px，以及成功、失败、多仓、剪贴板降级、推片、搜索、接口设置流程（35 项断言）。

```powershell
cd CatClawVideo.Android
$env:ANDROID_HOME = "C:\Users\Administrator\AppData\Local\Android\Sdk"
.\gradlew.bat testArm64DebugUnitTest assembleDebug --console=plain
```

Debug 包按 ABI 分别输出在 `app/build/outputs/apk/arm64/debug/` 与 `app/build/outputs/apk/arm32/debug/`。
