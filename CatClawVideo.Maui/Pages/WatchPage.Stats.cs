#if WINDOWS
namespace CatClawVideo.Maui.Pages;

/// <summary>
/// 左上角播放状态浮层（2026-10-18 用户要求）：
/// <code>
/// 源 25.00fps · 1920×1080
/// 出 60.00fps · 2560×1080      ← 仅当开了插帧/超分时出现
/// </code>
/// <para>全部取**真实**数值：源尺寸/帧率来自 mpv 的 video-params 与 container-fps，
/// 输出帧率来自 estimated-vf-fps（插帧生效时它真的会涨），输出尺寸来自 osd-dimensions
/// （超分生效时就是放大后的显示表面）。没出画时给占位，不编数字。</para>
/// <para>显隐与底部控件条一致：WatchPage 在切 ControlBar.IsVisible 的同一处调 SyncStatsOverlay。</para>
/// </summary>
public partial class WatchPage
{
    private IDispatcherTimer? _statsTimer;
    private long _lastStatsLogMs;   // 临时诊断用的节流

    private void SyncStatsOverlay(bool visible)
    {
        try
        {
            StatsOverlay.IsVisible = visible;
            if (!visible) { _statsTimer?.Stop(); return; }
            UpdateStatsOverlay();
            _statsTimer ??= CreateStatsTimer();
            _statsTimer.Start();
        }
        catch { }
    }

    private IDispatcherTimer CreateStatsTimer()
    {
        var timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) => UpdateStatsOverlay();
        return timer;
    }

    private void UpdateStatsOverlay()
    {
        try
        {
            // ★ 2026-11-04：必须**先判内核**再判统计。
            //   走 FFmpegInteropX / 原生 MF 时根本没有 mpv 实例，ReadStats() 恒为 null ——
            //   原顺序会让「画面正常在播」的状态浮层一直显示「尚未出画…」
            //   （用户截图反馈：已经出画面了还提示没有画面）。
            if (!Platforms.Windows.VideoPlayerViewHandler.ActiveKernelIsMpv)
            {
                // ★ 2026-11-04：mpv 已不随包 ⇒ 浮层要能在 MF/FFmpeg 内核下显示真实视频信息。
                //   分辨率/编码来自 FFmpegInteropX 的 VideoStreams（Handler 就绪时写入）。
                var brief = Platforms.Windows.VideoPlayerViewHandler.MfVideoBrief;
                StatsOverlayText.Text = string.IsNullOrEmpty(brief)
                    ? "MF 兼容内核（等待视频信息…）"
                    : brief + "\nMF 兼容内核";
                return;
            }

            var stats = Platforms.Windows.Mpv.MpvVideoBackend.Current?.ReadStats();
            if (stats is not { } s)
            {
                // mpv 在用、但还没解出视频帧（或正在切换）：说明是"等待出画"，不是"没有画面"
                StatsOverlayText.Text = "mpv 内核 · 等待出画…";
                return;
            }

            // 临时诊断（2026-10-18 自测）：把 mpv 原始数值一起记进 bt.log，用来判定
            // estimated-vf-fps 到底反不反映 lavfi 插帧的实际输出（浮层读数曾与源帧率一样，可疑）。
            if (Environment.TickCount64 - _lastStatsLogMs > 3000)
            {
                _lastStatsLogMs = Environment.TickCount64;
                Maui.Services.BtFileLog.Write(
                    $"[stats] 源={s.SrcW:0}x{s.SrcH:0}@{s.SrcFps:0.##} 出={s.OutW:0}x{s.OutH:0}@{s.OutFps:0.##} " +
                    ""
                    + $"实际={Platforms.Windows.Mpv.MpvVideoBackend.Current?.AchievedFps:0.##}fps | {Platforms.Windows.Mpv.MpvVideoBackend.Current?.DescribeFilters()}");
            }

            var src = $"源 {s.SrcFps:0.##}fps · {(long)s.SrcW}×{(long)s.SrcH}";

            // ⚠ 诚实优先（2026-10-18 自测修正）：jav 的 estimated-vf-fps 在 vo=libmpv 这条链上
            //   读不出 lavfi 插帧的实际输出（实测始终等于源帧率），拿它当"出 xx fps"是**假数据**。
            //   同时在 MF 兼容内核下根本不该读 mpv 的数值。所以：
            //   ① 非 mpv 内核 → 明确写出来，不给数；
            //   ② mpv 内核 → 源帧率给真实值（container-fps），插帧显示**目标**并注明档位，
            //      尺寸给真实的显示面（osd-dimensions）。没有一句是编的。
            if (!Platforms.Windows.VideoPlayerViewHandler.ActiveKernelIsMpv)
            {
                StatsOverlayText.Text = src + "\nMF 兼容内核（不读 mpv 数值）";
                return;
            }

            // 插帧/超分已整线移除 → 只报「源」、「真·实际上屏帧率」、「显示面」，不编任何档位
            var achievedFps = Platforms.Windows.Mpv.MpvVideoBackend.Current?.AchievedFps ?? 0;
            var parts = new List<string>();
            if (achievedFps > 0) parts.Add($"实际 {achievedFps:0.#}fps");
            parts.Add($"显示面 {(long)s.OutW}×{(long)s.OutH}");
            StatsOverlayText.Text = src + "\n" + string.Join(" · ", parts);
        }
        catch { }
    }
}
#endif
