using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Windows.Graphics;

namespace CatClawVideo.Win.Pages;

public sealed partial class PlayerPage : Page
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;
    private const int WsSysMenu = 0x00080000;
    private const int WsBorder = 0x00800000;
    private const int WsDlgFrame = 0x00400000;
    private const int WsExToolWindow = 0x00000080;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopMost = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point32 point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLongW(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLongW(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point32 point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    private const int VkShift = 0x10;

    // ── 全屏滚轮调音量：播放时视频被 mpv 子窗 / 独立控制条窗盖住，XAML 的 PointerWheelChanged 收不到，
    //    所以挂一个仅在前台是本进程时才生效的低级鼠标钩子（只拦 WM_MOUSEWHEEL）。
    private const int WhMouseLl = 14;
    private const int WmMouseWheel = 0x020A;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point32 pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    private LowLevelMouseProc? _mouseHookProc;
    private IntPtr _mouseHook;

    // ── 点播全屏键盘快捷键：WinUI 在没有控件聚焦时不会把 KeyDown 冒泡给 Page（全屏控制条还是独立置顶窗），
    //    所以用低级键盘钩子兜底：仅当前台是本进程、且在点播播放页时接管映射过的按键。
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
    private static extern IntPtr SetWindowsHookExKb(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    private LowLevelKeyboardProc? _keyboardHookProc;
    private IntPtr _keyboardHook;
    private DoubleClickHook? _vodDoubleClick;

    private PlayerRequest _request = new();
    private DispatcherTimer? _timer;
    private double _duration;
    private double _position;
    private bool _playing;
    private bool _muted;
    /// <summary>当前音量 0–100（非静音态）；由音量滑块 / ↑↓ / 滚轮 / mpv 状态回读共同维护。</summary>
    private double _volume = 100;
    private double _lastVolume = 100;
    private bool _suppressVolume;
    private DateTime _lastScreenshotAt = DateTime.MinValue;
    private bool _suppressSeek;
    private bool _ready;
    /// <summary>正在解析线路 / 加载播放地址：播放按钮置灰不可点，直到 mpv 真正就绪。</summary>
    private bool _lineLoading;
    private bool _real;
    private bool _coreReady;
    private MpvHost? _mpv;
    private PlayInfoDto? _info;
    private bool _fullScreen;
    private bool _shutdown;
    /// <summary>返回详情时播放器已原样交接给小窗（不能在退出收尾里 stop/destroy）。</summary>
    private bool _handedOffToDetail;
    private int _pickerLineIndex;
    private Window? _fullScreenTopWindow;
    private AppWindow? _watchedAppWindow;

    // ── 播放能力状态（与 mpv 真实属性同步）──────────────────────────
    private double _speed = 1.0;
    private string _aspect = "fit";
    private double _subDelay;
    private double _subScale = 1.0;
    private bool _danmakuOn;

    // ── 自动连播 / 换线 / 续播 ───────────────────────────────────
    private DateTime _lastHistorySave = DateTime.MinValue;
    private bool _eofHandled;
    private int _switchAttempts;
    private bool _autoNextPending;

    // ── 按影片记忆：片头片尾 / 手选音轨字幕轨（对齐 Android skip + TrackMemory）──
    /// <summary>影片级 key（站点#条目）；非订阅条目为空串 = 不记忆。</summary>
    private string _filmKey = "";
    private double _skipStartSec;
    private double _skipEndSec;
    private bool _skipEndFired;
    /// <summary>每次 load 递增：异步恢复轨道 / 挂弹幕时判断自己是否已被切集换线作废。</summary>
    private int _loadGeneration;

    // ── 直播叠加层（对齐 Android 横屏）────────────────────────────────
    private List<LiveChannel> _liveChannels = new();
    private int _liveIndex;
    private List<LiveProgram> _livePrograms = new();
    private bool _liveEpgLoading;
    private bool _liveNoFrame;          // 20s 无画面提示（直播看门狗）
    private bool _liveChromeVisible = true;
    private DispatcherTimer? _liveChromeTimer;
    private Windows.Foundation.Point _liveLastCursor;
    private DateTime _liveLastMoveAt = DateTime.Now;
    private bool _livePanelReady;

    public PlayerPage()
    {
        InitializeComponent();
        Loaded += PlayerPage_Loaded;
        Unloaded += PlayerPage_Unloaded;
        // 直播底栏的节目进度 / 接下来两行会随 EPG 加载出现或收起；高度变化时同步重算
        // 置顶控制窗的裁剪区域与贴底位置。
        LiveTopBar.SizeChanged += FullScreenLiveBar_SizeChanged;
        LiveBottomBar.SizeChanged += FullScreenLiveBar_SizeChanged;
        AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(PlayerPage_KeyDown), true);
        _speed = AppPrefs.Current.DefaultSpeed;
        _aspect = AppPrefs.Current.VideoAspect;
        _subScale = AppPrefs.Current.SubtitleScale;
        _danmakuOn = AppPrefs.Current.DanmakuEnabled;
        _volume = 100;
        _lastVolume = 100;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _request = AppServices.PendingPlayer ?? new PlayerRequest
        {
            Film = new Film(),
            Episode = 1,
            EpisodeName = "正片",
            SourceName = "",
        };

        // 按影片回读上次的倍速 / 画面比例 / 片头片尾（新片用全局默认）
        _filmKey = AppPrefs.FilmKey(_request.Film);
        if (_filmKey.Length > 0)
        {
            var filmPrefs = AppPrefs.GetFilmPlayback(_filmKey);
            _speed = filmPrefs?.Speed is > 0 ? filmPrefs.Speed.Value : AppPrefs.Current.DefaultSpeed;
            _aspect = string.IsNullOrWhiteSpace(filmPrefs?.Aspect)
                ? AppPrefs.Current.VideoAspect
                : filmPrefs!.Aspect!;
            var skip = AppPrefs.GetSkip(_filmKey);
            _skipStartSec = (skip?.StartMs ?? 0) / 1000.0;
            _skipEndSec = (skip?.EndMs ?? 0) / 1000.0;
        }

        ToolTipService.SetToolTip(BackButton, _request.IsLive ? "返回上一页" : "返回影片详情");
    }

    private async void PlayerPage_Loaded(object sender, RoutedEventArgs e)
    {
        var film = _request.Film;
        PlayerTitle.Text = film.Title;
        PlayerSubtitle.Text = film.Quote;
        PlayerMedia.Source = film.BackdropSource;
        _ready = false;
        _lineLoading = true;
        _real = false;
        _info = _request.Info;
        UpdateToolbarLabels();
        ApplyLiveChrome(_request.IsLive);
        UpdatePlaybackButtonsAvailability();
        UpdateMeta();
        // 点播和直播都支持滚轮 / ↑↓ 调音量；点播的 ↑↓ 走音量键，直播的 ↑↓ 是换台，
        // 所以直播只装滚轮鼠标钩子（不装点播键盘钩子）。
        InstallVodWheelHook();
        if (!_request.IsLive)
        {
            InstallVodKeyboardHook();
            // 双击画面退出全屏（回详情小窗）—— mpv 子窗盖住了画面，XAML 的 DoubleTapped 收不到
            _vodDoubleClick = new DoubleClickHook(IsVodPicturePoint, DispatcherQueue,
                () => Back_Click(this, new RoutedEventArgs()));
            // 点播播放页只有系统全屏一种形态（没有带标题栏的窗口态）：
            // 详情页小窗的全屏 / 本地文件直达满屏（首页「播放正片」/「继续播放」先进详情页自动起播小窗，再从小窗全屏）。
            // 必须等本帧 Loaded 返回后再切 presenter：在导航/Loaded 里同步 SetPresenter 会重入挂死 UI 线程（已实测）。
            DispatcherQueue.TryEnqueue(() =>
            {
                SetFullScreen(true);
                // 全屏控制条窗口的 Activate 会拿走前台焦点，还给主窗口（控制条窗口是 HWND_TOPMOST，仍盖在主窗上面）。
                App.MainWindow?.Activate();
                Focus(FocusState.Programmatic);
            });
        }

        if (_request.IsLive)
        {
            InitLiveContext();
            ApplyLiveChannelUi();
            if (_info?.Url is not { Length: > 0 } liveUrl)
            {
                ShowEmpty("直播源没有返回可播放地址");
                return;
            }
            // 直播播放页也采用系统全屏（对齐点播 / Android 横屏播放页）。mpv 子窗始终压在
            // 主窗口 XAML 之上，所以直播的顶 / 底控制层也必须和点播一样迁到置顶叠加窗。
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_shutdown)
                {
                    return;
                }
                SetFullScreen(true);
                App.MainWindow?.Activate();
                Focus(FocusState.Programmatic);
            });
            await StartRealAsync(liveUrl, _info);
            if (_shutdown)
            {
                return;
            }
            StartLiveChromeWatch();
            _ = LoadLiveEpgAsync();
            // 让页面拿到键盘焦点：横屏直播的方向键 / 空格 / E / F 才收得到
            Focus(FocusState.Programmatic);
            return;
        }

        // 详情小窗「全屏」交接：直接接管同一个 MpvHost + mpv 会话，不重建、不重新 load。
        var fullHandoff = AppServices.PendingFullScreenHandoff;
        AppServices.PendingFullScreenHandoff = null;
        if (fullHandoff is not null)
        {
            if (CanAdoptFullScreenHandoff(fullHandoff))
            {
                AdoptFullScreenHandoff(fullHandoff);
                return;
            }
            // 不接管就清掉没人要的宿主窗口，别让它留在屏幕上变孤儿黑框
            try { fullHandoff.Mpv.Dispose(); } catch { }
        }

        if (_info is null && film.IsReal)
        {
            ShowLoadingNotice("正在向订阅源解析线路和播放地址…");
            try
            {
                _info = await RealCatalogService.ResolvePlayAsync(film, _request.LineIndex, _request.EpisodeIndex);
            }
            catch (Exception ex)
            {
                _info = new PlayInfoDto { Title = film.Title, Note = ex.Message };
            }
        }

        if (_info?.Url is { Length: > 0 } url)
        {
            // 详情页小窗交接：沿用已解析的 info，并从小窗当前位置无缝续起（不再重打 playerContent）。
            var start = _request.StartPosition > 0.5 ? _request.StartPosition : await ResolveResumePositionAsync();
            await StartRealAsync(url, _info, start);
            return;
        }

        // 解析失败：先尝试自动换线，实在不行再把原因给用户。
        if (await SwitchToNextLineAsync(_info?.Note ?? "解析失败"))
        {
            return;
        }
        ShowEmpty(_info?.Note ?? "片源没有返回可播放的地址");
    }

    /// <summary>续播位置：同一站点 + 同一影片 + 同一线路 + 同一集才续（否则用户想看的就是新一集）。</summary>
    private async Task<double> ResolveResumePositionAsync()
    {
        if (!AppPrefs.Current.ResumePlayback || _request.IsLive)
        {
            return 0;
        }
        var film = _request.Film;
        if (!film.IsReal)
        {
            return 0;
        }
        try
        {
            var entry = await PlaybackStore.FindAsync(film.RealSiteKey ?? "", film.RealItemId ?? "");
            if (entry is null || entry.Position < 5)
            {
                return 0;
            }
            if (entry.LineIndex != _request.LineIndex || entry.EpisodeIndex != _request.EpisodeIndex)
            {
                return 0;
            }
            // 差 30 秒就播完了就别从末尾续，直接从头。
            if (entry.Duration > 0 && entry.Position > entry.Duration - 30)
            {
                return 0;
            }
            App.MainWindow?.ShowStatus($"从 {FormatTime(entry.Position)} 继续播放");
            return entry.Position;
        }
        catch
        {
            return 0;
        }
    }

    private async Task StartRealAsync(string url, PlayInfoDto info, double startSeconds = 0)
    {
        if (_shutdown)
        {
            return;
        }
        _real = false;
        _ready = false;
        _lineLoading = true;
        _coreReady = false;
        _eofHandled = false;
        _autoNextPending = false;
        _skipEndFired = false;
        UpdatePlaybackButtonsAvailability();
        var loadGen = ++_loadGeneration;
        // 片头跳过：起播位置不早于片头（对齐 Android：max(续播, 片头)）
        var skippedIntro = false;
        if (!_request.IsLive && _skipStartSec > 0.5 && startSeconds + 0.5 < _skipStartSec)
        {
            startSeconds = _skipStartSec;
            skippedIntro = true;
        }
        StopMpv();
        PlaybackNotice.Visibility = Visibility.Collapsed;
        PlayerMedia.Visibility = Visibility.Collapsed;
        VideoHost.Visibility = Visibility.Visible;
        QualityTag.Visibility = Visibility.Visible;
        FormatTag.Visibility = Visibility.Visible;
        CenterButton.Visibility = _request.IsLive ? Visibility.Collapsed : Visibility.Visible;
        SeekSlider.Visibility = _request.IsLive ? Visibility.Collapsed : Visibility.Visible;

        try
        {
            _mpv = new MpvHost();
            MpvHost.OnlyKeep(_mpv);   // 清掉其它页面遗留的 mpv 宿主窗口（防止旧窗口黑框盖画面）
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            _mpv.Attach(hwnd, VideoHost);
            var headers = new JsonObject();
            foreach (var pair in info.Headers)
            {
                headers[pair.Key] = pair.Value;
            }
            await AppServices.Core.CallAsync("player.create", new JsonObject
            {
                ["hwnd"] = _mpv.Hwnd.ToInt64(),
            });
            if (_shutdown)
            {
                return;
            }
            await AppServices.Core.CallAsync("player.load", new JsonObject
            {
                ["url"] = url,
                ["title"] = _request.Film.Title,
                ["headers"] = headers,
                ["start"] = startSeconds,
            });
            if (_shutdown)
            {
                return;
            }
            _coreReady = true;
            _real = true;
            _playing = true;
            RemoteMediaState.SetMedia(_request.Film.Title, _request.EpisodeName, url, _request.IsLive);
            _ready = true;
            _lineLoading = false;
            UpdatePlaybackButtonsAvailability();
            _startedAt = DateTime.Now;
            _stallReported = false;
            _liveFrameSeen = false;
            _liveNoFrameHinted = false;
            _liveNoFrame = false;
            App.MainWindow?.SetStatus(_request.IsLive ? "LIVE · PLAYING" : "PLAYBACK · LIVE");
            _duration = 0;
            _position = startSeconds;
            _suppressSeek = true;
            SeekSlider.Maximum = 1;
            SeekSlider.Value = 0;
            _suppressSeek = false;
            PlayerSub.Text = info.Note ?? $"{_request.SourceName} · 正在播放";
            await ApplyPlaybackPrefsAsync();
            if (_shutdown)
            {
                return;
            }
            StartTimer();
            UpdatePlaybackUi();
            if (startSeconds > 5)
            {
                _position = startSeconds;
            }
            // 恢复上次手选的音轨 / 字幕轨（有记忆才等轨道列出来，最多约 4 秒），然后才挂弹幕：
            // 这样「上次关了字幕」恢复成 sid=no 之后，弹幕仍能按既有规则挂到 secondary-sid / sid。
            await RestoreFilmTracksAsync(loadGen, waitSeconds: 4);
            if (loadGen != _loadGeneration || _shutdown || !_ready)
            {
                return;
            }
            if (skippedIntro)
            {
                App.MainWindow?.ShowStatus($"已跳过片头 · 从 {FormatTime(_skipStartSec)} 起播");
            }
            // 默认开弹幕：偏好开着就自动拉一次（失败只在状态栏提示，不影响播放）
            if (_danmakuOn && !_request.IsLive)
            {
                _ = EnableDanmakuAsync();
            }
            // 直播的频道 / 节目信息改由 XAML 直播叠加层显示（对齐 Android 横屏）；
            // 旧的 mpv show-text OSD 不再调用，避免和叠加层重复。
        }
        catch (Exception ex)
        {
            if (_shutdown)
            {
                return;
            }
            StopMpv();
            if (await SwitchToNextLineAsync(ex.Message))
            {
                return;
            }
            ShowEmpty($"播放器启动失败：{ex.Message}");
        }
    }

    /// <summary>把偏好里的倍速/画面比例/字幕参数写进 mpv（每次 load 之后都要重放：属性是全局的，但 resync 更稳）。</summary>
    private async Task ApplyPlaybackPrefsAsync()
    {
        if (!_coreReady)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "speed",
                ["value"] = _speed,
            });
            // 解码方式来自设置页（auto-safe / auto / no）
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "hwdec",
                ["value"] = AppPrefs.Current.DecoderMode,
            });
            await ApplyAspectAsync(_aspect, remember: false);
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "sub-scale",
                ["value"] = _subScale,
            });
            if (Math.Abs(_subDelay) > 0.001)
            {
                await AppServices.Core.CallAsync("player.set", new JsonObject
                {
                    ["name"] = "sub-delay",
                    ["value"] = _subDelay,
                });
            }
        }
        catch
        {
            // 属性在某些流上不可写（如纯音频），不影响播放
        }
    }

    /// <summary>画面比例：fit/fill 用 panscan，16:9 / 4:3 / original 用 aspect-override。</summary>
    private async Task ApplyAspectAsync(string aspect, bool remember = true)
    {
        if (!_coreReady)
        {
            return;
        }
        var props = aspect switch
        {
            "fill" => new JsonObject { ["panscan"] = "1.0", ["video-aspect-override"] = "no" },
            "16:9" => new JsonObject { ["panscan"] = "0", ["video-aspect-override"] = "16:9" },
            "4:3" => new JsonObject { ["panscan"] = "0", ["video-aspect-override"] = "4:3" },
            "original" => new JsonObject { ["panscan"] = "0", ["video-aspect-override"] = "-1" },
            _ => new JsonObject { ["panscan"] = "0", ["video-aspect-override"] = "no" },
        };
        try
        {
            await AppServices.Core.CallAsync("player.set-many", new JsonObject { ["props"] = props });
        }
        catch
        {
        }
        _aspect = aspect;
        AspectText.Text = AspectLabel(aspect);
        if (remember && _filmKey.Length > 0)
        {
            // 同片切集 / 换线保留手选画面比例（对齐 Android videoResizeMode）
            AppPrefs.UpdateFilmPlayback(_filmKey, fp => fp.Aspect = aspect);
        }
    }

    private static string AspectLabel(string aspect) => aspect switch
    {
        "fill" => "填充",
        "16:9" => "16:9",
        "4:3" => "4:3",
        "original" => "原始",
        _ => "适应",
    };

    private void UpdateToolbarLabels()
    {
        SpeedText.Text = $"{_speed:0.0}×";
        AspectText.Text = AspectLabel(_aspect);
        SetDanmakuLabel();
        UpdateSkipChip();
    }

    /// <summary>片头片尾按钮：设过就亮品牌色（对齐 Android 跳过按钮 tint）。</summary>
    private void UpdateSkipChip()
    {
        var active = _skipStartSec > 0.5 || _skipEndSec > 0.5;
        SkipText.Foreground = active
            ? (Brush)Application.Current.Resources["MediaAccentBrush"]
            : (Brush)Application.Current.Resources["MediaMutedBrush"];
        SkipButton.BorderBrush = active
            ? (Brush)Application.Current.Resources["MediaAccentBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0x2A, 0xEF, 0xE6, 0xD6));
        SkipButton.Background = active
            ? (Brush)Application.Current.Resources["MediaAccentSoftBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0x14, 0xEF, 0xE6, 0xD6));
    }

    private void SetDanmakuLabel()
    {
        DanmakuText.Text = _danmakuOn ? "弹幕开" : "弹幕";
        DanmakuText.Foreground = _danmakuOn
            ? (Brush)Application.Current.Resources["MediaAccentBrush"]
            : (Brush)Application.Current.Resources["MediaMutedBrush"];
        // 对齐 Android 0.4.5 ControlChip：开启时品牌色字/描边 + 柔光底
        DanmakuButton.BorderBrush = _danmakuOn
            ? (Brush)Application.Current.Resources["MediaAccentBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0x2A, 0xEF, 0xE6, 0xD6));
        DanmakuButton.Background = _danmakuOn
            ? (Brush)Application.Current.Resources["MediaAccentSoftBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0x14, 0xEF, 0xE6, 0xD6));
    }

    private void ApplyLiveChrome(bool live)
    {
        LiveBadge.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        SeekSlider.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Visibility = live ? Visibility.Collapsed : NextButton.Visibility;
        // 测试信号是点播放映机自检；直播失败页不提供，避免切到非直播请求后仍停留在直播全屏控制层。
        TestSignalButton.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        // 直播：点播那套 chrome 全部让位给「直播叠加层」（对齐 Android 横屏的直播播放页）
        VodTopBar.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        BottomControls.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        PlayerSubtitle.Visibility = live ? Visibility.Collapsed : PlayerSubtitle.Visibility;
        CenterButton.Visibility = live ? Visibility.Collapsed : CenterButton.Visibility;
        LiveOverlay.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (live)
        {
            CloseEpisodePicker();
            PlayerEp.Text = string.IsNullOrWhiteSpace(_request.LiveChannelName)
                ? "直播"
                : _request.LiveChannelName;
        }
    }

    /// <summary>
    /// 直播信息叠层：频道名 + 分辨率 + 码率，用 mpv 的 <c>show-text</c>（OSD）。
    /// <para>为什么不用 XAML 叠层：mpv 渲染在置顶子 HWND 上，XAML 会被压在下面。</para>
    /// <para>进台先弹一次，之后每 30 秒再弹一次（直播没有进度条，用户需要确认当前台与画质）。</para>
    /// </summary>
    private async Task ShowLiveOsdAsync()
    {
        if (!_coreReady || !_request.IsLive)
        {
            return;
        }
        try
        {
            // 等首帧信息就绪（state 里才有分辨率/码率）
            await Task.Delay(3000);
            for (var i = 0; i < 3 && _coreReady && _request.IsLive; i++)
            {
                PlayerStateDto state;
                try
                {
                    state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
                }
                catch
                {
                    return;
                }
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(_request.LiveChannelName))
                {
                    parts.Add(_request.LiveChannelName);
                }
                if (!string.IsNullOrWhiteSpace(_request.LiveGroup))
                {
                    parts.Add(_request.LiveGroup);
                }
                if (!string.IsNullOrWhiteSpace(state.Resolution))
                {
                    parts.Add(state.Resolution);
                }
                if (!string.IsNullOrWhiteSpace(state.VideoFormat))
                {
                    parts.Add(state.VideoFormat.ToUpperInvariant());
                }
                if (state.Bitrate > 0)
                {
                    parts.Add(state.BitrateText);
                }
                if (parts.Count > 0)
                {
                    await AppServices.Core.CallAsync("player.osd", new JsonObject
                    {
                        ["text"] = string.Join(" · ", parts),
                        ["durationMs"] = 4000,
                    });
                }
                await Task.Delay(30000);
            }
        }
        catch
        {
            // OSD 只是锦上添花，失败不影响播放
        }
    }

    private void ShowLoadingNotice(string message)
    {
        _lineLoading = true;
        PlaybackNoticeTitle.Text = "正在加载播放地址";
        PlaybackNoticeText.Text = message;
        PlaybackNoticeActions.Visibility = Visibility.Collapsed;
        PlaybackLoadingRing.Visibility = Visibility.Visible;
        PlaybackLoadingRing.IsActive = true;
        PlaybackNotice.Visibility = Visibility.Visible;
        UpdatePlaybackButtonsAvailability();
    }

    private void ShowEmpty(string message)
    {
        _real = false;
        _coreReady = false;
        _ready = false;
        _lineLoading = false;
        _playing = false;
        PlaybackNoticeTitle.Text = _request.IsLive ? "直播打不开" : "播放失败";
        PlaybackNoticeText.Text = _request.IsLive
            ? message + "\n可以换一个频道，或换一条线路。"
            : message + "\n可以返回详情换一条线路，或播放下面的测试信号确认放映机。";
        PlaybackNoticeActions.Visibility = Visibility.Visible;
        CrossSourceButton.Visibility = _request.IsLive ? Visibility.Collapsed : Visibility.Visible;
        PlaybackLoadingRing.IsActive = false;
        PlaybackLoadingRing.Visibility = Visibility.Collapsed;
        PlaybackNotice.Visibility = Visibility.Visible;
        PlayerMedia.Visibility = Visibility.Visible;
        VideoHost.Visibility = Visibility.Collapsed;
        QualityTag.Visibility = Visibility.Collapsed;
        FormatTag.Visibility = Visibility.Collapsed;
        CenterButton.Visibility = Visibility.Collapsed;
        CenterButton.IsEnabled = false;
        SeekSlider.IsEnabled = false;
        SeekSlider.Visibility = Visibility.Collapsed;
        CurTime.Text = "—";
        DurTime.Text = "—";
        PlayerSub.Text = _request.IsLive ? "直播源未返回地址" : "片源未提供播放地址";
        PlayerEp.Text = "片源未提供线路";
        NextButton.Visibility = Visibility.Collapsed;
        App.MainWindow?.SetStatus("PLAYBACK · NO SOURCE");
        UpdatePlaybackUi();
        CurTime.Text = "—";
        DurTime.Text = "—";
    }

    private void CrossSourceSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_request.IsLive) return;
        AppServices.PendingCrossSourceRequest =
            $"{_request.Film.RealSiteKey}#{_request.Film.RealItemId}";
        Back_Click(sender, e);
    }

    private void StartTimer()
    {
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _timer.Tick -= Timer_Tick;
        _timer.Tick += Timer_Tick;
        _timer.Start();
    }

    private void UpdateMeta()
    {
        var film = _request.Film;
        if (_request.IsLive)
        {
            PlayerSub.Text = string.IsNullOrWhiteSpace(_request.LiveGroup)
                ? _request.LiveChannelName
                : $"{_request.LiveGroup} · {_request.LiveChannelName}";
            PlayerEp.Text = "LIVE";
            NextButton.Visibility = Visibility.Collapsed;
            return;
        }
        if (film.Episodes > 0)
        {
            var name = _request.EpisodeName is { Length: > 0 }
                ? _request.EpisodeName
                : $"第 {_request.Episode} 集";
            PlayerSub.Text = string.IsNullOrWhiteSpace(_request.SourceName)
                ? name
                : $"{_request.SourceName} · {name}";
            PlayerEp.Text = $"第 {_request.Episode} 集 / 共 {film.Episodes} 集";
            NextButton.Visibility = _request.Episode < film.Episodes ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            PlayerSub.Text = string.IsNullOrWhiteSpace(_request.SourceName)
                ? $"{film.Kind} · {film.Duration}"
                : _request.SourceName;
            var kind = string.IsNullOrWhiteSpace(film.Kind) ? "" : film.Kind;
            var dur = string.IsNullOrWhiteSpace(film.Duration) ? "" : film.Duration;
            PlayerEp.Text = kind.Length == 0 ? dur : dur.Length == 0 ? kind : $"{kind} · {dur}";
            NextButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>首帧看门狗：mpv 已经 loadfile 但迟迟没有时间轴进展 = 流打不开（网盘直链常见）。</summary>
    private DateTime _startedAt;
    private bool _stallReported;
    private bool _liveFrameSeen;
    private bool _liveNoFrameHinted;
    private const double StallSeconds = 20;

    private async void Timer_Tick(object? sender, object e)
    {
        if (!_ready)
        {
            return;
        }
        if (_real)
        {
            PlayerStateDto state;
            try
            {
                state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
            }
            catch
            {
                return;
            }
            if (!_ready)
            {
                return;
            }

            if (state.Duration is > 0)
            {
                _duration = state.Duration.Value;
            }
            if (state.TimePos is >= 0)
            {
                _position = state.TimePos.Value;
            }
            SyncControlsFromState(state);

            // 直播没有时间轴，看门狗不能杀播放；但如果 15 秒还没出画面，至少提示一次「源可能失效」。
            if (_request.IsLive)
            {
                // 判据不能只看 dwidth：直播流的 dwidth 要等解码器初始化完才有值，
                // 而 15 秒时可能刚好还没到（实测画面已出但提示仍弹出）。
                // 有分辨率、有视频格式或有时长/码率任一即认为「出画面了」。
                var hasPicture = state.Width > 0 || state.Height > 0 ||
                                 !string.IsNullOrWhiteSpace(state.VideoFormat) ||
                                 state.Bitrate > 0;
                if (hasPicture)
                {
                    _liveFrameSeen = true;
                    _liveNoFrame = false;
                    // 之前误报过就把提示撤掉
                    if (_liveNoFrameHinted)
                    {
                        _liveNoFrameHinted = false;
                        PlayerSub.Text = string.IsNullOrWhiteSpace(_request.LiveGroup)
                            ? _request.LiveChannelName
                            : $"{_request.LiveGroup} · {_request.LiveChannelName}";
                        App.MainWindow?.SetStatus("LIVE · PLAYING");
                    }
                }
                else if (!_liveFrameSeen && !_liveNoFrameHinted &&
                         (DateTime.Now - _startedAt).TotalSeconds > 20)
                {
                    _liveNoFrameHinted = true;
                    _liveNoFrame = true;
                    ShowLiveChrome(true);
                    _liveLastMoveAt = DateTime.Now;
                    App.MainWindow?.ShowStatus("直播流暂无画面 · 可能是源失效，可换线或换频道");
                    PlayerSub.Text = "直播流暂无画面";
                }
            }

            // 点播：首帧超时（流打不开）才走换线/失败提示
            if (!_request.IsLive && !_stallReported && _duration <= 0 && _position <= 0 &&
                (DateTime.Now - _startedAt).TotalSeconds > StallSeconds)
            {
                _stallReported = true;
                var note = _info?.Note is { Length: > 0 } n
                    ? n
                    : "这条线路 20 秒内没有返回任何画面数据";
                if (await SwitchToNextLineAsync($"线路无响应：{note}"))
                {
                    return;
                }
                ShowEmpty($"线路无响应：{note}");
                return;
            }

            // 片尾跳过：距结尾剩余不足阈值时直接下一集（对齐 Android skipEnd / TVBox et）
            if (!_request.IsLive && !_skipEndFired && _skipEndSec > 0.5 &&
                _duration > 0 && _position > 0 && _position + _skipEndSec >= _duration)
            {
                _skipEndFired = true;
                if (HasNextEpisode())
                {
                    _autoNextPending = false;
                    App.MainWindow?.ShowStatus($"已跳过片尾（{FormatTime(_skipEndSec)}）· 下一集");
                    await GoToNextEpisodeAsync();
                    return;
                }
            }

            _playing = !state.Paused;
            RemoteMediaState.Update(_position, _duration, _playing);
            _suppressSeek = true;
            SeekSlider.Maximum = Math.Max(1, _duration);
            SeekSlider.Value = Math.Clamp(_position, 0, Math.Max(1, _duration));
            _suppressSeek = false;
            CurTime.Text = FormatTime(_position);
            DurTime.Text = FormatTime(_duration);
            CenterIcon.Glyph = _playing ? "\uE769" : "\uE768";
            PlayToggleIcon.Glyph = _playing ? "\uE769" : "\uE768";

            if (_request.IsLive)
            {
                UpdateLiveProgramUi();
                UpdateLivePausedUi();
            }

            if (state.Eof)
            {
                _playing = false;
                await HandleEofAsync();
            }
            else
            {
                _eofHandled = false;
                _autoNextPending = false;
            }

            if (!_request.IsLive && _duration > 0)
            {
                await SaveHistoryAsync(force: false);
                // 跨过弹幕分片边界就换一段（内部自己有 10 分钟粒度与并发保护）
                await EnsureDanmakuChunkAsync();
            }
            return;
        }

        _position = Math.Min(_duration, _position + 0.6);
        if (_position >= _duration)
        {
            _playing = false;
            _timer?.Stop();
            PlayToggleIcon.Glyph = "\uE768";
            CenterIcon.Glyph = "\uE768";
        }
        UpdatePlaybackUi();
    }

    /// <summary>把 mpv 的真实状态同步到控件（倍速/音轨/字幕/分辨率/码率）。</summary>
    private void SyncControlsFromState(PlayerStateDto state)
    {
        if (state.Speed > 0 && Math.Abs(state.Speed - _speed) > 0.01)
        {
            _speed = state.Speed;
            SpeedText.Text = $"{_speed:0.0}×";
        }
        if (!string.IsNullOrWhiteSpace(state.Resolution))
        {
            QualityText.Text = state.Resolution;
            if (_request.IsLive)
            {
                LiveResText.Text = state.Resolution;
            }
        }
        if (!string.IsNullOrWhiteSpace(state.VideoFormat))
        {
            FormatText.Text = state.VideoFormat.ToUpperInvariant();
        }
        _subDelay = state.SubDelay;
        _subScale = state.SubScale > 0 ? state.SubScale : _subScale;
        // 音量是 mpv 全局属性：可能被滚轮/按键绑定改掉，2 秒内回读到滑块与图标
        SyncVolumeFromState(state.Volume);
    }

    /// <summary>EOF：自动连播（3 秒倒计时，可被用户操作打断）。</summary>
    private async Task HandleEofAsync()
    {
        if (_eofHandled || _autoNextPending)
        {
            return;
        }
        _eofHandled = true;
        if (_request.IsLive || !AppPrefs.Current.AutoNext)
        {
            return;
        }
        if (!HasNextEpisode())
        {
            PlayerSub.Text = "已是最后一集";
            return;
        }

        _autoNextPending = true;
        for (var left = 3; left > 0; left--)
        {
            PlayerSub.Text = $"{left} 秒后自动播放下一集…";
            await Task.Delay(1000);
            // 用户在这 3 秒里暂停/切集/离开页面都要取消自动连播
            if (!_autoNextPending || !_ready || _timer is null)
            {
                return;
            }
        }
        _autoNextPending = false;
        PlayerSub.Text = "自动连播下一集";
        await GoToNextEpisodeAsync();
    }

    private bool HasNextEpisode()
    {
        var film = _request.Film;
        if (film.PlayLines.Count > 0)
        {
            var line = film.PlayLines[Math.Clamp(_request.LineIndex, 0, film.PlayLines.Count - 1)];
            return _request.EpisodeIndex + 1 < line.Episodes.Count;
        }
        return film.Episodes > 0 && _request.Episode < film.Episodes;
    }

    private void UpdatePlaybackUi()
    {
        _suppressSeek = true;
        SeekSlider.Value = Math.Clamp(_position, 0, Math.Max(1, _duration));
        _suppressSeek = false;
        CurTime.Text = FormatTime(_position);
        DurTime.Text = FormatTime(_duration);
        CenterIcon.Glyph = _playing ? "\uE769" : "\uE768";
        PlayToggleIcon.Glyph = _playing ? "\uE769" : "\uE768";
        UpdatePlaybackButtonsAvailability();
    }

    /// <summary>线路没解析出来 / 播放器没就绪时，播放按钮统一变灰且不可点击。</summary>
    private void UpdatePlaybackButtonsAvailability()
    {
        if (CenterButton is null || PlayToggleButton is null)
        {
            return;
        }
        var interactive = _ready && !_lineLoading && !_shutdown;
        CenterButton.IsEnabled = interactive;
        CenterButton.Opacity = interactive ? 1 : 0.55;
        CenterButton.Background = interactive
            ? new SolidColorBrush(ColorHelper.FromArgb(0xEB, 0xEF, 0xE6, 0xD6))
            : new SolidColorBrush(ColorHelper.FromArgb(0x99, 0x8E, 0x8A, 0x82));
        CenterIcon.Foreground = interactive
            ? (Brush)Application.Current.Resources["DarkInkBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x3F, 0x3D, 0x3A));
        PlayToggleButton.IsEnabled = interactive;
        PlayToggleButton.Opacity = interactive ? 1 : 0.45;
        PlayToggleIcon.Foreground = interactive
            ? (Brush)Application.Current.Resources["MediaPaperBrush"]
            : (Brush)Application.Current.Resources["MediaMutedBrush"];
    }

    private async void PlayToggle_Click(object sender, RoutedEventArgs e) => await TogglePlayAsync();

    private async Task TogglePlayAsync()
    {
        if (!_ready || _lineLoading)
        {
            return;
        }
        _autoNextPending = false;
        if (_real)
        {
            var paused = _playing;
            try
            {
                await AppServices.Core.CallAsync("player.pause", new JsonObject { ["paused"] = paused });
                _playing = !paused;
                UpdatePlaybackUi();
            }
            catch
            {
            }
            return;
        }
        if (_position >= _duration)
        {
            _position = 0;
        }
        _playing = !_playing;
        if (_playing)
        {
            _timer?.Start();
        }
        else
        {
            _timer?.Stop();
        }
        UpdatePlaybackUi();
    }

    private async void Seek_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || _suppressSeek)
        {
            return;
        }
        _position = e.NewValue;
        CurTime.Text = FormatTime(_position);
        if (_real)
        {
            try
            {
                await AppServices.Core.CallAsync("player.seek", new JsonObject { ["seconds"] = _position });
            }
            catch
            {
            }
        }
    }

    private async void Volume_Click(object sender, RoutedEventArgs e) => await ToggleMuteAsync();

    private async void VolumeSlider_ValueChanged(object sender,
        Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolume || !_ready)
        {
            return;
        }
        await SetVolumeAsync(e.NewValue);
        App.MainWindow?.ShowStatus(_muted ? "已静音" : $"音量 {Math.Round(_volume):0}%");
    }

    /// <summary>滚轮调音量：每次 ±5。XAML 层接不到的（mpv 子窗 / 独立控制条窗）由
    /// InstallVodWheelHook 的低级鼠标钩子兜底。</summary>
    private void PlayerRoot_PointerWheelChanged(object sender, PointerRoutedEventArgs e) => HandleVolumeWheel(e);

    private void HandleVolumeWheel(PointerRoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }
        // 直播频道 / 节目单抽屉里滚轮应滚列表，不要被音量劫持。
        if (_request.IsLive && LivePanelHost.Visibility == Visibility.Visible)
        {
            return;
        }
        int delta;
        try
        {
            delta = e.GetCurrentPoint(null).Properties.MouseWheelDelta;
        }
        catch
        {
            return;
        }
        if (delta == 0)
        {
            return;
        }
        e.Handled = true;
        _ = AdjustVolumeAsync(delta > 0 ? 5 : -5);
    }

    private void InstallVodWheelHook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            return;
        }
        try
        {
            _mouseHookProc = MouseHookProc;    // 持有引用，防 GC
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseHookProc, GetModuleHandle(null), 0);
        }
        catch
        {
            _mouseHook = IntPtr.Zero;
        }
    }

    private void RemoveVodWheelHook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            try
            {
                UnhookWindowsHookEx(_mouseHook);
            }
            catch
            {
            }
            _mouseHook = IntPtr.Zero;
        }
        _mouseHookProc = null;
    }

    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // 只处理「前台是本进程窗口」的滚轮：别的程序、本程序其它页面一律放行
        if (nCode >= 0 && wParam == (IntPtr)WmMouseWheel && _ready && !_shutdown)
        {
            try
            {
                if (_request.IsLive && LivePanelHost.Visibility == Visibility.Visible)
                {
                    return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }
                var fg = GetForegroundWindow();
                GetWindowThreadProcessId(fg, out var fgPid);
                if (fgPid == (uint)Environment.ProcessId)
                {
                    var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                    var delta = (short)((info.mouseData >> 16) & 0xFFFF);
                    if (delta != 0)
                    {
                        var step = delta > 0 ? 5 : -5;
                        _ = DispatcherQueue.TryEnqueue(() => _ = AdjustVolumeAsync(step));
                        return (IntPtr)1;      // 吞掉：别让 mpv 默认绑定拿去 seek
                    }
                }
            }
            catch
            {
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>双击退出全屏的命中判断：点在主窗口（画面）上才算，点顶/底控制条（独立窗口）不算。</summary>
    private bool IsVodPicturePoint(int screenX, int screenY)
    {
        if (!_fullScreen || !_ready || App.MainWindow is null)
        {
            return false;
        }
        if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
        {
            return false;
        }
        var hit = WindowFromPoint(new Point32 { X = screenX, Y = screenY });
        if (hit == IntPtr.Zero)
        {
            return false;
        }
        return GetAncestor(hit, 2) == WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
    }

    private void InstallVodKeyboardHook()
    {
        if (_keyboardHook != IntPtr.Zero || _request.IsLive)
        {
            return;
        }
        try
        {
            _keyboardHookProc = VodKeyboardHookProc;
            _keyboardHook = SetWindowsHookExKb(WhKeyboardLl, _keyboardHookProc, GetModuleHandle(null), 0);
        }
        catch
        {
            _keyboardHook = IntPtr.Zero;
        }
    }

    private void RemoveVodKeyboardHook()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            try
            {
                UnhookWindowsHookEx(_keyboardHook);
            }
            catch
            {
            }
            _keyboardHook = IntPtr.Zero;
        }
        _keyboardHookProc = null;
    }

    private IntPtr VodKeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WmKeyDown || wParam == (IntPtr)WmSysKeyDown) &&
            _ready && !_shutdown && !_request.IsLive && _fullScreen)
        {
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out var fgPid);
                if (fgPid == (uint)Environment.ProcessId)
                {
                    // Ctrl / Alt / Win 组合键留给系统与其它功能
                    if ((GetKeyState(VkControl) & 0x8000) == 0 &&
                        (GetKeyState(VkMenu) & 0x8000) == 0 &&
                        (GetKeyState(VkLWin) & 0x8000) == 0)
                    {
                        var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                        var key = (Windows.System.VirtualKey)info.vkCode;
                        if (IsVodShortcut(key))
                        {
                            var shift = (GetKeyState(VkShift) & 0x8000) != 0;
                            _ = DispatcherQueue.TryEnqueue(() => ApplyVodShortcut(key, shift));
                            return (IntPtr)1;      // 吞掉，避免和 XAML 层 / 聚焦按钮重复响应
                        }
                    }
                }
            }
            catch
            {
            }
        }
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private async Task AdjustVolumeAsync(double delta)
    {
        if (!_ready)
        {
            return;
        }
        await SetVolumeAsync(_volume + delta);
        App.MainWindow?.ShowStatus(_muted ? "已静音" : $"音量 {Math.Round(_volume):0}%");
    }

    private async Task ToggleMuteAsync()
    {
        if (!_ready)
        {
            return;
        }
        if (_muted || _volume <= 0)
        {
            await SetVolumeAsync(_lastVolume > 0 ? _lastVolume : 100);
        }
        else
        {
            _lastVolume = _volume;
            await SetVolumeAsync(0);
        }
        App.MainWindow?.ShowStatus(_muted ? "已静音" : $"音量 {Math.Round(_volume):0}%");
    }

    private async Task SetVolumeAsync(double volume)
    {
        var target = Math.Clamp(Math.Round(volume), 0, 100);
        _volume = target;
        _muted = target <= 0;
        if (target > 0)
        {
            _lastVolume = target;
        }
        UpdateVolumeUi();
        if (!_real)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.volume", new JsonObject { ["volume"] = target });
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("设置音量失败：" + ex.Message);
        }
    }

    private void UpdateVolumeUi()
    {
        _suppressVolume = true;
        try
        {
            if (Math.Abs(VolumeSlider.Value - _volume) > 0.01)
            {
                VolumeSlider.Value = _volume;
            }
            if (Math.Abs(LiveVolumeSlider.Value - _volume) > 0.01)
            {
                LiveVolumeSlider.Value = _volume;
            }
        }
        finally
        {
            _suppressVolume = false;
        }
        VolumeIcon.Glyph = _muted ? "\uE74F" : "\uE995";
        VolumeIcon.Opacity = _muted ? 0.55 : 1;
        LiveVolumeIcon.Glyph = _muted ? "\uE74F" : "\uE995";
        LiveVolumeIcon.Opacity = _muted ? 0.55 : 1;
    }

    /// <summary>状态回读：mpv 自己改过音量（如滚轮 / 按键绑定）后，滑块和图标跟上。</summary>
    private void SyncVolumeFromState(double volume)
    {
        var v = Math.Clamp(Math.Round(volume), 0, 100);
        if (Math.Abs(v - _volume) < 0.5)
        {
            return;
        }
        _volume = v;
        _muted = v <= 0;
        if (v > 0)
        {
            _lastVolume = v;
        }
        UpdateVolumeUi();
    }

    // ── 播放能力菜单──────────────────────────────────────────────

    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var speed in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 2.5, 3.0 })
        {
            var item = new MenuFlyoutItem
            {
                Text = $"{speed:0.0}×" + (Math.Abs(speed - _speed) < 0.01 ? "  ✓" : ""),
            };
            item.Click += async (_, _) => await SetSpeedAsync(speed);
            menu.Items.Add(item);
        }
        menu.ShowAt(SpeedButton);
    }

    private async Task SetSpeedAsync(double speed)
    {
        _speed = Math.Clamp(speed, 0.25, 4.0);
        SpeedText.Text = $"{_speed:0.0}×";
        if (_filmKey.Length > 0)
        {
            // 同片切集 / 换线保留手选倍速（对齐 Android videoSpeed）
            AppPrefs.UpdateFilmPlayback(_filmKey, fp => fp.Speed = _speed);
        }
        if (!_coreReady)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "speed",
                ["value"] = _speed,
            });
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("设置倍速失败：" + ex.Message);
        }
    }

    /// <summary>[ / ] 步进倍速：沿用倍速菜单的档位（0.5 → 3.0）。</summary>
    private async Task StepSpeedAsync(int direction)
    {
        var steps = new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 2.5, 3.0 };
        var idx = 0;
        var best = double.MaxValue;
        for (var i = 0; i < steps.Length; i++)
        {
            var d = Math.Abs(steps[i] - _speed);
            if (d < best)
            {
                best = d;
                idx = i;
            }
        }
        idx = Math.Clamp(idx + Math.Sign(direction), 0, steps.Length - 1);
        if (Math.Abs(steps[idx] - _speed) < 0.001)
        {
            App.MainWindow?.ShowStatus($"倍速 {_speed:0.##}×（已到{(direction > 0 ? "最高" : "最低")}档）");
            return;
        }
        await SetSpeedAsync(steps[idx]);
        App.MainWindow?.ShowStatus($"倍速 {_speed:0.##}×");
    }

    /// <summary>键盘快进/快退 / 数字键跳进度共用的跳转（同步滑块与时间标签）。</summary>
    private async Task SeekToAsync(double target, string? status = null)
    {
        if (!_ready || _duration <= 0.5)
        {
            return;
        }
        target = Math.Clamp(target, 0, Math.Max(0, _duration - 0.2));
        _position = target;
        _suppressSeek = true;
        try
        {
            SeekSlider.Value = Math.Clamp(target, 0, Math.Max(1, _duration));
        }
        finally
        {
            _suppressSeek = false;
        }
        CurTime.Text = FormatTime(target);
        if (_real)
        {
            try
            {
                await AppServices.Core.CallAsync("player.seek", new JsonObject { ["seconds"] = target });
            }
            catch
            {
            }
        }
        if (status is not null)
        {
            App.MainWindow?.ShowStatus($"{status} → {FormatTime(target)}");
        }
    }

    /// <summary>S 截图：mpv screenshot-to-file 到 图片\CatClawVideo\，文件名带片名 + 时间。</summary>
    private async Task SaveScreenshotAsync()
    {
        if (!_real || !_coreReady)
        {
            App.MainWindow?.ShowStatus("还没开始播放，无法截图");
            return;
        }
        if ((DateTime.Now - _lastScreenshotAt).TotalMilliseconds < 600)
        {
            return;
        }
        _lastScreenshotAt = DateTime.Now;
        try
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrWhiteSpace(pictures))
            {
                pictures = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            var dir = Path.Combine(pictures, "CatClawVideo");
            Directory.CreateDirectory(dir);
            // 片名 + 可选集名，去掉文件名非法字符
            var title = SanitizeFilePart(_request.Film.Title);
            if (_request.Episode > 0 && _request.Film.Episodes > 0)
            {
                title += $"_E{_request.Episode:00}";
            }
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var path = Path.Combine(dir, $"{title}_{stamp}.png");
            for (var n = 2; File.Exists(path); n++)
            {
                path = Path.Combine(dir, $"{title}_{stamp}_{n}.png");
            }
            await AppServices.Core.CallAsync("player.screenshot", new JsonObject { ["path"] = path });
            App.MainWindow?.ShowStatus($"截图已保存：{path}");
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("截图失败：" + ex.Message);
        }
    }

    private async void Screenshot_Click(object sender, RoutedEventArgs e) => await SaveScreenshotAsync();

    private static string SanitizeFilePart(string? raw)
    {
        var s = (raw ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            s = s.Replace(c, '_');
        }
        s = s.Replace(' ', '_');
        if (s.Length == 0)
        {
            s = "screenshot";
        }
        if (s.Length > 48)
        {
            s = s[..48];
        }
        return s;
    }

    private void Aspect_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        foreach (var (key, label) in new[]
                 {
                     ("fit", "适应（保留黑边）"), ("fill", "填充（裁切铺满）"),
                     ("16:9", "强制 16:9"), ("4:3", "强制 4:3"), ("original", "原始比例"),
                 })
        {
            var item = new MenuFlyoutItem
            {
                Text = label + (key == _aspect ? "  ✓" : ""),
            };
            item.Click += async (_, _) => await ApplyAspectAsync(key);
            menu.Items.Add(item);
        }
        menu.ShowAt(AspectButton);
    }

    private async void Audio_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        PlayerTracksDto? tracks = null;
        if (_coreReady)
        {
            try
            {
                tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
            }
            catch
            {
            }
        }
        if (tracks is null || tracks.Audio.Count == 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "这条流没有可选音轨", IsEnabled = false });
            menu.ShowAt(AudioButton);
            return;
        }
        foreach (var track in tracks.Audio)
        {
            var item = new MenuFlyoutItem
            {
                Text = track.Display + (track.Selected ? "  ✓" : ""),
            };
            item.Click += async (_, _) => await SetAudioTrackAsync(track.Id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var off = new MenuFlyoutItem { Text = "关闭声音轨" };
        off.Click += async (_, _) => await SetAudioTrackAsync(-1);
        menu.Items.Add(off);
        menu.ShowAt(AudioButton);
    }

    private async Task SetAudioTrackAsync(int id, bool remember = true)
    {
        if (!_coreReady)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "aid",
                ["value"] = id <= 0 ? "no" : id.ToString(),
            });
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("切换音轨失败：" + ex.Message);
            return;
        }
        if (!remember || _filmKey.Length == 0)
        {
            return;
        }
        // 记住手选音轨：按「语言|标题|编码」签名存，切集 / 换线时按签名找回来
        var key = "off";
        if (id > 0)
        {
            try
            {
                var tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
                var index = tracks.Audio.FindIndex(t => t.Id == id);
                if (index < 0)
                {
                    return;
                }
                key = TrackKey(tracks.Audio[index], index);
            }
            catch
            {
                return;
            }
        }
        AppPrefs.UpdateFilmPlayback(_filmKey, fp => fp.AudioTrack = key);
    }

    /// <summary>轨道签名：语言 | 标题 | 编码（全空时退回 #序号）。</summary>
    private static string TrackSignature(PlayerTrackDto track)
        => $"{track.Lang.Trim().ToLowerInvariant()}|{track.Title.Trim().ToLowerInvariant()}|{track.Codec.Trim().ToLowerInvariant()}";

    private static string TrackKey(PlayerTrackDto track, int ordinal)
    {
        var signature = TrackSignature(track);
        return signature == "||" ? $"#{ordinal}" : signature;
    }

    /// <summary>对白字幕轨：排除弹幕外挂轨（它是 App 自己挂的，不属于用户字幕记忆）。</summary>
    private static List<PlayerTrackDto> DialogueSubtitles(PlayerTracksDto tracks)
        => tracks.Sub.Where(t => !(t.External && t.Title.Contains("弹幕"))).ToList();

    private static int? FindTrackId(List<PlayerTrackDto> list, string key)
    {
        if (key.StartsWith('#'))
        {
            return int.TryParse(key.AsSpan(1), out var ordinal) && ordinal >= 0 && ordinal < list.Count
                ? list[ordinal].Id
                : null;
        }
        foreach (var track in list)
        {
            if (TrackSignature(track) == key)
            {
                return track.Id;
            }
        }
        return null;
    }

    /// <summary>
    /// 恢复按影片记住的手选音轨 / 字幕轨（对齐 Android TrackMemory）。
    /// 刚 loadfile 时 mpv 的 track-list 可能还没出来，所以最多轮询等 <paramref name="waitSeconds"/> 秒；
    /// 没有记忆时立刻返回，不拖慢起播。
    /// </summary>
    private async Task RestoreFilmTracksAsync(int loadGen, int waitSeconds)
    {
        if (_request.IsLive || _filmKey.Length == 0)
        {
            return;
        }
        var filmPrefs = AppPrefs.GetFilmPlayback(_filmKey);
        var wantAudio = filmPrefs?.AudioTrack is { Length: > 0 };
        var wantSub = filmPrefs?.SubTrack is { Length: > 0 };
        if (!wantAudio && !wantSub)
        {
            return;
        }
        PlayerTracksDto? tracks = null;
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, waitSeconds));
        while (loadGen == _loadGeneration && _coreReady && !_shutdown)
        {
            try
            {
                tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
            }
            catch
            {
                tracks = null;
            }
            if (tracks is { Count: > 0 })
            {
                break;
            }
            if (DateTime.UtcNow >= deadline)
            {
                return;
            }
            await Task.Delay(220);
        }
        if (tracks is null || tracks.Count == 0 || loadGen != _loadGeneration || !_coreReady)
        {
            return;
        }
        if (wantAudio)
        {
            var audio = filmPrefs!.AudioTrack!;
            if (audio == "off")
            {
                await SetAudioTrackAsync(-1, remember: false);
            }
            else
            {
                var id = FindTrackId(tracks.Audio, audio);
                if (id is not null)
                {
                    await SetAudioTrackAsync(id.Value, remember: false);
                }
            }
        }
        if (wantSub && loadGen == _loadGeneration && _coreReady)
        {
            var sub = filmPrefs!.SubTrack!;
            if (sub == "off")
            {
                await SetSubtitleTrackAsync(-1, remember: false);
            }
            else
            {
                var id = FindTrackId(DialogueSubtitles(tracks), sub);
                if (id is not null)
                {
                    await SetSubtitleTrackAsync(id.Value, remember: false);
                }
            }
        }
    }

    private async void Subtitle_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        PlayerTracksDto? tracks = null;
        if (_coreReady)
        {
            try
            {
                tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
            }
            catch
            {
            }
        }

        if (tracks is not null)
        {
            foreach (var track in tracks.Sub)
            {
                var item = new MenuFlyoutItem
                {
                    Text = track.Display + (track.Selected ? "  ✓" : ""),
                };
                var id = track.Id;
                item.Click += async (_, _) => await SetSubtitleTrackAsync(id);
                menu.Items.Add(item);
            }
            if (tracks.Sub.Count == 0)
            {
                menu.Items.Add(new MenuFlyoutItem { Text = "这条流没有内嵌字幕", IsEnabled = false });
            }
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var off = new MenuFlyoutItem { Text = "关闭字幕" };
        off.Click += async (_, _) => await SetSubtitleTrackAsync(-1);
        menu.Items.Add(off);

        var local = new MenuFlyoutItem { Text = "挂载本地字幕…" };
        local.Click += async (_, _) => await PickLocalSubtitleAsync();
        menu.Items.Add(local);

        var search = new MenuFlyoutItem { Text = "在线匹配字幕（按片名）" };
        search.Click += async (_, _) => await SearchOnlineSubtitleAsync();
        menu.Items.Add(search);

        menu.Items.Add(new MenuFlyoutSeparator());
        var minus = new MenuFlyoutItem { Text = $"字幕延迟 −{AppPrefs.Current.SubtitleDelayStep:0.0}s（当前 {_subDelay:+0.0;-0.0;0.0}s）" };
        minus.Click += async (_, _) => await AdjustSubtitleDelayAsync(-AppPrefs.Current.SubtitleDelayStep);
        menu.Items.Add(minus);
        var plus = new MenuFlyoutItem { Text = $"字幕延迟 +{AppPrefs.Current.SubtitleDelayStep:0.0}s" };
        plus.Click += async (_, _) => await AdjustSubtitleDelayAsync(AppPrefs.Current.SubtitleDelayStep);
        menu.Items.Add(plus);
        var reset = new MenuFlyoutItem { Text = "字幕延迟归零" };
        reset.Click += async (_, _) => await SetSubtitleDelayAsync(0);
        menu.Items.Add(reset);

        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var scale in new[] { 0.8, 1.0, 1.2, 1.5, 2.0 })
        {
            var item = new MenuFlyoutItem
            {
                Text = $"字幕缩放 {scale:0.0}×" + (Math.Abs(scale - _subScale) < 0.01 ? "  ✓" : ""),
            };
            var value = scale;
            item.Click += async (_, _) => await SetSubtitleScaleAsync(value);
            menu.Items.Add(item);
        }
        menu.ShowAt(SubtitleButton);
    }

    private async Task SetSubtitleTrackAsync(int id, bool remember = true)
    {
        if (!_coreReady)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "sid",
                ["value"] = id <= 0 ? "no" : id.ToString(),
            });
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("切换字幕失败：" + ex.Message);
            return;
        }
        if (!remember || _filmKey.Length == 0)
        {
            return;
        }
        // 记住手选字幕轨（含「关闭字幕」）：按签名存，切集 / 换线找回
        var key = "off";
        if (id > 0)
        {
            try
            {
                var tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
                var list = DialogueSubtitles(tracks);
                var index = list.FindIndex(t => t.Id == id);
                if (index < 0 || list[index].External)
                {
                    // 弹幕轨 / 本机外挂字幕：只对当前这一集有效，不写进字幕记忆
                    return;
                }
                key = TrackKey(list[index], index);
            }
            catch
            {
                return;
            }
        }
        AppPrefs.UpdateFilmPlayback(_filmKey, fp => fp.SubTrack = key);
    }

    private async Task AdjustSubtitleDelayAsync(double delta)
    {
        await SetSubtitleDelayAsync(_subDelay + delta);
    }

    private async Task SetSubtitleDelayAsync(double delay)
    {
        _subDelay = Math.Clamp(delay, -30, 30);
        if (_coreReady)
        {
            try
            {
                await AppServices.Core.CallAsync("player.set", new JsonObject
                {
                    ["name"] = "sub-delay",
                    ["value"] = _subDelay,
                });
            }
            catch
            {
            }
        }
        App.MainWindow?.ShowStatus($"字幕延迟 {_subDelay:+0.0;-0.0;0.0}s");
    }

    private async Task SetSubtitleScaleAsync(double scale)
    {
        _subScale = Math.Clamp(scale, 0.3, 4.0);
        if (_coreReady)
        {
            try
            {
                await AppServices.Core.CallAsync("player.set", new JsonObject
                {
                    ["name"] = "sub-scale",
                    ["value"] = _subScale,
                });
            }
            catch
            {
            }
        }
        App.MainWindow?.ShowStatus($"字幕缩放 {_subScale:0.0}×");
    }

    private async Task PickLocalSubtitleAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".srt");
        picker.FileTypeFilter.Add(".ass");
        picker.FileTypeFilter.Add(".ssa");
        picker.FileTypeFilter.Add(".vtt");
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!));
        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }
        await MtSubtitleAsync(file.Path, file.Name);
    }

    /// <summary>挂载一条外挂字幕（本地文件或已生成的字幕/弹幕 ASS 都走这里）。</summary>
    private async Task MtSubtitleAsync(string path, string title, bool select = true)
    {
        if (!_coreReady)
        {
            return;
        }
        try
        {
            await AppServices.Core.CallAsync("player.sub-add", new JsonObject
            {
                ["url"] = path,
                ["title"] = title,
                ["select"] = select,
                ["lang"] = "chi",
            });
            App.MainWindow?.ShowStatus($"已挂载字幕：{title}");
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("挂载字幕失败：" + ex.Message);
        }
    }

    private async Task SearchOnlineSubtitleAsync()
    {
        var film = _request.Film;
        try
        {
            App.MainWindow?.ShowStatus("正在按片名搜索字幕…");
            var result = await SubtitleService.FindAsync(film.Title, _duration);
            if (result is null || string.IsNullOrWhiteSpace(result.Path))
            {
                App.MainWindow?.ShowStatus("没有找到匹配的字幕，可以手动挂载本地字幕");
                return;
            }
            await MtSubtitleAsync(result.Path, result.Title);
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("在线字幕失败：" + ex.Message);
        }
    }

    private async void Danmaku_Click(object sender, RoutedEventArgs e) => await ToggleDanmakuAsync();

    private async Task ToggleDanmakuAsync()
    {
        _danmakuOn = !_danmakuOn;
        AppPrefs.Current.DanmakuEnabled = _danmakuOn;
        AppPrefs.Save();
        SetDanmakuLabel();
        if (_danmakuOn)
        {
            await EnableDanmakuAsync();
        }
        else
        {
            await DisableDanmakuAsync();
        }
    }

    private async Task EnableDanmakuAsync()
    {
        if (!_coreReady || _request.IsLive)
        {
            App.MainWindow?.ShowStatus("直播不出弹幕（没有时间轴）");
            return;
        }
        try
        {
            // 先摘掉上一次挂的弹幕轨，避免反复开关后堆一叠同名轨
            await RemoveDanmakuTrackAsync();
            App.MainWindow?.ShowStatus("正在拉取弹幕…");
            // 按当前播放位置取分片（长片弹幕上万条，整份 ASS 太大）
            var ass = await DanmakuService.BuildAssForAsync(
                _request.Film,
                _request.EpisodeName is { Length: > 0 } ep ? ep : $"第 {_request.Episode} 集",
                _duration,
                _info?.DanmakuUrl,
                _position);
            if (string.IsNullOrWhiteSpace(ass.FilePath))
            {
                App.MainWindow?.ShowStatus(ass.Message);
                _danmakuOn = false;
                SetDanmakuLabel();
                return;
            }
            await AttachDanmakuTrackAsync(ass.FilePath, ass.Count);
            _danmakuChunk = ass.Chunk;
            var blocked = ass.Blocked > 0 ? $" · 已屏蔽 {ass.Blocked} 条" : "";
            App.MainWindow?.ShowStatus(ass.TotalCount > ass.Count
                ? $"弹幕已开启（本段 {ass.Count} / 全片 {ass.TotalCount} 条{blocked}）"
                : $"弹幕已开启（{ass.Count} 条{blocked}）");
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("弹幕失败：" + ex.Message);
            _danmakuOn = false;
            SetDanmakuLabel();
        }
    }

    /// <summary>当前挂着的弹幕分片号；-1 = 没挂。</summary>
    private int _danmakuChunk = -1;
    private bool _danmakuChunkLoading;

    /// <summary>
    /// 播放位置跨过分片边界时换一段弹幕。
    /// <para>长片整份 ASS 可达数万行，mpv 每次 seek 都重解析；分片后每段最多 10 分钟。</para>
    /// </summary>
    private async Task EnsureDanmakuChunkAsync()
    {
        if (!_danmakuOn || !_coreReady || _request.IsLive || _danmakuChunkLoading)
        {
            return;
        }
        var want = Math.Max(0, (int)Math.Floor(_position / DanmakuService.ChunkSeconds));
        if (want == _danmakuChunk)
        {
            return;
        }
        _danmakuChunkLoading = true;
        try
        {
            var ass = await DanmakuService.BuildAssForAsync(
                _request.Film,
                _request.EpisodeName is { Length: > 0 } ep ? ep : $"第 {_request.Episode} 集",
                _duration,
                _info?.DanmakuUrl,
                _position);
            if (string.IsNullOrWhiteSpace(ass.FilePath))
            {
                return;
            }
            await RemoveDanmakuTrackAsync();
            await AttachDanmakuTrackAsync(ass.FilePath, ass.Count);
            _danmakuChunk = ass.Chunk;
            App.MainWindow?.ShowStatus($"弹幕第 {ass.Chunk + 1} 段（{ass.Count} 条）");
        }
        catch
        {
            // 分片切换失败不影响播放，下一段再试
        }
        finally
        {
            _danmakuChunkLoading = false;
        }
    }

    private async Task DisableDanmakuAsync()
    {
        if (!_coreReady)
        {
            return;
        }
        await RemoveDanmakuTrackAsync();
        App.MainWindow?.ShowStatus("弹幕已关闭");
    }

    /// <summary>
    /// 把弹幕 ASS 挂成第二条字幕轨。
    /// <para>mpv 同一时刻只渲染一条主字幕（sid），弹幕与对白字幕要同时出现必须走
    /// <c>secondary-sid</c>：有对白字幕时弹幕挂 secondary，没有时弹幕直接当主字幕。
    /// 只用 sub-add 不选中 sid 的话，轨在 track-list 里但画面上什么都没有。</para>
    /// </summary>
    private async Task AttachDanmakuTrackAsync(string assPath, int count)
    {
        await MtSubtitleAsync(assPath, "弹幕", select: false);
        var tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
        var danmaku = tracks.Sub.LastOrDefault(t => t.External && t.Title.Contains("弹幕"));
        if (danmaku is null)
        {
            App.MainWindow?.ShowStatus("弹幕轨挂载后没有出现在轨道列表里");
            return;
        }
        var hasDialogueSub = tracks.Sub.Any(t => t.Selected && !t.Title.Contains("弹幕"));
        await AppServices.Core.CallAsync("player.set", new JsonObject
        {
            ["name"] = hasDialogueSub ? "secondary-sid" : "sid",
            ["value"] = danmaku.Id.ToString(),
        });
        if (!hasDialogueSub)
        {
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "secondary-sid",
                ["value"] = "no",
            });
        }
    }

    /// <summary>只摘弹幕那条外挂轨；对白字幕用 sub-visibility 控制，不能一起关掉。</summary>
    private async Task RemoveDanmakuTrackAsync()
    {
        try
        {
            var tracks = await AppServices.Core.CallAsync<PlayerTracksDto>("player.tracks");
            var danmakuTracks = tracks.Sub.Where(t => t.External && t.Title.Contains("弹幕")).ToList();
            // 先把 secondary-sid 摘掉，否则桶里的 sid 悬空
            await AppServices.Core.CallAsync("player.set", new JsonObject
            {
                ["name"] = "secondary-sid",
                ["value"] = "no",
            });
            foreach (var track in danmakuTracks)
            {
                await AppServices.Core.CallAsync("player.sub-remove", new JsonObject
                {
                    ["id"] = track.Id,
                });
            }
        }
        catch
        {
            // 播放器还没就绪或轨道已不存在：忽略
        }
        DanmakuService.ClearLastTrack();
    }

    // ── 片头片尾跳过（对齐 Android skip.start / skip.end + 跳过弹窗）────

    private async void Cast_Click(object sender, RoutedEventArgs e)
    {
        var url = _info?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            App.MainWindow?.ShowStatus("当前没有可投屏的播放地址");
            return;
        }
        var flyout = new MenuFlyout();
        var searching = new MenuFlyoutItem { Text = "正在搜索同一 Wi-Fi 下的电视 / 盒子…", IsEnabled = false };
        flyout.Items.Add(searching);
        flyout.ShowAt(CastButton);

        List<DlnaDevice> devices;
        try
        {
            devices = await Task.Run(() => DlnaCastService.DiscoverAsync(TimeSpan.FromSeconds(2.5)));
        }
        catch (Exception ex)
        {
            searching.Text = "搜索失败：" + ex.Message;
            return;
        }
        flyout.Items.Clear();
        if (devices.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "未发现 DLNA 设备（请确认电视与电脑在同一局域网）",
                IsEnabled = false,
            });
            return;
        }
        foreach (var device in devices)
        {
            var item = new MenuFlyoutItem { Text = device.Name };
            var picked = device;
            item.Click += async (_, _) => await CastToDeviceAsync(picked);
            flyout.Items.Add(item);
        }
    }

    private async Task CastToDeviceAsync(DlnaDevice device)
    {
        var url = _info?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }
        try
        {
            var title = _info?.Title is { Length: > 0 } t ? t : _request.Film.Title;
            await DlnaCastService.CastAsync(device, url, title);
            PlayerEp.Text = $"DLNA · {device.Name}";
            App.MainWindow?.ShowStatus($"已投屏到 {device.Name}");
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("投屏失败：" + ex.Message);
        }
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        // 菜单文案与落点都用「打开菜单这一刻」的进度，避免点下去时已经过去几秒
        var menuPos = _position;
        var menuDur = _duration;
        var menu = new MenuFlyout();
        if (menuDur > 0)
        {
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = $"当前 {FormatTime(menuPos)} / {FormatTime(menuDur)}",
                IsEnabled = false,
            });
        }
        var startInfo = _skipStartSec > 0.5 ? $"起播跳过 {FormatTime(_skipStartSec)}" : "未设置";
        menu.Items.Add(new MenuFlyoutItem { Text = $"片头：{startInfo}", IsEnabled = false });
        var canSetStart = menuDur > 0 && menuPos > 0 && menuPos < menuDur / 2;
        var markStart = new MenuFlyoutItem
        {
            Text = canSetStart ? $"把当前 {FormatTime(menuPos)} 设为片头" : "把当前设为片头（需在播放前半程）",
            IsEnabled = canSetStart,
        };
        markStart.Click += (_, _) => MarkSkipStart(menuPos);
        menu.Items.Add(markStart);
        if (_skipStartSec > 0.5)
        {
            var clearStart = new MenuFlyoutItem { Text = "清除片头" };
            clearStart.Click += (_, _) => ClearSkipStart();
            menu.Items.Add(clearStart);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var endInfo = _skipEndSec > 0.5 ? $"末尾 {FormatTime(_skipEndSec)} 自动下一集" : "未设置";
        menu.Items.Add(new MenuFlyoutItem { Text = $"片尾：{endInfo}", IsEnabled = false });
        var canSetEnd = menuDur > 0 && menuPos > menuDur / 2;
        var remain = Math.Max(0, menuDur - menuPos);
        var markEnd = new MenuFlyoutItem
        {
            Text = canSetEnd
                ? $"把剩余 {FormatTime(remain)} 设为片尾（播到此处自动下一集）"
                : "把剩余设为片尾（需在播放后半程）",
            IsEnabled = canSetEnd,
        };
        markEnd.Click += (_, _) => MarkSkipEnd(menuPos, menuDur);
        menu.Items.Add(markEnd);
        if (_skipEndSec > 0.5)
        {
            var clearEnd = new MenuFlyoutItem { Text = "清除片尾" };
            clearEnd.Click += (_, _) => ClearSkipEnd();
            menu.Items.Add(clearEnd);
        }
        if (_filmKey.Length == 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(new MenuFlyoutItem { Text = "当前不是订阅影片，片头片尾不会记住", IsEnabled = false });
        }
        menu.ShowAt(SkipButton);
    }

    private void MarkSkipStart(double atPosition)
    {
        if (_duration <= 0 || atPosition <= 0 || atPosition >= _duration / 2)
        {
            return;
        }
        _skipStartSec = atPosition;
        PersistSkip();
        App.MainWindow?.ShowStatus($"已记住片头 {FormatTime(_skipStartSec)}（下次起播直接跳过）");
    }

    private void ClearSkipStart()
    {
        _skipStartSec = 0;
        PersistSkip();
        App.MainWindow?.ShowStatus("已清除片头");
    }

    private void MarkSkipEnd(double atPosition, double totalDuration)
    {
        if (totalDuration <= 0 || atPosition <= totalDuration / 2)
        {
            return;
        }
        _skipEndSec = Math.Max(0, totalDuration - atPosition);
        _skipEndFired = false;
        PersistSkip();
        App.MainWindow?.ShowStatus($"已记住片尾：距结尾 {FormatTime(_skipEndSec)} 起自动下一集");
    }

    private void ClearSkipEnd()
    {
        _skipEndSec = 0;
        PersistSkip();
        App.MainWindow?.ShowStatus("已清除片尾");
    }

    private void PersistSkip()
    {
        AppPrefs.SetSkip(
            _filmKey,
            (int)Math.Round(_skipStartSec * 1000),
            (int)Math.Round(_skipEndSec * 1000));
        UpdateSkipChip();
    }

    private async void NextEpisode_Click(object sender, RoutedEventArgs e)
    {
        _autoNextPending = false;
        await GoToNextEpisodeAsync();
    }

    private async Task GoToNextEpisodeAsync()
    {
        var film = _request.Film;
        if (film.PlayLines.Count > 0)
        {
            var line = film.PlayLines[Math.Clamp(_request.LineIndex, 0, film.PlayLines.Count - 1)];
            if (_request.EpisodeIndex + 1 < line.Episodes.Count)
            {
                await SaveHistoryAsync(force: true);
                _request.EpisodeIndex++;
                _request.Episode++;
                // 2026-12-15：自动连播后 episodeName 也要跟着换。之前只加了
                // EpisodeIndex/Episode，EpisodeName 还停在第 1 集 —— history 里
                // episodeIndex=2 却写着「第1集.mp4」，恢复播放/字幕对不上。
                // （切换线路的分支 SwitchToNextLineAsync 本来就设了，这里漏了。）
                _request.EpisodeName = line.Episodes[_request.EpisodeIndex].Name;
                try
                {
                    var info = await RealCatalogService.ResolvePlayAsync(film, _request.LineIndex, _request.EpisodeIndex);
                    if (info.Url is { Length: > 0 })
                    {
                        UpdateMeta();
                        await StartRealAsync(info.Url, info);
                        return;
                    }
                    if (!await SwitchToNextLineAsync(info.Note ?? "下一集解析失败"))
                    {
                        ShowEmpty(info.Note ?? "下一集解析失败");
                    }
                }
                catch (Exception ex)
                {
                    App.MainWindow?.ShowStatus("下一集失败：" + ex.Message);
                }
            }
            return;
        }

        if (film.Episodes <= 0 || _request.Episode >= film.Episodes)
        {
            return;
        }
        _request.Episode++;
        _request.EpisodeName = $"第 {_request.Episode} 集";
        _position = 0;
        _playing = true;
        _timer?.Start();
        UpdateMeta();
        UpdatePlaybackUi();
        await Task.CompletedTask;
    }

    /// <summary>
    /// 自动换线：首帧超时 / 解析失败时轮流试其它线路，最多 3 次。
    /// 真线可播时跟「换一条线路」按钮的效果一致，区别只是不用用户手点。
    /// </summary>
    private async Task<bool> SwitchToNextLineAsync(string reason)
    {
        if (_request.IsLive || !AppPrefs.Current.AutoSwitchLine)
        {
            return false;
        }
        var film = _request.Film;
        if (film.PlayLines.Count <= 1)
        {
            return false;
        }

        // 从当前线路往后挨个试，最多再试 3 条（含首条失败的这条）。
        for (var attempt = 1; attempt <= 3 && _switchAttempts < 3; attempt++)
        {
            var next = (_request.LineIndex + attempt) % film.PlayLines.Count;
            var line = film.PlayLines[next];
            if (line.Episodes.Count == 0)
            {
                continue;
            }
            _switchAttempts++;
            App.MainWindow?.ShowStatus($"正在换线 {_switchAttempts}/3 · {Shorten(reason, 40)}");
            var episodeIndex = Math.Clamp(_request.EpisodeIndex, 0, line.Episodes.Count - 1);
            try
            {
                var info = await RealCatalogService.ResolvePlayAsync(film, next, episodeIndex);
                if (info.Url is not { Length: > 0 })
                {
                    continue;
                }
                _request.LineIndex = next;
                _request.EpisodeIndex = episodeIndex;
                _request.Episode = episodeIndex + 1;
                _request.EpisodeName = line.Episodes[episodeIndex].Name;
                _info = info;
                UpdateMeta();
                await StartRealAsync(info.Url, info, await ResolveResumePositionAsync());
                return true;
            }
            catch
            {
                // 这条也不行，继续下一条
            }
        }
        return false;
    }

    private static string Shorten(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "…";

    // ── 播放历史 ─────────────────────────────────────────────────

    /// <summary>每 10 秒 + 切集/退出时保存位置；直播不记（没有可续的时间轴）。</summary>
    private async Task SaveHistoryAsync(bool force)
    {
        if (_request.IsLive)
        {
            return;
        }
        var film = _request.Film;
        if (!film.IsReal || _position <= 1 || _duration <= 0)
        {
            return;
        }
        if (!force && DateTime.UtcNow - _lastHistorySave < PlaybackStore.SaveInterval)
        {
            return;
        }
        _lastHistorySave = DateTime.UtcNow;
        try
        {
            await PlaybackStore.SaveAsync(
                film.RealSiteKey ?? "",
                film.RealItemId ?? "",
                film.Title,
                film.RemotePosterUrl,
                _request.LineIndex,
                _request.EpisodeIndex,
                _request.EpisodeName is { Length: > 0 } n ? n : $"第 {_request.Episode} 集",
                _position,
                _duration);
        }
        catch
        {
        }
    }

    private void FullScreen_Click(object sender, RoutedEventArgs e)
    {
        if (_fullScreen)
        {
            // 点播页没有窗口态：全屏态下点「退出全屏 / 缩小」= 回影片详情页（小窗接管同一条 mpv 会话）。
            Back_Click(sender, e);
            return;
        }
        SetFullScreen(true);
    }

    /// <summary>
    /// 全屏按钮随状态切换样式：全屏态显示「退出全屏 / 缩小」(E73F)，非全屏兜底显示「全屏」(E740)。
    /// 全屏时底栏整体被搬到置顶叠加窗，但按钮是同一个实例，改字形/提示即刻生效。
    /// </summary>
    private void UpdateFullScreenButton()
    {
        FullScreenIcon.Glyph = _fullScreen ? "\uE73F" : "\uE740";
        var tip = _fullScreen ? "退出全屏" : "全屏";
        ToolTipService.SetToolTip(FullScreenButton, tip);
        AutomationProperties.SetName(FullScreenButton, tip);
        LiveFullScreenIcon.Glyph = _fullScreen ? "\uE73F" : "\uE740";
        ToolTipService.SetToolTip(LiveFullScreenButton, tip);
        AutomationProperties.SetName(LiveFullScreenButton, tip);
    }

    /// <summary>
    /// 进入/退出系统全屏（点播和直播都使用）：视频铺满屏幕，当前顶/底控制层迁到置顶暗色叠加窗，
    /// 点播 4 秒无操作自动隐藏（由 ControlsHideTimer），直播由 LiveChromeTimer 按直播状态处理。
    /// </summary>
    private void SetFullScreen(bool entering)
    {
        var appWindow = App.MainWindow?.AppWindow;
        if (appWindow is null || _fullScreen == entering)
        {
            return;
        }

        try
        {
            if (entering)
            {
                // 先挂边界监听：下方 SetPresenter 可能立刻触发 AppWindow.Changed，叠加窗需按最终全屏尺寸重排。
                WatchFullScreenBounds();
            }
            appWindow.SetPresenter(entering ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
            _fullScreen = entering;
            UpdateFullScreenButton();
            App.MainWindow?.SetPlayerFullScreen(entering);
            // 只改一次 VideoHost 尺寸（进入/退出全屏），控制条显隐绝不再动它 ——
            // 频繁改尺寸会让 mpv 的 D3D11 swapchain 崩（0xc0000005 @ mpv-2.dll）。
            ApplyPlayerLayout();
            ShowFullScreenControls(entering);
            if (entering)
            {
                if (_request.IsLive)
                {
                    // 直播沿用 LiveChromeTimer 的 4s 自动收起（它还会处理暂停 / 频道抽屉等特例）。
                    _liveChromeVisible = true;
                    LiveChrome.Visibility = Visibility.Visible;
                }
                else
                {
                    StartControlsAutoHide();
                    StartMouseWatch();
                }
            }
            else
            {
                UnwatchFullScreenBounds();
                StopControlsAutoHide();
                StopMouseWatch();
            }
        }
        catch (Exception ex)
        {
            UnwatchFullScreenBounds();
            App.MainWindow?.ShowStatus("全屏切换失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 全屏视频区始终保持铺满整屏（点播 / 直播都只有全屏一种形态，没有窗口态留边）。
    /// <para><b>只在进入/退出全屏时调用</b>，绝不能在控制条显隐时调用：
    /// 改 VideoHost.Margin 会触发 MpvHost.UpdateBounds → SetWindowPos 改变 mpv 渲染窗口尺寸，
    /// 频繁变尺寸会让 mpv 的 D3D11 swapchain 崩溃（实测 0xc0000005 @ mpv-2.dll）。</para>
    /// <para>控制条由独立置顶窗口叠加（不进 XAML 布局，不动 mpv 尺寸）。</para>
    /// </summary>
    private void ApplyPlayerLayout()
    {
        VideoHost.Margin = new Thickness(0);
    }

    private void ExitFullScreen()
    {
        if (_fullScreen)
        {
            SetFullScreen(false);
        }
    }

    /// <summary>全屏控制条的自动隐藏计时器（鼠标静止 N 秒后隐藏）。</summary>
    private DispatcherTimer? _controlsHideTimer;
    /// <summary>全屏时轮询鼠标位置（mpv 窗口会吃掉 XAML 的 PointerMoved）。</summary>
    private DispatcherTimer? _mouseWatchTimer;
    private Windows.Foundation.Point _lastMousePos;
    private Window? _fullScreenControlsWindow;
    private Panel? _bottomControlsParent;
    private Panel? _topControlsParent;
    private int _bottomControlsIndex = -1;
    private int _topControlsIndex = -1;
    private FrameworkElement? _movedTopControls;
    private FrameworkElement? _movedBottomControls;

    /// <summary>当前全屏要搬进置顶叠加窗的顶 / 底控制层：点播用点播栏，直播用直播叠加层。</summary>
    private FrameworkElement FullScreenTopContent =>
        _movedTopControls ?? (_request.IsLive ? LiveTopBar : (FrameworkElement)VodTopBar);
    private FrameworkElement FullScreenBottomContent =>
        _movedBottomControls ?? (_request.IsLive ? LiveBottomBar : (FrameworkElement)BottomControls);

    /// <summary>
    /// 显示/隐藏全屏控制叠层（顶栏 + 底栏，各自独立置顶暗色小窗）。
    /// <para><b>为什么必须用独立窗口</b>：mpv 的渲染 HWND 是置顶的，会盖住同一位置的
    /// XAML 元素。所以控制条既不能留在 XAML 里（会被盖住），也不能靠改 VideoHost 尺寸让位
    /// （频繁改尺寸会让 mpv 的 D3D11 swapchain 崩，实测 0xc0000005 @ mpv-2.dll）。</para>
    /// <para>底栏窗用 SetWindowRgn 裁成整条底带（其余区域不属于窗口 → 完全透出视频），
    /// 顶栏窗本身就是一个窄条；两者都不改 mpv 尺寸，显示/隐藏只移动窗口。</para>
    /// </summary>
    private void ShowFullScreenControls(bool show)
    {
        if (show)
        {
            if (_fullScreenControlsWindow is not null)
            {
                return;
            }

            var bottomBar = FullScreenBottomContent;
            var topBar = FullScreenTopContent;
            _movedTopControls = topBar;
            _movedBottomControls = bottomBar;

            // ── 底部控制条 ──
            _bottomControlsParent = bottomBar.Parent as Panel;
            _bottomControlsIndex = _bottomControlsParent?.Children.IndexOf(bottomBar) ?? -1;
            _bottomControlsParent?.Children.Remove(bottomBar);
            var host = new Grid
            {
                // 不透明深色底：窗口整体 alpha 负责让它「半透明」，合成后就是暗带
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x0C, 0x0B, 0x09)),
            };
            bottomBar.Opacity = 1;
            host.Children.Add(bottomBar);
            // 控制条在独立置顶窗里：点过控制条后键盘焦点会落在这个窗口，所以同样挂一套快捷键 + 滚轮音量
            host.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(PlayerPage_KeyDown), true);
            host.PointerWheelChanged += (_, pe) => HandleVolumeWheel(pe);
            _fullScreenControlsWindow = new Window { Content = host };
            RemoveWindowFrame(WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow));

            // ── 顶部控制条（点播：返回 / 标题元信息 / 选集；直播：返回 / 频道身份 / 上下台 / 收藏）──
            _topControlsParent = topBar.Parent as Panel;
            _topControlsIndex = _topControlsParent?.Children.IndexOf(topBar) ?? -1;
            _topControlsParent?.Children.Remove(topBar);
            var topHost = new Grid
            {
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x0C, 0x0B, 0x09)),
            };
            topBar.Opacity = 1;
            topHost.Children.Add(topBar);
            topHost.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(PlayerPage_KeyDown), true);
            topHost.PointerWheelChanged += (_, pe) => HandleVolumeWheel(pe);
            _fullScreenTopWindow = new Window { Content = topHost };
            var topHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenTopWindow);
            RemoveWindowFrame(topHwnd);
            var topEx = GetWindowLongW(topHwnd, GwlExStyle);
            SetWindowLongW(topHwnd, GwlExStyle, topEx | WsExLayered);
            SetLayeredWindowAttributes(topHwnd, 0, ControlsAlpha, LwaAlpha);

            PositionFullScreenControlsWindow();
            _fullScreenControlsWindow.Activate();
            _fullScreenTopWindow.Activate();

            // ⚠ 裁剪必须等布局完成：窗口刚创建时 ActualWidth 还是 0，
            //   直接算出来 bands.Count==0 就 return 了，窗口保持整块不透明 ——
            //   用 LayoutUpdated 等到有尺寸再算一次。
            _regionApplied = false;
            host.LayoutUpdated -= ControlsHost_LayoutUpdated;
            host.LayoutUpdated += ControlsHost_LayoutUpdated;
            topHost.LayoutUpdated -= ControlsHost_LayoutUpdated;
            topHost.LayoutUpdated += ControlsHost_LayoutUpdated;

            return;
        }

        StopControlsAutoHide();
        StopMouseWatch();
        var controlsWindow = _fullScreenControlsWindow;
        var topWindow = _fullScreenTopWindow;
        _fullScreenControlsWindow = null;
        _fullScreenTopWindow = null;
        _regionApplied = false;
        var restoredTopBar = FullScreenTopContent;
        var restoredBottomBar = FullScreenBottomContent;
        // 先还原顶部（原始下标较小），再按原下标还原底部，保证仍位于 EpisodePickerHost / LiveOverlay 之下。
        if (_topControlsParent is not null)
        {
            (restoredTopBar.Parent as Panel)?.Children.Remove(restoredTopBar);
            restoredTopBar.Opacity = 1;
            var index = _topControlsIndex >= 0
                ? Math.Min(_topControlsIndex, _topControlsParent.Children.Count)
                : _topControlsParent.Children.Count;
            _topControlsParent.Children.Insert(index, restoredTopBar);
            _topControlsParent = null;
            _topControlsIndex = -1;
        }
        if (_bottomControlsParent is not null)
        {
            (restoredBottomBar.Parent as Panel)?.Children.Remove(restoredBottomBar);
            restoredBottomBar.Opacity = 1;
            var index = _bottomControlsIndex >= 0
                ? Math.Min(_bottomControlsIndex, _bottomControlsParent.Children.Count)
                : _bottomControlsParent.Children.Count;
            _bottomControlsParent.Children.Insert(index, restoredBottomBar);
            _bottomControlsParent = null;
            _bottomControlsIndex = -1;
        }
        _movedTopControls = null;
        _movedBottomControls = null;
        if (_request.IsLive)
        {
            LiveChrome.Visibility = _liveChromeVisible ? Visibility.Visible : Visibility.Collapsed;
        }
        try
        {
            App.MainWindow?.Activate();
            controlsWindow?.Close();
            topWindow?.Close();
        }
        catch
        {
        }
    }

    private bool _regionApplied;

    private void ControlsHost_LayoutUpdated(object? sender, object e)
    {
        if (_regionApplied || _fullScreenControlsWindow is null)
        {
            return;
        }
        if (ApplyControlsWindowRegion())
        {
            _regionApplied = true;
            if (_fullScreenControlsWindow?.Content is FrameworkElement bottomHost)
            {
                bottomHost.LayoutUpdated -= ControlsHost_LayoutUpdated;
            }
            if (_fullScreenTopWindow?.Content is FrameworkElement topHost)
            {
                topHost.LayoutUpdated -= ControlsHost_LayoutUpdated;
            }
        }
    }

    private void FullScreenLiveBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_fullScreen || _fullScreenControlsWindow is null)
        {
            return;
        }
        // 自动收起或频道抽屉打开时窗口本来在屏幕外；节目单加载导致的尺寸变化不能把它拉回来。
        if (_request.IsLive && (!_liveChromeVisible || LivePanelHost.Visibility == Visibility.Visible))
        {
            return;
        }
        ApplyControlsWindowRegion();
    }

    /// <summary>系统全屏切换/窗口尺寸变化后，叠加控制窗要跟着主窗口重新定位并重算底带区域。</summary>
    private void WatchFullScreenBounds()
    {
        var appWindow = App.MainWindow?.AppWindow;
        if (appWindow is null || _watchedAppWindow == appWindow)
        {
            return;
        }
        UnwatchFullScreenBounds();
        _watchedAppWindow = appWindow;
        appWindow.Changed += AppWindow_Changed;
    }

    private void UnwatchFullScreenBounds()
    {
        if (_watchedAppWindow is not null)
        {
            _watchedAppWindow.Changed -= AppWindow_Changed;
            _watchedAppWindow = null;
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_fullScreen)
        {
            return;
        }
        // 尺寸/位置可能连续变化；合并到 UI 队列下一次刷新，确保按最终 AppWindow 边界重算。
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_fullScreen && _fullScreenControlsWindow is not null &&
                (!_request.IsLive || (_liveChromeVisible && LivePanelHost.Visibility != Visibility.Visible)))
            {
                ApplyControlsWindowRegion();
            }
        });
    }

    /// <summary>
    /// 把控制条窗口做成「整条半透明暗底 + 半透明按钮」，对齐 TVBox 的观感。
    /// <para><b>为什么不是逐控件裁剪</b>：TVBox 的控制条是一整条半透明暗色带（能看到画面透出来），
    /// 按钮是比底更亮一点的半透明圆角块。逐控件裁剪只能做「完全不透明或完全不存在」，
    /// 做不出这种层次。</para>
    /// <para><b>怎么实现半透明</b>：WS_EX_LAYERED + SetLayeredWindowAttributes(LWA_ALPHA)。
    /// 这是整窗统一 alpha，由 DWM 合成时应用，不像色键那样要求 GDI 绘制，对 WinUI 3 有效。</para>
    /// </summary>
    /// <returns>成功应用返回 true（布局还没就绪时返回 false，等下一次 LayoutUpdated）。</returns>
    private bool ApplyControlsWindowRegion()
    {
        if (_fullScreenControlsWindow is null ||
            _fullScreenControlsWindow.Content is not FrameworkElement root ||
            App.MainWindow is null)
        {
            return false;
        }
        // 布局定下来后按真实高度重新贴底/贴顶（初始用的是兜底高度，可能偏大/偏小）
        PositionFullScreenControlsWindow();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow);
        var scale = root.XamlRoot?.RasterizationScale ?? 1.0;
        var controlsHeight = GetControlsWindowHeight(scale);
        var size = App.MainWindow.AppWindow.Size;

        // 区域 = 整条底带（全宽 × 控制条真实高度）
        IntPtr rgn = CreateRectRgn(0, 0, size.Width, controlsHeight);
        if (SetWindowRgn(hwnd, rgn, true) == 0)
        {
            DeleteObject(rgn);
            return false;
        }

        // 整窗半透明：alpha=200/255 ≈ 78%，能明显看到视频透出但不影响按钮可读性
        var ex = GetWindowLongW(hwnd, GwlExStyle);
        SetWindowLongW(hwnd, GwlExStyle, ex | WsExLayered);
        SetLayeredWindowAttributes(hwnd, 0, ControlsAlpha, LwaAlpha);

        // 顶栏是独立的窄窗（全宽 × 顶栏高度），同样整窗半透明
        if (_fullScreenTopWindow is not null)
        {
            var topHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenTopWindow);
            var topEx = GetWindowLongW(topHwnd, GwlExStyle);
            SetWindowLongW(topHwnd, GwlExStyle, topEx | WsExLayered);
            SetLayeredWindowAttributes(topHwnd, 0, ControlsAlpha, LwaAlpha);
        }
        return true;
    }

    /// <summary>
    /// 控制条窗口需要的高度 = 内容实际高度 + 上下留白（点播底栏 / 直播底栏各自按当前内容算）。
    /// <para>不再写死 200px：那样底部会有一大片「有半透明黑底但没有任何控件」的空白，
    /// 视觉上就是「工具栏占了一大块」。</para>
    /// </summary>
    private int GetControlsWindowHeight(double scale)
    {
        // 点播 BottomControls 的 Margin 是 "30,0,30,14"，直播底栏是 "26,0,26,16"；上下留白都要算进去
        var bottomBar = FullScreenBottomContent;
        var contentHeight = bottomBar.ActualHeight;
        if (contentHeight <= 0)
        {
            // 布局还没就绪：点播兜底约 66 逻辑像素；直播底栏还有节目进度 / 接下来两行，给足一点。
            contentHeight = _request.IsLive ? 112 : 68;
        }
        var topGap = 8.0;
        var bottomGap = Math.Max(bottomBar.Margin.Bottom, 10.0);
        var logical = contentHeight + topGap + bottomGap;
        return Math.Max(_request.IsLive ? 72 : 64, (int)Math.Ceiling(logical * scale));
    }

    /// <summary>全屏顶栏叠加窗高度 = 当前顶栏（点播 / 直播）实际高度 + 顶部外边距 + 底部留白。</summary>
    private int GetTopControlsHeight(double scale)
    {
        var topBar = FullScreenTopContent;
        var contentHeight = topBar.ActualHeight;
        if (contentHeight <= 0)
        {
            contentHeight = _request.IsLive ? 46 : 44;
        }
        var topGap = Math.Max(topBar.Margin.Top, 8.0);
        var logical = contentHeight + topGap + 8.0;
        return Math.Max(56, (int)Math.Ceiling(logical * scale));
    }

    /// <summary>控制条窗口整体不透明度（0-255）。对齐 TVBox：暗底约 78%，按钮再亮一档。</summary>
    private const byte ControlsAlpha = 200;

    private const int WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    private static void RemoveWindowFrame(IntPtr hwnd)
    {
        var style = GetWindowLongW(hwnd, GwlStyle);
        SetWindowLongW(hwnd, GwlStyle,
            style & ~(int)(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu | WsBorder | WsDlgFrame));
        var exStyle = GetWindowLongW(hwnd, GwlExStyle);
        SetWindowLongW(hwnd, GwlExStyle, exStyle | WsExToolWindow);
        SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpFrameChanged | SwpNoActivate);
    }

    /// <summary>控制叠层窗口贴到主窗口顶部/底部：顶栏窄窗 + 底栏窄窗（中间完全镂空）。</summary>
    private void PositionFullScreenControlsWindow()
    {
        if (_fullScreenControlsWindow is null || App.MainWindow is null)
        {
            return;
        }
        var position = App.MainWindow.AppWindow.Position;
        var size = App.MainWindow.AppWindow.Size;
        var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
        var controlsHeight = GetControlsWindowHeight(scale);
        _fullScreenControlsWindow.AppWindow.MoveAndResize(
            new RectInt32(position.X, position.Y + size.Height - controlsHeight, size.Width, controlsHeight));
        if (_fullScreenTopWindow is not null)
        {
            var topHeight = GetTopControlsHeight(scale);
            _fullScreenTopWindow.AppWindow.MoveAndResize(
                new RectInt32(position.X, position.Y, size.Width, topHeight));
        }
    }

    /// <summary>
    /// 显示/隐藏全屏控制条：靠挪动窗口而不是改 Opacity。
    /// <para>不能只改 Opacity —— 窗口区域的裁剪是物理的，透明度要配合窗口位置才有意义；
    /// 挪到屏幕下方之外最省事，也避免 WinUI 的 AppWindow.Hide 之后 Show 唤不回来。</para>
    /// </summary>
    private void ShowControls(bool show)
    {
        if (_fullScreenControlsWindow is null || App.MainWindow is null)
        {
            return;
        }
        var position = App.MainWindow.AppWindow.Position;
        var size = App.MainWindow.AppWindow.Size;
        var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
        var controlsHeight = GetControlsWindowHeight(scale);
        if (show)
        {
            // 选集面板打开时它画在主窗口全屏画布上，顶/底叠加条先让位，避免盖住面板和关闭按钮。
            if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
            {
                return;
            }
            // 直播频道 / 节目单抽屉同样画在主窗口上：置顶控制条先让位，收起后再出现。
            if (_request.IsLive && LivePanelHost is not null && LivePanelHost.Visibility == Visibility.Visible)
            {
                return;
            }
            PositionFullScreenControlsWindow();
            if (!_regionApplied)
            {
                // 区域还没算出来（首次显示），再催一次
                if (ApplyControlsWindowRegion())
                {
                    _regionApplied = true;
                }
            }
        }
        else
        {
            _fullScreenControlsWindow.AppWindow.MoveAndResize(
                new RectInt32(position.X, position.Y + size.Height + 300, size.Width, controlsHeight));
            if (_fullScreenTopWindow is not null)
            {
                _fullScreenTopWindow.AppWindow.MoveAndResize(
                    new RectInt32(position.X, position.Y + size.Height + 300, size.Width, GetTopControlsHeight(scale)));
            }
        }
    }

    private void StartControlsAutoHide()
    {
        _controlsHideTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _controlsHideTimer.Tick -= ControlsHideTimer_Tick;
        _controlsHideTimer.Tick += ControlsHideTimer_Tick;
        _controlsHideTimer.Stop();
        _controlsHideTimer.Start();
    }

    private void StopControlsAutoHide()
    {
        if (_controlsHideTimer is not null)
        {
            _controlsHideTimer.Stop();
            _controlsHideTimer.Tick -= ControlsHideTimer_Tick;
        }
    }

    private void ControlsHideTimer_Tick(object? sender, object e)
    {
        if (!_fullScreen)
        {
            StopControlsAutoHide();
            return;
        }
        // 鼠标停在控制条上时不隐藏，避免用户正要点按钮它却消失了
        var pos = GetCursorPoint();
        if (_fullScreen && IsCursorOverControls(pos))
        {
            return;
        }
        ShowControls(false);
        _controlsHideTimer?.Stop();
    }

    /// <summary>鼠标是否落在底部控制条条带内（用窗口坐标判断，不依赖 XAML 命中测试）。</summary>
    private bool IsCursorOverControls(Windows.Foundation.Point cursor)
    {
        if (App.MainWindow is null)
        {
            return false;
        }
        try
        {
            var p = App.MainWindow.AppWindow.Position;
            var s = App.MainWindow.AppWindow.Size;
            var scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            var topBandBottom = p.Y + GetTopControlsHeight(scale);
            var bottomBandTop = p.Y + s.Height - GetControlsWindowHeight(scale);
            // 鼠标停在顶栏（返回/选集）或底栏（进度/能力胶囊）上时都不自动隐藏
            return (cursor.Y >= p.Y && cursor.Y <= topBandBottom)
                   || (cursor.Y >= bottomBandTop && cursor.Y <= p.Y + s.Height);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 全屏时轮询全局鼠标位置来唤出控制条。
    /// <para>为什么不用 PointerMoved：鼠标在视频画面上移动时，事件被 mpv 的 HWND 吃掉，
    /// XAML 的 PointerMoved 收不到。GetCursorPos 轮询最可靠，200ms 开销可忽略。</para>
    /// </summary>
    private void StartMouseWatch()
    {
        _mouseWatchTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _mouseWatchTimer.Tick -= MouseWatchTimer_Tick;
        _mouseWatchTimer.Tick += MouseWatchTimer_Tick;
        _lastMousePos = GetCursorPoint();
        _mouseWatchTimer.Start();
    }

    private void StopMouseWatch()
    {
        if (_mouseWatchTimer is not null)
        {
            _mouseWatchTimer.Stop();
            _mouseWatchTimer.Tick -= MouseWatchTimer_Tick;
        }
    }

    private void MouseWatchTimer_Tick(object? sender, object e)
    {
        if (!_fullScreen)
        {
            StopMouseWatch();
            return;
        }
        if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
        {
            return;
        }
        var now = GetCursorPoint();
        if (now.X != _lastMousePos.X || now.Y != _lastMousePos.Y)
        {
            _lastMousePos = now;
            ShowControls(true);
            StartControlsAutoHide();
        }
    }

    private static Windows.Foundation.Point GetCursorPoint()
    {
        if (GetCursorPos(out var pt))
        {
            return new Windows.Foundation.Point(pt.X, pt.Y);
        }
        return new Windows.Foundation.Point(0, 0);
    }

    // ══ 直播叠加层（对齐 Android 横屏直播播放页）══════════════════════════

    private LiveChannel? CurrentLiveChannel
        => _liveIndex >= 0 && _liveIndex < _liveChannels.Count ? _liveChannels[_liveIndex] : null;

    private void InitLiveContext()
    {
        _liveChannels = _request.LiveChannels ?? new List<LiveChannel>();
        _liveIndex = _liveChannels.Count == 0
            ? 0
            : Math.Clamp(_request.LiveChannelIndex, 0, _liveChannels.Count - 1);
        _livePanelReady = false;
    }

    /// <summary>频道身份（徽标 / 名称 / CH / 线路 / 收藏）→ 直播叠加层。</summary>
    private void ApplyLiveChannelUi()
    {
        var ch = CurrentLiveChannel;
        var name = ch?.Name ?? _request.LiveChannelName;
        var group = ch?.Group ?? _request.LiveGroup;
        var spec = LiveVisuals.Emblem(name, group);

        LiveTitle.Text = string.IsNullOrWhiteSpace(name) ? "直播" : name;
        LiveTopEmblem.Background = LiveVisuals.EmblemBackground(name, group);
        LiveTopEmblemTop.Text = spec.Top;
        LiveTopEmblemTop.Visibility = LiveVisuals.HasTop(spec.Top) ? Visibility.Visible : Visibility.Collapsed;
        LiveTopEmblemMain.Text = spec.Main;

        if (ch is not null)
        {
            LiveMeta.Text = $"CH {LiveVisuals.ChannelNo(_liveIndex)} · {ch.Group} · 线路 {ch.CurrentUrl + 1}/{Math.Max(1, ch.Urls.Count)}";
            LiveIndex.Text = $"{LiveVisuals.ChannelNo(_liveIndex)} / {_liveChannels.Count}";
            LiveLineText.Text = $"线路 {ch.CurrentUrl + 1}/{Math.Max(1, ch.Urls.Count)}";
            LiveLineButton.IsEnabled = ch.Urls.Count > 1;
        }
        else
        {
            LiveMeta.Text = string.IsNullOrWhiteSpace(group) ? "LIVE" : $"LIVE · {group}";
            LiveIndex.Text = "";
            LiveLineText.Text = "线路 1/1";
            LiveLineButton.IsEnabled = false;
        }
        UpdateLiveFavoriteUi();
        UpdateLivePausedUi();
    }

    private void UpdateLiveFavoriteUi()
    {
        var ch = CurrentLiveChannel;
        var fav = ch is not null && AppPrefs.Current.LiveFavorites.Contains(ch.Key);
        LiveFavIcon.Glyph = fav ? "\uE735" : "\uE734";
        LiveFavIcon.Foreground = (Brush)Application.Current.Resources[fav ? "MediaAccentBrush" : "MediaPaperBrush"];
    }

    /// <summary>暂停浮层 / 暂停按钮文案；暂停时临时藏起 mpv 子窗口（它总在 XAML 之上）。</summary>
    private void UpdateLivePausedUi()
    {
        if (!_request.IsLive)
        {
            return;
        }
        var paused = _real && _ready && !_playing;
        var panelOpen = LivePanelHost.Visibility == Visibility.Visible;
        LivePausedOverlay.Visibility = paused && !panelOpen ? Visibility.Visible : Visibility.Collapsed;
        LivePauseIcon.Glyph = paused ? "\uE768" : "\uE769";
        LivePauseLabel.Text = paused ? "继续" : "暂停";
        SyncLiveVideoVisibility();
        if (paused || panelOpen)
        {
            _liveLastMoveAt = DateTime.Now;
        }
    }

    private void SyncLiveVideoVisibility()
    {
        if (!_request.IsLive || _mpv is null)
        {
            return;
        }
        var panelOpen = LivePanelHost.Visibility == Visibility.Visible;
        var paused = _real && _ready && !_playing;
        _mpv.SetVisible(!(panelOpen || paused));
    }

    /// <summary>底栏节目信息：正在播出 + 只读进度 + 接下来（对齐 Android 的只读节目进度）。</summary>
    private void UpdateLiveProgramUi()
    {
        if (!_request.IsLive)
        {
            return;
        }
        if (_liveNoFrame)
        {
            LiveProgTag.Text = "无画面";
            LiveProgTitle.Text = "直播流暂无画面 · 可能源失效，可换线或换频道";
            LiveProgProgressRow.Visibility = Visibility.Collapsed;
            LiveNextRow.Visibility = Visibility.Collapsed;
            return;
        }
        if (_liveEpgLoading && _livePrograms.Count == 0)
        {
            LiveProgTag.Text = "节目单";
            LiveProgTitle.Text = "正在读取节目单…";
            LiveProgProgressRow.Visibility = Visibility.Collapsed;
            LiveNextRow.Visibility = Visibility.Collapsed;
            return;
        }
        if (_livePrograms.Count == 0)
        {
            LiveProgTag.Text = "节目单";
            LiveProgTitle.Text = "暂无节目单";
            LiveProgProgressRow.Visibility = Visibility.Collapsed;
            LiveNextRow.Visibility = Visibility.Visible;
            LiveNextText.Text = string.IsNullOrWhiteSpace(AppPrefs.Current.LiveEpgUrl)
                ? "在直播列表的「直播源」里填 XMLTV 地址后显示节目单"
                : "这个频道暂时没有节目数据";
            return;
        }

        var now = DateTimeOffset.Now;
        var ordered = _livePrograms.OrderBy(p => p.Start).ToList();
        var current = ordered.FirstOrDefault(p => p.IsNow(now));
        var next = ordered.FirstOrDefault(p => p.Start > now);

        if (current is not null)
        {
            LiveProgTag.Text = "正在播出";
            LiveProgTitle.Text = LiveService.DisplayTitle(current);
            LiveProgStart.Text = current.Start.ToString("HH:mm");
            LiveProgEnd.Text = current.End.ToString("HH:mm");
            var total = Math.Max(1, (current.End - current.Start).TotalSeconds);
            var done = Math.Clamp((now - current.Start).TotalSeconds / total, 0, 1);
            LiveProgBar.Value = done;
            LiveProgPct.Text = $"已播 {done * 100:0}%";
            LiveProgProgressRow.Visibility = Visibility.Visible;
        }
        else if (next is not null)
        {
            LiveProgTag.Text = "即将播出";
            LiveProgTitle.Text = LiveService.DisplayTitle(next);
            LiveProgStart.Text = next.Start.ToString("HH:mm");
            LiveProgEnd.Text = next.End.ToString("HH:mm");
            LiveProgBar.Value = 0;
            LiveProgPct.Text = "未开始";
            LiveProgProgressRow.Visibility = Visibility.Visible;
        }
        else
        {
            LiveProgTag.Text = "节目单";
            LiveProgTitle.Text = "今天的节目已播完";
            LiveProgProgressRow.Visibility = Visibility.Collapsed;
        }

        if (current is not null)
        {
            LiveNextRow.Visibility = Visibility.Visible;
            LiveNextText.Text = next is not null
                ? $"{next.Start:HH:mm} {LiveService.DisplayTitle(next)}"
                : "今天没有更多节目";
        }
        else if (next is not null)
        {
            // 「即将播出」这一档已经在主行显示，下一行要写它后面的那一档（没有就收起）
            var after = ordered.FirstOrDefault(p => p.Start >= next.End);
            LiveNextRow.Visibility = after is not null ? Visibility.Visible : Visibility.Collapsed;
            LiveNextText.Text = after is not null ? $"{after.Start:HH:mm} {LiveService.DisplayTitle(after)}" : "";
        }
        else
        {
            LiveNextRow.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadLiveEpgAsync()
    {
        var ch = CurrentLiveChannel;
        if (ch is null)
        {
            return;
        }
        var key = ch.Key;
        var url = AppPrefs.Current.LiveEpgUrl;
        _liveEpgLoading = !string.IsNullOrWhiteSpace(url);
        if (!_liveEpgLoading)
        {
            _livePrograms = new List<LiveProgram>();
            UpdateLiveProgramUi();
            return;
        }
        UpdateLiveProgramUi();
        List<LiveProgram> list;
        try
        {
            list = await LiveService.LoadEpgAsync(url, ch.Name, ch.EpgId);
        }
        catch
        {
            list = new List<LiveProgram>();
        }
        _liveEpgLoading = false;
        if (CurrentLiveChannel?.Key != key)
        {
            return; // 已换台：旧请求的结果丢掉，别串台
        }
        _livePrograms = list;
        UpdateLiveProgramUi();
        if (LivePanelEpgPane.Visibility == Visibility.Visible)
        {
            RenderLivePanelEpg();
        }
    }

    private void RenderLivePanelChannels()
    {
        var keyword = LivePanelSearch.Text.Trim();
        var vms = new List<LivePanelVm>();
        for (var i = 0; i < _liveChannels.Count; i++)
        {
            var c = _liveChannels[i];
            if (keyword.Length > 0 &&
                !c.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                !c.Group.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            vms.Add(new LivePanelVm
            {
                Index = i,
                No = LiveVisuals.ChannelNo(i),
                Name = c.Name,
                Mark = i == _liveIndex ? "●" : "",
            });
        }
        LivePanelChannelList.ItemsSource = vms;
    }

    private void RenderLivePanelEpg()
    {
        LivePanelEpgList.Children.Clear();
        var now = DateTimeOffset.Now;
        var today = _livePrograms
            .Where(p => p.Start >= now.Date && p.Start < now.Date.AddDays(1))
            .OrderBy(p => p.Start)
            .ToList();
        if (today.Count == 0)
        {
            LivePanelEpgList.Children.Add(new TextBlock
            {
                Text = _liveEpgLoading ? "节目单加载中…" : "今天暂无节目数据",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MediaMutedBrush"],
                Margin = new Thickness(2, 12, 0, 0),
            });
            return;
        }

        var accent = (Brush)Application.Current.Resources["MediaAccentBrush"];
        var paper = (Brush)Application.Current.Resources["MediaPaperBrush"];
        var muted = (Brush)Application.Current.Resources["MediaMutedBrush"];
        var faint = (Brush)Application.Current.Resources["MediaFaintBrush"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];

        foreach (var p in today)
        {
            var live = p.IsNow(now);
            var meta = new TextBlock
            {
                Text = live ? $"{p.Start:HH:mm} · 直播中" : p.RangeText,
                FontFamily = mono,
                FontSize = 9,
                Foreground = live ? accent : faint,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            var title = new TextBlock
            {
                Text = LiveService.DisplayTitle(p),
                FontSize = 12.5,
                FontWeight = live ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = live ? paper : muted,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(meta, 0);
            Grid.SetColumn(title, 1);
            row.Children.Add(meta);
            row.Children.Add(title);
            LivePanelEpgList.Children.Add(new Border
            {
                Child = row,
                Padding = new Thickness(8, 7, 8, 7),
                CornerRadius = new CornerRadius(6),
                Background = live
                    ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x24, 0xE7, 0xA2, 0x3E))
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderBrush = live
                    ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x88, 0xE7, 0xA2, 0x3E))
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(1),
            });
        }
    }

    private void SwitchLivePanelTab(int tab)
    {
        var epg = tab == 1;
        LivePanelChannelsHeader.Visibility = epg ? Visibility.Collapsed : Visibility.Visible;
        LivePanelChannelList.Visibility = epg ? Visibility.Collapsed : Visibility.Visible;
        LivePanelEpgPane.Visibility = epg ? Visibility.Visible : Visibility.Collapsed;
        var accent = (Brush)Application.Current.Resources["MediaAccentBrush"];
        var muted = (Brush)Application.Current.Resources["MediaMutedBrush"];
        LiveTabChannelsText.Foreground = epg ? muted : accent;
        LiveTabChannelsText.FontWeight = epg ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        LiveTabEpgText.Foreground = epg ? accent : muted;
        LiveTabEpgText.FontWeight = epg ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        if (epg)
        {
            RenderLivePanelEpg();
        }
    }

    private void OpenLivePanel(int tab)
    {
        _livePanelReady = false;
        LivePanelSearch.Text = string.Empty;
        _livePanelReady = true;
        LivePanelHost.Visibility = Visibility.Visible;
        SwitchLivePanelTab(tab);
        RenderLivePanelChannels();
        if (tab == 1)
        {
            RenderLivePanelEpg();
        }
        UpdateLivePausedUi();
        // 全屏时顶 / 底栏是独立置顶窗；打开频道 / 节目单抽屉先收起，避免盖住抽屉与关闭按钮。
        ShowLiveChrome(false);
        _liveLastMoveAt = DateTime.Now;
        // 焦点交还主窗口，抽屉里的搜索框 / 列表 / Esc 才能接收到输入。
        App.MainWindow?.Activate();
        Focus(FocusState.Programmatic);
    }

    private void CloseLivePanel()
    {
        if (LivePanelHost.Visibility != Visibility.Visible)
        {
            return;
        }
        LivePanelHost.Visibility = Visibility.Collapsed;
        UpdateLivePausedUi();
        _liveLastMoveAt = DateTime.Now;
        ShowLiveChrome(true);
        App.MainWindow?.Activate();
        Focus(FocusState.Programmatic);
    }

    private void LiveChannels_Click(object sender, RoutedEventArgs e) => OpenLivePanel(0);

    private void LiveEpg_Click(object sender, RoutedEventArgs e) => OpenLivePanel(1);

    private void LiveTabChannels_Click(object sender, RoutedEventArgs e) => SwitchLivePanelTab(0);

    private void LiveTabEpg_Click(object sender, RoutedEventArgs e) => SwitchLivePanelTab(1);

    private void LivePanelDismiss_Click(object sender, RoutedEventArgs e) => CloseLivePanel();

    private void LivePanelSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_livePanelReady)
        {
            RenderLivePanelChannels();
        }
    }

    private async void LivePanelChannel_Click(object sender, RoutedEventArgs e)
    {
        if (e is not ItemClickEventArgs { ClickedItem: LivePanelVm vm })
        {
            return;
        }
        CloseLivePanel();
        if (vm.Index == _liveIndex && _ready && _real)
        {
            return;
        }
        await SwitchLiveChannelAsync(vm.Index);
    }

    private async void LivePrev_Click(object sender, RoutedEventArgs e) => await SwitchLiveChannelAsync(_liveIndex - 1);

    private async void LiveNext_Click(object sender, RoutedEventArgs e) => await SwitchLiveChannelAsync(_liveIndex + 1);

    private async void LiveLine_Click(object sender, RoutedEventArgs e)
    {
        var ch = CurrentLiveChannel;
        if (ch is null || !_ready)
        {
            return;
        }
        if (ch.Urls.Count <= 1)
        {
            App.MainWindow?.ShowStatus("当前频道只有 1 条线路");
            return;
        }
        ch.NextUrl();
        _request.Info = new PlayInfoDto { Title = ch.Name, Url = ch.PlayUrl, Headers = ch.Headers(), Note = ch.Group };
        ApplyLiveChannelUi();
        ShowLiveChrome(true);
        _liveLastMoveAt = DateTime.Now;
        await StartRealAsync(ch.PlayUrl, _request.Info);
    }

    private void LiveFavorite_Click(object sender, RoutedEventArgs e)
    {
        var ch = CurrentLiveChannel;
        if (ch is null)
        {
            return;
        }
        var favs = AppPrefs.Current.LiveFavorites;
        if (favs.Contains(ch.Key))
        {
            favs.Remove(ch.Key);
        }
        else
        {
            favs.Add(ch.Key);
        }
        AppPrefs.Save();
        UpdateLiveFavoriteUi();
        App.MainWindow?.ShowStatus(favs.Contains(ch.Key) ? "已收藏" : "已取消收藏");
    }

    private async void LivePause_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || !_real)
        {
            return;
        }
        _autoNextPending = false;
        var pause = _playing; // 正在播 → 点它是暂停
        try
        {
            await AppServices.Core.CallAsync("player.pause", new JsonObject { ["paused"] = pause });
            _playing = !pause;
        }
        catch
        {
            return;
        }
        UpdateLivePausedUi();
        UpdatePlaybackUi();
        ShowLiveChrome(true);
        _liveLastMoveAt = DateTime.Now;
    }

    /// <summary>切台：换频道 → 重启 mpv → 重拉节目单（对齐 Android 的上一台 / 下一台 / 频道列表）。</summary>
    private async Task SwitchLiveChannelAsync(int index)
    {
        if (_liveChannels.Count == 0)
        {
            return;
        }
        index = ((index % _liveChannels.Count) + _liveChannels.Count) % _liveChannels.Count;
        if (index == _liveIndex && _ready && _real)
        {
            return;
        }

        var ch = _liveChannels[index];
        _liveIndex = index;
        _request.LiveChannelName = ch.Name;
        _request.LiveGroup = ch.Group;
        _request.LiveChannelIndex = index;
        _request.Film.Title = ch.Name;
        _request.Film.SourceName = ch.Group;
        _livePrograms = new List<LiveProgram>();
        _liveEpgLoading = false;
        _liveNoFrame = false;
        _request.Info = new PlayInfoDto
        {
            Title = ch.Name,
            Url = ch.PlayUrl,
            Headers = ch.Headers(),
            Note = ch.Group,
        };
        AppPrefs.Current.LiveLastChannel = ch.Key;
        AppPrefs.Save();

        ApplyLiveChannelUi();
        UpdateLiveProgramUi();
        ShowLiveChrome(true);
        _liveLastMoveAt = DateTime.Now;
        _ = LoadLiveEpgAsync();
        await StartRealAsync(ch.PlayUrl, _request.Info);
    }

    // ── 直播叠加层自动收起（4s；暂停 / 面板打开时不收）──────────────────

    private void StartLiveChromeWatch()
    {
        _liveChromeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _liveChromeTimer.Tick -= LiveChromeTimer_Tick;
        _liveChromeTimer.Tick += LiveChromeTimer_Tick;
        _liveLastCursor = GetCursorPoint();
        _liveLastMoveAt = DateTime.Now;
        ShowLiveChrome(true);
        UpdateLiveClock();
        _liveChromeTimer.Start();
    }

    private void StopLiveChromeWatch()
    {
        if (_liveChromeTimer is not null)
        {
            _liveChromeTimer.Stop();
            _liveChromeTimer.Tick -= LiveChromeTimer_Tick;
        }
    }

    private void LiveChromeTimer_Tick(object? sender, object e)
    {
        if (!_request.IsLive || !_ready)
        {
            return;
        }
        var now = GetCursorPoint();
        var panelOpen = LivePanelHost.Visibility == Visibility.Visible;
        if (now.X != _liveLastCursor.X || now.Y != _liveLastCursor.Y)
        {
            _liveLastCursor = now;
            if (!panelOpen)
            {
                _liveLastMoveAt = DateTime.Now;
                ShowLiveChrome(true);
                UpdateLiveClock();
            }
        }

        if (panelOpen)
        {
            _liveLastMoveAt = DateTime.Now;
            if (_liveChromeVisible)
            {
                ShowLiveChrome(false);
            }
            return;
        }

        // 鼠标停在顶 / 底控制条上时不要自动收起（和点播一致），否则刚要点按钮就消失。
        if (IsCursorOverControls(now))
        {
            _liveLastMoveAt = DateTime.Now;
            ShowLiveChrome(true);
            return;
        }

        var hold = !_playing || _liveNoFrame;
        if (hold)
        {
            _liveLastMoveAt = DateTime.Now;
            ShowLiveChrome(true);
            return;
        }
        if (_liveChromeVisible && (DateTime.Now - _liveLastMoveAt).TotalSeconds > 4)
        {
            ShowLiveChrome(false);
        }
    }

    private void ShowLiveChrome(bool show)
    {
        var wasVisible = _liveChromeVisible;
        _liveChromeVisible = show;
        if (!show)
        {
            // 隐藏期间直播底栏可能因节目单加载而变高；下次显示时重新计算窗口裁剪区域。
            _regionApplied = false;
        }
        LiveChrome.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_fullScreen && _fullScreenControlsWindow is not null && show != wasVisible)
        {
            ShowControls(show);
        }
    }

    private void UpdateLiveClock()
    {
        var now = DateTime.Now;
        LiveClock.Text = now.ToString("HH:mm");
        LiveDate.Text = now.ToString("M月d日 ddd", new System.Globalization.CultureInfo("zh-CN"));
    }

    /// <summary>鼠标在 XAML 区域（顶栏 / 底栏 / 黑边）上动：控制栏收起时立刻唤出。</summary>
    private void PlayerRoot_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_request.IsLive)
        {
            return;
        }
        if (LivePanelHost.Visibility == Visibility.Visible)
        {
            return;
        }
        if (!_liveChromeVisible)
        {
            ShowLiveChrome(true);
        }
        _liveLastMoveAt = DateTime.Now;
        _liveLastCursor = GetCursorPoint();
    }

    /// <summary>
    /// 横屏直播的键盘映射（对齐 Android 遥控器）：↑↓ 换台 · ←→ 换线 · 空格 暂停 ·
    /// Enter 频道列表 · E 节目单 · F 收藏 · M 静音 · S 截图 · Esc 收起 / 返回；控制栏收起时任意键先唤出。
    /// </summary>
    private void PlayerPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_request.IsLive)
        {
            HandleVodKeyDown(e);
            return;
        }
        if (LivePanelHost.Visibility == Visibility.Visible)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                CloseLivePanel();
                e.Handled = true;
            }
            return; // 面板里的方向键 / 回车交给列表
        }
        if (!_liveChromeVisible)
        {
            ShowLiveChrome(true);
            _liveLastMoveAt = DateTime.Now;
            e.Handled = true;
            return;
        }
        // 焦点在按钮上时：空格 / 回车让按钮自己响应（避免双触发）；在音量滑块上时方向键交给滑块。
        // 全屏控制栏在独立置顶窗里，OriginalSource 才是那个窗口里的聚焦元素。
        var src = e.OriginalSource ?? FocusManager.GetFocusedElement(XamlRoot);
        var onButton = IsInsideButton(src) ||
                       FocusManager.GetFocusedElement(XamlRoot) is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase;
        var onSlider = IsInsideSlider(src);
        if (onSlider && e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right
                or Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)
        {
            return;
        }
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Escape:
                Back_Click(sender, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Up:
                _ = SwitchLiveChannelAsync(_liveIndex - 1);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Down:
                _ = SwitchLiveChannelAsync(_liveIndex + 1);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Left:
            case Windows.System.VirtualKey.Right:
                if ((CurrentLiveChannel?.Urls.Count ?? 0) > 1)
                {
                    LiveLine_Click(sender, new RoutedEventArgs());
                }
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Space:
                if (onButton)
                {
                    return;
                }
                LivePause_Click(sender, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Enter:
                if (onButton)
                {
                    return;
                }
                OpenLivePanel(0);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.E:
                OpenLivePanel(1);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.F:
                LiveFavorite_Click(sender, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.M:
                _ = ToggleMuteAsync();
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.S:
                _ = SaveScreenshotAsync();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// 点播全屏的键盘映射（对齐 PotPlayer / mpv 常用键位）：
    /// 空格 / K 播放暂停 · ←→ 快退 / 快进 5s（Shift 30s）· ↑↓ 音量 ±5 · M 静音 · S 截图 ·
    /// N / PageDown 下一集 · D 弹幕 · [ ] 倍速 · 0–9 跳到百分比 · Esc 返回详情。
    /// 焦点在按钮上时空格仍交给按钮；焦点在滑块上时方向键交给滑块。
    /// </summary>
    private void HandleVodKeyDown(KeyRoutedEventArgs e)
    {
        if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                CloseEpisodePicker();
                e.Handled = true;
            }
            return; // 面板里的方向键 / 回车交给列表
        }

        // 事件来自别的窗口（全屏控制条是独立置顶窗）时，OriginalSource 更准；取不到再看主窗口焦点。
        var src = e.OriginalSource ?? FocusManager.GetFocusedElement(XamlRoot);
        var onButton = IsInsideButton(src);
        var onSlider = IsInsideSlider(src);
        if (onButton && e.Key == Windows.System.VirtualKey.Space)
        {
            return; // 空格交给聚焦的按钮（播放器里正常用鼠标操作按钮）
        }
        if (onSlider && e.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right
                or Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)
        {
            return;        // 方向键交给已聚焦的滑块（进度条 / 音量条）
        }

        var shift = (GetKeyState(VkShift) & 0x8000) != 0;
        if (ApplyVodShortcut(e.Key, shift))
        {
            e.Handled = true;
        }
    }

    /// <summary>点播快捷键判断（给低级键盘钩子用：先看是不是我们处理的键）。</summary>
    private bool IsVodShortcut(Windows.System.VirtualKey key)
    {
        if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
        {
            return key == Windows.System.VirtualKey.Escape;
        }
        switch (key)
        {
            case Windows.System.VirtualKey.Space:
            case Windows.System.VirtualKey.K:
            case Windows.System.VirtualKey.Left:
            case Windows.System.VirtualKey.Right:
            case Windows.System.VirtualKey.Up:
            case Windows.System.VirtualKey.Down:
            case Windows.System.VirtualKey.M:
            case Windows.System.VirtualKey.S:
            case Windows.System.VirtualKey.N:
            case Windows.System.VirtualKey.PageDown:
            case Windows.System.VirtualKey.D:
            case Windows.System.VirtualKey.Escape:
            case (Windows.System.VirtualKey)219: // [
            case (Windows.System.VirtualKey)221: // ]
                return true;
            default:
                var num = (int)key;
                return num >= (int)Windows.System.VirtualKey.Number0 && num <= (int)Windows.System.VirtualKey.Number9;
        }
    }

    /// <summary>执行点播快捷键；返回 true 表示已处理。</summary>
    private bool ApplyVodShortcut(Windows.System.VirtualKey key, bool shift)
    {
        if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
        {
            if (key == Windows.System.VirtualKey.Escape)
            {
                CloseEpisodePicker();
                return true;
            }
            return false;
        }
        switch (key)
        {
            case Windows.System.VirtualKey.Space:
            case Windows.System.VirtualKey.K:
                _ = TogglePlayAsync();
                return true;
            case Windows.System.VirtualKey.Left:
                _ = SeekToAsync(_position - (shift ? 30 : 5), shift ? "快退 30s" : "快退 5s");
                return true;
            case Windows.System.VirtualKey.Right:
                _ = SeekToAsync(_position + (shift ? 30 : 5), shift ? "快进 30s" : "快进 5s");
                return true;
            case Windows.System.VirtualKey.Up:
                _ = AdjustVolumeAsync(5);
                return true;
            case Windows.System.VirtualKey.Down:
                _ = AdjustVolumeAsync(-5);
                return true;
            case Windows.System.VirtualKey.M:
                _ = ToggleMuteAsync();
                return true;
            case Windows.System.VirtualKey.S:
                _ = SaveScreenshotAsync();
                return true;
            case Windows.System.VirtualKey.N:
            case Windows.System.VirtualKey.PageDown:
                if (HasNextEpisode())
                {
                    _autoNextPending = false;
                    _ = GoToNextEpisodeAsync();
                }
                else
                {
                    App.MainWindow?.ShowStatus("已是最后一集");
                }
                return true;
            case Windows.System.VirtualKey.D:
                _ = ToggleDanmakuAsync();
                return true;
            case (Windows.System.VirtualKey)219: // [
                _ = StepSpeedAsync(-1);
                return true;
            case (Windows.System.VirtualKey)221: // ]
                _ = StepSpeedAsync(1);
                return true;
            case Windows.System.VirtualKey.Escape:
                Back_Click(this, new RoutedEventArgs());
                return true;
            default:
                var num = (int)key;
                if (num >= (int)Windows.System.VirtualKey.Number0 && num <= (int)Windows.System.VirtualKey.Number9)
                {
                    var frac = (num - (int)Windows.System.VirtualKey.Number0) / 10.0;
                    _ = SeekToAsync(_duration * frac, $"跳到 {frac * 100:0}%");
                    return true;
                }
                return false;
        }
    }

    private static bool IsInsideButton(object? source)
    {
        var d = source as DependencyObject;
        while (d is not null)
        {
            if (d is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
            {
                return true;
            }
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private static bool IsInsideSlider(object? source)
    {
        var d = source as DependencyObject;
        while (d is not null)
        {
            if (d is Slider)
            {
                return true;
            }
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private async void TestSignal_Click(object sender, RoutedEventArgs e)
    {
        _request = new PlayerRequest
        {
            Film = RealCatalogService.CreateTestSignal(),
            Episode = 1,
            EpisodeName = "Big Buck Bunny",
            SourceName = "放映机自检",
            Info = new PlayInfoDto
            {
                Title = "放映机自检",
                Url = "https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8",
            },
        };
        _info = _request.Info;
        _switchAttempts = 0;
        PlayerTitle.Text = _request.Film.Title;
        PlayerSub.Text = "HLS · 公开测试流";
        PlayerMedia.Source = _request.Film.BackdropSource;
        CenterButton.Visibility = Visibility.Visible;
        CenterButton.IsEnabled = true;
        SeekSlider.Visibility = Visibility.Visible;
        SeekSlider.IsEnabled = true;
        UpdateMeta();
        await StartRealAsync(_info.Url, _info);
    }

    // ══ 点播选集 / 线路面板（对齐 Android EpisodePickerSheet）══════════════════

    private void EpisodePicker_Click(object sender, RoutedEventArgs e) => OpenEpisodePicker();

    private void EpisodePickerDismiss_Click(object sender, RoutedEventArgs e) => CloseEpisodePicker();

    private void OpenEpisodePicker()
    {
        if (_request.IsLive || _request.Film.PlayLines.Count == 0)
        {
            App.MainWindow?.ShowStatus(_request.IsLive ? "直播选集请在频道列表切换" : "当前片源没有可选线路");
            return;
        }
        _pickerLineIndex = Math.Clamp(_request.LineIndex, 0, _request.Film.PlayLines.Count - 1);
        PickerFilmTitle.Text = _request.Film.Title;
        BuildEpisodePicker();
        EpisodePickerHost.Visibility = Visibility.Visible;
        // mpv HWND 置顶会盖住 XAML 面板；打开面板先收起渲染窗口（音频继续）
        _mpv?.SetVisible(false);
        if (_fullScreen)
        {
            // 全屏时顶/底栏在独立置顶叠加窗里；打开选集先收起叠加窗，让主窗口的全屏选集面板完整显示。
            ShowControls(false);
            StopControlsAutoHide();
        }
    }

    private void CloseEpisodePicker()
    {
        if (EpisodePickerHost is null || EpisodePickerHost.Visibility != Visibility.Visible)
        {
            return;
        }
        EpisodePickerHost.Visibility = Visibility.Collapsed;
        if (_mpv is not null && !_request.IsLive)
        {
            _mpv.SetVisible(true);
        }
        if (_fullScreen)
        {
            ShowControls(true);
            StartControlsAutoHide();
        }
    }

    private void BuildEpisodePicker()
    {
        var film = _request.Film;
        if (film.PlayLines.Count == 0)
        {
            return;
        }
        _pickerLineIndex = Math.Clamp(_pickerLineIndex, 0, film.PlayLines.Count - 1);
        PickerSourcePanel.Children.Clear();
        var paper = (Brush)Application.Current.Resources["MediaPaperBrush"];
        var accent = (Brush)Application.Current.Resources["MediaAccentBrush"];
        var accentSoft = (Brush)Application.Current.Resources["MediaAccentSoftBrush"];
        for (var i = 0; i < film.PlayLines.Count; i++)
        {
            var index = i;
            var selected = i == _pickerLineIndex;
            var label = new TextBlock
            {
                Text = film.PlayLines[i].Name,
                FontSize = 11,
                Foreground = selected ? accent : paper,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["PlayerChipButtonStyle"],
                Content = label,
                Tag = i,
            };
            if (selected)
            {
                button.Background = accentSoft;
                button.BorderBrush = accent;
            }
            button.Click += (_, _) =>
            {
                _pickerLineIndex = index;
                BuildEpisodePicker();
            };
            PickerSourcePanel.Children.Add(button);
        }

        var line = film.PlayLines[_pickerLineIndex];
        PickerLineLabel.Text = $"线路 {_pickerLineIndex + 1}/{film.PlayLines.Count} · {(line.Episodes.Count > 0 ? $"{line.Episodes.Count} 集" : "无剧集")}";
        PickerEpisodeLabel.Text = string.IsNullOrWhiteSpace(line.Name) ? "—" : line.Name;
        var items = new List<EpisodeVm>();
        for (var i = 0; i < line.Episodes.Count; i++)
        {
            var name = line.Episodes[i].Name;
            var current = _pickerLineIndex == _request.LineIndex && i == _request.EpisodeIndex;
            items.Add(new EpisodeVm(
                PickerEpisodeText(name, i, line.Episodes.Count),
                current,
                _pickerLineIndex,
                i + 1));
        }
        PickerEpisodeRepeater.ItemsSource = items;
    }

    /// <summary>下载盘线路的“集名”常是整条资源文件名；选集格只显示简短集号（对齐 Android episodeLabel）。</summary>
    private static string PickerEpisodeText(string? name, int index, int count)
    {
        var text = (name ?? "").Trim();
        var looksLikeFile = text.Contains(".mp4", StringComparison.OrdinalIgnoreCase)
                            || text.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
                            || text.Contains(".mkv", StringComparison.OrdinalIgnoreCase)
                            || text.Length > 16;
        if (string.IsNullOrWhiteSpace(text) || looksLikeFile)
        {
            return count <= 1 ? "正片" : $"第 {index + 1} 集";
        }
        return text;
    }

    private async void PickerEpisode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: EpisodeVm vm })
        {
            return;
        }
        var index = Math.Max(0, vm.EpisodeNumber - 1);
        CloseEpisodePicker();
        await SwitchToEpisodeAsync(vm.LineIndex, index);
    }

    /// <summary>面板里手动切线路/切集：沿用播放页的解析、错误提示与自动换线逻辑。</summary>
    private async Task SwitchToEpisodeAsync(int lineIndex, int episodeIndex)
    {
        var film = _request.Film;
        if (film.PlayLines.Count == 0)
        {
            return;
        }
        lineIndex = Math.Clamp(lineIndex, 0, film.PlayLines.Count - 1);
        var line = film.PlayLines[lineIndex];
        if (line.Episodes.Count == 0)
        {
            ShowEmpty("这条线路没有可选剧集");
            return;
        }
        episodeIndex = Math.Clamp(episodeIndex, 0, line.Episodes.Count - 1);
        if (lineIndex == _request.LineIndex && episodeIndex == _request.EpisodeIndex && _ready)
        {
            return;
        }
        await SaveHistoryAsync(force: true);
        _autoNextPending = false;
        _eofHandled = false;
        _switchAttempts = 0;
        _request.LineIndex = lineIndex;
        _request.EpisodeIndex = episodeIndex;
        _request.Episode = episodeIndex + 1;
        _request.EpisodeName = line.Episodes[episodeIndex].Name;
        _request.Info = null;
        UpdateMeta();
        ShowLoadingNotice($"正在解析：{line.Name} · {_request.EpisodeName}");
        try
        {
            var info = await RealCatalogService.ResolvePlayAsync(film, lineIndex, episodeIndex);
            if (info.Url is { Length: > 0 })
            {
                _info = info;
                _request.Info = info;
                await StartRealAsync(info.Url, info);
                return;
            }
            if (!await SwitchToNextLineAsync(info.Note ?? "解析失败"))
            {
                ShowEmpty(info.Note ?? "解析失败");
            }
        }
        catch (Exception ex)
        {
            ShowEmpty("切换选集失败：" + ex.Message);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (EpisodePickerHost is not null && EpisodePickerHost.Visibility == Visibility.Visible)
        {
            CloseEpisodePicker();
            return;
        }
        if (!_request.IsLive)
        {
            PrepareDetailPreviewHandoff();
            NavigateToFilmDetail();
            return;
        }
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
        }
        else
        {
            Frame.Navigate(typeof(DetailPage), _request.Film.Id);
        }
    }

    /// <summary>
    /// 点播页左上角返回（全屏态下也就是「退出全屏」）：无论是从小窗直达全屏、首页“播放正片/继续观看”、
    /// 历史续播还是本地文件进入，都回到当前影片的详情页（对齐 Android：全屏播放返回详情，而不是回首页，也不经过窗口态播放页）。
    /// <para>上一层已经是这部片的详情页时直接 GoBack（保留详情滚动位置与状态）；
    /// 否则导航到该片详情，并把当前 PlayerPage 从返回栈移除——这样详情页再点返回会回到首页/历史等来源页，
    /// 不会又弹回播放器。</para>
    /// </summary>
    private void NavigateToFilmDetail()
    {
        var film = _request.Film;
        // 历史续播/首页直开时影片可能只是一个临时 Film：登记进 CatalogStore，详情页按 id 才能取到。
        CatalogStore.Register(film);
        // 详情固定进常驻播放 Tab；这里会先交接 mpv，再卸载 PlayerPage。
        App.MainWindow?.OpenFilmDetailFromPlayer(film.Id);
    }

    /// <summary>
    /// 返回影片详情前，把同一个 mpv 会话与小窗宿主交给 DetailPage。
    /// 只隐藏宿主窗口等待新页面按新位置重绑，不暂停、不 seek、不重建；暂停/播放状态原样带走。
    /// </summary>
    private void PrepareDetailPreviewHandoff()
    {
        if (_handedOffToDetail || _request.IsLive || !_real || !_coreReady || _mpv is null ||
            _info?.Url is not { Length: > 0 })
        {
            return;
        }
        _handedOffToDetail = true;
        // 不隐藏、不跟随尺寸：退出全屏时窗口会经历多次尺寸过渡，mpv 宿主若跟着连续 resize 会把
        // mpv 的渲染子窗口弄丢（黑屏有声）。由 DetailPage 接管并在布局稳定后一次定位。
        _mpv.SetLayoutSuspended(true);
        AppServices.PendingDetailPreview = new DetailPreviewHandoff
        {
            Request = _request,
            Mpv = _mpv,
            Info = _info,
            Paused = !_playing,
            Eof = !_playing && _duration > 0 && _position >= _duration - 1.0,
            Position = _position,
            Duration = _duration,
        };
    }

    /// <summary>交接后把宿主 HWND 重新下发给 mpv（wid），让 mpv 在当前窗口上重建视频输出子窗口。</summary>
    private void RebindMpvWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            AppServices.Core.Call("player.set", new JsonObject { ["name"] = "wid", ["value"] = hwnd.ToInt64() });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[play] 重绑 wid 失败：" + ex.Message);
        }
    }

    private bool CanAdoptFullScreenHandoff(DetailPreviewHandoff h)
    {
        if (_shutdown || h.Mpv is null || (h.Info?.Url ?? _request.Info?.Url) is not { Length: > 0 })
        {
            return false;
        }
        var fid = _request.Film?.Id;
        var hfid = h.Request.Film?.Id;
        return string.IsNullOrEmpty(fid) || string.IsNullOrEmpty(hfid) ||
               string.Equals(fid, hfid, StringComparison.Ordinal);
    }

    /// <summary>
    /// 接管详情小窗交来的 MpvHost 与 mpv 会话：不 create / 不 load、不 seek，
    /// 只把宿主窗口重新绑定到全屏 VideoHost，界面状态按现场初始化。
    /// </summary>
    private void AdoptFullScreenHandoff(DetailPreviewHandoff h)
    {
        _mpv = h.Mpv;
        _info = h.Info ?? _request.Info ?? _info;
        MpvHost.OnlyKeep(_mpv);

        PlaybackNotice.Visibility = Visibility.Collapsed;
        PlayerMedia.Visibility = Visibility.Collapsed;
        VideoHost.Visibility = Visibility.Visible;
        QualityTag.Visibility = Visibility.Visible;
        FormatTag.Visibility = Visibility.Visible;
        CenterButton.Visibility = Visibility.Visible;
        SeekSlider.Visibility = Visibility.Visible;

        _mpv.Rebind(VideoHost);
        _mpv.SetVisible(true);
        RebindMpvWindow(_mpv.Hwnd);

        _real = true;
        _coreReady = true;
        _ready = true;
        _playing = !h.Paused;
        _position = h.Position;
        _duration = h.Duration > 0 ? h.Duration : 0;
        _startedAt = DateTime.Now;
        _stallReported = false;
        _suppressSeek = true;
        SeekSlider.Maximum = Math.Max(1, _duration);
        SeekSlider.Value = Math.Clamp(_position, 0, SeekSlider.Maximum);
        _suppressSeek = false;
        PlayerSub.Text = _info?.Note ?? $"{_request.SourceName} · 正在播放";
        App.MainWindow?.SetStatus("PLAYBACK · LIVE");
        UpdatePlaybackUi();
        StartTimer();
        System.Diagnostics.Debug.WriteLine("[play] 全屏接管小窗会话（未重建）");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        // 页面离开就停：不依赖 Unloaded 是否触发，也不让全屏 mpv 在后台继续出声。
        ShutdownPlayback();
    }

    private void PlayerPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ShutdownPlayback();
    }

    private void ShutdownPlayback()
    {
        if (_shutdown)
        {
            return;
        }
        _shutdown = true;
        _vodDoubleClick?.Dispose();
        _vodDoubleClick = null;
        RemoveVodWheelHook();
        RemoveVodKeyboardHook();
        try
        {
            CloseEpisodePicker();
        }
        catch
        {
        }
        _timer?.Stop();
        _timer = null;
        StopLiveChromeWatch();
        _ready = false;
        try
        {
            ExitFullScreen();
        }
        catch
        {
        }
        // 退出时同步落一次历史（卸载后不能再 await，fire-and-forget）
        _ = SaveHistoryAsync(force: true);
        if (_handedOffToDetail)
        {
            // 所有权已经交给 DetailPage 的小窗：父页不能释放 MpvHost 或停全局 mpv。
            _mpv = null;
            _coreReady = false;
            _real = false;
        }
        else
        {
            RemoteMediaState.Clear(_info?.Url ?? "");
            StopMpv();
        }
    }

    private void StopMpv()
    {
        // 顺序铁律：先 player.destroy（Rust 侧同步 terminate_destroy，阻塞到旧 mpv 的渲染链拆完），
        // 再销毁子窗口；反过来的话旧 mpv 还在往已销毁的 HWND 上画 → mpv-2.dll 0xc0000005。
        // 不看 _coreReady：load 中途失败时实例也已经创建，同样需要销毁（slot 为空时 destroy 是空操作）。
        try { AppServices.Core.Call("player.stop"); } catch { }
        try { AppServices.Core.Call("player.destroy"); } catch { }
        _coreReady = false;
        _real = false;
        _mpv?.Dispose();
        _mpv = null;
        VideoHost.Visibility = Visibility.Collapsed;
        PlayerMedia.Visibility = Visibility.Visible;
    }

    private static string FormatTime(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }
}

/// <summary>直播播放页「频道列表」抽屉的行。</summary>
public sealed class LivePanelVm
{
    public int Index { get; init; }
    public string No { get; init; } = "";
    public string Name { get; init; } = "";
    public string Mark { get; init; } = "";
}
