using System;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 悬浮播放窗的**进程级持有者**。
///
/// <p>背景：悬浮窗原先由详情页字段持有，`OnNavigatedFrom` 一被调用就
/// `CloseFloating()`；而关闭时的回调又把 mpv 宿主 `Reparent` 回主窗口并
/// `SetVisible(true)`——此时详情页正在销毁，这块视频 HWND 就盖在新页面之上，
/// 表现为「切 tab 后一片黑」。而且悬浮播放本身也被打断了。</p>
///
/// <p>现在把「离开详情页」当作<em>移交</em>：窗口与 mpv 宿主交到这里继续播放，
/// 只有用户点悬浮窗的关闭按钮、或主窗口关闭、或开始新的播放时，才统一关停。</p>
/// </summary>
public static class FloatingPlayback
{
    private static FloatingPlayerWindow? _window;
    private static MpvHost? _host;
    private static bool _closing;

    /// <summary>悬浮窗正在显示（无论是否已脱离详情页）。</summary>
    public static bool IsActive => _window is not null;

    /// <summary>详情页已经离开，窗口由本类独立持有。</summary>
    public static bool Detached { get; private set; }

    public static void Attach(FloatingPlayerWindow window, MpvHost host)
    {
        _window = window;
        _host = host;
        Detached = false;
    }

    /// <summary>详情页离开：窗口继续播，不再回接到页面。</summary>
    public static void MarkDetached()
    {
        if (_window is not null)
        {
            Detached = true;
            // 兜底：页面收尾阶段任何一次 SetVisible(false) 都会让悬浮窗变黑，
            // 交接时强制把宿主显示出来（位置由悬浮窗内的占位控件重新计算）。
            try
            {
                _host?.SetVisible(true);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// 关停悬浮播放：静默关窗（不触发页面的返回回调）、停掉并销毁 mpv、释放宿主。
    /// 用于主窗口关闭、开始新播放、或用户在脱离态点关闭。
    /// </summary>
    public static void Shutdown()
    {
        if (_closing)
        {
            return;
        }
        _closing = true;
        try
        {
            var window = _window;
            var host = _host;
            _window = null;
            _host = null;
            Detached = false;
            try
            {
                window?.CloseSilently();
            }
            catch
            {
            }
            try
            {
                AppServices.Core.Call("player.stop");
                AppServices.Core.Call("player.destroy");
            }
            catch
            {
            }
            try
            {
                host?.Dispose();
            }
            catch
            {
            }
        }
        finally
        {
            _closing = false;
        }
    }

    /// <summary>只在「已脱离详情页」时关停；页面内的悬浮窗由页面自己管。</summary>
    public static void ShutdownIfDetached()
    {
        if (Detached)
        {
            Shutdown();
        }
    }
}
