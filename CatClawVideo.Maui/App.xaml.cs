using CatClawVideo.Maui.Services;

namespace CatClawVideo.Maui;

public partial class App : Application
{
#if WINDOWS
    private static IntPtr _appHwnd;
    private static Microsoft.UI.Windowing.AppWindow? _appWindow;

    /// <summary>原生窗口 / AppWindow 静态访问器（照抄猫爪音乐：页面用 SetTitleBar 指定拖拽区）</summary>
    public static Microsoft.UI.Xaml.Window? CurrentNativeWindow { get; private set; }
    public static Microsoft.UI.Windowing.AppWindow? CurrentAppWindow { get; private set; }

    /// <summary>主窗口句柄（原生对话框 owner 用；窗口创建前为 Zero）</summary>
    public static IntPtr MainWindowHwnd => _appHwnd;

    /// <summary>
    /// 播放页原地全屏：窗口切换 FullScreen/Overlapped presenter（不重建页面/播放器）。
    /// 非 Windows 平台由各页自行处理（Android 走横屏 + 沉浸式）。
    ///
    /// <para><b>幂等</b>（2026-09-19 用户实测「全屏时 NVIDIA 浮窗反复闪烁」）：重复调用
    /// <c>SetPresenter</c> 会让窗口经历一次「退出全屏 → 再进全屏」的状态抖动，
    /// 这类抖动会被 GPU 厂商的覆盖层（NVIDIA GeForce Experience / AMD 等）识别为
    /// 全屏状态变化并弹出/刷新它们的提示浮窗 —— 表现为浮窗闪烁。故状态未变时直接返回。</para>
    /// </summary>
    public static void SetWindowFullscreen(bool fullscreen)
    {
        try
        {
            if (_appWindow == null) return;

            var want = fullscreen
                ? Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen
                : Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped;
            if (_appWindow.Presenter.Kind == want) return;   // 已是目标状态：不重复设置

            _appWindow.SetPresenter(want);

            // ★ 2026-10-25 用户实拍：Win11 的 FullScreen presenter 只是「无边框铺满显示器」，
            //   **不带 WS_EX_TOPMOST 就盖不住任务栏**，而且任何窗口一激活就会把它压下去。
            //   所以进全屏后显式置顶 + 起一个 800ms 守护（被抢前台就再压回去），退出时撤销。
            ApplyFullscreenTopmost(fullscreen);
            if (fullscreen) StartFullscreenTopmostWatchdog();
            else StopFullscreenTopmostWatchdog();

            // ⚠ presenter 一切换，WinUI 按新 presenter 重建窗口边框，「内容延伸进标题栏」
            //   与折叠掉的 MAUI 标题栏宿主会被还原 —— 直观表现就是「退出全屏后窗口上方
            //   露出系统标题栏、沉浸状态丢失」。这里立刻补一次，并在 150ms 后再补一次
            //   （等框架自己那轮布局/激活跑完，否则会被它覆盖回去）。
            ReapplyImmersiveFrame();
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            var t = dq?.CreateTimer();
            if (t is not null)
            {
                t.Interval = TimeSpan.FromMilliseconds(150);
                t.IsRepeating = false;
                t.Tick += (_, _) => { t.Stop(); ReapplyImmersiveFrame(); };
                t.Start();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] SetWindowFullscreen({fullscreen}) failed: {ex.Message}");
        }
    }

    /// <summary>
    /// 重新施加「沉浸式」窗口外观：内容延伸进标题栏（<c>ExtendsContentIntoTitleBar</c>）
    /// + 折叠 MAUI 内部 32px 标题栏宿主（反射 workaround dotnet/maui#36040）+ 重设拖拽区。
    ///
    /// <para><b>为什么需要反复施加</b>：这些设置在 presenter 切换（FullScreen ↔ Overlapped）、
    /// 由系统侧改变窗口状态（Win+↓ / 贴边 / 任务栏还原）之后都可能被系统或框架还原，
    /// 一旦还原，窗口顶部就会出现系统标题栏、内容被顶下去（沉浸状态丢失）。</para>
    /// </summary>
    public static void ReapplyImmersiveFrame()
    {
        try
        {
            if (_appWindow?.TitleBar is { } titleBar)
            {
                titleBar.ExtendsContentIntoTitleBar = true;

                // ★ 关键：**必须把标题栏底色设成透明**。
                //   只设 ExtendsContentIntoTitleBar 时客户区仍是满高（所以量客户区高度看不出来），
                //   但系统会按主题给顶部那 32px 涂一块不透明默认底色 —— 深色主题实测 #202020，
                //   表现为「窗口上方露出一条系统标题栏色的带子、沉浸状态没了」（用户 2026-10-03 实拍：
                //   顶部 0..30 行从应用背景 (18,16,43) 变成 (0,13,22) / (32,32,32)）。
                //   底色透明后，顶部透出的就是应用自己的内容/背景，恢复沉浸观感。
                titleBar.BackgroundColor = global::Windows.UI.Color.FromArgb(0x00, 0x00, 0x00, 0x00);
                titleBar.InactiveBackgroundColor = global::Windows.UI.Color.FromArgb(0x00, 0x00, 0x00, 0x00);
            }

            var mauiWindow = Application.Current?.Windows.FirstOrDefault();
            if (mauiWindow is not null)
                InvokeMauiSetTitleBarVisibility(mauiWindow);

            (Application.Current as App)?.SyncTitleBarDrag();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] ReapplyImmersiveFrame failed: {ex.Message}");
        }
    }
#endif

    public App()
    {
        InitializeComponent();

        // 应用主题 + 跟随系统深浅色变化
        try
        {
            var themeService = MauiProgram.Services.GetRequiredService<IThemeService>();
            themeService.ApplyTheme();
            RequestedThemeChanged += (_, _) =>
            {
                MainThread.BeginInvokeOnMainThread(themeService.ApplyTheme);
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] Theme init failed: {ex.Message}");
        }

        // WebDAV 本地流代理预热：播放历史里存的是 http://127.0.0.1:{port}/wd/... 代理 URL，
        // 重启后直接从历史回放时代理必须已在监听。默认端口优先（跨会话尽量复用同一端口），
        // 未配置过连接则不占端口（此时历史里也不可能有网络播放记录）。
        try
        {
            var webDavProxy = MauiProgram.Services.GetRequiredService<CatClawVideo.Core.Network.WebDavStreamProxy>();
            if (!webDavProxy.IsRunning && webDavProxy.HasProfiles)
                webDavProxy.EnsureStarted();
        }
        catch { /* 代理启动失败只影响 WebDAV 回放，不阻塞启动 */ }
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var shell = MauiProgram.Services.GetRequiredService<AppShell>();

#if ANDROID
        // Android 启动页：窗口先落轻量启动页，布局稳定后切主界面。
        // 直接以主界面冷启动时，MAUI 的窗口 inset 重置竞态会让底部留一块空白；
        // 「进二级页再返回」式的页面切换会触发完整重排——把这次切换搬到启动时。
        var window = new Window(new Pages.SplashPage()) { Title = "" };
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(1500); } catch { }
            MainThread.BeginInvokeOnMainThread(() => window.Page = shell);
        });
        return window;
#else
        var window = new Window(shell)
        {
            // 清空原生窗口标题文字（避免任务栏/Alt+Tab 显示 "CatClawVideo"）
            Title = "",
        };
#endif // ANDROID

#if WINDOWS
        // 窗口尺寸：默认 1600×800；用户调整过则回放上次尺寸（见 LoadSavedWindowSize）
        var (initW, initH) = LoadSavedWindowSize();
        window.MinimumWidth = 900;
        window.MinimumHeight = 600;
        window.Width = initW;
        window.Height = initH;

        // MAUI 内容根默认按"有标题栏"预留 ~32px 占位 → 设不可见 TitleBar 让内容延伸进标题栏区域
        window.TitleBar = new Microsoft.Maui.Controls.TitleBar { IsVisible = false };

        // 关程序时把「我们自己拉起的模拟器」一并关掉（否则 3~4GB 的 qemu 会一直挂在后台，
        // 下次再开还会因为端口/AVD 锁被占而连不上）。只回收本应用专用端口上的那个，
        // 不碰用户自己在 Android Studio 里开的模拟器。
        window.Destroying += (_, _) =>
        {
            // ★ 模拟器常驻（2026-10-18 用户要求）：打开后退出**不关**模拟器，
            //   下次启动直接复用（启动路径本来就有 EmulatorRunning 复用判断），
            //   省掉每次约 1 分钟的冷启动 —— 代价是常驻约 2.5GB 内存。
            if (Services.EmulatorPrefs.KeepAlive)
            {
                Services.BtFileLog.Write("[桥] 模拟器常驻已开启 → 退出时不关闭模拟器（下次启动直接复用）");
            }
            else
            {
                try { CatClawVideo.Core.Providers.SpiderBridgeClient.ShutdownEmulator(); } catch { }
            }
        };

        window.HandlerChanged += (_, _) =>
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
            {
                CurrentNativeWindow = nativeWindow;
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(nativeWindow);
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
                var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);
                _appHwnd = hwnd;
                _appWindow = appWindow;
                CurrentAppWindow = appWindow;

                // 启动窗口尺寸 + 居中（物理像素 = 逻辑 × DPI）：
                // 尺寸优先回放用户上次调整值，无记录时用默认 1600×800
                ApplyStartupWindowSize(appWindow, hwnd);

                // ★ 窗口永远不超过所在屏幕的工作区（14:02 用户要求「限制窗口大小不能超过屏幕」）：
                //   拖到分辨率更小的副屏时窗口不会自动收缩，右侧超出的部分把播放器画面和控件
                //   都带出屏幕外。屏幕变更/窗口移动后把窗口夹回该屏工作区。
                //   全屏播放不受影响：FullScreen presenter 由 OS 管理，Resize 在其上无效。
                // ⚠ 重入锁：Resize 会**同步**再触发一次 Changed。没有它，「Changed → 判超屏
                //   → Resize → Changed」就是一个紧循环 —— 实测单秒刷出 257 条钳制日志，
                //   窗口肉眼可见地持续抖动（GPU 覆盖层也跟着闪）。
                bool clamping = false;

                void ClampWindowToDisplay()
                {
                    if (clamping) return;
                    try
                    {
                        // ⚠ 全屏 presenter 直接跳过：全屏窗口=整个屏幕（含任务栏区域），
                        //   必然「大于」工作区 → 钳制会与 OS 全屏管理互相拉扯 → 窗口闪烁（14:28 实测）。
                        if (_appWindow?.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
                            return;

                        // ⚠ 最大化同样必须跳过（2026-10-03 抖动根因）：最大化窗口的**外框**
                        //   = 工作区 + 每边 8px 的不可见缩放边框 —— 1920×1080 屏实测 1936×1096、
                        //   2560×1080 屏实测 2576×1096，拿它跟工作区比**永远**判为「超屏」；
                        //   而对最大化窗口 Resize 是空操作、却仍会触发 Changed → 死循环。
                        //   日志实证：近 60MB 里 10473 条钳制，其中 1936×1096 占 9929 条、
                        //   2576×1096 占 330 条，单秒峰值 257 条。最大化本身就意味着不出屏。
                        if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op
                            && op.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
                            return;

                        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(appWindow.Id,
                            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
                        var size = appWindow.Size;   // 物理像素（含不可见边框）
                        int maxW = area.WorkArea.Width, maxH = area.WorkArea.Height;
                        // DPI 缩放（125% 等）下逻辑最小宽 900 会换算出比小屏还宽的物理值，
                        // 把窗口顶在最小值上永远缩不进屏 —— 最小值必须先让路。
                        double scale = nativeWindow.Content?.XamlRoot?.RasterizationScale ?? 1.0;
                        if (scale <= 0) scale = 1.0;
                        if (window.MinimumWidth * scale > maxW) window.MinimumWidth = maxW / scale;
                        if (window.MinimumHeight * scale > maxH) window.MinimumHeight = maxH / scale;

                        // 恢复态窗口的外框也含那 8px/边 的不可见边框，所以要留出余量再判超屏：
                        // 否则「外框 1934 宽、可见内容只有 1918 宽」的窗口会被无意义地反复缩小
                        // （实测 151 条）。真正的超屏（如 2216 宽）仍会被夹回来。
                        if (size.Width > maxW + WindowFrameAllowance || size.Height > maxH + WindowFrameAllowance)
                        {
                            clamping = true;
                            try
                            {
                                appWindow.Resize(new Windows.Graphics.SizeInt32(
                                    Math.Min(size.Width, maxW), Math.Min(size.Height, maxH)));
                            }
                            finally { clamping = false; }
                            CatClawVideo.Maui.Services.BtFileLog.Write(
                                $"[window] 钳制到所在屏：{size.Width}x{size.Height} -> ≤{maxW}x{maxH} (dpi {scale:F2})");
                        }
                    }
                    catch { }
                }
                ClampWindowToDisplay();
                // 只在「尺寸 / 呈现方式」真变化时响应：激活、Z 序、可见性变化一样会走 Changed，
                // 无差别响应等于把每个无关事件都变成一次全屏判定（抖动放大器）。
                appWindow.Changed += (_, e) =>
                {
                    // 系统侧改 presenter（Win+↓、贴边、任务栏还原）不会走 SetWindowFullscreen，
                    // 这里兜底补回沉浸式外观，否则用户会看到「退出全屏后露出系统标题栏」。
                    if (e.DidPresenterChange) ReapplyImmersiveFrame();
                    if (e.DidSizeChange || e.DidPresenterChange) ClampWindowToDisplay();
                };

                // 兜底：Changed 在**任务视图打开期间 / 显示器热插拔 / DPI 切换**等场景不触发，
                // 窗口就会停在超屏状态（右侧与底部出屏，底部播放控件被裁，14:42 实测）。
                // 每秒复查一次（ClampWindowToDisplay 幂等 + 全屏时直接 return，无副作用）。
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                var clampTimer = dq?.CreateTimer();
                if (clampTimer != null)
                {
                    clampTimer.Interval = TimeSpan.FromSeconds(1);
                    clampTimer.Tick += (_, _) => ClampWindowToDisplay();
                    clampTimer.Start();
                }

                // 退出时记住窗口尺寸，下次启动回放
                nativeWindow.Closed += (_, _) => SaveWindowSize(appWindow, hwnd);

                try
                {
                    // ① 内容延伸到标题栏区域（隐藏系统标题栏绘制，顶导航即标题栏）
                    appWindow.TitleBar.ExtendsContentIntoTitleBar = true;

                    // ①b 拖拽矩形随窗口尺寸重算：顶栏那段空白是 * 列，宽度跟着窗口变，
                    //    不重算就会错位（旧版「窗口拖不动」的另一半原因）。
                    nativeWindow.SizeChanged += (_, _) => SyncTitleBarDrag();
                    // ② 保留标题栏实体（原生拖拽与窗口能力的前提），能力全保留
                    if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter overlappedPresenter)
                    {
                        overlappedPresenter.IsMaximizable = true;
                        overlappedPresenter.IsResizable = true;
                        overlappedPresenter.IsMinimizable = true;
                    }
                    // ③ 显式恢复 Windows 11 原生圆角
                    int cornerRound = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerRound,
                        (uint)System.Runtime.InteropServices.Marshal.SizeOf<int>());
                }
                catch { }

                UpdateWindowsTheme(MauiProgram.Services.GetService<IThemeService>()?.IsEffectivelyDark()
                    ?? RequestedTheme == Microsoft.Maui.ApplicationModel.AppTheme.Dark);

                // ③ 窗口拖拽区：照抄猫爪音乐用 Window.SetTitleBar(元素)，由框架托管元素位置 ——
                //   **不需要**挂 SizeChanged 重算（这是替代 SetDragRectangles 的关键好处）。

                // ③b 每次导航后按当前页面重设拖拽元素：
                //   主页/观看页各自有拖拽元素，其它页面（搜索/设置/源配置…）没有 → 传 null，
                //   避免元素不可用时留下一个无效拖拽区。
                if (Microsoft.Maui.Controls.Shell.Current is { } sh)
                    sh.Navigated += (_, _) => SyncTitleBarDrag();

                // ④ 窗口激活后（布局完成）：反射折叠 MAUI 内部 32px 标题栏宿主（官方 workaround dotnet/maui#36040）
                global::Windows.Foundation.TypedEventHandler<object, Microsoft.UI.Xaml.WindowActivatedEventArgs>? firstActivated = null;
                firstActivated = (_, _) =>
                {
                    nativeWindow.Activated -= firstActivated;
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(150);
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            try
                            {
                                // 启动即施加完整沉浸外观（内容延伸进标题栏 + 标题栏底色透明 +
                                // 折叠 MAUI 32px 标题栏宿主 + 拖拽区），少一样就会出现顶部色带。
                                ReapplyImmersiveFrame();
                                UpdateWindowsTheme(MauiProgram.Services.GetService<IThemeService>()?.IsEffectivelyDark()
                                    ?? RequestedTheme == Microsoft.Maui.ApplicationModel.AppTheme.Dark);
                            }
                            catch { }
                        });
                    });
                };
                nativeWindow.Activated += firstActivated;
            }
        };
#endif
        return window;
    }

#if ANDROID
    /// <summary>
    /// 当前是否处于横屏。App 基准方向即横屏（MainActivity 声明 SensorLandscape），
    /// 故初始为 true —— 播放页旋转按钮首次点击应切到竖屏，而不是"先切一次无效的横屏"。
    /// </summary>
    public bool ManualLandscape { get; private set; } = true;

    /// <summary>切回横屏（基准方向）。播放页旋转按钮 / 退出播放页时用。</summary>
    public void ForceLandscape()
    {
        ManualLandscape = true;
        try
        {
            if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is { } activity)
                activity.RequestedOrientation = Android.Content.PM.ScreenOrientation.SensorLandscape;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[App] 切横屏失败: {ex.Message}"); }
    }

    /// <summary>临时切竖屏（播放页旋转按钮覆盖基准横屏）。</summary>
    public void ReleaseLandscape()
    {
        ManualLandscape = false;
        try
        {
            if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is { } activity)
                activity.RequestedOrientation = Android.Content.PM.ScreenOrientation.SensorPortrait;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[App] 切竖屏失败: {ex.Message}"); }
    }

    /// <summary>切换横竖屏（旋转按钮）：当前横屏则切竖屏，当前竖屏则切回横屏。</summary>
    public void ToggleLandscape()
    {
        if (ManualLandscape) ReleaseLandscape();
        else ForceLandscape();
    }
#endif

#if WINDOWS
    /// <summary>Windows：更新标题栏深浅色配色（DWM 沉浸式深色模式 + caption 按钮颜色）</summary>
    public static void UpdateWindowsTheme(bool isDark)
    {
        try
        {
            if (_appHwnd == IntPtr.Zero) return;

            int darkMode = isDark ? 1 : 0;
            DwmSetWindowAttribute(_appHwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<int>());

            if (_appWindow?.TitleBar is { } titleBar)
            {
                var transparent = global::Windows.UI.Color.FromArgb(0x00, 0x00, 0x00, 0x00);
                // 主题切换会重刷标题栏配色：底色也必须一起刷成透明，否则顶部又会浮出色带
                titleBar.BackgroundColor = transparent;
                titleBar.InactiveBackgroundColor = transparent;
                titleBar.ButtonBackgroundColor = transparent;
                titleBar.ButtonInactiveBackgroundColor = transparent;
                if (isDark)
                {
                    titleBar.ButtonForegroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0x8D, 0x93, 0xB7);
                    titleBar.ButtonHoverForegroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
                    titleBar.ButtonHoverBackgroundColor = global::Windows.UI.Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
                    titleBar.ForegroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
                }
                else
                {
                    titleBar.ButtonForegroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x52, 0x78);
                    titleBar.ButtonHoverForegroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1F, 0x3A);
                    titleBar.ButtonHoverBackgroundColor = global::Windows.UI.Color.FromArgb(0x1A, 0x00, 0x00, 0x00);
                    titleBar.ForegroundColor = global::Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1F, 0x3A);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] UpdateWindowsTheme failed: {ex.Message}");
        }
    }

    // ─────────── 全屏置顶（盖住任务栏 / 始终保持最上层）───────────

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORRECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public MONITORRECT rcMonitor; public MONITORRECT rcWork; public uint dwFlags; }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008;

    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _fullscreenTopmostTimer;

    /// <summary>全屏时把窗口压到最上层 / 退出时撤销。
    /// <para>Win11 的 <c>AppWindowPresenterKind.FullScreen</c> 只负责「无边框 + 铺满显示器」，
    /// 不带 topmost 时任务栏会盖在画面之上、其它窗口激活也会把播放器压下去（用户 2026-10-25 实拍）。</para></summary>
    private static void ApplyFullscreenTopmost(bool on)
    {
        if (_appHwnd == IntPtr.Zero) return;
        try
        {
            if (!on)
            {
                SetWindowPos(_appHwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                Services.BtFileLog.Write("[fullscreen] 退出：撤销置顶");
                return;
            }

            // ⚠ 2026-10-25 实测：FullScreen presenter 在双屏 + 任务栏场景下只铺到「工作区」
            //   （2560×1032 = 1080 减任务栏 48px），任务栏照样露在下面。这里直接按**显示器矩形**
            //   铺满（含任务栏区域），再压到最上层，任务栏就被盖住了。
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            var mon = MonitorFromWindow(_appHwnd, MONITOR_DEFAULTTONEAREST);
            if (GetMonitorInfo(mon, ref mi))
            {
                SetWindowPos(_appHwnd, HWND_TOPMOST,
                    mi.rcMonitor.Left, mi.rcMonitor.Top,
                    mi.rcMonitor.Right - mi.rcMonitor.Left,
                    mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                    SWP_SHOWWINDOW | SWP_NOACTIVATE);
                Services.BtFileLog.Write(
                    $"[fullscreen] 铺满显示器 ({mi.rcMonitor.Left},{mi.rcMonitor.Top}) " +
                    $"{mi.rcMonitor.Right - mi.rcMonitor.Left}x{mi.rcMonitor.Bottom - mi.rcMonitor.Top} + TOPMOST");
            }
            else
            {
                SetWindowPos(_appHwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }
        catch (Exception ex)
        {
            Services.BtFileLog.Write($"[fullscreen] 置顶失败: {ex.Message}");
        }
    }

    /// <summary>全屏期间的置顶守护：被别的窗口抢到前面时（游戏/播放器类窗口很常见）自动重新置顶。
    /// 只读 <c>WS_EX_TOPMOST</c> 判断，已置顶则零开销。</summary>
    private static void StartFullscreenTopmostWatchdog()
    {
        if (_fullscreenTopmostTimer is not null || _appHwnd == IntPtr.Zero) return;
        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dq is null) return;
        _fullscreenTopmostTimer = dq.CreateTimer();
        _fullscreenTopmostTimer.Interval = TimeSpan.FromMilliseconds(800);
        _fullscreenTopmostTimer.IsRepeating = true;
        _fullscreenTopmostTimer.Tick += (_, _) =>
        {
            if (_appHwnd == IntPtr.Zero) return;
            // 已退出全屏（用户用系统手势/其它路径退出）→ 收拾干净
            if (_appWindow?.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
            {
                ApplyFullscreenTopmost(false);
                StopFullscreenTopmostWatchdog();
                return;
            }
            var ex = GetWindowLongPtr(_appHwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOPMOST) == 0) { ApplyFullscreenTopmost(true); return; }

            // 尺寸被抢回去（任务栏重新露出的典型症状）→ 重新铺满
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            var mon = MonitorFromWindow(_appHwnd, MONITOR_DEFAULTTONEAREST);
            if (GetMonitorInfo(mon, ref mi))
            {
                var want = (mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                var size = _appWindow!.Size;
                if (size.Width != want.Item1 || size.Height != want.Item2) ApplyFullscreenTopmost(true);
            }
        };
        _fullscreenTopmostTimer.Start();
    }

    private static void StopFullscreenTopmostWatchdog()
    {
        _fullscreenTopmostTimer?.Stop();
        _fullscreenTopmostTimer = null;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint dwAttribute, ref int pvAttribute, uint cbAttribute);

    private const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33; // 值：0=默认 1=不圆角 2=圆角(ROUND)

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>
    /// 按**当前页面**设置窗口拖拽元素（照抄猫爪音乐：<c>Window.SetTitleBar(element)</c>）。
    ///
    /// <para>取代原先的 <c>AppWindow.TitleBar.SetDragRectangles</c> 方案 —— 那套要自己算矩形
    /// （坐标系换算 + DPI + 窗口按钮留白），且**算一次就定死**：布局未就绪、页面切换、
    /// 窗口缩放时不重算就会错位或归零，表现为「窗口突然拖不动、缩放一下才恢复」。
    /// <c>SetTitleBar</c> 由框架托管元素位置，**任何尺寸变化都自动跟随，无需重算**。</para>
    ///
    /// <para>页面自带拖拽元素的用页面的（观看页），其余页面用主页顶栏的空白段（MainPage），
    /// 都没有则不设，避免元素不可用时留下无效拖拽区。</para>
    /// </summary>
    public void SyncTitleBarDrag()
    {
        try
        {
            var current = Microsoft.Maui.Controls.Shell.Current?.CurrentPage;

            // ① 页面自管优先：播放页这类「空白分散在控件四周」的顶栏，由页面自己按
            //    「整条顶栏的横向补集」声明（AttachStrip）。必须在这里处理 —— 页面在
            //    OnAppearing 里自己设会被下面 ② 的清零覆盖掉。
            if (current is Services.IWindowDragArea selfManaged && selfManaged.ApplyWindowDragArea())
            {
                DiagLog.Write($"[drag] sync → 页面自管 {current?.GetType().Name}");
                return;
            }

            var el = current switch
            {
                Pages.MainPage mp => mp.TitleBarDragElement,
                _ => null,
            };

            // 有拖拽元素的页面 → 声明矩形；没有的页面 → 清空。
            // 清空是必须的：否则上一页留下的拖拽区会在这个页面上把顶栏当标题栏、误吞点击。
            DiagLog.Write(el is null
                ? $"[drag] sync → 清空（页面 {current?.GetType().Name} 无拖拽元素）"
                : $"[drag] sync → 挂 {current?.GetType().Name} 顶栏空白段");
            // 2026-10-20：没有拖拽元素的页面（详情/搜索/设置/源配置/下载/收藏/直播…）原来走 Detach()
            // （SetDragRectangles([]) 清空）⇒ 这些页面**完全拖不动窗口**。改挂"顶部 30 DIP 兜底带"。
            if (el is null) Services.WindowDragHelper.AttachFallbackTopBar();
            else Services.WindowDragHelper.Attach(el);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] SyncTitleBarDrag failed: {ex.Message}");
        }
    }

    /// <summary>
    /// 反射调用 MAUI 内部 NavigationRootManager.SetTitleBarVisibility(false)：
    /// 折叠内容根里 32px 标题栏宿主、清零 NavigationViewContentMargin（官方 workaround dotnet/maui#36040）。
    /// </summary>
    private static void InvokeMauiSetTitleBarVisibility(Microsoft.Maui.Controls.Window mauiWindow)
    {
        try
        {
            var mauiContext = mauiWindow.Handler?.MauiContext;
            var navManager = mauiContext?.Services.GetService(typeof(Microsoft.Maui.Platform.NavigationRootManager));
            if (navManager == null)
                navManager = FindNavigationRootManagerFromWindow(mauiWindow);
            if (navManager == null) return;

            var method = navManager.GetType().GetMethod("SetTitleBarVisibility",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public);
            method?.Invoke(navManager, new object[] { false });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] InvokeMauiSetTitleBarVisibility failed: {ex.Message}");
        }
    }

    /// <summary>遍历原生视觉树找 WindowRootView，反射读其 _navigationRootManager 私有字段。</summary>
    private static object? FindNavigationRootManagerFromWindow(Microsoft.Maui.Controls.Window mauiWindow)
    {
        try
        {
            var nativeWindow = mauiWindow.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
            if (nativeWindow == null) return null;

            var windowRootView = FindVisualNode(nativeWindow.Content, "WindowRootView");
            if (windowRootView == null) return null;

            var field = windowRootView.GetType().GetField("_navigationRootManager",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return field?.GetValue(windowRootView);
        }
        catch { return null; }
    }

    private static Microsoft.UI.Xaml.DependencyObject? FindVisualNode(Microsoft.UI.Xaml.DependencyObject? el, string typeName, int depth = 0)
    {
        if (el == null || depth > 8) return null;
        if (el.GetType().Name == typeName) return el;
        try
        {
            var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(el);
            for (int i = 0; i < count; i++)
            {
                var hit = FindVisualNode(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(el, i), typeName, depth + 1);
                if (hit != null) return hit;
            }
        }
        catch { }
        return null;
    }

    // ═══════════ 窗口尺寸记忆（默认 1600×800；用户调整后下次启动保持）═══════════

    private const string PrefWinW = "window_width";
    private const string PrefWinH = "window_height";
    private const double DefaultWinW = 1600;
    private const double DefaultWinH = 800;

    /// <summary>窗口外框相对可见内容的不可见缩放边框余量（每边 8px，Windows 实测）：
    /// 判「窗口是否超出屏幕」时留出它，避免把正常窗口误判为超屏而反复 Resize。</summary>
    private const int WindowFrameAllowance = 16;

    /// <summary>回放窗口逻辑尺寸：优先上次用户调整值，无记录 / 值非法时用默认 1600×800。</summary>
    private static (double Width, double Height) LoadSavedWindowSize()
    {
        try
        {
            var w = Microsoft.Maui.Storage.Preferences.Default.Get(PrefWinW, 0d);
            var h = Microsoft.Maui.Storage.Preferences.Default.Get(PrefWinH, 0d);
            if (w >= 400 && h >= 300) return (w, h);
        }
        catch { }
        return (DefaultWinW, DefaultWinH);
    }

    /// <summary>按逻辑尺寸 × DPI 还原窗口大小并居中（只记忆尺寸，不记忆位置）。</summary>
    private static void ApplyStartupWindowSize(Microsoft.UI.Windowing.AppWindow appWindow, IntPtr hwnd)
    {
        try
        {
            var (logicalW, logicalH) = LoadSavedWindowSize();
            var work = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            var dpi = (int)GetDpiForWindow(hwnd);
            var scale = dpi > 0 ? dpi / 96.0 : 1.0;
            var winW = (int)Math.Min(logicalW * scale, work.Width);
            var winH = (int)Math.Min(logicalH * scale, work.Height);
            appWindow.MoveAndResize(new global::Windows.Graphics.RectInt32
            {
                X = work.X + (work.Width - winW) / 2,
                Y = work.Y + (work.Height - winH) / 2,
                Width = winW,
                Height = winH,
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] ApplyStartupWindowSize failed: {ex.Message}");
        }
    }

    /// <summary>持久化当前窗口尺寸（换算成逻辑像素，跨不同 DPI 依然有效）。
    /// 最大化 / 全屏 / 最小化时不覆盖 —— 用户还原窗口后仍回到上次设定尺寸。</summary>
    private static void SaveWindowSize(Microsoft.UI.Windowing.AppWindow appWindow, IntPtr hwnd)
    {
        try
        {
            if (appWindow.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped) return;
            if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
                { State: not Microsoft.UI.Windowing.OverlappedPresenterState.Restored }) return;
            if (appWindow.Size.Width <= 0 || appWindow.Size.Height <= 0) return;

            var dpi = (int)GetDpiForWindow(hwnd);
            var scale = dpi > 0 ? dpi / 96.0 : 1.0;
            Microsoft.Maui.Storage.Preferences.Default.Set(PrefWinW, appWindow.Size.Width / scale);
            Microsoft.Maui.Storage.Preferences.Default.Set(PrefWinH, appWindow.Size.Height / scale);
        }
        catch { }
    }
#endif
}
