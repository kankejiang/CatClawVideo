using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

    public PlayerPage()
    {
        InitializeComponent();
        Loaded += PlayerPage_Loaded;
        Unloaded += PlayerPage_Unloaded;
        // 全屏时鼠标一动就唤出控制条（事件会从子元素冒泡到这里）
        PointerMoved += PlayerPage_PointerMoved;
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
            if (_info?.Url is not { Length: > 0 } liveUrl)
            {
                ShowEmpty("直播源没有返回可播放地址");
                return;
            }
            await StartRealAsync(liveUrl, _info);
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
        CenterButton.Visibility = Visibility.Visible;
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
            // 直播：用 mpv 的 osd 叠一层「频道 · 分辨率 · 码率」。
            // 不走 XAML —— mpv 是置顶子 HWND，XAML 覆盖层会被压住。
            if (_request.IsLive)
            {
                _ = ShowLiveOsdAsync();
            }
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
            VideoHost.Margin = entering ? new Thickness(0) : new Thickness(0, 92, 0, 178);
            App.MainWindow?.SetPlayerFullScreen(entering);
            ShowFullScreenControls(entering);
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowStatus("全屏切换失败：" + ex.Message);
        }
    }

    private void ExitFullScreen()
    {
        if (!_fullScreen)
        {
            return;
        }

        _fullScreen = false;
        StopControlsAutoHide();
        ShowFullScreenControls(false);
        VideoHost.Margin = new Thickness(0, 92, 0, 178);
        App.MainWindow?.SetPlayerFullScreen(false);
        try
        {
            App.MainWindow?.AppWindow?.SetPresenter(AppWindowPresenterKind.Overlapped);
        }
        catch
        {
        }
    }

    private Window? _fullScreenControlsWindow;
    private Panel? _bottomControlsParent;
    /// <summary>全屏控制条的自动隐藏计时器（鼠标静止 N 秒后隐藏）。</summary>
    private DispatcherTimer? _controlsHideTimer;
    /// <summary>控制条隐藏动画用（改 Opacity 让按钮淡出，而不是整个窗口消失）。</summary>
    private Storyboard? _controlsFade;
    /// <summary>全屏时轮询鼠标位置（mpv 窗口会吃掉 XAML 的 PointerMoved）。</summary>
    private DispatcherTimer? _mouseWatchTimer;
    private Windows.Foundation.Point _lastMousePos;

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

            // ⚠ 背景必须**完全透明**：这个窗口是浮在 mpv 画面之上的独立 HWND，
            //   以前用 235 不透明度的深色垫底，等于在画面底部糊了一条 280px 的黑带
            //   （实测 2560x1080 全屏时挡住整条底边）。
            //   现在窗口本体全透明，只让按钮/滑条自己带不透明底色，画面完全透出来。
            var host = new Grid
            {
                Background = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0)),
            };
            // 控制条本身也不要有背景，靠内部控件的 Opacity/底色可见
            BottomControls.Opacity = 1;
            host.Children.Add(BottomControls);

            _fullScreenControlsWindow = new Window { Content = host };
            RemoveWindowFrame(WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow));
            PositionFullScreenControlsWindow();
            _fullScreenControlsWindow.Activate();
            // 窗口客户区会被裁剪成「只包含控件」的形状，空隙处透出视频
            ApplySolidControlsBackdrop(true);
            ShowControls(true);
            // 等一帧让布局稳定（ActualWidth 才可信）再算裁剪区域
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => ApplyControlsWindowRegion());
            StartControlsAutoHide();
            StartMouseWatch();
            return;
        }

        StopControlsAutoHide();
        var controlsWindow = _fullScreenControlsWindow;
        _fullScreenControlsWindow = null;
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

    /// <summary>
    /// 让控制条窗口的「空白处」真正透出下面的视频。
    /// <para><b>踩过的两条死路</b>：WS_EX_LAYERED + 色键、DwmExtendFrameIntoClientArea
    /// 都试过，对 WinUI 3 全部无效 —— 内容走 DirectComposition 合成，不是 GDI 绘制，
    /// 色键匹配不到像素；DWM 玻璃也只对「客户区背景」生效，而这里客户区里是 XAML 控件树。
    /// 实测采样：控制条显示时像素是 (0,0,0)，隐藏时是视频画面色 (112,102,87)，确凿是黑的。</para>
    /// <para><b>可行做法</b>：SetWindowRgn 把窗口裁剪成「只包含控件实际所在区域」的形状。
    /// 区域之外根本不属于这个窗口，自然 100% 透出视频；区域内是按钮自己的不透明底，
    /// 正好符合「背景透明、按钮不透明」的要求。</para>
    /// <para><b>按横向条带裁而不是逐个控件</b>：控制条是三行（时间 / 进度条 / 按钮行），
    /// 每行是一条水平长条。只把这三条真实占用的横带纳入窗口区域，横带之间的垂直空隙、
    /// 以及整条控制条上方的大片空白都不属于窗口 → 完全透出视频。
    /// 逐控件裁会留下断续的窗口底色小方块（实测 y≈1040 一排 (16,14,11) 就是这种现象）。</para>
    /// </summary>
    private void ApplyControlsWindowRegion()
    {
        if (_fullScreenControlsWindow is null)
        {
            return;
        }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow);
        if (_fullScreenControlsWindow.Content is not FrameworkElement root)
        {
            return;
        }
        var scale = root.XamlRoot?.RasterizationScale ?? 1.0;

        // 三个可交互行（都按可见性过滤，直播时进度条隐藏就不裁）
        var bands = new List<Rect32>();
        void AddBand(FrameworkElement fe)
        {
            if (fe.Visibility != Visibility.Visible || fe.ActualWidth <= 0 || fe.ActualHeight <= 0)
            {
                return;
            }
            try
            {
                var t = fe.TransformToVisual(root);
                var b = t.TransformBounds(
                    new Windows.Foundation.Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                // 每条横带按窗口全宽裁（横带内部本来就要显示按钮和滑条）
                var left = (int)Math.Floor(b.X * scale);
                var right = (int)Math.Ceiling((b.X + b.Width) * scale);
                var top = (int)Math.Floor(b.Y * scale);
                var bottom = (int)Math.Ceiling((b.Y + b.Height) * scale);
                if (right > left && bottom > top)
                {
                    bands.Add(new Rect32 { Left = left, Top = top, Right = right, Bottom = bottom });
                }
            }
            catch
            {
            }
        }

        AddBand(TimeRow);
        AddBand(SeekSlider);
        AddBand(ControlRow);

        if (bands.Count == 0)
        {
            return;
        }

        IntPtr combined = CreateRectRgn(0, 0, 0, 0);
        foreach (var r in bands)
        {
            IntPtr one = CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            CombineRgn(combined, combined, one, RgnOr);
            DeleteObject(one);
        }
        if (SetWindowRgn(hwnd, combined, true) == 0)
        {
            DeleteObject(combined);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const int RgnOr = 2;

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr dest, IntPtr src1, IntPtr src2, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    /// <summary>给控制条里的按钮加深色实心底，保证在任意画面上都看得清（透明背景下的对比度）。</summary>
    private void ApplySolidControlsBackdrop(bool apply)
    {
        var brush = apply
            ? new SolidColorBrush(ColorHelper.FromArgb(0xE6, 0x12, 0x10, 0x0C))
            : null;
        foreach (var button in EnumerateDescendants<Button>(BottomControls))
        {
            button.Background = brush ?? new SolidColorBrush(Colors.Transparent);
            button.CornerRadius = new CornerRadius(19);
            button.Padding = new Thickness(6, 0, 6, 0);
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

    /// <summary>显示/隐藏控制条（淡入淡出，不销毁窗口，避免反复重建）。</summary>
    private void ShowControls(bool show)
    {
        // 控制条在独立窗口里。淡出后再用 MoveAndResize 把它挪到屏幕外
        // （不用 AppWindow.Hide：WinUI 的 Hide 之后 Show 不可靠，实测唤不回来）。
        if (_fullScreenControlsWindow is not null && App.MainWindow is not null)
        {
            var position = App.MainWindow.AppWindow.Position;
            var size = App.MainWindow.AppWindow.Size;
            const int controlsHeight = 220;
            if (show)
            {
                _fullScreenControlsWindow.AppWindow.MoveAndResize(
                    new RectInt32(position.X, position.Y + size.Height - controlsHeight,
                        size.Width, controlsHeight));
                // 每次显示都重算裁剪区域（控件位置可能因内容变化而移动）
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => ApplyControlsWindowRegion());
            }
            else
            {
                // 挪到屏幕下方之外（保留窗口存活，避免重建闪烁）
                _fullScreenControlsWindow.AppWindow.MoveAndResize(
                    new RectInt32(position.X, position.Y + size.Height + 200,
                        size.Width, controlsHeight));
            }
        }

        var fade = new DoubleAnimation
        {
            To = show ? 1.0 : 0.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(160)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(fade, BottomControls);
        Storyboard.SetTargetProperty(fade, "Opacity");
        _controlsFade = new Storyboard();
        _controlsFade.Children.Add(fade);
        _controlsFade.Begin();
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
        StopMouseWatch();
    }

    /// <summary>
    /// 全屏时轮询全局鼠标位置来唤出控制条。
    /// <para><b>为什么不用 PointerMoved</b>：mpv 的渲染窗口是独立 HWND 且置顶，
    /// 鼠标在画面上移动时事件被它吃掉，XAML 的 PointerMoved 根本收不到
    /// （实测唤不出控制条）。用 GetCursorPos 轮询最可靠，开销也可忽略。</para>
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
        return GetCursorPos(out var pt) ? new Windows.Foundation.Point(pt.X, pt.Y)
            : new Windows.Foundation.Point(0, 0);
    }

    /// <summary>鼠标静止 3 秒后隐藏控制条；任何鼠标移动都会重新计时并显示。</summary>
    private void ControlsHideTimer_Tick(object? sender, object e)
    {
        if (!_fullScreen)
        {
            StopControlsAutoHide();
            return;
        }
        ShowControls(false);
        _controlsHideTimer?.Stop();
    }

    private void PlayerPage_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_fullScreen)
        {
            return;
        }
        ShowControls(true);
        StartControlsAutoHide();
    }

    private void PositionFullScreenControlsWindow()
    {
        if (_fullScreenControlsWindow is null || App.MainWindow is null)
        {
            return;
        }

        var position = App.MainWindow.AppWindow.Position;
        var size = App.MainWindow.AppWindow.Size;
        // 高度给足：控制条本体约 150px，留出余量避免按钮被裁；
        // 窗口背景全透明，所以「窗口比控制条大」不会产生黑边。
        const int controlsHeight = 220;
        _fullScreenControlsWindow.AppWindow.MoveAndResize(
            new RectInt32(position.X, position.Y + size.Height - controlsHeight, size.Width, controlsHeight));
    }

    private static void RemoveWindowFrame(IntPtr hwnd)
    {
        var style = GetWindowLongW(hwnd, GwlStyle);
        SetWindowLongW(hwnd, GwlStyle,
            style & ~(WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu | WsBorder | WsDlgFrame));
        var exStyle = GetWindowLongW(hwnd, GwlExStyle);
        SetWindowLongW(hwnd, GwlExStyle, exStyle | WsExToolWindow);
        SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpFrameChanged | SwpNoActivate);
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
