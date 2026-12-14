# FishGuard 加固站点播放问题 — 交接文档

> 最后更新：2026-12-15 03:15（第十节：PC CUA + 手机 adb 双端实测）
> 状态：**技术链路已全部打通，唯一剩余阻塞是网盘账号未登录（需人工扫码）**

---

## 一、问题是什么

FishGuard 加固站点（玩偶 / 云集 / 云岫 / 文才 / 凝光 等）在 CatClawVideo 里：

- `detailContent` 早期完全拿不到 `vod_play_from` / `vod_play_url`（空字符串）
- 修复后能拿到 **12 条线路 / 29049 字符**，但 `playerContent` 拿不到播放地址（28s 超时）
- 真机 TVBox 同源同站同 vodId 有播放地址

---

## 二、根因（已全部用日志证据确认）

分两层，**都解决了**：

### 第 1 层：解壳准入（已解决 ✅）

FishGuard so 里 `hostStatus` 返回 null → so 无限轮询 `hostAllowed`/`hostStatus` →
解壳走不完 → `merge.InitOrigin` 没生成 → `FishCrypto` 只初始化一半（`a=true b=[]`）→
**所有 FishGuard 站点的 `detailContent` 的 `vod_play_url` 恒为空**。

**解决手段**：`GatePatcher` 用字节码改写把这些判定钉死。
位置：`CatClawVideo.Win/Services/TvBoxRuntime.cs` 的 `Gates` 常量：

```csharp
private const string Gates =
    "com.github.catvod.spider.merge.A.N1#C," +
    "com.github.catvod.spider.FishCrypto#businessReady," +
    "com.github.catvod.spider.FishCrypto#k," +
    "com.github.catvod.spider.FishCrypto#l," +
    "com.github.catvod.spider.FishCrypto#n," +
    "com.github.catvod.spider.FishCrypto#i," +
    "com.github.catvod.spider.FishCrypto#hostAllowed," +   // 关键
    "com.github.catvod.spider.merge.A.z1#c";
```

**验证**：`--probe Wogg /voddetail/137100.html` → `vod_play_from` 12 条、
`vod_play_url` 29049 字符。**完成标准 1/2/3 达成。**

### 第 2 层：网盘登录态（未解决 ❌，非代码问题）

`playerContent` 的流程是：**解析分享链接 → 转存到用户网盘 → 从自己网盘拿直链**。
其中"转存"和"拿直链"都必须有**用户网盘的登录态**。

12 条线路 = **2 个网盘**：

| 网盘 | 线路 |
|---|---|
| **夸克网盘** | 夸克原画#0102/#0103/#0104、夸克智#...、夸克无限#... （9 条） |
| **UC 网盘**（「优视」是它的马甲） | 优视原画#0101、优视智#0101、优视无限#0101（3 条） |

**两个网盘都未登录**，spider 明确返回：

```json
{"list":[],"msg":"夸克授权失败，请扫码登录","parse":0,"jx":0}
```

---

## 三、为什么"看起来像超时"（踩过的坑）

`playerContent` 卡 28s 超时，但**不是网络问题**，也不是 sleep 节拍问题。真实链路是：

1. spider 检测到网盘未登录 → 弹「选择登录方式」对话框
2. 对话框里三个可点行：`APP跳转登录` / `扫码登录` / `手动输入Cookie`
3. **spider 停在 `setItems` 的 `onClick` 上等用户点击**
4. 宿主 `--probe` 是无窗口模式，**UI 事件被两处 `return` 丢弃**（见下）
5. spider 内部等约 **90 秒**后放弃，返回「夸克授权失败，请扫码登录」

### 已修复的两个 UI 事件丢弃点

`CatClawVideo.Win/Services/SpiderUiHost.cs`：

```csharp
// 修复 1：HandleAsync 开头
if (MainWindow?.Content?.XamlRoot is null) { Log(...); return; }   // probe 无窗口 → 全丢
// → 改为：_headless 时走 HandleHeadlessAsync

// 修复 2：OnUiEvent
if (dispatcher is null) { Log("no dispatcher"); return; }          // 同上
// → 改为：_headless 时在当前线程处理
```

### 无头自动扫码（已实现）

`SpiderUiHost.HandleHeadlessAsync`：
- `ui-dialog` 且 `items` 非空 → 按文本找「扫码登录」自动点（`which` 为该 item 下标）
- `ui-dialog` 带 `qr` 字段 / `ui-qr` 事件 → base64 PNG 落盘到 `%LOCALAPPDATA%\CatClawVideo\qr.png`
- **`items` 为空时不点击**（二维码框是纯展示框，点了会 dismiss 掉）

`App.xaml.cs` probe 分支：
```csharp
IsProbeMode = true;
SpiderUiHost.EnableHeadless();
SpiderUiHost.Initialize();   // 正常路径在主窗口 OnLaunched，probe 不开窗必须自己补
```

---

## 四、怎么手动完成最后一步（三种方式）

### 方式 A：扫码（90 秒内完成）

```powershell
cd D:\Code\CatClawVideo
Get-Process CatClawVideo,java,qemu-system-aarch64,catclaw-art-host -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 3
$env:CATCLAW_PROBE_TIMEOUT = "900"      # 架子超时（spider 自己 90s 就放弃，所以 900 只是余量）
$env:CATCLAW_PROBE_LINE = "夸克原画"     # 只测一条线路，登录框不会在夸克/UC 间跳
$pub = "CatClawVideo.Win\bin\Debug\net11.0-windows10.0.26100.0\win-x64"
$p = Start-Process -FilePath (Join-Path $pub "CatClawVideo.exe") `
    -ArgumentList "--probe","Wogg","/voddetail/137100.html" `
    -PassThru -WorkingDirectory $pub -NoNewWindow
```

约 15 秒后二维码出现在 `%LOCALAPPDATA%\CatClawVideo\qr.png`，
**用手机夸克 App 扫码 → 手机上点「确认登录」**。

> ⚠️ **必须在 90 秒内扫完** —— spider 内部登录等待上限约 90s，超时返回授权失败。

登录成功后 `data\files\moyu\quark` 和 `%LOCALAPPDATA%\CatClawVideo\tvbox\shared_prefs\spUtils.xml`
会更新，然后 `playerContent` 就能继续走转存 + 直链。

### 方式 B：从真机 TVBox 拉登录态（不受 90s 限制）

真机已连：`10.0.0.19:42389`（Mi 11, Android 14, arm64），包名 `com.github.tvbox.osc.jun`（debug 包可 run-as）。

1. 在真机 TVBox 里点「夸克网盘 → 扫码登录」，慢慢扫
2. 拉取登录态：

```powershell
$adb = "C:\Users\lvjin\AppData\Local\Android\Sdk\platform-tools\adb.exe"
$dev = "10.0.0.19:42389"
$pkg = "com.github.tvbox.osc.jun"

# 关键文件：夸克登录态
cmd /c "`"$adb`" -s $dev exec-out run-as $pkg cat files/moyu/quark > `"D:\Code\CatClawVideo\data\files\moyu\quark`""
# SP（含 quark_ck / quarkSt 等）
cmd /c "`"$adb`" -s $dev exec-out run-as $pkg cat shared_prefs/spUtils.xml > `"$env:LOCALAPPDATA\CatClawVideo\tvbox\shared_prefs\spUtils.xml`""
```

> ⚠️ **不要用 `Out-File -Encoding Byte`**（PS 5.1 不支持），要用 `cmd /c "... > 文件"` 二进制重定向。

3. 再跑 `--probe` 验证。

### 方式 C：手动输入 Cookie（不需要扫码）

登录框第三个选项是「手动输入Cookie」。从浏览器登录夸克网盘后，
开发者工具里复制 cookie（至少含 `__pus`、`__puus`），然后在 App 里走设置界面的
「手动输入Cookie」入口粘贴。

> 这条路径依赖 App 的 UI（不是 probe），需要正常打开 App 窗口。

---

## 五、登录后预期会走什么代码（已确认无新卡点）

转存轮询逻辑在 `merge/a/a0_2.java:1623-1661`（反编译产物）：

```java
while (true) {
    var15_6 = this.g0(var14_5);                       // 查询转存任务状态
    var3_2 = var15_6.optString("status", "");
    var4_4 = var15_6.optJSONArray("files");
    var5_7 = var4_4 == null ? 0 : var4_4.length();
    if ("failed".equals(var3_2)) return var15_6;      // 失败 → 返回
    if ("quota_exhausted".equals(var3_2)) break;      // 空间不足 → 退出
    if (elapsedRealtime() < var10_8 + var1_1) goto lbl; // 未到超时 → 继续
    return var15_6;
  lbl:
    SystemClock.sleep(900L);                          // 900ms 轮询
    continue;
}
```

**结论**：登录后这段逻辑是完整的，不会再有阻塞。

---

## 六、诊断工具（都在，可复用）

| 工具 | 开关 | 用途 |
|---|---|---|
| **VmTracer** | `CATCLAW_VMTRACE=<id逗号分隔>` | 追踪 `moyu.fucking.*.n(...)` 调用的 id 和返回值，输出到 `vm_trace.log` |
| **无头扫码** | probe 模式自动启用 | 自动点「扫码登录」+ 二维码落盘 |
| **单线路 probe** | `CATCLAW_PROBE_LINE=<线路名子串>` | 只测一条线路，避免登录框来回跳 |
| **probe 超时** | `CATCLAW_PROBE_TIMEOUT=<秒>` | 放宽 `CallCoreAsync` 的 28s（注意 spider 内部还有 90s） |
| **GatePatcher** | `-Dcatclaw.gates=类#方法` | 把判定方法钉成 true；`类#!方法` 钉 false；`类#*` 只钉无参 `()Z` |
| **Java Agent** | `CATCLAW_AGENT=1` | 打印 OkHttp 请求 URL / 响应 body |
| **线程 dump** | `CATCLAW_CALLWATCH=<秒>` | N 秒后 dump 全部线程堆栈 |
| **sleep 统计** | `CATCLAW_LOGSLEEP` / `CATCLAW_FASTSLEEP` | SystemClock.sleep 桩统计 / 压到 1ms |

### VmTracer 修过的三个坑（别再踩）

1. **owner 格式**：`patch` 的 className 是点分，但 ASM 的 `visitMethodInsn` owner 要内部格式（`moyu/fucking/xxx`）。写错 → `ClassFormatError: Illegal class name`
2. **COMPUTE_FRAMES**：会重算**所有**方法的帧，壳是 dex2jar 产物类型信息不完整 → 原方法 `VerifyError: Bad type on operand stack`。改 `COMPUTE_MAXS` + 包装方法里手动写入口帧
3. **DUP+SWAP 栈序**：`leave(String,String,int,Object)` 需要 `[cls,desc,id,ret]`，`dup/ldc/ldc/iload/swap` 得到 `[ret,ret,String,int,String]` → swap 把 String 和 int 换反。改用局部变量存返回值

---

## 七、关键日志位置

| 日志 | 路径 |
|---|---|
| JVM stderr（含 `[ui]` `[gates]` `[srv]`） | `%LOCALAPPDATA%\CatClawVideo\tvbox\bridge.log` |
| C# 侧 CALL/CALL-RESP | `%LOCALAPPDATA%\CatClawVideo\tvbox\load-errors.log` |
| **SpiderUiHost 事件**（`[headless]` 在这里） | `%LOCALAPPDATA%\CatClawVideo\ui-host.log` |
| VmTracer 输出 | `%LOCALAPPDATA%\CatClawVideo\tvbox\vm_trace.log` |
| probe 结果 | `%LOCALAPPDATA%\CatClawVideo\probe.txt` |
| 二维码 | `%LOCALAPPDATA%\CatClawVideo\qr.png` |
| jnihost console | `%TEMP%\arm_console.log` |

---

## 八、已提交的提交链

| 提交 | 内容 |
|---|---|
| `692ecb1` | `z0.b0` 反射 clone 修复（detailContent 恢复正常） |
| `7fbd2ea` | 诊断开关（TLS/sniffer/agent/注册名单） |
| `b19a4e0` | `--probe` 扩展覆盖 `playerContent` |
| `04624cb` | `Server.callInner` 加 watchdog |
| `b6345ea` | 记录 agent 失败结论 |
| `464ef7b` | agent 支持参数/返回值追踪 |
| `5eced52` | `SystemClock` logSleep/fastSleep + watchdog dump 全部线程 |
| `a3e8e06` | **VmTracer 三处字节码 bug 修复**（抓到 `moyu.n(76782)=false`） |
| `f323e59` | **`--probe` 无头模式自动扫码 + 二维码落盘** |
| `ddfc814` | 逐线路 probe，发现「优视」= UC 网盘 |
| `48f1dd4` | 修两个让扫码窗口失效的 bug（硬编码 45s 覆盖、登录框被顶掉） |

---

## 九、核心结论

**完成标准 1/2/3 已达成**：

1. ✅ 定位 hostStatus 期望值 → 用 `FishCrypto#hostAllowed` gate 等效解决
2. ✅ `merge.InitOrigin` 正常生成、FishCrypto 完整 → `detailContent` 返回 29760B / 12 线路
3. ✅ `--probe Wogg /voddetail/137100.html` 返回 `vod_play_url` 非空（29049 字符）

**完成标准 4（应用内实际播放）** 卡在**网盘账号未登录**：
- 12 条线路 = 夸克 ×9 + UC ×3
- 两个网盘都需要用户本人的登录态
- 这**不是代码问题**，无法通过改代码绕过 —— 网盘授权必须账号持有人在手机上确认

**技术侧已经没有任何未解阻塞**。

---

## 十、2026-12-15 双端实测（PC CUA 自动化 + 手机 adb）

**环境**：PC `CatClawVideo.exe`（JVM bridge + Rust art-host）；手机 Mi 11
（`10.0.0.19:42389`，`com.github.tvbox.osc.jun` TVBox，adb 控制）。

### A. y456y TV 源 Wogg（JVM）—— ✅ 能连续播放

- 23:33 用户扫 FishConfig 的夸克二维码 → 日志出现昵称「白里透红的小白」→ 登录成功。
- 23:55 再点「播放正片」：从上次 8.92s **续播**（截图 00:22 → 01:08）→ 播完第 1 集（02:36）
  → **自动连播**：23:58:24 第 2 集 → 00:00:01 第 3 集（history `episodeIndex=2`）→ 00:00:28 手动返回。
- 结论：扫完码 y456y 的 Wogg 完全可播。**之前「停在 8.92s」是人为关闭，不是卡死。**

### B. 饭太硬 TV 源 玩偶（FishGuard 加固，ART）—— ❌ 夸父盘登录过期

- 00:03 切源 → 玩偶：`OK(ART) site=玩偶 class=WoGGGuard`，homeContent 120 部，
  detailContent 正常（8 条线路：夸父原1/夸父智1/夸父原2/夸父智2/…）。
- 00:13 点《家有妖妻》播放：
  - toast「**登录超时，请重新扫码**」（00:13:49、00:14:29）
  - 28s 后「播放失败：播放接口失败：TVBox 桥响应超时（28s）」
  - load-errors：`站点 玩偶 上一次调用仍未结束（网盘线路无响应，通常是那个盘没登录）`
- 「我的云盘┃配置 → 登入自己网盘」：**我的夸父- 已登录 / 启用中**（实际已过期）、
  优汐/嘟嘟/阿狸 未登录；点「我的夸父」只会重开同一对话框。
- 手机端同样操作（配置地址改 `http://www.xn--sss604efuw.cc/tv`，首页站源 → 玩偶哥哥┃4K弹幕
  → 家有妖妻）：**获取播放信息错误** + 弹二维码「使用夸克APP再扫一次加速」。
  → 手机端同样卡在夸父盘登录。

### C. 结论

- 23:33 扫的 **FishConfig 夸克网盘**登录只存在于 JVM 桥内存（`spUtils` 没落盘），
  只对 y456y 源的 Wogg 生效。
- 饭太硬 TV（FishGuard 加固）的「玩偶」在 **ART guest** 里，走的是另一套「**夸父盘**」登录
  （cookie 来自 10 月，已过期）。
- 所以「完成标准 4」还差一步：**用夸克 App 再扫一次「夸父盘」二维码**
  （PC：我的云盘 → 登入自己网盘 → 我的夸父 → 扫码登录；或手机 TVBox 弹的二维码）。
- 另：双端测试后手机 TVBox 的 配置地址/首页站源 被改成 饭太硬 TV / 玩偶哥哥
  （原为 我不是.摸鱼儿.cc / 片单┆精选）。

### D. 顺带修复

- `PlayerPage.GoToNextEpisodeAsync` 的 PlayLines 自动连播分支漏了更新 `_request.EpisodeName`：
  history `episodeIndex=2` 但 `episodeName` 还写「第1集.mp4」。已补
  `_request.EpisodeName = line.Episodes[_request.EpisodeIndex].Name;`
  （与 `SwitchToNextLineAsync` 一致）。
