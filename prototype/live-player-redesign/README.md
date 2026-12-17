# 猫爪影视 · 直播播放页改版（LIVE PLAYER · ON AIR）

> 直播的**播放页面**单独设计一套 UI，**不复用点播播放页**。先交付可交互 HTML demo，
> 现已落地到 Android（见下方 [Android 落地状态](#android-落地状态已实现)，2026-12-17）。

当前 Android 直播播放页是 `LivePlayerScreen` 里 `PlayerView(useController = true)` 直接套 ExoPlayer 默认控制器：
大号「上一集 / 快退 15 / 暂停 / 快进 15 / 下一集」+ 可拖动进度条 + 「00:04 / 00:33」——这是点播那套控件，
直播既不能拖进度、也没有「下一集」，信息重点（在播什么、下一档、哪个频道 / 线路、信号状态）反而被压在角落里。

这次把直播播放页按直播语义重做：**正在播出 / 接下来**是主角，**换台**是第一动作，进度条只读，
不再有 15 秒快进快退、上下集与点播式时间轴。

![手机竖屏](shots/portrait.png)

## 怎么玩

直接用浏览器打开 `index.html`（无构建、无外链素材；视频区是自绘 SVG 演示画面）。

- 顶部切 **竖屏 / 电视横屏 / 手机横屏**
- 竖屏：点画面暂停；点「换台 / 节目单 / 线路 / 设置」；点右上角全屏切到手机横屏
- 电视 / 手机横屏：移动鼠标或按任意键唤出控制栏，约 4 秒无操作自动收起
- 刷新页面恢复初始状态；`index.html?mode=tv` / `?mode=phone-land` 可直接进入对应模式

### 键盘 / 遥控映射（电视 / 手机横屏）

| 按键 | 动作 |
|---|---|
| `↑` / `↓` | 上一台 / 下一台（演示按总频道号顺序；Android 落地沿用现有「分组内切换 + 跨组偏好」） |
| `←` / `→` | 上一条 / 下一条线路；单线路频道提示「当前频道只有 1 条线路」 |
| `Enter` | 打开「频道列表」；面板内为确认 |
| `E` | 打开 / 关闭「节目单」；面板内 `←→` 换天、`↑↓` 选节目、`Enter` 回看 / 回到直播 |
| `M` / `S` | 打开 / 关闭「播放设置」；`↑↓` 移动焦点、`Enter` 确认 |
| `空格` | 暂停 / 继续直播 |
| `F` | 收藏 / 取消收藏当前频道 |
| `0–9` | 数字键直达（1.3 秒内输入多位，如 `1` `3` → CCTV-13 新闻）；无此频道会提示 |
| `Esc` | 关面板 → 收起控制栏 → 再按返回（手机横屏则退出全屏） |
| 鼠标点击画面 | 显示 / 隐藏控制栏（不暂停）；点「暂停」按钮或空格才暂停 |

频道列表内：`↑↓` 选频道、`←→` 切分组、`Enter` 切换、`Esc` 关闭；搜索框用鼠标 / 触屏输入。
节目单内：`↑↓` 选节目、`←→` 换日期、`Enter` 确认（当前行回到直播、往期行回看、未来行提示未开始）、`Esc` 关闭。

| 态 | 截图 |
|---|---|
| 竖屏 · 直播控制台 | [portrait.png](shots/portrait.png) |
| 竖屏 · 暂停 | [portrait-paused.png](shots/portrait-paused.png) |
| 竖屏 · 节目单（底部抽屉） | [portrait-epg.png](shots/portrait-epg.png) |
| 竖屏 · 回看（时间只读、有「回到直播」） | [portrait-replay.png](shots/portrait-replay.png) |
| 竖屏 · 换台抽屉 | [portrait-channels.png](shots/portrait-channels.png) |
| 竖屏 · 播放设置 | [portrait-settings.png](shots/portrait-settings.png) |
| 竖屏 · 错误态 | [portrait-error.png](shots/portrait-error.png) |
| 竖屏 · 缓冲态 | [portrait-buffering.png](shots/portrait-buffering.png) |
| 竖屏 · 切到湖南卫视 | [portrait-hunan.png](shots/portrait-hunan.png) |
| 竖屏 · 320dp 窄屏响应式 | [portrait-narrow.png](shots/portrait-narrow.png) |
| 电视横屏 · 控制栏 | [tv-controls.png](shots/tv-controls.png) |
| 电视横屏 · 自动收起（只剩水印） | [tv-idle.png](shots/tv-idle.png) |
| 电视横屏 · 数字键直达 | [tv-number.png](shots/tv-number.png) |
| 电视横屏 · 换台 HUD | [tv-zap.png](shots/tv-zap.png) |
| 电视横屏 · 频道列表（左抽屉） | [tv-channels.png](shots/tv-channels.png) |
| 电视横屏 · 湖南卫视（城市画面） | [tv-city.png](shots/tv-city.png) |
| 电视横屏 · 节目单（右抽屉） | [tv-epg.png](shots/tv-epg.png) |
| 电视横屏 · 回看 | [tv-replay.png](shots/tv-replay.png) |
| 电视横屏 · 播放设置 | [tv-settings.png](shots/tv-settings.png) |
| 电视横屏 · 暂停 | [tv-paused.png](shots/tv-paused.png) |
| 电视横屏 · 错误态 | [tv-error.png](shots/tv-error.png) |
| 电视横屏 · 缓冲态 | [tv-buffering.png](shots/tv-buffering.png) |
| 手机横屏（约 20:9） | [phone-landscape.png](shots/phone-landscape.png) |
| 手机横屏 · 频道列表 | [phone-landscape-channels.png](shots/phone-landscape-channels.png) |
| 手机横屏 · 节目单 | [phone-landscape-epg.png](shots/phone-landscape-epg.png) |
| 手机横屏 · 暂停 | [phone-landscape-paused.png](shots/phone-landscape-paused.png) |

## 设计要点

### 1. 和点播播放页划清边界

| 点播（`PlayerScreen.kt`，不动） | 直播（本设计） |
|---|---|
| 可拖动进度条 + 当前 / 总时长（`00:04 / 00:33`） | **节目进度只读**：当前节目开始—结束 + 已播 % + 剩余分钟；不可拖动、无滑块 |
| 快退 15 / 快进 15 / 上一集 / 下一集 | 无。改为 **上一台 / 下一台** + 数字键直达 + 频道列表 |
| 中央大号传输键（上一集 / 快退 / 暂停 / 快进 / 下一集） | 无中央五联键；暂停收进底栏按钮（空格），画面中央只在暂停时出现「已暂停直播」 |
| 选集 / 倍速 / 字幕 / 音轨 / 清晰度 | 无这些点播设置；**线路**就是直播的画质 / 源切换，另加直播叠加开关与超时换源 |
| 播放态 = 正在播放 / 缓冲 | 直播专属状态：**LIVE / 回看 / 已暂停 / 缓冲超时自动换线路 / 播放失败重试 / 数字键输入 / 换台 HUD** |

保留下来的直播能力（对应现有 `LivePlayerScreen`）：频道切换（分组内前后台、数字键）、多线路（同名频道合并）、
7 天 EPG、按 `catchupSource` 回看、节目单跳转回看、超时自动换源、`LIVE_SHOW_TIME / SPEED / RESOLUTION` 叠加开关、
返回直播列表，以及暂停直播 / 回到直播。

### 2. 两套布局、一套状态

- **手机竖屏**（406×862 演示框）：上方 16:9 画面 + 下方「直播控制台」。滚动区域含：
  频道眉标与大标题（带收藏）→ 正在播出卡（节目 / 只读进度 / 接下来）→ 操作条
  （换台 · 节目单 · 线路 · 设置）→ 同组频道横滑条 → 今日节目单（接下来 3 条）→ 信号 / 源信息。
  视频浮层固定：返回、LIVE / 回看 / 已暂停、全屏；底栏是暂停、线路、分辨率、频道水印。
  首屏信息完整、不靠 hover；点画面即可暂停。
- **电视 / 宽横屏**（1120×630 演示画布）：全屏画面 + 自动收起的沉浸叠加。
  - 顶栏：返回、频道徽标 + 频道名 + LIVE、`CH 01 · 央视 · 线路 1/2`；右侧 1080P / 2.4 Mbps / 时钟日期 / 收藏 / 设置。
  - 左右边缘：上一台 / 下一台 + `05 / 57` 序号。
  - 底栏：正在播出（标签 + 节目名 + 只读进度 + 起止 + 已播% + 接下来）、频道列表（主按钮）、节目单、线路、暂停。
  - 收起后只剩右下角「频道徽标 + 频道名 + 直播 · 演示画面」水印（`tv-idle.png`）。
- **手机横屏**（918×415，约 20:9）：同一套电视叠加 DOM；用 CSS 容器查询（`@container tv (max-height: 500px)`）
  收紧字号、内边距、按钮高度、隐藏 `kbd` 与日期等；布局逻辑零重复。
- 竖屏 / 横屏共用同一份 `state`：切模式（或真机旋转）时当前频道、线路、收藏、暂停 / 回看、弹层都不丢；
  横屏下把弹层从侧边抽屉切到底部抽屉（同一份模板，`#tvDrawer` / `#ppSheet`）。

### 3. 直播语义的 UI 决策

- **只读节目进度**：轨道带 15 分钟刻度点，橙色渐变填充 + 小白点表示「现在」，但没有可拖动把手、
  没有 slider 语义；`aria-label="节目进度，仅展示，不可拖动"`。回看态下进度条隐藏，只显示
  「今天 06:00 — 08:30 · 回看节目 · 已播完」。
- **换台是第一动作**：竖屏「换台」是橙色主按钮 + 同组频道横滑条；电视 `Enter` / 底部主按钮开左抽屉；
  换台时出现左侧大 HUD（频道徽标 + 频道名 + 正在播 + 进度），同时切换 4 套自绘画面风格
  （公路 / 城市 / 体育场 / 演播室）代表不同频道内容，视频区有轻微呼吸运动与换台闪烁。
- **线路是直播的「清晰度」**：`←→` 或按钮一键切换；每条线路自带 host / 画质 / 码率（演示值）；
  切线路会重连、清掉回看、恢复直播；单线路时明确提示。设置面板里也能看线路列表与 URL。
- **回看不抢直播的主位**：从节目单点往期节目后进入「回看中」：顶栏 LIVE 变琥珀色「回看」，
  节目卡变琥珀色回看标签 + 日期时间段，下一行变成「正在直播 · 当前节目」并出现「回到直播 →」；
  切台 / 切线路自动退出回看。这样回看与直播的层级清楚，不会误以为回看是另一套点播页。
- **暂停是直播暂停**：整块画面压暗，显示「已暂停直播 / 继续后从当前直播位置接着看 / 继续播放」；
  暂停时控制栏不自动收起（避免想继续时找不到按钮）；恢复后重新计时。
- **超时换源是可见过程**：缓冲态显示「线路 1/2 · 正在连接 · 超时 2 秒自动换源」；
  演示 2 秒后按设置里的「缓冲超时自动换线路」处理：多线路 → 自动切下一条线路并 toast
  「缓冲超时 · 已自动切换 线路 2/2 · 720P」；单线路或关闭开关 → 转错误态。
- **失败有出口**：错误态不只是一行字，给「重试 / 切换线路 x/y / 上一个频道」；重试先回到缓冲态，
  650ms 后恢复；失败文案含当前线路与错误码（演示 22001）。
- **设置是直播设置**：线路列表（radio）、直播叠加（显示时钟 / 网速 / 分辨率，对应现有三个
  `LIVE_SHOW_*` 偏好）、缓冲超时自动换线路、演示状态（模拟缓冲 / 播放失败 / 恢复正常，仅 demo 用）。
- **状态提示层级**：所有频道切换 / 线路切换 / 回看 / 重试 / 收藏都有 toast（电视上浮在画面下三分之一、
  不遮控制栏）；换台另有 HUD；数字键有右上角大数字 + 目标频道；错误 / 暂停 / 缓冲有整屏态。

### 4. 兼容性 / 尺寸细节

- 画面区始终 `16:9`（竖屏按宽度自适应，320dp 小屏也保持比例，不写死高度）；控制台正文高度自适应。
- 电视画布：`1120×630`（接近 1080p @ xhdpi 的 960×540dp）；`800×480dp` 这类矮屏走
  `@container tv (max-height: 500px)` 紧凑档；918×415 手机横屏同样走该档；宽度 < 980 时频道名 / 节目名再收一档。
- 竖屏 ≤ 360dp：`@container pp (max-width: 360px)` 收紧标题、内边距、操作块、按钮字号；
  320dp 宽下四个操作块仍在一行、频道卡不溢出（见 [portrait-narrow.png](shots/portrait-narrow.png)）。
- 超长文案：频道名 / 节目名 / 下一档全部单行省略；节目卡当前标题最多两行；分区标题单行。
- 安全区：真机落地时竖屏用 `statusBarsPadding + navigationBarsPadding`，横屏用
  `WindowInsets.safeDrawing.only(Horizontal+Bottom)`；电视 / 手机横屏布局保证与刘海、挖孔、手势条不打架。
- 遥控焦点：真机落地时所有按钮 / 行可聚焦并带 `focusRing`；频道列表 / 节目单用 `↑↓`（焦点）与
  `←→` 切换；弹层关闭后焦点回到原频道行 / 原按钮。Demo 用一套等价的键盘模型演示。
- 动效克制：LIVE 点呼吸、画面缓慢推近、换台 HUD 滑入、抽屉 300ms、底部抽屉 260ms；
  `prefers-reduced-motion` 下全关。

### 5. 演示数据（哪些是真实字段，哪些是演示值）

- 57 个频道 / 3 个分组沿用直播页原型的演示表；频道 `catchup` 标记沿用（CCTV 及部分卫视支持回看）。
- 节目单仍用原型里的模板生成器（今天 = 当前档 + 后续，其他天填充）；实际由 `EpgApi.load` 提供。
- **线路**：演示给 2 条线路的频道为 `[1,5,6,25,26,27]`（CCTV-1、CCTV-5、CCTV-5+、湖南、浙江、江苏），
  其余 1 条；切换线路时 `720P / 1.6 Mbps` 等画质与码率是演示值，真机应由实际码流 / 线路信息决定。
- 频道列表里只有当前频道显示 `ON AIR` 与第二行「正在播出」；其它频道只显示分组与收藏星标——
  因为现有 Android 只为选中频道按需拉 EPG，不假装知道所有频道的正在播节目。
- 视频区 4 个场景（`road / city / stadium / studio`）为自绘 SVG 示意，不是真实视频；换台时切换场景只为展示反馈。
- 顶部时钟固定 20:42（与 20:06–21:00 当前节目对齐）；网络码率 / 分辨率 / 延迟是演示值。

## 自测

```powershell
python prototype/live-player-redesign/selftest.py
```

Playwright 驱动本机 Edge，实际点击 / 键盘 / 输入，**194 项断言全通过**（约 76 秒），覆盖：

- 竖屏：初始、点画面暂停/继续、收藏、切线路与画质码率联动、节目单 7 天 / 加载态 / 回看 / 回到直播、
  换台抽屉搜索 / 空态 / 分组 / 切台、设置三个叠加开关、错误 → 重试 → 缓冲 → 恢复、
  缓冲超时自动换线路、全屏切手机横屏再返回；
- 窄屏 320dp：画面仍为 16:9、四个操作块保持一行且不越界、页面无横向溢出、同组频道与今日节目单完整；
- 电视横屏：自动收起（4 秒）/ 鼠标唤回、数字键 `5` → CCTV-5、数字输入层、↑↓ 换台、←→ 切线路、
  F 收藏、`Enter` 频道列表（键盘光标 / 分组 / 搜索 / 点击选台 → 湖南卫视城市画面）、
  `E` 节目单（7 天 / 换天 / 未来节目提示 / 回看 / 回到直播）、`M` 设置（键盘选线路 / 叠加开关）、
  错误态三动作、重试、缓冲超时自动换线路、空格暂停（暂停时控制栏不收起）、`Esc` 收起 / 返回；
- 手机横屏：934×431 尺寸、键盘换台 / 频道列表 / 节目单 / 暂停、点画面收起、鼠标唤回、
  返回退出全屏并保留频道；
- 全程无 `pageerror`、无 console error。

## 文件

| 文件 | 说明 |
|---|---|
| [index.html](index.html) | 页面骨架：竖屏控制台 + 横屏叠加 + 两套面板容器 |
| [style.css](style.css) | 全部样式：直播叠加、SVG 场景、抽屉 / 底部弹层、容器查询、动效 |
| [app.js](app.js) | 演示数据、状态机、键盘 / 触控交互、渲染（无依赖、无构建） |
| [selftest.py](selftest.py) | Playwright 自测（194 项） |
| [shots/](shots/) | 自测生成的 26 张截图 |

## Android 落地状态（已实现）

> **2026-12-17**：已按本原型在 `CatClawVideo.Android` 落地，播放页从 `LiveScreen.kt` 拆到
> `ui/LivePlayerScreen.kt`，加 `LivePlayerModels.kt` / `LivePlayerUi.kt` / `LivePlayerPanels.kt` /
> `LivePlayerPreviews.kt`（16 个 @Preview）与 `LivePlayerVisualsTest.kt`（19 项单测；含 `LivePreviewTest`
> 后总单测 80/80）。
> `PlayerView.useController = false`，不复用点播控制层；`PlayerScreen.kt` 未改。
>
> **已落地**：手机竖屏直播控制台（16:9 画面 + 正在播出 / 只读进度 / 四格操作 / 同组横滑 / 接下来 3 行 /
> 信号与源信息）；手机点全屏 → 横屏叠加，返回先退全屏；TV 恒横屏；竖屏视频控制层 / 横屏叠加统一
> 4s 自动收起 + 单击唤出 / 收起 + 双击暂停 + 任意键唤出（收起后 Android 不再显示常驻水印）；顶栏时钟 / 网速 /
> 分辨率（真实值）/ 收藏 / 设置；左右换台；换台 HUD；数字键卡；
> 暂停 / 缓冲 / 错误浮层（重试 / 切换线路 / 上一个频道）；回看态与回到直播；频道 / 节目单 / 设置三 tab
> 面板（手机底部 sheet、电视右侧抽屉）；EPG 7 天 / 回看 / 已播 / 预告 / 加载 / 空 / 重试；设置里线路单选、
> 三个叠加开关、5–30s 超时循环、暂停 / 收藏 / 回到直播；偏好全部写回 `Prefs`（收藏、叠加、超时、上次频道）。
>
> **与原型的差异（有意）**：
> - 频道 / 节目单 / 设置统一成一个 **三 tab 面板**（原型：频道左抽屉、节目单 / 设置右抽屉）。
>   这样纯方向键 + 确定键也能从频道列表切到节目单 / 设置；频道抽屉落在右侧。
> - 设置里多了 **暂停 / 继续直播、收藏当前频道、回到直播** 三行，补齐纯遥控器可达性；
>   电视快捷键仍保留：`E / INFO / GUIDE` 节目单、`M / S / MENU` 设置、`Space / 媒体键` 暂停、`F` 收藏、
>   `Enter` 频道列表（暂停时 = 继续）；方向键 / 确定键在面板与错误浮层里交给 Compose 焦点系统。
> - 数字键沿用 Android 旧版 **2.5s** 生效（原型演示 1.3s）；没有「模拟缓冲 / 模拟失败」演示按钮，
>   缓冲 / 错误 / 超时换源都来自真实 ExoPlayer 状态与 `sourceTries` 逻辑。
> - 时钟 / 网速 / 分辨率读真实 `Prefs` 与播放器带宽 / 画面尺寸；新播放页默认开启（显式关闭保留）。
>   真实码率 / 分辨率拿到之前不显示，线路只显示「线路 N/M + 真实 host」（M3U 无画质字段不伪造）。
> - 手机竖屏沿用沉浸式（不画假状态栏 / 导航条）；点全屏或物理旋转进入横屏；全屏返回先退全屏。
> - 回看节目单「点正在播出的一行」= 回到直播；错误态「重试」保留当前回看地址重试；切台 / 切线 / 回直播清空回看。
> - 旧 `LivePlayerScreen`、旧 `EpgDialog` / `LiveChannelListDialog`、旧时钟 / 网速工具已从 `LiveScreen.kt` 移除。
>
> **尚未验证**：本机没有可用硬件加速模拟器 / 真机，只有编译 + JVM 单测 + @Preview（未渲染截图）+ 静态走查。
> 真机检查清单见 `CatClawVideo.Android/README.md`「直播播放页改版」末尾。

### 真机反馈修正（2026-12-17，直播列表页）

真机装包后反馈了直播**列表页**的三点，已在 Android 侧修正（该页不在这份播放页原型的画板里）：

1. 去掉列表页顶部「直播」大标题与右上角 `+`；手机头部只保留 `LIVE CHANNELS` 眉标 + 统计 + 右侧
   「直播源 · N」配置按钮（显示当前源 host；合并时显示「全部源 · N」）。TV 左栏头部同步去掉标题 / 加号。
2. 多源不再铺成胶囊 / 平铺列表：点「直播源」按钮弹出 `LiveSourceDialog`（现标题「直播源配置」），
   在弹窗里单选当前源、选「全部源（合并）」、删除或新增源；选完即切换并关闭弹窗。
3. 选源不再「回到第一个」且返回不再刷新：选中源 / 合并模式写 `Prefs.liveActiveUrl / liveMergeAll`
   （重启 / 配置备份也恢复）；新增 `LiveSessionState`（`AppContainer.liveSession`）在离开列表页
   （进播放页 / 切 Tab）时保存频道列表、源、分组、搜索、只看收藏、选中频道、EPG 与滚动位置，
   返回时按 `liveRequestKey` 命中缓存直接恢复，不重拉 M3U、不出加载骨架、不跳回顶部。
   单测增至 **73 / 73**（新增 `LiveSessionTest` 10 项）。

> 本 HTML 原型画板仍保留旧的「直播」标题 / 加号 / 源胶囊作为最初设计记录；Android 列表页以真机反馈为准。

### 真机反馈修正（2026-12-17 第二轮：竖屏手势 + 列表舞台静音预览）

1. **竖屏播放页的控制层也自动收起，单击不再暂停**：竖屏视频区（返回 / 状态 pill / 全屏 / 暂停 / 线路 /
   分辨率 / 频道水印）与横屏叠加统一 4s 自动收起（暂停 / 缓冲 / 错误 / 面板 / 数字输入时不收）；
   **单击画面 = 唤出 / 收起控制层，双击画面 = 暂停 / 继续**。下方直播控制台仍常驻。
   暂停浮层背景不再吃单击（双击画面或点「继续播放」按钮继续），提示文案同步更新。
2. **直播列表的舞台静音预览**：手机竖屏与电视 / 横屏中栏的 `LiveStage` 对当前选中频道自动起一个
   **静音预览 ExoPlayer**（不抢音频焦点）；**首帧出来前继续显示原频道 ident**，`onRenderedFirstFrame`
   后才露出画面（顶栏补频道名 +「静音预览」角标，底栏节目信息保留）；预览失败回到 ident。
   切换选中频道会换预览；切 Tab / 离开列表 / 退后台暂停或释放。
3. **进入播放页复用预览播放器**：点舞台 /「观看直播」→ `LivePreviewController.prepareHandoff(url)` →
   `LivePlayerScreen` 用 `takeForPlayer(url)` 接管**同一个 ExoPlayer**：只取消静音、恢复音频焦点、
   继续播放，不重建 / 不重新 prepare（只换 PlayerView 表面）。不满足交接条件（预览失败 / 回看 / 无预览）
   才走新建播放器。同名多线路频道初始线路跟随列表选中的 URL，保证预览与播放页是同一路流。
   从播放页返回列表时列表状态仍走会话缓存、不刷新；舞台预览会重新起一个静音播放器。
4. 单测增至 **80 / 80**（新增 `LivePreviewTest` 7 项：交接 gate 与初始线路）。
5. **收起后不再保留右下角常驻频道水印**：真机反馈收起控制层后右下角还挂着「频道徽标 + 频道名 · 直播」
   胶囊（原型 `tv-idle` 的常驻水印），要求一起隐藏。Android 已删除该常驻水印；控制层收起后只留视频画面，
   频道徽标 / 频道名只在控制层展开时的底栏里出现。

> 本 HTML 原型仍保留旧的竖屏「点画面暂停」、无舞台预览、横屏 `tv-idle` 常驻水印；Android 以以上真机反馈为准。

## 下一步：Android 落地对照（建议已实现）

> 目标：`LivePlayerScreen` 继续做 ExoPlayer 播放、线路、EPG、回看、TvKeyRouter；**UI 全部换成新的
> 直播专用叠加层**，不再走 `PlayerView.useController = true` 与点播 `PlayerScreen` 的控件。

1. **播放器**：`ExoPlayer` + `PlayerView` 保留，`useController = false`；`Box` 里 `AndroidView(PlayerView)`
   垫底，上层用 Compose 做本设计的竖屏控制台 / 横屏叠加。复用现有 HLS source、UA、`onVideoSizeChanged`、
   带宽回调（给码率）、`STATE_BUFFERING / READY / onPlayerError`、`connectTimeoutSec` 换源逻辑与
   `LifecycleEventEffect(ON_STOP) { player.pause() }`。
2. **竖屏**：现在 `LivePlayerScreen` 会按视频方向 `requestedOrientation` 强制切横屏；建议改成：
   手机竖屏默认进本设计的「直播控制台」（画面 16:9 在顶部），点全屏 / 旋转才进手机横屏叠加；
   TV 仍恒横屏。这样竖屏下也能看节目单 / 换台 / 收藏，而不是被迫全屏。
3. **新增 Compose 文件建议**（不塞进 `PlayerScreen.kt`）：
   `LivePlayerOverlay.kt`（竖屏控制台 + 横屏叠加 + 自动收起 + 状态浮层）、
   `LivePlayerPanels.kt`（频道列表 / 节目单 / 播放设置 / 底部抽屉）、
   `LivePlayerModels.kt`（纯逻辑：线路 label、时间 / 进度计算、键盘映射、可单测）。
4. **键位**：现有 `TvKeyRouter.onLiveKey / onChannelSwitch` 已处理 ↑↓ 换台、←→ 切线路、数字键、
   Enter 呼出频道列表；在此基础上补 `E / M / Space / F`（以及 Back 关面板）。注意保留
   `Prefs.liveChannelReverse()`（上下反转）、`Prefs.liveCrossGroup()`（跨分组）、
   `Prefs.liveConnectTimeoutSeconds()` 的语义；本 demo 的 ↑↓ 按总频道号顺序只是为了好演示。
5. **数据映射**：
   - 频道列表：`buildLiveEntries(channels)` 的 entry（同名合并线路）；分组 / 搜索用现有字段；
     每行第二行只放分组（+当前项 `ON AIR`），**不要**为所有频道拉 EPG。
   - 节目单：`EpgApi.load` + 现有 7 天 `EpgDayOffsets` / `epgDayMs`；回看 `buildReplayUrl` +
     `Prefs` 的 catchup；新增 `replay` 状态，切台 / 切线路时清空，并复用现有「回到直播」行为。
   - 设置：`showTime/Speed/Resolution` 读 `Prefs.liveShowTime / liveShowSpeed / liveShowResolution`；
     码率用现有 `AnalyticsListener.onBandwidthEstimate`，分辨率用 `liveVideoSize`；
     「超时自动换线路」沿用 `connectTimeoutSec` + `sourceTries`（当前换源逻辑已存在，只是没有设置 UI）。
   - 收藏：`Prefs.liveFavorites / toggleLiveFavorite`（直播页已有），播放页星标直接调用。
   - 暂停：`player.playWhenReady = false / true`；回看态用现有 `replayUrl`；暂停 / 恢复与 `ON_STOP` 生命周期配合。
   - 错误：`onPlayerError` 的 errorCodeName 接入错误卡；`重试` 调 `player.prepare()`；
     `切换线路` 调现有 `switchSource`；`上一个频道` 调 `switchChannelBy`。
6. **状态机**：`Live` ⇄ `Paused`；`Buffering`（含超时换源）；`Error`；`Replay`（来自节目单）；
   `Channel list / EPG / Settings` 抽屉；数字键 buffer 1.3s；自动收起 4s（暂停 / 缓冲 / 错误 / 弹层时不收）。
   Demo 里 `app.js` 的 `state` 与 `simulateBuffer / simulateError / retry / startReplay / goLive`
   可以直接对照转成 Kotlin 状态。
7. **验证**：Android 落地后仍需真机 / 电视走查（本机无可用硬件加速模拟器）；本 demo 的 26 张状态截图
   可作为验收对照。真机需另测：HLS 暂停后继续 / 回看时直播位、真实超时换源、D-pad 焦点顺序、
   刘海屏 / 手势条安全区、800×480 / 1080p 电视字号、手机竖屏锁屏 / 切后台恢复。

### 当时待确认的几点（已按推荐默认落地）

用户回复「开始落地吧」，未另提修改，因此按以下推荐默认实现：① 手机竖屏保留控制台 + 全屏横屏；
② 接受 `E / M / Space / F`，并补齐纯遥控 tab / 设置行可达；③ 回看留在播放页节目单，同页进入回看中并可回到直播；
④ 线路列表用「线路 N + 真实 host」，不伪造画质 / 码率。

1. 手机竖屏是否按本设计**保留竖屏观看 + 全屏横屏**（推荐），还是维持旧版「进播放页强制横屏」？
2. 电视快捷键 `E 节目单 / M 设置 / Space 暂停 / F 收藏` 是否接受？若只想用方向键 + 确定键，
   设置与节目单可全部走焦点树（本 demo 已支持 `Enter` / 点击两条路径）。
3. 回看是否仍保留在播放页的节目单里（当前设计：往期节目点「回看」→ 同页进入「回看中」→ 可一键回到直播）？
4. 线路列表需要展示真实 host / URL 吗？真机上画质 / 码率未必有（M3U 多数不带），可退化为「线路 1 / 线路 2 + host」。
