# 代码审计与清理报告（2026-10-22）

> 目标：扫描全部代码，清理死代码与过期文件，并检查是否有可优化之处。
> 范围：`CatClawVideo.Core` / `.Data` / `.Stream` / `.Maui`（239 个 .cs / 约 69500 行，26 个 .xaml，14 个 Java）+ 构建脚本/资源/本地残留。
> 方法：全仓词边界引用计数（排除 ORM 反射 / System.Text.Json DTO / XAML 绑定 / DI / 源生成器）+ 编译警告分诊 + 两份只读扫描报告交叉验证 + 每次改动后**全量重建**校验。

## 一、清理成果

| 类别 | 数量 | 说明 |
| --- | --- | --- |
| 重复/分叉代码 | **22 个文件** | `CatClawVideo.Maui/Providers/` 曾与 `Core/Providers/` 重复（19 个字节完全相同）；CS0436 类型冲突警告 **432 → 0** |
| 死代码（成员） | **30+ 处** | `Core/Models/TvBoxConfig.cs` 整文件(261 行)、`Core/Services/BtStats.cs` 整文件、`VideoDatabase` 5 个被取代查询、`DownloadDetailPage` BT 文件面板(75 行)、`DownloadManager` 3 个死方法、`WindowDragHelper` 永久关闭的指针兜底(112 行) 等 |
| 已移除功能的残留 | **约 200 行** | 插帧/超分整线：mpv 两段不可达分支 + 重源保护 + 4 个惰性桩 + 浮层死分支 |
| 过期文件 | **10 个** | `prototype/` 7 个设计稿、`run_reopen.txt`、`tools/stream-probe/t3-capture.h264`、零引用图标 **30 个** |
| 本地可再生垃圾 | **约 786 MB** | 仓库根 `APKINDEX*/base/initrd.cpio/pkg_initrd.gz/dump/`（33MB）+ `CatClawVideo.Maui/build/`（753MB，未跟踪） |
| 代码净变化 | **−11500 行左右** | 5 轮清理累计（含删除文件） |

### 提交记录
- `cf5e048` 删 22 个重复/死拷贝 + 9 处死代码 + 过期文件
- `bb5b8c2` 修 Android 目标长期编译不过（`SyncStatsOverlay` 缺 `#if WINDOWS`）
- `1ab76f7` 合并 `SpiderVodProvider` 双份到 Core（**恢复从未生效的线路重排热修**）
- `d9c5029` Core/Data/Stream 21 个死成员 + 插帧/超分残留 + 30 个零引用图标
- `7bdfdd1` 下载模块死代码 + **修好速度图恒空** + `bt.log` 轮转
- `a9b7e5a` 弃用 API 迁移（源码侧 CS0618 → 0）+ 4 处真实空引用风险
- 本轮：CS0108 / CS8618 / CS1570 全部清零

## 二、清理中发现并修好的真 bug（不是死代码，是功能坏了）

1. **「线路稳定重排」热修从未生效** —— `SpiderVodProvider` 双份，Maui 副本在编译时遮蔽 Core 版，10-19 的修复没跑；合并后日志实证 `[线路] 已重排`。
2. **Android 目标长期编译不过** —— `WatchPage` 调 Windows-only 的 `SyncStatsOverlay` 没加 `#if WINDOWS`。
3. **下载速度图恒空** —— `PushSpeedSample` 全仓无调用方，绑定的 `SpeedHistory` 永远是空数组。
4. **`bt.log` 无上限** —— 实测 167.8 MB；已加 32MB 上限 + 单份轮转，实测 `bt.log 167.8MB → bt.1.log`。
5. **下载任务详情页逐文件面板整体不可达** —— `_lastStats` 恒 null，按钮点了没反应；已换成说明文案。

## 三、剩余警告分诊（全量重建 112 条）

| 类别 | 条数 | 结论 |
| --- | --- | --- |
| CS0618 弃用 API | 40 | **全部在 `obj/**.g.cs` 生成代码**（MAUI 源生成器产物），源码侧已归零；等 MAUI 升级 |
| CS8602/8601/8603/8625/8604 可空性 | 约 64 | 集中在 `SpiderVodProvider`、`WebDavService`、`SpiderProxyServer`、`MauiProgram`；多数位于 try/catch 兜底路径，机械加 `!` 会掩盖风险 → 建议按模块逐个处理 |
| CS0108 / CS8618 / CS1570 | **0** | 本轮全部修完 |
| 其它 | 约 8 | `CS0436` 已为 0；剩余为多目标框架重复计数 |

### `.Result / .Wait()` 审计结论
源码 10 处：3 处是 `SemaphoreSlim.Wait()`（误报）；其余均在 `WaitForExitAsync` / `Task.WhenAny` 之后读取、或已完成才读 —— **无死锁风险，不改**。

## 四、可优化项（按收益排序，尚未实施）

1. **拆分超大文件**（可读性/编译增量收益明显）：
   `Pages/WatchPage.xaml.cs`（3500+ 行）、`Providers/JavaSpiderRuntime.cs`（3000 行）、`Platforms/Windows/Mpv/MpvVideoBackend.cs`、`Pages/SettingsPage.xaml.cs` —— 建议按「播放控制 / 换源 / 弹幕 / 诊断」拆 partial。
2. **开启分析器持续防死代码**：csproj 加 `<AnalysisLevel>latest-recommended</AnalysisLevel>` +`EnforceCodeStyleInBuild`；当前只会抓到编译器级 `CS0169/CS0414/CS0067`，public 死成员需要 IDE0051/CA1822 这类分析器。
3. **`Task.Run` 85 处**：建议 spot-check 是否把 IO 密集（网络/文件）包进了线程池任务；MAUI 上 `Task.Run` + `MainThread.BeginInvoke` 的组合容易在热路径上堆消息队列（本轮已修一处类似的 UI 队列风险注释）。
4. **Core/Maui 仍共享 4 个 Provider 文件**（Maui 侧是超集）：可把差异（首页推荐缓存 / 磁力失败原因 / 坏地址兜底 / detail 诊断）提升为 Core 接口的默认实现，最终只剩一份。
5. **诊断包体积**：`bt.1.log` 仍可能到 32MB；导出诊断包前建议做一次裁剪（只保留最近 N 行 + 关键字行）。
6. **Android 打包链路**：C# 编译已通过，卡在 `java.exe`（Xamarin.Android 打包阶段，`MSB6006`）—— 属工具链/JDK 配置问题，建议单独排查，不属代码清理范围。

## 五、复核方式

```powershell
# Windows 全量重建（0 error / 112 warnings）
dotnet build CatClawVideo.Maui\CatClawVideo.Maui.csproj -c Debug -f net11.0-windows10.0.26100.0 --no-incremental
# Android 的 C# 编译（CS1570/CS 错误均为 0；后续 java 打包失败属工具链）
dotnet build CatClawVideo.Maui\CatClawVideo.Maui.csproj -c Debug -f net11.0-android
```

证据文件：`%APPDATA%\CatClawVideo.debug\logs\bt.log` / `watch-debug.log`（换源、线路重排、拖拽区、日志轮转都有落盘）。

## 六、收尾（第 6 轮补充）

最后一轮把两份扫描报告里剩下的「0 调用方」公共成员清完，并把仍要保留的逐条写清理由：

| 已删除 | 说明 |
| --- | --- |
| `PlaybackControlBar.FocusSeek` / `SeekBarView.TrackThickness` | 无调用方（焦点环由内部 OnFocus 画） |
| `MpvRenderHost.GetBufferHandle` | 无调用方（日志直接用 `fb.GLFrameBufferHandle`） |
| `DolbyVisionDetector.ProbeFile` / `Ascii` | 本地文件 DV 探测已无入口（在线走 `ProbeAsync`） |
| `JavaSpiderRuntime.EnsureThunderVmAsync` / `CanProvideThunderVm` / `WarmUpAsync` / `BatchSearchAsync` / `CachedJarPathOf` / `ClassNameFor` / `ThunderMergeInitrdName` | 全部无调用方；聚合搜索实际走 `Core.SpiderBridgeClient.StartBatchSearchAsync` |
| `DanmakuOverlay.FrameSeconds` / `WallCard.WallSection` / `IJsRuntimeService.EnsureLoaded` / `IThemeService.AvailableThemes` / `DarkModeSetting.FollowSystem` / `CatClawSourceWebRules.DetailTitle` | 0 引用（外观设置已下线、DTO 字段从未被读取） |
| `Core.Providers.NullWebSniffer` + `MauiProgram` 的 `#else` 分支 | 项目只有 ANDROID/WINDOWS 两个 TFM ⇒ `#else` 永不编译；分支已换成 `#error` 明确表态 |

明确**保留**（有意为之，不算死代码）：

- `WebDavService.ListAllFilesAsync` 等 6 个公开辅助方法 —— 注释自述「留给整库扫描/外部调试」，属对外保留 API；
- `TvBoxConfigStore.ApplyHostMap` —— hosts 镜像替换尚未接线（采集已做），保留待接线；
- `LiveSourcePrefs.ShowNetSpeed` —— 注释明确「v1 未接入，保留」；
- `CodecSupport.Enable` —— 解码器交付点的预留开关；
- `MpvLib` 的 interop 结构与常量（约 20 个）—— 与 mpv C API 一一对应，删了下次对接要重抄。

### 最终状态（证据）

```
Windows 全量重建 : 0 error / 112 warnings
Android C# 编译  : 0 error（java.exe 打包阶段失败，属工具链，非代码）
源码侧 CS0618 / CS0108 / CS8618 / CS1570 : 全为 0
代码净变化       : 从清理开始算起 约 −11600 行（含删除文件）
```
