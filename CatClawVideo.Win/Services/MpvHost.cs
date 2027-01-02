using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 在 WinUI 窗口里创建一个原生子 HWND，交给 libmpv 作为渲染目标（mpv --wid）。
/// mpv 自己建 D3D11 交换链，HDR/DV 由 mpv 处理；代价是子窗口区域会盖住同位置的 XAML 元素
/// （所以控件栏放在视频区之外）。
///
/// 注意：WinUI 3 的 XAML 内容装在一个 DesktopChildSiteBridge 子窗口里。把 mpv 宿主挂进
/// 那层内容桥，画面能出来，但窗口激活 / 遮挡 / 置顶时会出现原生死锁（UI 线程卡在
/// WinUI 消息循环，连 SetWindowPos 都不返回）。因此这里把宿主挂到顶层窗口，并保持
/// HWND_TOP：内容桥在 Z 序上被压在下面，视频可见，同时不会和内容桥共用线程状态。
/// </summary>
public sealed class MpvHost : IDisposable
{
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;
    private const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string? lpWindowName, uint dwStyle,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private IntPtr _hwnd;
    private FrameworkElement? _area;
    private (int X, int Y, int W, int H) _last;
    private bool _visible = true;
    private static readonly object ActiveGate = new();
    private static readonly List<MpvHost> ActiveHosts = new();

    public MpvHost()
    {
        lock (ActiveGate)
        {
            ActiveHosts.Add(this);
        }
    }

    /// <summary>
    /// 离开播放/预览页面时的兜底：停掉核心播放器并销毁所有仍存活的 mpv 宿主子窗口，
    /// 避免页面生命周期异常时视频声音继续在首页/其他页面后台播放。
    /// </summary>
    public static void DisposeAllActive()
    {
        MpvHost[] copy;
        lock (ActiveGate)
        {
            copy = ActiveHosts.ToArray();
            ActiveHosts.Clear();
        }
        foreach (var host in copy)
        {
            try
            {
                host.Dispose();
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// 销毁除 <paramref name="keep"/> 以外的所有遗留宿主窗口。
    /// <para>2027-01-02：切全屏 / 退全屏时旧页面的 MpvHost 可能没被释放（PlayFrame 只是被隐藏），
    /// 旧窗口留在左上角成一块黑框盖在新画面上。接管方绑定窗口后调一次这里清场即可。</para>
    /// </summary>
    public static void OnlyKeep(MpvHost? keep)
    {
        MpvHost[] copy;
        lock (ActiveGate)
        {
            copy = ActiveHosts.ToArray();
        }
        foreach (var h in copy)
        {
            if (ReferenceEquals(h, keep))
            {
                continue;
            }
            try { h.Dispose(); } catch { }
        }
    }

    /// <summary>只隐藏所有 mpv 子窗口，不停止/不销毁播放会话（切离播放 Tab 用）。</summary>
    public static void HideAllActive()
    {
        MpvHost[] copy;
        lock (ActiveGate)
        {
            copy = ActiveHosts.ToArray();
        }
        foreach (var host in copy)
        {
            try { host.SetVisible(false); } catch { }
        }
    }

    public IntPtr Hwnd => _hwnd;

    public void Attach(IntPtr parentWindow, FrameworkElement area)
    {
        _area = area;
        _hwnd = CreateWindowExW(
            0, "static", null,
            WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            0, 0, 16, 16, parentWindow, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        area.LayoutUpdated += Area_LayoutUpdated;
        area.SizeChanged += Area_SizeChanged;
        UpdateBounds();
    }

    private void Area_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateBounds();

    private void Area_LayoutUpdated(object? sender, object e) => UpdateBounds();

    private bool _layoutSuspended;

    /// <summary>
    /// 交接窗口期间挂起位置跟随：避免全屏 ↔ 窗口切换途中被连续 resize 几十次，
    /// 导致 mpv 的 D3D11 渲染子窗口在反复重建中被销毁（黑屏有声）。布局稳定后调用 SetLayoutSuspended(false) 一次到位。
    /// </summary>
    public void SetLayoutSuspended(bool suspended)
    {
        _layoutSuspended = suspended;
        if (!suspended)
        {
            _last = default;
            UpdateBounds();
        }
    }

    private void UpdateBounds()
    {
        if (_layoutSuspended) return;
        if (_hwnd == IntPtr.Zero || _area is null || !_visible)
        {
            return;
        }
        try
        {
            var root = _area.XamlRoot;
            if (root is null || _area.ActualWidth <= 0 || _area.ActualHeight <= 0)
            {
                return;
            }
            var transform = _area.TransformToVisual(null);
            var bounds = transform.TransformBounds(
                new Windows.Foundation.Rect(0, 0, _area.ActualWidth, _area.ActualHeight));
            var scale = root.RasterizationScale;
            var rect = (
                X: (int)Math.Round(bounds.X * scale),
                Y: (int)Math.Round(bounds.Y * scale),
                W: Math.Max(1, (int)Math.Round(bounds.Width * scale)),
                H: Math.Max(1, (int)Math.Round(bounds.Height * scale)));
            if (rect == _last)
            {
                return;
            }
            _last = rect;
            // HWND_TOP（IntPtr.Zero）把宿主压到内容桥之上；不激活、不改变前台状态。
            SetWindowPos(_hwnd, IntPtr.Zero, rect.X, rect.Y, rect.W, rect.H, SWP_NOACTIVATE);
        }
        catch
        {
            // 布局尚未稳定时忽略
        }
    }

    /// <summary>
    /// 显示 / 隐藏视频宿主窗口（暂停浮层、频道抽屉要盖在视频上时用 —— mpv 的 HWND 置顶，
    /// XAML 盖不住它）。只是 ShowWindow，mpv 仍在后台解码，恢复时立刻能接着看。
    /// </summary>
    public void SetVisible(bool visible)
    {
        if (_visible == visible)
        {
            return;
        }
        _visible = visible;
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }
        if (visible)
        {
            _last = default;
            ShowWindow(_hwnd, 5); // SW_SHOW
            UpdateBounds();
        }
        else
        {
            ShowWindow(_hwnd, 0); // SW_HIDE
        }
    }

    /// <summary>
    /// 把同一个 mpv 宿主窗口改绑到新的 XAML 占位区域（全屏播放页 → 详情小窗交接）。
    /// 只重算 HWND 位置与显隐，不碰 mpv 播放状态，所以返回时正在播/已暂停原样延续。
    /// </summary>
    public void Rebind(FrameworkElement area)
    {
        if (_area is not null)
        {
            _area.LayoutUpdated -= Area_LayoutUpdated;
            _area.SizeChanged -= Area_SizeChanged;
        }
        _area = area;
        area.LayoutUpdated += Area_LayoutUpdated;
        area.SizeChanged += Area_SizeChanged;
        _last = default;
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }
        _visible = true;
        ShowWindow(_hwnd, 5); // SW_SHOW
        UpdateBounds();
    }

    /// <summary>
    /// 把同一个 mpv 渲染 HWND 迁移到另一个顶层窗口（详情页内嵌小窗 ↔ 悬浮播放窗）。
    /// 不重启播放器、不重新 load，只改变父子窗口和坐标基准；关闭悬浮窗后原路迁回即可。
    /// </summary>
    public void Reparent(IntPtr parentWindow, FrameworkElement area)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }
        if (_area is not null)
        {
            _area.LayoutUpdated -= Area_LayoutUpdated;
            _area.SizeChanged -= Area_SizeChanged;
        }
        SetParent(_hwnd, parentWindow);
        _area = area;
        area.LayoutUpdated += Area_LayoutUpdated;
        area.SizeChanged += Area_SizeChanged;
        _last = default;
        _visible = true;
        ShowWindow(_hwnd, 5); // SW_SHOW
        UpdateBounds();
    }

    public void Dispose()
    {
        lock (ActiveGate)
        {
            ActiveHosts.Remove(this);
        }
        if (_area is not null)
        {
            _area.LayoutUpdated -= Area_LayoutUpdated;
            _area.SizeChanged -= Area_SizeChanged;
            _area = null;
        }
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
