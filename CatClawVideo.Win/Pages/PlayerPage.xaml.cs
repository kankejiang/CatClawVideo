using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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

    public PlayerPage()
    {
        InitializeComponent();
        Loaded += PlayerPage_Loaded;
        Unloaded += PlayerPage_Unloaded;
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
            await StartRealAsync(url, _info);
            return;
        }

        ShowEmpty(_info?.Note ?? "片源没有返回可播放的地址");
    }

    private async Task StartRealAsync(string url, PlayInfoDto info)
    {
        _real = false;
        _coreReady = false;
        StopMpv();
        PlaybackNotice.Visibility = Visibility.Collapsed;
        PlayerMedia.Visibility = Visibility.Collapsed;
        VideoHost.Visibility = Visibility.Visible;
        QualityTag.Visibility = Visibility.Visible;
        FormatTag.Visibility = Visibility.Visible;
        CenterButton.Visibility = Visibility.Visible;
        SeekSlider.Visibility = Visibility.Visible;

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
            });
            _coreReady = true;
            _real = true;
            _playing = true;
            _ready = true;
            _startedAt = DateTime.Now;
            _stallReported = false;
            App.MainWindow?.SetStatus("PLAYBACK · LIVE");
            _duration = 0;
            _position = 0;
            _suppressSeek = true;
            SeekSlider.Maximum = 1;
            SeekSlider.Value = 0;
            _suppressSeek = false;
            PlayerSub.Text = info.Note ?? $"{_request.SourceName} · 正在播放";
            StartTimer();
            UpdatePlaybackUi();
        }
        catch (Exception ex)
        {
            StopMpv();
            ShowEmpty($"播放器启动失败：{ex.Message}");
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
        PlaybackNoticeTitle.Text = "播放失败";
        PlaybackNoticeText.Text = message + "\n可以返回详情换一条线路，或播放下面的测试信号确认放映机。";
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
        PlayerSub.Text = "片源未提供播放地址";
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
    private const double StallSeconds = 20;

    private async void Timer_Tick(object? sender, object e)
    {
        if (!_ready)
        {
            return;
        }
        if (_real)
        {
            try
            {
                var state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
                if (state.Duration is > 0)
                {
                    _duration = state.Duration.Value;
                }
                if (state.TimePos is >= 0)
                {
                    _position = state.TimePos.Value;
                }
                // 流一直不出画面：别让用户对着 00:00 干等，直接给可操作的失败提示。
                if (!_stallReported && _duration <= 0 && _position <= 0 &&
                    (DateTime.Now - _startedAt).TotalSeconds > StallSeconds)
                {
                    _stallReported = true;
                    var note = _info?.Note is { Length: > 0 } n
                        ? n
                        : "这条线路 20 秒内没有返回任何画面数据";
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
                }
            }
            catch
            {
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

    private async void NextEpisode_Click(object sender, RoutedEventArgs e)
    {
        var film = _request.Film;
        if (film.PlayLines.Count > 0)
        {
            var line = film.PlayLines[Math.Clamp(_request.LineIndex, 0, film.PlayLines.Count - 1)];
            if (_request.EpisodeIndex + 1 < line.Episodes.Count)
            {
                _request.EpisodeIndex++;
                _request.Episode++;
                try
                {
                    var info = await RealCatalogService.ResolvePlayAsync(film, _request.LineIndex, _request.EpisodeIndex);
                    if (info.Url is { Length: > 0 })
                    {
                        await StartRealAsync(info.Url, info);
                    }
                }
                catch
                {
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
                Background = new SolidColorBrush(ColorHelper.FromArgb(235, 8, 6, 4)),
            };
            host.Children.Add(BottomControls);
            _fullScreenControlsWindow = new Window { Content = host };
            RemoveWindowFrame(WinRT.Interop.WindowNative.GetWindowHandle(_fullScreenControlsWindow));
            PositionFullScreenControlsWindow();
            _fullScreenControlsWindow.Activate();
            return;
        }

        var controlsWindow = _fullScreenControlsWindow;
        _fullScreenControlsWindow = null;
        if (_bottomControlsParent is not null)
        {
            (BottomControls.Parent as Panel)?.Children.Remove(BottomControls);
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

    private void PositionFullScreenControlsWindow()
    {
        if (_fullScreenControlsWindow is null || App.MainWindow is null)
        {
            return;
        }

        var position = App.MainWindow.AppWindow.Position;
        var size = App.MainWindow.AppWindow.Size;
        _fullScreenControlsWindow.AppWindow.MoveAndResize(
            new RectInt32(position.X, position.Y + size.Height - 280, size.Width, 280));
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
        var m = (total % 3600) / 60;
        var s = total % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }
}
