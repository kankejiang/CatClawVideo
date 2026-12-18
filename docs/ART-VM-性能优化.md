# ART 虚拟机（Rust 宿主 + QEMU guest）性能审核与优化记录

> 2026-12-14 · 审核范围：`backend/art-host`（Rust，QEMU 宿主）、`CatClawVideo.Win/Services/TvBoxRuntime.cs`
> 的 ART 启动/多桥调度、`QemuGuest/x86guest/art_initrd_x64.gz` 里的 guest `/init`。
>
> 2026-12-18：本轮的 **slim2** initrd 已固化到 CatClaw.Qemu `vm-assets-v2`（`tools/fetch-assets.ps1` 默认取到），
> 随包校验见 `QemuGuest/PROVENANCE.md`。

## 结论

一次冷启（`serve` 握手 → 3 条桥全部可用）从 **约 29s** 降到 **约 11s**（-60%）；
单桥握手从 **7.6–8.1s** 降到 **6.6–6.9s**（-12%）。
顺带修掉三个真 bug：**16GB 持久盘从未格式化**、**三桥 guardctrl 端口冲突**、**逐桥启动错峰 8s×2**。

## 实测对比（Ryzen 5 5600 / 32GB / WHPX / 6GB / 4 vCPU / 3 桥）

| 指标 | 优化前 | 优化后 | 说明 |
|---|---|---|---|
| 启动 → `PORT=` 握手（3 桥） | 7.60–8.08 s | **6.64–6.74 s** | 轮询从 1.5s 改为 250ms、ping 超时 4s→0.8s |
| 副桥 1 就绪 | 15.5–15.9 s | **8.67–8.69 s** | init 错峰 `sleep 8` → `bdelay` 默认 2s |
| 副桥 2 就绪 | 23.6–23.8 s | **10.72–10.74 s** | 同上 |
| C# `ART 桥就绪`（从 SIDEBRIDGES 算起） | +6 s | **+2 s** | 3 条通道探测由串行 3s×2 改为并行 2s |
| 副桥纳入调度（从 SIDEBRIDGES 算起） | **+21 s**（17:34:09→17:34:30） | **+4 s**（23:12:03→23:12:07） | 健康检查首轮 15s → 2s，之后 5s；重连 ping 4s→2s |
| guard 回归（1.33MB jar，3 桥） | writefile 143–157ms / load 861–891ms / call 997–1298ms | writefile 119–139ms / load 591–714ms / call 944–1232ms | 同机同 jar，波动 ±20%，无退化 |
| `-m 4096` 下 3 桥 guard | — | ✅ 通过（call 1232ms，18 条数据） | 3 桥空闲时 QEMU WS 约 1.87GB（`-m 8192`） |
| 持久盘 | fsck rc=8 / mount RC=255，/data 退回 tmpfs | ✅ ext4 magic `53ef`，16GB 挂载 | 之前 16GB 镜像全是 0，从未格式化 |

> 启动拆解（`--verbose` 串口时间线，优化前）：0–5.29s 是 QEMU/kernel/initrd 加载，
> 5.29–5.43s insmod+mount，5.43–6.43s 固定 `sleep 1`，6.44–6.72s artlaunch，
> 6.72s bridge 监听，7.55s 宿主才探测到（1.5s 轮询对齐 + ping 读超时）。

## 已实施的改动

### A. Rust 宿主 `backend/art-host`

1. **`main.rs` 启动探测**：`wait_ready` 轮询 1500ms → **250ms**；`Bridge::connect` 超时
   3s → 500ms；就绪 ping 读超时 4s → 800ms。原实现会在 guest 已监听后还白等
   0.5–1.2s；`wait_attach` 同步调整（500ms → 250ms）。
2. **`jsonlite.rs` 零分配应答判断**：
   - `is_ok` 原来 `line.chars().filter(!whitespace).collect::<String>()` 再 `contains`，
     **每个应答（detailContent/categoryContent 可达数 MB）都复制一遍**；改为原地扫描，
     并跳过字符串值内（`result` 是转义后的 JSON 字符串）的 `"ok":true` 防误判。
   - `line_id` 原来收集数字 `String` 再 parse，改为直接切片 parse；同样只认顶层 key。
   - `snippet` 合并为单遍、避免双次复制。
   - 补了 2 个单测（`cargo test -p catclaw-art-host --release` → 3 passed）。
3. **`rpc.rs`**：`BufReader` 缓冲 8KB → **64KB**（大应答行少很多次 syscall）；读超时值缓存，
   同一超时不再每次 `setsockopt`；新增 `ping_timeout`（启动探测用短超时，正常 ping 仍 4s）。
4. **`dns.rs` 正向解析缓存**：guest 每次 HTTP/重定向可能重复问宿主；加 60s TTL 缓存
   （最多 512 条，host 小写归一化），并给连接加 5s 读写超时防半开连接占线程。

### B. C# 宿主 `TvBoxRuntime.cs`（ART 启动/调度）

1. `ProbeChannelsAtStartupAsync`：**并行探测** 3 条通道（原来 `foreach` 串行，每条超时 3s；
   副桥初始化期间不响应时白等 6s 才 `_artReady=true`）。单条超时 3s → 2s。
2. `StartChannelHealthMonitor`：首轮延迟 **15s → 2s**，之后每 **5s** 重探（原 15s）；
   `TryReconnectAndPingAsync` 连接超时 6s → 3s、ping 4s → 2s。
   效果：副桥就绪后约 2–3s 内纳入调度，而不是 15–21s。

### C. Guest `/init`（`tools/initrd/art_init_20261214.sh`，由 `tools/initrd/repack_art_init.py` 打进 initrd）

1. **修复持久盘首启格式化**：slim1 的 init 丢了 `mke2fs -F` 兜底与 `resize2fs`/`mkdir` 段，
   导致 16GB `art-guest-data.img` 从未格式化、每次 `fsck rc=8` + `mount RC=255`、`/data`
   退回 tmpfs（网盘 Cookie 等文件重启即丢）。已从归档版恢复完整块：fsck → mount →
   mke2fs 兜底 → resize2fs → 建 `/data/...` 目录。**已实测 magic=0x53ef、resize2fs 识别 16GB。**
2. **去掉固定 `sleep 1`**：fakelogd 启动后改为轮询 `/dev/socket/logdw`（`usleep 50000`，
   最多 1s），socket 就绪即继续，省约 0.8–0.9s。
3. **多桥错峰 8s → 可调 `bdelay`（默认 2s）**：3 桥时副桥从 +8/+16s 提前到 +2/+4s；
   内核 cmdline 可用 `bdelay=N` 覆盖（0=不等待）。
4. **`CATCLAW_GUARD_PORT=$((18090 + i))` 注入**：`GuestMain` 早已支持按桥分配 GuardCtrl 端口，
   但 init 从未传过；三桥全绑 18090 导致副桥反复 `EADDRINUSE`（art-bridge.log 累计 392 次）。
   现在三桥分别是 18090/18091/18092（`--verbose` 实测 `[guest] guardctrl 端口 = 18091/18092`）。
   注：当前 initrd 里的 `gb.dex` 较旧（见下），还不认识该环境变量，所以此改动要等 gb.dex 更新后才生效。

## 发现但未在本轮实施的问题

| 优先级 | 问题 | 说明 / 建议 |
|---|---|---|
| 高 | **initrd 里的 `gb.dex` 是 11 月 8 日前的旧版**（294KB / 253 类） | 当前 `JavaBridge/bridge.jar` 的 `Server` 会调 `android.content.res.AssetManager.setSourceJar`，而 ART 里 `android.*` 由真实平台类优先加载 → 重建 gb.dex 后 guard load 报 `NoSuchMethodError` / `dlopen EM_AARCH64`。**不要直接拿当前 bridge.jar 重打 gb.dex**；要更新 gb.dex 需先把 `AssetManager` 等 JVM 专属桩收拢到 `Art.onArt()` 分支/换成无平台冲突的实现。本仓库现存 `bridge.jar` 是 JVM 宿主用版本（与 ART guest 版本已分叉）。 |
| 高 | **`GuardCtrl.start()` 每会话重复调用** | `GuestMain` 按连接循环调用 `Server.main`，每次都会 `GuardCtrl.start()`；旧 GuardCtrl 线程仍占端口，后续会话重试 5 次（~5s）后打印 EADDRINUSE。建议 `GuardCtrl` 加 `AtomicBoolean started` 幂等保护（或移到 `GuestMain` 接受连接前只起一次）。 |
| 中 | **冷启 0–5.3s 主要花在 kernel + initrd 加载/解包** | 继续 P3+ 裁剪（`system/lib64` ~201MB、`system/bin` ~47MB）；或 P4 的 QEMU 快照/预热（`savevm/loadvm`，目标 ≤5s）。initrd 裁剪收益最直接。 |
| 中 | **`writefile` 协议整包 base64 + JSON 单行** | 1.33MB jar 约 120–140ms；大 jar（5MB+）按 2.3× 内存放大（jar→base64→JSON body）且 guest 侧整行 parse。可改分块/二进制传输（协议兼容性需评估）。 |
| 中 | **QEMU 内存默认 8192MB（C#）/6144MB（Rust）** | 3 桥空闲 QEMU WS 约 1.87GB；`--mem 4096` + 3 桥 guard 回归已通过。建议把 `ART_MEM_MB` 默认降到 4096（或 6144），释放宿主内存。 |
| 低 | **QEMU `-cpu max` vs `-cpu host` / `-smp`** | 实测两者冷启在噪声范围内（6.4–7.1s），`-cpu max` + `-smp 4` 保持即可；3 桥并发下 4 vCPU 有利。 |
| 低 | **`Qemu::shutdown` 无超时** | `kill()` 后直接 `wait()`；极端情况下可能卡住。建议加 5s 超时再强杀。 |
| 低 | **`jsonlite::escape` / `base64` 微优化** | 每次 `format!` 小字符串；`base64` 可查表批处理。相对 ART 耗时占比很小，暂不改。 |
| 低 | **多桥内存/CPU 争用** | 3 条 ART 各自初始化，错峰 2s 是折中；可按机器核数（`nproc`）动态选 1–3 桥。 |

## 复现 / 回滚

```powershell
# 1) 构建 Rust 宿主（需要 VS 开发者环境）
tools\build-art-host.bat

# 2) 用优化后的 init 重打 initrd 候选并启用（当前 QemuGuest 已是 slim2）
python tools\initrd\repack_art_init.py `
  --input QemuGuest/x86guest/art_initrd_x64.gz `
  --init tools/initrd/art_init_20261214.sh `
  --output .zwork/slim/art_initrd_slim2.gz
python tools/slim_initrd.py apply --candidate .zwork/slim/art_initrd_slim2.gz

# 3) 回滚
python tools/slim_initrd.py apply --restore
# 或用本轮的备份：.zwork/slim/art_initrd_slim1_prev.gz（旧 init、旧 gb.dex）
```

验证命令：

```powershell
# 单桥 guard 回归（应 SUMMARY failures=0）
backend\target\release\catclaw-art-host.exe --runtime-dir QemuGuest `
  --mem 6144 --smp 4 guard --jar <guard.jar> --class AiDjGuard --site rustprobe `
  --method categoryContent --args '["genre|comic_series","1",true,{}]'

# 3 桥启动测量：.tmp\bench_art_host.py 2 3（输出 handshake 与各桥 ready 时间）
```

## 备注

- `QemuGuest/` 与 `.zwork/` 都被 gitignore；`art_initrd_x64.gz` 的实际内容不进仓库。本仓库记录的是
  `tools/initrd/art_init_20261214.sh` 与重打包脚本，方便随时重放/合入外部 `CatClaw.Qemu` 仓库。
- 本轮修改与验证基于当前 `.zwork/slim/art_initrd_slim2.gz`（旧 gb.dex）。`gb.dex` 重建实验的
  产物在 `slim3/4/5`，已确认不可用，保留在 `.zwork/slim/` 仅作追溯，未部署。
