# QemuGuest（QEMU ART guest 运行时）

Windows 上承载 **x86_64 Android 13 ART guest**（爬虫桥 / TVBox jar 壳解壳 / 直播源）的 QEMU 运行时，
随应用分发到 `<app>/QemuGuest/`，宿主侧实现见 `CatClaw.Qemu/src/CatClaw.Qemu/Services/QemuGuest/`，
guest 侧构建工具链见 `CatClaw.Qemu/guest/qemu-src/`。

> **2026-10-03 起只剩 x86 线**：aarch64/TCG 旧线（`qemu-system-aarch64.exe`、`pkg_kernel`、
> `pkg_initrd.gz`、`art_initrd.gz`、`art_initrd_merged.gz`）已退役，不再随包。
> ⚠ **必须有硬件虚拟化（WHPX）**：x86 线只认 WHPX，不可用直接判引擎不可用，无软件模拟兜底。

| 文件 | 说明 | sha256（前 16 位） |
|---|---|---|
| `qemu-system-x86_64.exe` | QEMU win64（x86_64 系统模拟） | `47d57a6072e0bb3b` |
| `share/` | 43 个 QEMU 运行时件（PC BIOS 等，x86 直启必需，aarch64 不需要） | — |
| 其余 110 个 DLL | QEMU 依赖（**图形栈已裁剪**：libGLESv2×3 / libEGL×2 / libvk_swiftshader 共 6 个 DLL 已移除，`-nographic` 无头运行不需要；其余硬依赖经存活探测确认保留） | — |
| `x86guest/vmlinuz-6.1.0-50-amd64` | Debian 6.1 内核（含 binder_linux.ko，init 负责 insmod） | `653421d9774c0de2` |
| `x86guest/art_initrd_x64.gz` | guest initrd = busybox 基座 + Android 13 子集 + ART 13 + ndk_translation + 桥（`gb.dex`/`ui_stub.dex`）+ `artlaunch`；由 `tools/x86guest/mk_x86_initrd.sh` 组装、条目级注入见 `tools/initrd/replace_initrd_entries.py`；发行前以 gzip -9 重压缩（解压后内容 sha256 `bf859d794a5bc560…`，与 .pre-verifier 备份解压内容一致） | `3197c2b765f74f78` |

合计 155 个文件 / 524.1 MB。

⚠️ **guest initrd 里两条同名条目**：`artlaunch` 与 `system/bin/artlaunch` 是**两条独立条目**，
init 起的是**后者**。改 `artlaunch` 必须两条一起换（用 `replace_initrd_entries.py`），
只换一条等于什么都没改。

⚠️ **崩溃现场链路（2026-10-05 起常开）**：`artlaunch` 的信号哨兵默认开着，崩溃现场写
`/data/catclaw/sig-crash.log`（stderr 只留前 6 行指路牌）。`/data` 是持久 ext4 数据盘 ——
**换 initrd 时别把持久盘逻辑改回去**（`/init` 里的 crc16 修复是挂盘前提，见
`docs/调试报告-网盘登录持久化-20261005.md`）。自检开关 `CATCLAW_SIGTEST=<秒>` 只在实验时设。

⚠️ **端口约定**：桥监听 `18600`（TCP 行协议），guest 以 `10.0.2.2` 回连宿主控制/媒体口。
改端口需重新组装 initrd，并同步宿主 `QemuArtGuest` 的对应常量。

⚠️ **进程生命周期**：QEMU 只由应用按需启动（懒启动），空闲自动回收；子进程挂在
KillOnClose 的 Job Object 上，应用退出/崩溃不会留下孤儿 VM。桥进程 139 死由 guest 内
init 监督器原地重启（VM 与 `/data` 不动），宿主无需重启 VM。
