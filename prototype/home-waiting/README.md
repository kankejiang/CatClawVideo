# 猫爪影视 · 「等待片库」进度条 + 动效原型（已落地 WinUI）

单文件可交互 HTML demo：**直接双击 [index.html](./index.html)**，用 Edge / Chrome 打开即可。
无外部依赖、无外链图片、无需构建。

复刻 Windows 首页的「等待片库」态（深夜放映厅：暖炭黑 + 纸张色 + 琥珀），在这一帧上加了
**四段式进度条**和一组**等待动画**。**已按此方案落进 `CatClawVideo.Win` 的 `HomePage`**（见下文「已落地到 WinUI」）。

| 默认等待态 | 模拟慢网络 |
|---|---|
| ![等待 · 唤醒放映机](./shots/01-waiting-engine.png) | ![慢网络](./shots/03-waiting-slow.png) |
| **连接订阅源** | **就绪** |
| ![连接订阅源](./shots/02-waiting-connect.png) | ![就绪](./shots/04-waiting-ready.png) |

落地后的真机截图（WinUI，1386×813）：

| 等待（36% · 4.9s） | 等待（光束扫过） | **100% · 片库已就绪** | 加载完成 |
|---|---|---|---|
| ![WinUI 等待](./shots/win-01-waiting.png) | ![WinUI 等待 · 光束](./shots/win-02-waiting-beam.png) | ![WinUI 100% 就绪](./shots/win-04-ready.png) | ![WinUI 加载完成](./shots/win-03-loaded.png) |

---

## 怎么玩（HTML demo）

打开后自动演示一次：默认 **约 8.1 秒**走完四段
（`配置 → 引擎 → 连接 → 片库`）。

顶部 demo 控制条：

- **↻ 重播**（快捷键 `R`）：从头再来一次。
- **🐢 模拟慢网络**（快捷键 `S`）：「连接订阅源」段拉长约 5 秒，文案切暖红
  「订阅源响应较慢 · 仍在等待」，条也变暖红；用来预览「等太久」时的样子。
- **减少动效**：关掉所有 CSS 动画 / 过渡（等价系统的 `prefers-reduced-motion`）。

调试 / 截图用 URL 参数：

- `?at=1800`：**冻结**在「加载到 1.8 秒」的那一刻（不跑动画，用于设计评审截图）。
  只对首次渲染生效，之后点「重播」/ 按 `R` 恢复动画。
- `?slow=1`：直接以慢网络模式开始。
- `?motion=on`：无视系统 `prefers-reduced-motion`，强制打开动画
  （headless Edge 默认报 reduce；`shots/` 里的截图都带了它，所以「减少动效」按钮没按下）。

> 预览节奏是**模拟**的：4 段时长是 `320 / 4200 / 1500 / 2100 ms`。
> 真实落地时进度不是定时器，而是挂在 `LoadRealAsync` 各个 `await` 点上的阶段推进（见下）。

---

## 这一版加了什么

### 1. 四段式进度条（主视觉里）

```
● 正在唤醒放映机                                      20%
━━━━━━●━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
✓ 配置 ── ○ 引擎 ── ○ 连接 ── ○ 片库
已等待 1.8 秒 · 冷启动通常需要 6–12 秒
```

- **阶段**：`读取订阅配置 → 唤醒放映机 → 连接订阅源 → 拉取片库列表`
  （对应真实链路的 读配置 → ART/QEMU 冷启 → homeContent → 解析片库）。
- **进度条**：4px 圆角 track + 琥珀渐变 fill + 光晕；**进度头一个亮点**跟着走；
  fill 里有一条**走光带**；条上三个 1px 刻度就是阶段分界（8% / 58% / 82%）。
- **步进器**：`配置 ✓ → 引擎 ● → 连接 ○ → 片库 ○`，完成打勾变琥珀实心，当前是空心环 + 外发光。
- **进度数字**：右侧等宽数字（tabular-nums）`20%`，`aria-valuenow` 同步。
- **已等待计时**：`已等待 1.8 秒`，让「等了多久」可见；超过阈值换提示（慢网络）。
- **慢网络态**：状态点/进度条/文案一起切暖红（`--bad #C97A63`），
  并在 hint 里说明「慢网络模拟：多等约 5 秒」。

### 2. 等待动画

| 位置 | 动画 |
|---|---|
| 「等待片库」标题 | 后面三个**呼吸圆点**（错峰 0.15s 上下弹） |
| 海报槽 | **胶片齿孔**（上下）+ 旋转**片盘**（SVG，9s 一圈）+ 虚线外环反向 16s + 斜向流光 + `LOADING` 呼吸字 |
| 主视觉背景 | 一道很淡的**放映机光束**斜着扫过（6.5s 一轮） |
| 右侧放映单 | 脉冲状态点（ripple）+ 文案同步阶段 + 细进度线 + 副文案 |
| 片库索引 | 5 张**流光骨架卡**（海报 360px + 两行标题占位），错峰 0.18s |
| 顶部胶囊 | 状态点 ripple，文案「本地配置 · 连接中」 |
| 就绪时 | 标题 `片库已就绪`、进度变绿 100%、步进器全勾、数字→120 部、toast「片库已就绪 · 120 部 · 8.1s」 |

### 3. 文案与状态联动

- `SourcePillName = "… · 连接中"` 会同步变成「本地配置 · 连接中」；就绪后「本地配置 · 已就绪」「120 部」。
- 右栏 `等待订阅源返回影片信息` 会跟阶段走：
  `正在唤醒放映机 → 正在连接订阅源 → 正在拉取片库列表 → 今晚的放映单已备好`。
- 等待期间「播放正片 / 影片详情 / 继续观看 / 切换站点」点了只弹 toast（片库还在路上），
  不触发真实跳转。

---

## 已落地到 WinUI（HomePage）

改动 3 个文件（0 警告 0 错误，Debug 构建）：

| 文件 | 改了什么 |
|---|---|
| `CatClawVideo.Win/Services/RealCatalogService.cs` | 新增 `HomeLoadStage`（Config / Engine / Connect / Fetch）与 `LoadHomeAsync(..., Action<HomeLoadStage>? onStage = null)`；在 `LoadAsync()` 前、`LoadSiteAsync()` 前、`CallAsync(homeContent)` 前、`homeContent` 返回后各 `onStage?.Invoke(...)`。可选参数，其它调用方一行不用改。 |
| `CatClawVideo.Win/Pages/HomePage.xaml` | `Page.Resources` 里一组 `WaitingLoopStoryboard`（圆点 / ripple / 片盘 / 外环 / 流光 / 光束 / 状态点 / 骨架呼吸）；hero 新增 `HeroLoadingPanel`（进度条 + 4 步 + 已等待 + 百分比 + 阶段文案）、`HeroTypingDots`、`HeroPosterSkeleton`（胶片齿孔 + 片盘 + LOADING + 流动高光）、`HeroBeam`；`HeroMetaRow` 加名以便等待时折叠；放映单 `SideStateDot` / `SideMiniTrack` / `SideWaitHint`；索引区 `HomeSkeleton`（5 张骨架卡）。 |
| `CatClawVideo.Win/Pages/HomePage.xaml.cs` | 等待状态机：`EnterWaitingState()` / `ExitWaitingState()` / `OnHomeStage` / `ApplyWaitStage` / `WaitTimer_Tick`（80ms）/ `ApplyWaitProgress` / `StartWaitAnimations` / `StopWaitAnimations`；`LoadRealAsync` 进出等待态；`ShowFilms` 等待时不再提前亮「这个分类暂时没有片子」。 |

### 真实阶段与实际节奏（本机 Debug，冷启实测）

```
23:14:12.785  ENTER / Config
23:14:12.839  Engine  （ART 桥冷启，14.6s —— 最慢的一段）
23:14:27.441  Connect （homeContent，24ms）
23:14:27.465  Fetch   （解析 / 海报已缓存，28ms）
23:14:27.493  EXIT → ApplyResult → SetHero / ShowFilms
```

- 阶段 → 进度区间：`0–8 / 8–58 / 58–82 / 82–100`；段内用 `1 - exp(-t/τ)` 缓动
  （τ = 400 / 6000 / 2000 / 1500ms）往**上限**爬、自己不越界，阶段推进才翻篇 ——
  不假装精确，也不会在 58% 卡住不动。
- 实测：3.1s → 28%，4.9s → 36%，8.1s → 45%，10.9s → 50%，13.6s → 53%。
  Connect / Fetch 真实只各几十毫秒（说明真实瓶颈就是「唤醒放映机」）—— 所以需要下面的收尾。
- 超过 12s：`首次冷启动可能会久一点，请稍候…`；连接阶段（idx ≥ 2）→ `订阅源响应较慢，仍在等待…`。
- 动画只动 `opacity` / `transform`（`HeroProgressFill.Width` 由 80ms 定时器按宽度改，量很小）。
  `WaitingLoopStoryboard.Begin()` 失败被 catch，不影响加载本身（已实测 Begin OK）。
- **没有**按 `UISettings.AnimationsEnabled` 关动画：本机这项是 `False`（系统「动画效果」被关），
  按系统设置走等待态会一点动效都看不到；如需遵循系统设置，在 `StartWaitAnimations()` 加一行判断即可。
- HTML demo 里的「慢网络」是手动模拟；真机没有这个开关 —— 慢了就 12s 后自动切慢提示文案。

### 收尾到 100%（修「还没到 100 就启动了」）

真实链路里 Connect / Fetch 只有几十毫秒（海报已缓存时），`LoadHomeAsync` 一返回就 `ApplyResult`
的话，进度会停在引擎段（~53%）然后突然出片。现在 `LoadRealAsync` 拿到结果后先
`await CompleteWaitingStateAsync(result.Films.Count)`：

1. 当前阶段之后漏掉的阶段依次补上：`Connect` 180ms（53→82%）→ `Fetch` 260ms（82→100%），步进器逐个打勾；
2. `ApplyWaitReady()`：标题换「片库已就绪」、`100%`、四步全勾、`共 8 部 · 用时 16.7 秒`、
   右侧「今晚的放映单已备好」—— 停留 **480ms**（`win-04-ready.png` 就是这一帧）；
3. `ExitWaitingState()` → `ApplyResult()` → `SetHero` / `ShowFilms` 进正常首页。

- 数据返回后多约 **0.9s** 的收尾把 100% 走完；`AnimateWaitToAsync` 用 16ms `Task.Delay` + easeOutCubic 推进度。
- 收尾期间 `_waitFinishing = true`，80ms 定时器让位；异常被 catch，`finally` 里必定 `ExitWaitingState()`，不会挡住内容。
- 失败路径（异常）仍然直接 Exit → 原错误文案，不演 100%。

### 相比 HTML demo 的取舍

- 骨架卡用 5 张静态占位 + 整体 opacity 呼吸（没做逐张错峰流光，省 XAML）。
- 去掉了顶部 demo 控制条（重播 / 慢网络 / 减少动效）与 URL 参数。
- 就绪态用 Amber 100% + 「片库已就绪」停 480ms（HTML demo 里是变绿 + toast），不再演完整「已就绪」首页。

---

## 验证记录

### HTML demo

- 截图：`shots/01…04` 用 `?at=` 冻结态截（Edge headless `--screenshot`，1436×900，含 demo 条）。
- 实时动画用 CDP 量过（Edge headless + `Page.captureScreenshot`）：
  - 2.6s → `34% / 正在唤醒放映机 / 已等待 2.5 秒`
  - 6.2s → `82% / 正在拉取片库列表 / 已等待 6.2 秒`
  - 9.0s → `100% / 片库已就绪 / 共 120 部`（`state=ready`）
  - `?slow=1` 8.0s → `70% / 订阅源响应较慢 · 仍在等待`（暖红态）
- `--dump-dom` 校验了 `aria-valuenow="20"` 等状态与预期一致；无 console 报错。

### WinUI 落地（真机截图 + 帧间像素对比）

- `shots/win-*` 是 Debug 版窗口的 CUA 截图（1386×813）。
- 连续 7 帧（约 0.7s 间隔）做像素差确认动画在跑：
  - 片盘区域相邻帧 diff **16–26**，圆点区域 **1.8–7.5**，骨架区域 **0.7–2.9**；
  - 对照：没启动 Storyboard 时这些区域帧间 diff 全是 **0**（当时 `UISettings.AnimationsEnabled=False` 把动画关了）。
- 等待 → 加载完成：完成后 hero 恢复（标题「登入自己网盘」、meta / quote 回来、dots / 骨架 / 骨架占位全部隐藏），
  截图与改动前逐字节一致（`c230ea…`）。
- 收尾验证：CUA 截图抓到了 `片库已就绪 / 100% / 四步全勾 / 共 8 部 · 用时 16.7 秒` 那一帧
  （`win-04-ready.png`），约 480ms 后才切到 `win-03-loaded.png`。

---

## 文件

| 文件 | 说明 |
|---|---|
| [index.html](./index.html) | 单文件 demo（HTML + CSS + 原生 JS，无依赖） |
| `shots/01…05` | HTML demo 各阶段截图（01 引擎 / 02 连接 / 03 慢网络 / 04 就绪 / 05 全页含说明） |
| `shots/win-*` | 落地后 WinUI 真机截图（等待 / 光束 / 100% 就绪 / 加载完成） |

源码改动：
- `CatClawVideo.Win/Pages/HomePage.xaml`
- `CatClawVideo.Win/Pages/HomePage.xaml.cs`
- `CatClawVideo.Win/Services/RealCatalogService.cs`
