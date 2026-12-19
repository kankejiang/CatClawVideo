# QemuGuest（QEMU ART guest 运行时）

Windows 上承载 **x86_64 Android 13 ART guest**（爬虫桥 / TVBox jar 壳解壳 / 直播源）的 QEMU 运行时，
随应用分发到 `<app>/QemuGuest/`。宿主侧实现见 `CatClaw.Qemu/src/CatClaw.Qemu/`
（`QemuArtGuest.cs` / `QemuHostRuntime.cs` 等），guest 侧构建工具链见 `CatClaw.Qemu/guest/qemu-src/`。

> **当前载荷：`CatClaw.Qemu` Release `vm-assets-v2` 的 `qemu-guest-win64.zip`（2026-12-18）**。
> 解压后即本目录：**155 个文件 / 345.85 MB（362,636,125 字节）**，不含任何 `*.bak` / `*.pre-*` 备份。
> 取件：主仓库根目录 `pwsh tools/fetch-assets.ps1`（或 `-SkipMpv` 只取 QemuGuest）；
> 清单 `CatClaw.Qemu/tools/assets.json` 按 size + SHA256 校验。
> 旧的 `vm-assets-v1`（2026-10-03，原版 initrd 416.15 MB，整包 549.55 MB）已被 v2 取代，仅留作回滚。

> **2026-10-03 起只剩 x86 线**：aarch64/TCG 旧线（`qemu-system-aarch64.exe`、`pkg_kernel`、
> `pkg_initrd.gz`、`art_initrd.gz`、`art_initrd_merged.gz`）已退役，不再随包。
> ⚠ **必须有硬件虚拟化（WHPX）**：x86 线只认 WHPX，不可用直接判引擎不可用，无软件模拟兜底。

| 文件 | 说明 | sha256（前 16 位） |
|---|---|---|
| `qemu-system-x86_64.exe` | QEMU win64（x86_64 系统模拟） | `47d57a6072e0bb3b` |
| `share/` | 43 个 QEMU 运行时件（PC BIOS 等，x86 直启必需） | — |
| 其余 110 个 DLL | QEMU 依赖（**图形栈已裁剪**：libGLESv2×3 / libEGL×2 / libvk_swiftshader 共 6 个 DLL 已移除，`-nographic` 无头运行不需要；其余硬依赖经存活探测确认保留） | — |
| `x86guest/vmlinuz-6.1.0-50-amd64` | Debian 6.1 内核（含 binder_linux.ko，init 负责 insmod） | `653421d9774c0de2` |
| `x86guest/art_initrd_x64.gz` | **slim2 + ui_stub 修复（2026-12-19）**：slim2 基础上把 `/ui_stub.dex` 换成用当前 JavaBridge 源码重建的版本（240 桩类，含 `Intent.setData(Uri)`，修夸父扫码登录在 ART 里的 `NoSuchMethodError`）。**211.38 MB（221,608,484 字节），解压 518,903,376 字节**。 | `1110fa3b50b56eca` |

**slim2 initrd 是怎么来的**：2026-11-29 的瘦身把 initrd 从 416.15 MB 压到 211.3 MB（`docs/PLAN-20261129-art-guest-slimming.md`），
2026-12-14 再用 `tools/initrd/art_init_20261214.sh` 重打 `/init`（`tools/initrd/repack_art_init.py`；
slim3/4/5 为 gb.dex 重建实验，已确认不可用、未部署）——修持久盘首启格式化兜底、去固定 `sleep 1`、
多桥错峰 `bdelay` 2s、逐桥 `CATCLAW_GUARD_PORT` 等；`-Ximage` / verifier 补丁也已在内。
冷启/多桥实测见主仓库 `docs/ART-VM-性能优化.md`（三桥约 29s→11s、单桥握手 6.6–6.9s）。

⚠️ **guest initrd 里两条同名条目**：`artlaunch` 与 `system/bin/artlaunch` 是**两条独立条目**，
init 起的是**后者**。改 `artlaunch` 必须两条一起换（用 `replace_initrd_entries.py`），
只换一条等于什么都没改。

⚠️ **崩溃现场链路（2026-10-05 起常开）**：`artlaunch` 的信号哨兵默认开着，崩溃现场写
`/data/catclaw/sig-crash.log`（stderr 只留前 6 行指路牌）。`/data` 是持久 ext4 数据盘 ——
**换 initrd 时别把持久盘逻辑改回去**（`/init` 里的 crc16 修复是挂盘前提）。
自检开关 `CATCLAW_SIGTEST=<秒>` 只在实验时设。

⚠️ **slim2 里的 `gb.dex` 仍是 11 月 8 日前的旧版**（294 KB / 253 类）——重建 gb.dex 前先读
`docs/ART-VM-性能优化.md` 的「发现但未在本轮实施的问题」；不要直接拿当前 `bridge.jar` 重打。

⚠️ **2026-12-19：`/ui_stub.dex` 是手工补过的**。slim2 原包里的那份是 10-11 的旧构建（201 类），
`android.content.Intent` 没有 `setData(Uri)` → 玩偶「夸父原1」等夸父盘线路的扫码登录线程
抛 `NoSuchMethodError: setData(Landroid/net/Uri;)` 静默死掉（只弹「登录超时，请重新扫码」，
host 端 28s 超时）。已用当前 JavaBridge 源码重建（`.zwork/uistub-new/ui_stub.dex`，240 类 /
202,940 B，`build_gb_dex.build_ui_stub_dex`）并用 `tools/b1-build/inject_dex.py` 注入本 initrd；
原 slim2 备份在 `.zwork/art_initrd_x64.slim2-pre-uistub-20261219.gz`。`gb.dex` 未动（仍 294,284 B）。
注意：GitHub `vm-assets-v2` 的 zip 里还是旧 ui_stub，重新拉资产会覆盖这个修复。

⚠️ **端口约定**：桥监听 `18600`（TCP 行协议），guest 以 `10.0.2.2` 回连宿主控制/媒体口。
改端口需重新组装 initrd，并同步宿主 `QemuArtGuest` 的对应常量。

⚠️ **进程生命周期**：QEMU 只由应用按需启动（懒启动），空闲自动回收；子进程挂在
KillOnClose 的 Job Object 上，应用退出/崩溃不会留下孤儿 VM。桥进程 139 死由 guest 内
init 监督器原地重启（VM 与 `/data` 不动），宿主无需重启 VM。
