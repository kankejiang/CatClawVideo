using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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

    private PlayerRequest _request = new();
    private DispatcherTimer? _timer;
    private double _duration;
    private double _position;
    private bool _playing;
    private bool _muted;
    private bool _suppressSeek;
    private bool _ready;
    private bool _real;
    private bool _coreReady;
    private MpvHost? _mpv;
    private PlayInfoDto? _info;
    private bool _fullScreen;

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
        AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(PlayerPage_KeyDown), true);
        _speed = AppPrefs.Current.DefaultSpeed;
        _aspect = AppPrefs.Current.VideoAspect;
        _subScale = AppPrefs.Current.SubtitleScale;
        _danmakuOn = AppPrefs.Current.DanmakuEnabled;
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

        var previous = Frame.BackStack.Count > 0
            ? Frame.BackStack[Frame.BackStack.Count - 1].SourcePageType
            : null;
        BackLabel.Text = previous == typeof(DetailPage) ? "返回详情" : "返回片库";
    }

    private async void PlayerPage_Loaded(object sender, RoutedEventArgs e)
    {
        var film = _request.Film;
        PlayerTitle.Text = film.Title;
        PlayerSubtitle.Text = film.Quote;
        PlayerMedia.Source = film.BackdropSource;
        _ready = false;
        _real = false;
        _info = _request.Info;
        UpdateToolbarLabels();
        ApplyLiveChrome(_request.IsLive);

        if (_request.IsLive)
        {
            InitLiveContext();
            ApplyLiveChannelUi();
            if (_info?.Url is not { Length: > 0 } liveUrl)
            {
                ShowEmpty("直播源没有返回可播放地址");
                return;
            }
            await StartRealAsync(liveUrl, _info);
            StartLiveChromeWatch();
            _ = LoadLiveEpgAsync();
            // 让页面拿到键盘焦点：横屏直播的方向键 / 空格 / E / F 才收得到
            Focus(FocusState.Programmatic);
            return;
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
            await StartRealAsync(url, _info, await ResolveResumePositionAsync());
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
        _real = false;
        _coreReady = false;
        _eofHandled = false;
        _autoNextPending = false;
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
            await AppServices.Core.CallAsync("player.load", new JsonObject
            {
                ["url"] = url,
                ["title"] = _request.Film.Title,
                ["headers"] = headers,
                ["start"] = startSeconds,
            });
            _coreReady = true;
            _real = true;
            _playing = true;
            _ready = true;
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
            StartTimer();
            UpdatePlaybackUi();
            if (startSeconds > 5)
            {
                _position = startSeconds;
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
            await ApplyAspectAsync(_aspect);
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
    private async Task ApplyAspectAsync(string aspect)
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
    }

    private void SetDanmakuLabel()
    {
        DanmakuText.Text = _danmakuOn ? "弹幕开" : "弹幕";
        DanmakuText.Foreground = _danmakuOn
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : (Brush)Application.Current.Resources["MutedBrush"];
    }

    private void ApplyLiveChrome(bool live)
    {
        LiveBadge.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        SeekSlider.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Visibility = live ? Visibility.Collapsed : NextButton.Visibility;
        // 直播：点播那套 chrome 全部让位给「直播叠加层」（对齐 Android 横屏的直播播放页）
        VodTopBar.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        BottomControls.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        PlayerSubtitle.Visibility = live ? Visibility.Collapsed : PlayerSubtitle.Visibility;
        CenterButton.Visibility = live ? Visibility.Collapsed : CenterButton.Visibility;
        LiveOverlay.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (live)
        {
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
        PlaybackNoticeTitle.Text = "正在加载播放地址";
        PlaybackNoticeText.Text = message;
        PlaybackNoticeActions.Visibility = Visibility.Collapsed;
        PlaybackLoadingRing.Visibility = Visibility.Visible;
        PlaybackLoadingRing.IsActive = true;
        PlaybackNotice.Visibility = Visibility.Visible;
    }

    private void ShowEmpty(string message)
    {
        _real = false;
        _coreReady = false;
        _ready = false;
        _playing = false;
        PlaybackNoticeTitle.Text = _request.IsLive ? "直播打不开" : "播放失败";
        PlaybackNoticeText.Text = _request.IsLive
            ? message + "\n可以换一个频道，或换一条线路。"
            : message + "\n可以返回详情换一条线路，或播放下面的测试信号确认放映机。";
        PlaybackNoticeActions.Visibility = Visibility.Visible;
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
            PlayerSub.Text = $"第 {_request.Episode} 集 · {name}";
            PlayerEp.Text = $"第 {_request.Episode} 集 / 共 {film.Episodes} 集";
            NextButton.Visibility = _request.Episode < film.Episodes ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            PlayerSub.Text = $"{film.Kind} · {film.Duration}";
            PlayerEp.Text = _request.SourceName;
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

            _playing = !state.Paused;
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
    }

    private async void PlayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready)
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

    private async void Volume_Click(object sender, RoutedEventArgs e)
    {
        _muted = !_muted;
        VolumeIcon.Glyph = _muted ? "\uE74F" : "\uE995";
        VolumeIcon.Opacity = _muted ? 0.55 : 1;
        if (_real)
        {
            try
            {
                await AppServices.Core.CallAsync("player.volume", new JsonObject { ["volume"] = _muted ? 0 : 100 });
            }
            catch
            {
            }
        }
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

    private async Task SetAudioTrackAsync(int id)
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

    private async Task SetSubtitleTrackAsync(int id)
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
        }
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

    private async void Danmaku_Click(object sender, RoutedEventArgs e)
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
            App.MainWindow?.ShowStatus(ass.TotalCount > ass.Count
                ? $"弹幕已开启（本段 {ass.Count} / 全片 {ass.TotalCount} 条）"
                : $"弹幕已开启（{ass.Count} 条）");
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
        var appWindow = App.MainWindow?.AppWindow;
        if (appWindow is null)
        {
            return;
        }

        var entering = !_fullScreen;
        try
        {
            appWindow.SetPresenter(entering ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
            _fullScreen = entering;
            App.MainWindow?.SetPlayerFullScreen(entering);
            // 只改一次 VideoHost 尺寸（进入/退出全屏），控制条显隐绝不再动它 ——
            // 频繁改尺寸会让 mpv 的 D3D11 swapchain 崩（0xc0000005 @ mpv-2.dll）。
            ApplyPlayerLayout();
            ShowFullScreenControls(entering);
            if (entering)
            {
                StartControlsAutoHide();
                StartMouseWatch();
            }
            else
            {
                StopControlsAutoHide();
                StopMouseWatch();
            }
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("全屏切换失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 按当前状态调整视频区位置。
    /// <para><b>只在进入/退出全屏时调用</b>，绝不能在控制条显隐时调用：
    /// 改 VideoHost.Margin 会触发 MpvHost.UpdateBounds → SetWindowPos 改变 mpv 渲染窗口尺寸，
    /// 频繁变尺寸会让 mpv 的 D3D11 swapchain 崩溃（实测 0xc0000005 @ mpv-2.dll）。</para>
    /// <para>全屏时视频铺满整个屏幕，控制条由独立置顶窗口叠加（不进 XAML 布局，不动 mpv 尺寸）。</para>
    /// </summary>
    private void ApplyPlayerLayout()
    {
        VideoHost.Margin = _fullScreen
            ? new Thickness(0)
            : new Thickness(0, 92, 0, 178);
    }

    private void ExitFullScreen()
    {
        if (!_fullScreen)
        {
            return;
        }

        _fullScreen = false;
        StopControlsAutoHide();
        StopMouseWatch();
        ShowControls(true);
        ApplyPlayerLayout();
        App.MainWindow?.SetPlayerFullScreen(false);
        try
        {
            App.MainWindow?.AppWindow?.SetPresenter(AppWindowPresenterKind.Overlapped);
        }
        catch
        {
        }
    }

    /// <summary>全屏控制条的自动隐藏计时器（鼠标静止 N 秒后隐藏）。</summary>
    private DispatcherTimer? _controlsHideTimer;
    /// <summary>全屏时轮询鼠标位置（mpv 窗口会吃掉 XAML 的 PointerMoved）。</summary>
    private DispatcherTimer? _mouseWatchTimer;
    private Windows.Foundation.Point _lastMousePos;
    private Window? _fullScreenControlsWindow;
    private Panel? _bottomControlsParent;
    /// <summary>
    /// 显示/隐藏全屏控制条。
    /// <para><b>为什么必须用独立窗口</b>：mpv 的渲染 HWND 是置顶的，会盖住同一位置的
    /// XAML 元素。所以控制条既不能留在 XAML 里（会被盖住），也不能靠改 VideoHost 尺寸让位
    /// （频繁改尺寸会让 mpv 的 D3D11 swapchain 崩，实测 0xc0000005 @ mpv-2.dll）。</para>
    /// <para><b>怎么做到背景透明</b>：用 SetWindowRgn 把窗口裁剪成「只包含各个控件的矩形」，
    /// 区域之外根本不属于这个窗口 → 100% 透出视频；区域之内是控件自己（按钮有实心底）。</para>
    /// </summary>
    private void ShowFullScreenControls(bool show)
    {
        if (show)
        {
            if (_fullScreenControlsWindow is not null)
            {
                return;
            }

            _bottomControlsParent = BottomControls.Parent as Panel;
            _bottomControlsParent?.Children.Remove(BottomControls);

            var host = new Grid
            {
                // 不透明黑底：窗口整体 alpha 负责让它「半透明」，合成后就是 TVBox 那种暗带
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x0A, 0x0A, 0x0A)),
            };
            BottomControls.Opacity = 1;
            host.Children.Add(BottomControls);

            _fullScreenControlsWindow = new Window { Content = host };
            RemoveWindowFrame(WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow));
            PositionFullScreenControlsWindow();
            _fullScreenControlsWindow.Activate();
            ApplySolidControlsBackdrop(true);

            // ⚠ 裁剪必须等布局完成：窗口刚创建时 ActualWidth 还是 0，
            //   直接算出来 bands.Count==0 就 return 了，窗口保持整块不透明 ——
            //   这正是「黑条看得见」的直接原因。用 LayoutUpdated 等到有尺寸再算一次。
            _regionApplied = false;
            host.LayoutUpdated -= ControlsHost_LayoutUpdated;
            host.LayoutUpdated += ControlsHost_LayoutUpdated;

            StartControlsAutoHide();
            StartMouseWatch();
            return;
        }

        StopControlsAutoHide();
        StopMouseWatch();
        var controlsWindow = _fullScreenControlsWindow;
        _fullScreenControlsWindow = null;
        _regionApplied = false;
        if (_bottomControlsParent is not null)
        {
            (BottomControls.Parent as Panel)?.Children.Remove(BottomControls);
            BottomControls.Opacity = 1;
            ApplySolidControlsBackdrop(false);
            _bottomControlsParent.Children.Add(BottomControls);
            _bottomControlsParent = null;
        }
        try
        {
            App.MainWindow?.Activate();
            controlsWindow?.Close();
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
            if (sender is FrameworkElement fe)
            {
                fe.LayoutUpdated -= ControlsHost_LayoutUpdated;
            }
        }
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
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow);
        var scale = root.XamlRoot?.RasterizationScale ?? 1.0;
        var controlsHeight = GetControlsWindowHeight(scale);

        // 布局定下来后按真实高度重新贴底（初始用的是兜底高度，可能偏大）
        var position = App.MainWindow.AppWindow.Position;
        var size = App.MainWindow.AppWindow.Size;
        _fullScreenControlsWindow.AppWindow.MoveAndResize(
            new RectInt32(position.X, position.Y + size.Height - controlsHeight, size.Width, controlsHeight));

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
        return true;
    }

    /// <summary>
    /// 控制条窗口需要的高度 = 内容实际高度 + 上下留白。
    /// <para>不再写死 200px：那样底部会有一大片「有半透明黑底但没有任何控件」的空白，
    /// 视觉上就是「工具栏占了一大块」。</para>
    /// </summary>
    private int GetControlsWindowHeight(double scale)
    {
        // BottomControls 的 Margin 是 "34,0,34,22"，上下留白都要算进去
        var contentHeight = BottomControls.ActualHeight;
        if (contentHeight <= 0)
        {
            // 布局还没就绪：给一个够用的兜底（三行内容约 100 逻辑像素）
            contentHeight = 100;
        }
        var topGap = 8.0;
        var bottomGap = Math.Max(BottomControls.Margin.Bottom, 10.0);
        var logical = contentHeight + topGap + bottomGap;
        return Math.Max(80, (int)Math.Ceiling(logical * scale));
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

    /// <summary>控制条窗口贴到屏幕底部，高度按控制条实际需要给足余量。</summary>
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
    }

    /// <summary>
    /// 控制条配色对齐 TVBox：整条半透明暗底 + 比底略亮的半透明圆角按钮。
    /// <para>窗口整体已经有 alpha（见 <see cref="ControlsAlpha"/>），所以这里用
    /// 「不透明黑底 + 浅灰按钮」，合成后自然变成 TVBox 那种层次。</para>
    /// </summary>
    private void ApplySolidControlsBackdrop(bool apply)
    {
        var brush = apply
            ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x28, 0x28, 0x28))
            : new SolidColorBrush(Colors.Transparent);
        foreach (var button in EnumerateDescendants<Button>(BottomControls))
        {
            button.Background = brush;
            button.CornerRadius = new CornerRadius(8);
            button.Padding = new Thickness(10, 0, 10, 0);
        }
    }

    private static IEnumerable<T> EnumerateDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }
            foreach (var nested in EnumerateDescendants<T>(child))
            {
                yield return nested;
            }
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
            _fullScreenControlsWindow.AppWindow.MoveAndResize(
                new RectInt32(position.X, position.Y + size.Height - controlsHeight, size.Width, controlsHeight));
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
        }
    }

    private void StartControlsAutoHide()
    {
        _controlsHideTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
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
            var bandTop = p.Y + s.Height - (int)(120 * scale);
            return cursor.Y >= bandTop && cursor.Y <= p.Y + s.Height;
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
        LiveFavIcon.Foreground = (Brush)Application.Current.Resources[fav ? "AccentBrush" : "PaperBrush"];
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
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(2, 12, 0, 0),
            });
            return;
        }

        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var faint = (Brush)Application.Current.Resources["FaintBrush"];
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
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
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
        SyncLiveVideoVisibility();
        ShowLiveChrome(true);
        _liveLastMoveAt = DateTime.Now;
    }

    private void CloseLivePanel()
    {
        if (LivePanelHost.Visibility != Visibility.Visible)
        {
            return;
        }
        LivePanelHost.Visibility = Visibility.Collapsed;
        SyncLiveVideoVisibility();
        _liveLastMoveAt = DateTime.Now;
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
        if (now.X != _liveLastCursor.X || now.Y != _liveLastCursor.Y)
        {
            _liveLastCursor = now;
            _liveLastMoveAt = DateTime.Now;
            ShowLiveChrome(true);
            UpdateLiveClock();
        }

        var hold = !_playing || LivePanelHost.Visibility == Visibility.Visible || _liveNoFrame;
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
        _liveChromeVisible = show;
        LiveChrome.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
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
        if (!_liveChromeVisible)
        {
            ShowLiveChrome(true);
        }
        _liveLastMoveAt = DateTime.Now;
        _liveLastCursor = GetCursorPoint();
    }

    /// <summary>
    /// 横屏直播的键盘映射（对齐 Android 遥控器）：↑↓ 换台 · ←→ 换线 · 空格 暂停 ·
    /// Enter 频道列表 · E 节目单 · F 收藏 · Esc 收起 / 返回；控制栏收起时任意键先唤出。
    /// </summary>
    private void PlayerPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_request.IsLive)
        {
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
        // 焦点在按钮上时：空格 / 回车让按钮自己响应（避免双触发），其它快捷键照常。
        var onButton = FocusManager.GetFocusedElement(XamlRoot) is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase;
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
        }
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

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
        }
        else
        {
            Frame.Navigate(typeof(DetailPage), _request.Film.Id);
        }
    }

    private void PlayerPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        StopLiveChromeWatch();
        _ready = false;
        ExitFullScreen();
        // 退出时同步落一次历史（卸载后不能再 await，fire-and-forget）
        _ = SaveHistoryAsync(force: true);
        StopMpv();
    }

    private void StopMpv()
    {
        try
        {
            if (_coreReady)
            {
                AppServices.Core.Call("player.stop");
                AppServices.Core.Call("player.destroy");
            }
        }
        catch
        {
        }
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
