# 计划：ART guest 瘦身 + Rust 后端推进（2026-11-29）

> 老方案（WSL + qemu-user 轻量 ARM 层、aarch64 TCG、迅雷独立 VM、Waydroid/模拟器）已退役。
> 本文只描述**现行**架构：Windows → QEMU(WHPX) x86_64 Android 13 ART guest →
> `libndk_translation` 原生桥 → ARM64 加固壳 / binfmt runner → Rust/.NET 宿主桥。

## 目标与状态

| 指标 | 基线 | 目标 | 当前 |
|---|---|---|---|
| 本地 `QemuGuest/` 体积 | 1.31 GB（3 份 initrd） | ≤ 550 MB | **525 MB**（已删重复副本） |
| initrd 体积 | 390.9 MB | ≤ 250 MB | **211.3 MB（-46%，已启用）** |
| 冷启到桥就绪 | 11.5 s | ≤ 12 s，目标 ≤ 10 s | **7.5 s（-35%，已启用）** |
| guard 回归 | YGP/AiDj load + AiDj 片单 | 每批裁剪都通过 | ✅ YGP.homeContent、AiDj.categoryContent（18 条真实数据）；2026-12-10 复测全站搜索 12/12 |
| guest 内存 | ~600 MB WS（上限 8 GB） | 上限 3 GB 通过 | 待 P4 |

## 阶段

### P0 清理过期文档/实验产物 ✅（2026-11-29）
- 删除：`docs/` 两篇旧报告、`JavaBridge/armlayer/*.md`（11 篇）、`JavaBridge/qemu-src/README.md` + 2 个示例日志、
  `CatClawVideo.Stream/README.md`、4 个旧工具 README、`.codebuddy/.trae` 旧计划、根 `sources.txt`；
- `.zwork` 旧 initrd/日志/armmini 产物清理：1,565 MB → 118 MB（保留 libart/ndk 补丁件与脚本）。

### P1 基线 + 工具 ✅
- Rust host 新增 `--initrd` / `--kernel`（快速回归任意候选，7.5–12 s/轮）；
- 修正 Rust host 的 guest DNS：不是 UDP DNS 转发，而是 **TCP 两行协议** `Q <host>` → `A <ip…>` / `NX`
  （与 `CatClaw.Qemu.ArtDnsServer` 对齐）；
- `tools/slim_initrd.py`：`list`（条目/体积/目录聚合）+ `slim`（前缀/正则裁剪 + 流式重打包）。

### P1.5 原生桥宿主 parity（Rust，2026-11-29 追加）
- ✅ `serve` 模式：`PORT=` / `TUNNELS=` 两行握手、stdin EOF 回收 VM（exit 0）、
  QEMU 意外退出 exit=2（已用杀 qemu 子进程验证）；
- ✅ Windows Job Object kill-on-close：host 被 `Stop-Process -Force` 时 QEMU 一并回收（实测无残留）；
- ✅ 持久盘：`--data-image` 或默认 `%LOCALAPPDATA%\CatClawVideo\art-guest-data.img`（`CATCLAW_ART_DATA=0` 关）；
- ✅ A/B（`tools/ab_art_host.ps1`，2 轮中位，同 guest/同 guard 站点）：
  Rust vs .NET —— 启动→握手 **11.58 s vs 12.75 s**；writefile 157 vs 132 ms；
  load 891 vs 713 ms；categoryContent 1298 vs 1089 ms；两者均 exit=0、无 QEMU 残留；
- ✅ 产品接入（2026-11-30）：`TvBoxRuntime` **默认优先 Rust 宿主**（缺失回落 .NET，
  `CATCLAW_ART_HOST=dotnet` 强制回退）；csproj 构建时把 Rust host 拷进输出目录；
  真实 app 实测（AiDj，`CATCLAW_BRIDGES=3`）：`ART 桥就绪 port=19600`、
  qemu hostfwd 7 条 / bridges=3 / adb 隧道 19630、homeContent 18109B / categoryContent 5790B；
  强制 dotnet 回退同样出真实数据；两种宿主强杀 app 后均级联回收（残留 0）；
- ⏳ 未对齐：默认 `virtio-gpu`（需 `--gpu`）、副桥端口未暴露给父进程（.NET 同）。

### P2 发布瘦身 ✅（本仓库侧）
- 删除 `QemuGuest/x86guest/art_initrd_x64.orig.gz` / `art_initrd_diag.gz`（约 780 MB）；
- `QemuGuest/` 1.31 GB → 525 MB（单份官方 initrd）；
- 外部 `CatClaw.Qemu` 打包脚本的同步清单：只带 `art_initrd_x64.gz` + 内核 + qemu 依赖。

### P3 initrd 裁剪 — Batch A ✅
丢弃 376 条 / 305.4 MB（未压缩）；保留 1851 条 / 494.6 MB。

| 丢弃项 | 体积 |
|---|---|
| `b1/`（mesa/android-stack/weston 旧构建产物） | 101.8 MB |
| `system/framework/oat/`（预编译 odex） | 82.6 MB |
| `system/framework/x86/`（旧 boot 镜像） | 21.1 MB |
| `data/dalvik-cache` | 21.0 MB |
| `apex/*/lib/`（32 位，共 5 个 apex） | 23.3 MB |
| `system/lib/`（32 位 x86） | 15.8 MB |
| 根 `qemu-aarch64-static` + `bin/qemu-aarch64-static` | 28.2 MB |
| `thunder-arm/`（旧迅雷 ARM harness） | 10.7 MB |
| `harness` / `fty.jar` / `init.orig.bak*` / `thunder-data` | ~1 MB |

回归（slim1，Rust 自起 VM、WHPX、6 GB/4 vCPU）：
- 桥就绪 **7.5 s / 8.2 s**（基线 11.5 s）；
- `YGPGuard.homeContent`：writefile 133–150 ms、load 668–701 ms、call ok；
- `AiDjGuard.categoryContent`：load 701 ms、call 1.7 s，返回 **18 条真实片单**。

产物：`.zwork/slim/art_initrd_slim1.gz`（211.3 MB，gitignored）。

### P3 Batch A 启用 ✅（2026-12-10）
**slim1 已切为默认**（此前一直是「已构建、未替换」状态，实际跑的还是 390.9 MB 原版）。
新增 `tools/slim_initrd.py apply` 子命令把「构建候选」和「启用候选」分开（原 `slim`
只产出候选，运行时读的是 `QemuGuest/x86guest/art_initrd_x64.gz`）：

```
python tools/slim_initrd.py apply            # 启用 .zwork/slim/art_initrd_slim1.gz
python tools/slim_initrd.py apply --restore  # 回滚到 .gz.bak 原件
```

⚠ `QemuGuest/` 来自外部 CatClaw.Qemu 资产且被 gitignore。**2026-12-18 起 `vm-assets-v2` 已是瘦身后的
slim2**，`tools/fetch-assets.ps1` 拉到的就是 slim 版（此前「重新跑会覆盖回原版、拉完要再 `apply`」已过时）。

实测（Ryzen 5 5600 / WHPX / 6 GB / 4 vCPU，宿主侧 `guest 桥就绪，用时 X s`，各 3 次）：

| initrd | 体积 | 各次 | 平均 |
|---|---|---|---|
| 原版 gzip | 390.9 MB | 11.5 / 11.5 / 11.5 | **11.5 s** |
| slim1 | **211.3 MB** | 7.5 / 7.5 / 7.5 | **7.5 s** |

→ **冷启快 4 秒（-35%），体积小 46%**。

功能回归（关键词「繁花」全站搜索）：**12/12 站点全部命中，零装载失败**
（点我切源/MDrive/alllive/玩偶/MTV1/爱刷/粤迷/seed/韩剧/厂长/YGP/光影）。

补充：试过「不裁剪 + 改未压缩 cpio」（682.5 MB）也能到 7.5 s，但体积是 slim1 的
3.2 倍，且打包后反而更小（gzip -mx1 → 310.9 MB）—— 收益相同、代价更高，**不采用**。

### P3+ 后续批次（待做）
1. `system/bin/` 仅保留 `linker*` / `artlaunch` / ndk runner / tcpfwd 等必需项（47 MB）；
2. `system/lib64/` 去掉图形/音频/相机等无关大库（surfaceflinger/libhwui/libpdfium…，201 MB）；
3. `data/catclaw/art/lib/` 播放器库（ijkffmpeg/cronet/p2p，~20 MB，需先确认 pvideo 不用）；
4. 未在 BCP 的 framework jar（services.jar 等）；
5. 每批都跑 `ping + YGP + AiDj`，失败即回滚。

### P4 内存/启动优化（待做）
- guest 上限 8 GB → 3 GB（再试 2 GB）；
- `-smp` 4 → 2；
- 可选：QEMU 快照/预热（savevm/loadvm），目标冷启 ≤ 5 s。

### P5 交付与文档（待做）
- `docs/ARCHITECTURE.md`（现行 ART/libndk 通路 + 宿主协议 + 约束）；
- 重写根 `README.md`（去掉 MAUI/mpv/y456y/WinUI 竖切旧描述）；
- `QemuGuest/PROVENANCE.md` 改 UTF-8 并更新哈希/体积；
- CHANGELOG 记一笔；
- Rust host parity 清单（TUNNELS / UI 事件 / 多桥 / 持久盘）留给下一阶段。

## 验收（每阶段结束）

1. `catclaw-art-host guard --jar <guard.jar> --class YGPGuard` → `load ok=true`；
2. `catclaw-art-host guard ... --class AiDjGuard --method categoryContent --args '["genre|comic_series","1",true,{}]'` → `list` ≥ 10 条；
3. 启动/体积/内存数据进报告；
4. 失败可回滚（保留原 initrd + 每批产物带批次名）。

## 风险与约束

- 裁剪可能破坏 ART/linker/bionic/ndk 的隐式依赖 → Rust host 快速回归；
- 现行 initrd 由外部 `CatClaw.Qemu` 构建，最终发布打包需同步外部仓库；
- 工作区中 Android 相关文件有其他改动，本计划不触碰。
