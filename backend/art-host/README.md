# catclaw-art-host（Rust 后端原型）

把 **Windows 宿主 → x86_64 Android 13 ART guest（libndk_translation 原生桥）** 这条通路
做成 Rust 可复用后端：拉起 QEMU(WHPX)、转发 guest DNS、走行协议连 guest 内 `bridge.Server`，
并能把 raw guard jar 写进 guest、`load`（ART 里 `System.load` 的 ARM64 so 由
`libndk_translation` 转译执行）、调用爬虫方法。

这是「后端使用 Rust」的第一步打样，目标不是立刻替换 `tools/ArtBridgeHost`（.NET），
而是先证明 **Rust 侧能把这条 ART/ARM 通路完整跑通**，并给出可复现的验收命令。

## 结论（2026-11-29 实测）

- Rust 能独立拉起 QEMU(WHPX) ART guest：**冷启到桥就绪 11.5–11.6 s**。
- 原生桥确实在工作（guest 串口审计）：
  - `artlaunch: PreInitializeNativeBridge = 1`
  - `artlaunch: InitializeNativeBridge = 1`
  - `artlaunch: IsSupported(/system/lib64/arm64/libc++.so) = 1`
  - `artlaunch: NativeBridgeLoadLibrary(arm64 libc++.so) = OK`
- 端到端 guard 链路（raw jar → writefile → load → call）：
  | 场景 | writefile | load | call |
  |---|---|---:|---:|---:|
  | 自起 VM + `YGPGuard.homeContent` | 166 ms | 846 ms | 5266 ms（首次含网络） |
  | 附着已有 guest + `YGPGuard.homeContent` | 110 ms | 734 ms | 214 ms |
  | 附着 + `AiDjGuard.homeContent` | 58 ms | 649 ms | 13 ms |
  | 附着 + `AiDjGuard.categoryContent` | 44 ms | 1 ms（已加载） | 923 ms |
- `categoryContent` 返回**真实片单**（18 条，含 `vod_name` / `vod_id` / `vod_pic`，片源为番茄小说 CDN），
  说明 ARM64 加固壳在 x86_64 ART + libndk_translation 下完成了原生解密与爬虫逻辑。
- 瘦身候选（2026-11-29，P3 Batch A）：initrd **390.9 MB → 211.3 MB**，
  自起冷启 **11.5 s → 7.5–8.2 s**，`YGPGuard.homeContent` / `AiDjGuard.categoryContent` 回归全过
  （详见 [docs/PLAN-20261129-art-guest-slimming.md](../../docs/PLAN-20261129-art-guest-slimming.md)）。

> 注：`homeContent` 对部分站点只返回分类、`list` 为空（站点语义如此），
> 验证真实列表请用 `categoryContent`。

## 组成

| 模块 | 作用 |
|---|---|
| `src/qemu.rs` | 按 C# 套件同款参数拉起 `qemu-system-x86_64.exe`（WHPX、x86guest 内核/initrd、slirp hostfwd 桥端口 + proxy 隧道），收集串口日志，退出时回收进程 |
| `src/dns.rs` | guest 没有 netd，bionic 不读 `/etc/resolv.conf`；`proppreload.so` 的 dnsshim 用 **TCP 两行协议**问宿主 `10.0.2.2:<ctrl>`（`Q <host>` → `A <ip…>` / `NX`），这里用宿主 resolver 代答 |
| `src/rpc.rs` | guest 桥的行协议客户端（一行一 JSON、`id` 匹配、跳过无 id 的 UI 上行事件） |
| `src/jsonlite.rs` | 只做转义 / `"ok":true` 判定 / `id` 提取，避免为几 MB 应答引入 JSON 库 |
| `src/base64.rs` | `writefile` 的 `data` 字段编码 |

零第三方依赖，编译产物 `backend/target/release/catclaw-art-host.exe`。

## 与 .NET `ArtBridgeHost` 对齐（drop-in 形态）

`serve` 子命令复刻 `tools/ArtBridgeHost` 的握手与生命周期：

```text
# 父进程启动 rust host，然后读两行：
PORT=<宿主可连的 guest 桥端口>
TUNNELS=proxy=<宿主 /proxy 隧道端口>;goproxy=<宿主 GoProxy 隧道端口>

# 父进程直接连 127.0.0.1:<PORT> 说桥协议；关闭 host 的 stdin ⇒ host 回收 VM 退出
```

已对齐：
- 无子命令时默认 `serve`（.NET `ArtBridgeHost` 被父进程无参启动）；带 `--attach` 时默认 `ping`；
- `PORT=` / `TUNNELS=` 两行握手（stdout 只有这两行，日志全走 stderr）；
- stdin EOF ⇒ 回收 QEMU（exit 0）；QEMU 意外退出 ⇒ host 退出码 2（父进程可据此重启）；
- **Windows Job Object kill-on-close**：host 被强杀时内核一并回收 QEMU（已实测 `Stop-Process -Force`）；
- 持久盘：`--data-image` 显式指定，或默认 `%LOCALAPPDATA%\CatClawVideo\art-guest-data.img`
  （`CATCLAW_ART_DATA=0` 关闭），与 .NET `QemuArtGuest` 的落点一致；
- 产品环境变量：`ART_RUNTIME_DIR` / `ART_MEM_MB`（与 .NET 宿主一致）；
- **多桥**：`CATCLAW_BRIDGES=2..8` 或 `--bridges N` —— guest cmdline `bridges=N`，副桥 hostfwd
  宿主端口自动探测（父进程仍只连主桥，与 .NET `ArtBridgeHost` 一致）；
- **adb 隧道**：默认 hostfwd→guest 5555（宿主端口打 stderr 日志），`CATCLAW_ART_ADB=0` 关闭；
- 运行时可指定 `--initrd` / `--kernel`，便于瘦身候选回归。

尚未对齐（接入 WinUI 前要补）：
- 默认 `virtio-gpu`（当前需 `--gpu` 手动开；.NET 宿主默认挂）；
- 副桥宿主端口未通过握手行暴露给父进程（.NET 同样未暴露）。

## 产品接入（WinUI，2026-11-30 已验证）

- `TvBoxRuntime.ResolveArtHostExe()` **默认优先 Rust 宿主**（输出目录 `catclaw-art-host.exe` →
  开发目录 `backend/target/release`），缺失时自动回落 .NET `ArtBridgeHost.exe`；
  `CATCLAW_ART_HOST=dotnet` 强制 .NET，`CATCLAW_ART_HOST=rust` 强制 Rust（缺失即报错），
  也可直接给 exe 路径；
- `CatClawVideo.Win.csproj` 的 `CopyRustArtHost(ToPublish)` 在构建/发布时把 Rust host 拷进输出目录；
- app 侧启动 Rust host 时沿用 `ART_RUNTIME_DIR` / `ART_MEM_MB` / `CATCLAW_BRIDGES`，无需改调用参数。

实测（真实 app，AiDj 守卫站点）：

```text
默认（未设 CATCLAW_ART_HOST）+ CATCLAW_BRIDGES=3：
  load-errors.log: ART 桥就绪 port=19600 proxy=19602 goproxy=19603   ← Rust host 端口
  qemu cmdline: hostfwd 7 条 / bridges=3 / adb 宿主端口 19630
  OK(ART) site=AiDj；homeContent 18109B / categoryContent 5790B（真实数据）
  强杀 CatClawVideo → catclaw-art-host 与 QEMU 全部回收（残留 0）

CATCLAW_ART_HOST=dotnet（回退验证）：
  ArtBridgeHost 进程 + gui cmdline bridges=3；homeContent/categoryContent 同样出真实数据；
  强杀 app → ArtBridgeHost / QEMU 全部回收（残留 0）
```

## A/B：Rust host vs .NET ArtBridgeHost（2026-11-29，同 guest/同站点）

`tools/ab_art_host.ps1`（2 轮取中位，AiDjGuard.categoryContent，均 exit=0、无 QEMU 残留）：

| 指标 | Rust host | .NET ArtBridgeHost |
|---|---:|---:|
| 启动→握手 | **11.58 s** | 12.75 s |
| writefile | 157 ms | 132 ms |
| load | 891 ms | 713 ms |
| categoryContent | 1298 ms | 1089 ms |

结论：启动略快，guard 链路在噪声范围内同级；两者都能驱动同一个 x86_64 ART + libndk guest。

## serve 模式实测（2026-11-29）

```powershell
# 终端 A
.\backend\target\release\catclaw-art-host.exe serve --runtime-dir .\QemuGuest
# 输出：PORT=19600 / TUNNELS=proxy=19602;goproxy=19603
# 终端 B（父进程视角）
.\backend\target\release\catclaw-art-host.exe --attach 127.0.0.1:19600 --timeout 30 guard ...
```

结果：`serve` 自起 VM → 握手 → attach 跑 `AiDjGuard.categoryContent`：load 780 ms / call 1.65 s，
返回 18 条真实片单；关闭 stdin 后 host exit=0、无残留 QEMU。该轮同时验证了
slim1 initrd（211 MB）+ 持久盘挂载。

## 构建

```powershell
.\tools\build-art-host.bat
# 产物：backend\target\release\catclaw-art-host.exe
```

（与 `tools/build-rust.bat` 同一套 VS 环境：本机 VS18 只有 `lib\onecore\x64`，脚本会按
`%VCToolsInstallDir%` 动态补 `LIB`。）

## 用法

```powershell
# 1) 自起 VM，只 ping（验证 QEMU/ART/桥就绪）
.\backend\target\release\catclaw-art-host.exe --runtime-dir .\QemuGuest ping

# 2) 附着到已在跑的 guest（例如 CatClawVideo 正开着的 ART guest 副桥）
.\backend\target\release\catclaw-art-host.exe --attach 127.0.0.1:18644 ping

# 2b) 用候选 initrd 回归（瘦身/重建后先在这里过一遍，再动部署文件）
.\backend\target\release\catclaw-art-host.exe --initrd D:\Code\CatClawVideo\.zwork\slim\art_initrd_slim1.gz ping

# 3) guard 端到端：raw jar → writefile → load → homeContent
$jar = "$env:LOCALAPPDATA\CatClawVideo\jars-http\633e21981a60-b8dd1a2814d9e09181f679d3ef09eb6e.jpg.jar"
.\backend\target\release\catclaw-art-host.exe --runtime-dir .\QemuGuest guard `
  --jar $jar --class YGPGuard --site rustprobe --method homeContent

# 4) 取真实列表（categoryContent）
.\backend\target\release\catclaw-art-host.exe --attach 127.0.0.1:18644 guard `
  --jar $jar --class AiDjGuard --site rustprobe2 `
  --ext '{"type":"video","name":"短剧","danMu":false}' `
  --method categoryContent --args '["genre|comic_series","1",true,{}]'
```

退出码：`0` 全部成功；`1` 参数/环境错误；`2` 某一步桥调用失败。

## 现状边界

- 只实现单桥（guest 侧 `bridges=1`）；多桥 hostfwd / 连接池未接。
- 无持久数据盘、无 GPU、无 adb 隧道（参数已预留，默认关）。
- 不转发 UI 上行事件（`ui-dialog` / `ui-qr` / `ui-rows`），也不上报 `TUNNELS=`
  （guest 代理端口改写还没接）——这两项是把 .NET `ArtBridgeHost` 换掉前必须补的。
- `--ext` 是原样透传（JSON 对象/字符串），不做站点配置解析。
- 崩溃/重启监督器未做（guest init 自带的桥监督仍在，但 Rust 侧不重启 VM）。

## 下一步建议

1. **补齐替换 .NET 宿主所需的协议面**：`TUNNELS=proxy=…;goproxy=…` 行、UI 事件转发、
   多桥连接池、持久盘 / GPU / adb 参数 → 即可在 WinUI 侧切换后端。
2. **native bridge 细粒度自检**：编一个最小 ARM64 `.so`（JNI_OnLoad + RegisterNatives +
   字符串/加密往返），在 `load` 前先跑一遍，把 `libndk_translation` 回归钉进构建验收
   （与 `img_check` 一起跑）。
3. **性能对比**：Rust host 的启动/转发开销 vs 现有 .NET `ArtBridgeHost`，再决定是否整体替换。
4. 需要的话，把本 crate 的 guard 自测做成 `cargo test` / CI 任务。
