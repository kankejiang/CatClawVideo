using Microsoft.UI.Windowing;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Windows.Graphics;
using WinRT.Interop;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 无边框悬浮播放窗：视频 HWND 直接从详情页小窗迁移过来，不重启 mpv。
///
/// <para>鼠标移入时顶部标题栏向下展开（拖动区 / 最小化 / 最大化 / 关闭），
/// 移出后收起，只留无边框视频。窗口按视频宽高比约束，拖动改变尺寸时
/// 始终保留原始比例，画面由 mpv 自己做等比例 letterbox。</para>
/// </summary>
public sealed class FloatingPlayerWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>
    /// 隐藏/恢复鼠标指针。ShowCursor 是**计数**语义（每调一次 -1/+1），
    /// 所以这里只用自己的一对调用，并靠 [_cursorHidden] 保证成对出现。
    /// </summary>
    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool show);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private readonly MpvHost _host;
    private readonly Action _onReturn;
    private readonly Grid _root;
    private readonly Grid _videoHost;
    private readonly Grid _titleBar;
    private readonly RowDefinition _titleRow;
    private readonly TextBlock _titleText;
    private readonly StackPanel _buttons;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverTimer;
    private readonly OverlappedPresenter? _presenter;
    private readonly IntPtr _hwnd;
    private double _aspect;
    private bool _titleVisible;
    private bool _closed;
    private bool _returned;
    private bool _adjusting;

    /// <summary>鼠标静止多久后连指针一起隐藏（毫秒）。</summary>
    private const int IdleHideMs = 2600;
    private readonly Border _controls;
    private readonly Button _playButton;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly Button _rewindButton;
    private readonly Button _forwardButton;
    private readonly Button _episodesButton;
    private readonly TextBlock _episodeText;
    private readonly FloatingPlayerBinding? _binding;
    private readonly Slider _seekSlider;
    private readonly TextBlock _curTimeText;
    private readonly TextBlock _durTimeText;
    private readonly RowDefinition _episodesRow;
    private readonly Border _episodesPanel;
    private readonly TextBlock _episodesHeader;
    private readonly ScrollViewer _episodesScroll;
    private readonly Grid _episodesGrid;
    private readonly RowDefinition _controlsRow;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _progressTimer;
    private bool _controlsVisible;
    private bool _seeking;
    private bool _episodePickerOpen;
    private bool _switchingEpisode;
    private bool _cursorHidden;
    private long _lastCursorMoveMs;
    private int _lastCursorX = int.MinValue;
    private int _lastCursorY = int.MinValue;

    public FloatingPlayerWindow(
        MpvHost host,
        IntPtr ownerWindow,
        double videoAspect,
        string title,
        Action onReturn,
        FloatingPlayerBinding? binding = null)
    {
        _host = host;
        _onReturn = onReturn;
        _binding = binding;
        _aspect = videoAspect > 0.1 && videoAspect < 10 ? videoAspect : 16.0 / 9.0;
        _hwnd = WindowNative.GetWindowHandle(this);
        Title = title;
        ExtendsContentIntoTitleBar = true;

        _root = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0)) };
        _root.RowDefinitions.Add(_titleRow = new RowDefinition { Height = new GridLength(0) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // 选集面板与底部控件都必须占独立行：mpv 是子 HWND 且始终置顶，
        // 任何叠在视频区域上的 XAML（包括 Flyout/Popup）都会被它整块盖住，鼠标根本点不到。
        _root.RowDefinitions.Add(_episodesRow = new RowDefinition { Height = new GridLength(0) });
        _root.RowDefinitions.Add(_controlsRow = new RowDefinition { Height = new GridLength(0) });

        _videoHost = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0)),
        };
        Grid.SetRow(_videoHost, 1);
        _root.Children.Add(_videoHost);

        // ── 底部播放控件（与标题栏同步显隐）──────────────────────
        // 悬浮窗本质上就是个无边框播放器，所以按播放器的惯例给齐：
        // 上一集 / 快退 10s / 播放暂停 / 快进 10s / 下一集 / 进度条 / 选集。
        _playButton = MakeControlButton("\uE768", "播放或暂停", TogglePlayPause);
        _prevButton = MakeControlButton("\uE892", "上一集", () => _ = StepEpisodeAsync(-1));
        _nextButton = MakeControlButton("\uE893", "下一集", () => _ = StepEpisodeAsync(1));
        _rewindButton = MakeTextControlButton("-10s", "快退 10 秒", () => SeekRelative(-10));
        _forwardButton = MakeTextControlButton("+10s", "快进 10 秒", () => SeekRelative(10));
        _episodesButton = new Button
        {
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = "选集",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 230, 214)),
            },
        };
        ToolTipService.SetToolTip(_episodesButton, "选择集数");
        _episodesButton.Click += (_, _) => ToggleEpisodePanel();
        _episodeText = MakeTimeText("");
        _episodeText.VerticalAlignment = VerticalAlignment.Center;
        _curTimeText = MakeTimeText("00:00");
        _durTimeText = MakeTimeText("00:00");
        _seekSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            Height = 26,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
            MinWidth = 60,
        };
        // Slider 内部会处理指针事件，用 AddHandler(handledEventsToo: true) 才收得到；
        // 松开或丢失捕获时都提交一次，避免拖到一半被 UpdateProgress 覆盖。
        _seekSlider.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => _seeking = true), true);
        _seekSlider.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler((_, _) => { if (_seeking) CommitSeek(); }), true);
        _seekSlider.AddHandler(UIElement.PointerCaptureLostEvent,
            new PointerEventHandler((_, _) => { if (_seeking) CommitSeek(); }), true);
        // 两行：上面进度，下面按钮，窄窗口也不会挤成一团
        var bar = new Grid();
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var seekRow = new Grid();
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        seekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_curTimeText, 0);
        Grid.SetColumn(_seekSlider, 1);
        Grid.SetColumn(_durTimeText, 2);
        seekRow.Children.Add(_curTimeText);
        seekRow.Children.Add(_seekSlider);
        seekRow.Children.Add(_durTimeText);

        var buttonsRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        buttonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var playCluster = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        playCluster.Children.Add(_prevButton);
        playCluster.Children.Add(_rewindButton);
        playCluster.Children.Add(_playButton);
        playCluster.Children.Add(_forwardButton);
        playCluster.Children.Add(_nextButton);
        Grid.SetColumn(playCluster, 0);
        var rightCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        rightCluster.Children.Add(_episodeText);
        rightCluster.Children.Add(_episodesButton);
        Grid.SetColumn(rightCluster, 2);
        buttonsRow.Children.Add(playCluster);
        buttonsRow.Children.Add(rightCluster);

        Grid.SetRow(seekRow, 0);
        Grid.SetRow(buttonsRow, 1);
        bar.Children.Add(seekRow);
        bar.Children.Add(buttonsRow);
        _controls = new Border
        {
            Visibility = Visibility.Collapsed,
            Opacity = 0,
            Padding = new Thickness(10, 2, 12, 4),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(215, 12, 10, 8), Offset = 1 },
                },
            },
            Child = bar,
        };
        Grid.SetRow(_controls, 3);
        _root.Children.Add(_controls);

        // ── 选集面板（在视频与控件条之间的独立行，展开时视频自动让位）────
        _episodesHeader = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(2, 0, 0, 6),
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 188, 170)),
        };
        _episodesGrid = new Grid { ColumnSpacing = 6, RowSpacing = 4 };
        _episodesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _episodesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _episodesScroll = new ScrollViewer
        {
            MaxHeight = 150,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _episodesGrid,
        };
        var episodesStack = new StackPanel();
        episodesStack.Children.Add(_episodesHeader);
        episodesStack.Children.Add(_episodesScroll);
        _episodesPanel = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(10, 6, 12, 8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(240, 18, 16, 14)),
            Child = episodesStack,
        };
        Grid.SetRow(_episodesPanel, 2);
        _root.Children.Add(_episodesPanel);

        _titleBar = new Grid
        {
            Height = 38,
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(230, 20, 18, 15)),
            RenderTransform = new TranslateTransform { Y = -38 },
            Opacity = 0,
        };
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dragArea = new Grid();
        dragArea.Children.Add(_titleText = new TextBlock
        {
            Text = title,
            Margin = new Thickness(12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 230, 214)),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(dragArea, 0);
        _titleBar.Children.Add(dragArea);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        buttons.Children.Add(MakeCaptionButton("\uE921", "最小化", () => _presenter?.Minimize()));
        buttons.Children.Add(MakeCaptionButton("\uE922", "最大化", ToggleMaximize));
        buttons.Children.Add(MakeCaptionButton("\uE8BB", "关闭悬浮窗", CloseFromButton));
        Grid.SetColumn(buttons, 1);
        _titleBar.Children.Add(buttons);
        _buttons = buttons;
        Grid.SetRow(_titleBar, 0);
        _root.Children.Add(_titleBar);

        Content = _root;

        var appWindow = AppWindow;
        _presenter = appWindow.Presenter as OverlappedPresenter;
        if (_presenter is not null)
        {
            // 保留可缩放边框，但用 DWM 把边框颜色设为透明；
            // SetBorderAndTitleBar(false,false) 会让鼠标无法从窗口边缘拖拽缩放。
            _presenter.SetBorderAndTitleBar(true, false);
            _presenter.IsResizable = true;
            _presenter.IsMaximizable = true;
            _presenter.IsMinimizable = true;
            _presenter.IsAlwaysOnTop = true;
        }
        var noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(_hwnd, 34, ref noBorder, sizeof(int)); // DWMWA_BORDER_COLOR
        appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        appWindow.Changed += AppWindow_Changed;

        _hoverTimer = DispatcherQueue.CreateTimer();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(120);
        _hoverTimer.Tick += (_, _) => UpdateHoverState();

        // 控件可见时才轮询进度，隐藏时省掉 IPC
        _progressTimer = DispatcherQueue.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromMilliseconds(500);
        _progressTimer.Tick += (_, _) => UpdateProgress();

        Closed += (_, _) => CompleteReturn();
    }

    public IntPtr WindowHandle => _hwnd;

    public void ShowFloating(IntPtr ownerWindow)
    {
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        // 初始占屏幕工作区的四分之一：先取半宽，再按视频比例算高；
        // 超高视频（竖屏/4:3）再受半高约束，避免一打开就接近全屏。
        var width = Math.Max(320, work.Width / 2);
        var height = (int)Math.Round(width / _aspect);
        var maxHeight = Math.Max(180, work.Height / 2);
        if (height > maxHeight)
        {
            height = maxHeight;
            width = Math.Max(320, (int)Math.Round(height * _aspect));
        }
        var x = work.X + Math.Max(16, work.Width - width - 32);
        var y = work.Y + Math.Max(16, work.Height - height - 32);
        Activate();
        // 激活时 WinUI 可能把新窗口恢复成默认/最大化尺寸，先还原再放在右下角。
        try { _presenter?.Restore(); } catch { }
        var target = new RectInt32(x, y, width, height);
        AppWindow.MoveAndResize(target);
        // 再补一次，避免个别机器在 Activate 的布局回调里覆盖初始尺寸。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_closed && _presenter?.State != OverlappedPresenterState.Maximized)
            {
                AppWindow.MoveAndResize(target);
            }
        });
        _host.Reparent(_hwnd, _videoHost);
        _host.SetVisible(true);
        UpdateEpisodeUi();
        // 首帧布局后再登记一次：此时按钮组已有 ActualWidth，Caption 不会被按钮压住
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            UpdateCaptionRegion();
        });
        _hoverTimer.Start();
    }

    private Button MakeCaptionButton(string glyph, string description, Action action)
    {
        var button = new Button
        {
            Width = 42,
            Height = 38,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 12,
                FontFamily = IconFontFamily(),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 230, 214)),
            },
        };
        ToolTipService.SetToolTip(button, description);
        button.Click += (_, _) => action();
        return button;
    }

    private void ToggleMaximize()
    {
        if (_presenter is null)
        {
            return;
        }
        if (_presenter.State == OverlappedPresenterState.Maximized)
        {
            _presenter.Restore();
        }
        else
        {
            _presenter.Maximize();
        }
    }

    private void CloseFromButton() => CloseFloating();

    private void CompleteReturn()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        _hoverTimer.Stop();
        AppWindow.Changed -= AppWindow_Changed;
        if (!_returned)
        {
            _returned = true;
            _onReturn();
        }
    }

    public void CloseFloating()
    {
        if (_closed)
        {
            return;
        }
        Close();
        CompleteReturn();
    }

    /// <summary>
    /// 静默关闭：不触发返回回调。页面已离开或由 <see cref="FloatingPlayback"/> 统一关停时使用，
    /// 否则回调会把 mpv 宿主重新挂回主窗口，在别的页面上盖出一块黑屏。
    /// </summary>
    public void CloseSilently()
    {
        if (_closed)
        {
            return;
        }
        _returned = true;
        Close();
        CompleteReturn();
    }

    private void UpdateHoverState()
    {
        if (_closed)
        {
            return;
        }
        if (_presenter?.State == OverlappedPresenterState.Minimized)
        {
            SetChrome(false);
            return;
        }
        if (!GetWindowRect(_hwnd, out var rect) || !GetCursorPos(out var cursor))
        {
            return;
        }
        var inside = cursor.X >= rect.Left && cursor.X < rect.Right &&
                     cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        var now = Environment.TickCount64;
        if (cursor.X != _lastCursorX || cursor.Y != _lastCursorY)
        {
            _lastCursorX = cursor.X;
            _lastCursorY = cursor.Y;
            _lastCursorMoveMs = now;
        }
        var idle = now - _lastCursorMoveMs;
        // 鼠标停在控件条/标题栏上、正在拖进度条、或选集面板开着时，不能因为静止就收起控件。
        var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
        var overControls = _controlsVisible &&
            cursor.Y >= rect.Bottom - (int)Math.Round(_controls.ActualHeight * scale) - 4;
        var overTitle = _titleVisible &&
            cursor.Y <= rect.Top + (int)Math.Round(38 * scale) + 4;
        var keepChrome = _seeking || _episodePickerOpen || overControls || overTitle;
        // 鼠标在窗口内且刚动过：显示控件；静止超过阈值：连指针一起藏起来。
        // 选集弹层开着/拖进度条时即使指针移出窗口也保持控件可见。
        SetChrome(_episodePickerOpen || _seeking || (inside && (idle < IdleHideMs || keepChrome)));
        SetCursorHidden(inside && idle >= IdleHideMs && !keepChrome);
    }

    /// <summary>标题栏与底部控件共用一套显隐（与「鼠标移入才出现」的既有手感一致）。</summary>
    private void SetChrome(bool show)
    {
        ShowTitleBar(show);
        ShowControls(show);
    }

    private void ShowControls(bool show)
    {
        if (_controlsVisible == show)
        {
            return;
        }
        _controlsVisible = show;
        if (show)
        {
            // 占一行而不是浮在视频上：mpv 子 HWND 置顶，叠在画面上的控件会被遮住。
            // 高度用 Auto：进度条一行 + 按钮一行，固定值会裁掉第二行按钮。
            _controlsRow.Height = new GridLength(1, GridUnitType.Auto);
            _controls.Visibility = Visibility.Visible;
            var fade = new Storyboard();
            var opacity = new DoubleAnimation
            {
                From = _controls.Opacity,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(140),
            };
            Storyboard.SetTarget(opacity, _controls);
            Storyboard.SetTargetProperty(opacity, "Opacity");
            fade.Children.Add(opacity);
            fade.Begin();
            UpdateProgress();
            _progressTimer.Start();
        }
        else
        {
            _progressTimer.Stop();
            _seeking = false;
            _controls.Visibility = Visibility.Collapsed;
            _controls.Opacity = 0;
            _controlsRow.Height = new GridLength(0);
        }
    }

    /// <summary>按计数语义隐藏指针；只在状态真正变化时调一次，避免计数漂移。</summary>
    private void SetCursorHidden(bool hidden)
    {
        if (_cursorHidden == hidden)
        {
            return;
        }
        _cursorHidden = hidden;
        try
        {
            ShowCursor(!hidden);
        }
        catch
        {
        }
    }

    private async void TogglePlayPause()
    {
        try
        {
            var state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
            await AppServices.Core.CallAsync("player.pause", new JsonObject { ["paused"] = !state.Paused });
            UpdateProgress();
        }
        catch
        {
            // 播放器已销毁时忽略
        }
    }

    private async void CommitSeek()
    {
        _seeking = false;
        try
        {
            var seconds = _seekSlider.Value;
            if (seconds < 0)
            {
                return;
            }
            await AppServices.Core.CallAsync("player.seek", new JsonObject { ["seconds"] = seconds });
            UpdateProgress();
        }
        catch
        {
        }
    }

    /// <summary>快进/快退：按当前进度偏移，夹在 [0, 时长] 内。</summary>
    private async void SeekRelative(double delta)
    {
        if (_closed)
        {
            return;
        }
        try
        {
            var state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
            if (_closed)
            {
                return;
            }
            var duration = state.Duration ?? 0;
            var pos = state.TimePos ?? 0;
            var max = duration > 0 ? Math.Max(0, duration - 0.25) : Math.Max(0, pos + Math.Max(0, delta));
            var target = Math.Clamp(pos + delta, 0, max);
            await AppServices.Core.CallAsync("player.seek", new JsonObject { ["seconds"] = target });
            UpdateProgress();
        }
        catch
        {
            // 播放器已销毁时忽略
        }
    }

    /// <summary>上一集 / 下一集：集数据在详情页，经绑定回调切集（复用同一个 mpv 与 HWND）。</summary>
    private async Task StepEpisodeAsync(int delta)
    {
        if (_closed || _switchingEpisode || _binding is null)
        {
            return;
        }
        FloatingEpisodeState? state;
        try
        {
            state = _binding.EpisodeState();
        }
        catch
        {
            return;
        }
        if (state is null || state.Count <= 0)
        {
            return;
        }
        var target = state.Index + delta;
        if (target < 0 || target >= state.Count)
        {
            App.MainWindow?.ShowStatus(delta < 0 ? "已经是第一集" : "已经是最后一集");
            return;
        }
        await SwitchToEpisodeAsync(target);
    }

    /// <summary>切集期间锁住上一集/下一集/选集按钮并显示「切换中…」，切完自动刷新状态。</summary>
    private async Task SwitchToEpisodeAsync(int index)
    {
        if (_closed || _switchingEpisode || _binding is null)
        {
            return;
        }
        SetEpisodePanelVisible(false);
        _switchingEpisode = true;
        UpdateEpisodeUi();
        try
        {
            await _binding.PlayEpisode(index);
        }
        catch
        {
        }
        finally
        {
            if (!_closed)
            {
                _switchingEpisode = false;
                UpdateEpisodeUi();
            }
        }
    }

    /// <summary>
    /// 选集面板：按当前线路列出全部集数，点选即切集。
    /// 不能再用 Flyout/Popup —— 它和窗口在同一 XAML 树里，会被置顶的 mpv 子 HWND 整块盖住，
    /// 只能作为独立布局行展开，让视频区域自动让位。
    /// </summary>
    private void ToggleEpisodePanel()
    {
        if (_closed || _binding is null)
        {
            return;
        }
        if (_episodePickerOpen)
        {
            SetEpisodePanelVisible(false);
            return;
        }
        FloatingEpisodeState? state;
        try
        {
            state = _binding.EpisodeState();
        }
        catch
        {
            return;
        }
        if (state is null || state.Count <= 0)
        {
            return;
        }
        _episodesGrid.Children.Clear();
        _episodesGrid.RowDefinitions.Clear();
        _episodesHeader.Text = $"选集 · 共 {state.Count} 集（当前第 {state.Index + 1} 集）";
        Button? currentButton = null;
        for (var i = 0; i < state.Count; i++)
        {
            var row = i / 2;
            while (_episodesGrid.RowDefinitions.Count <= row)
            {
                _episodesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            var index = i;
            var isCurrent = index == state.Index;
            var name = i < state.Names.Count && !string.IsNullOrWhiteSpace(state.Names[i])
                ? state.Names[i]
                : $"第 {i + 1} 集";
            var button = new Button
            {
                Content = name,
                Height = 28,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(0),
                FontSize = 11,
                Background = new SolidColorBrush(isCurrent
                    ? Windows.UI.Color.FromArgb(255, 236, 190, 110)
                    : Windows.UI.Color.FromArgb(255, 34, 30, 26)),
                Foreground = new SolidColorBrush(isCurrent
                    ? Windows.UI.Color.FromArgb(255, 20, 16, 12)
                    : Windows.UI.Color.FromArgb(255, 230, 220, 205)),
            };
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) =>
            {
                SetEpisodePanelVisible(false);
                if (index != state.Index)
                {
                    _ = SwitchToEpisodeAsync(index);
                }
            };
            Grid.SetRow(button, row);
            Grid.SetColumn(button, i % 2);
            _episodesGrid.Children.Add(button);
            if (isCurrent)
            {
                currentButton = button;
            }
        }
        // 面板高度按窗口高度收敛，避免小窗时把视频挤没。
        _episodesScroll.MaxHeight = Math.Clamp(AppWindow.Size.Height / 3, 64, 160);
        SetEpisodePanelVisible(true);
        if (currentButton is not null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { currentButton.StartBringIntoView(); } catch { }
            });
        }
    }

    private void SetEpisodePanelVisible(bool show)
    {
        _episodePickerOpen = show;
        _episodesPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _episodesRow.Height = show ? new GridLength(1, GridUnitType.Auto) : new GridLength(0);
    }

    /// <summary>按绑定里的当前集状态刷新「第 x/y 集」标签与上一集/下一集/选集按钮可用性。</summary>
    private void UpdateEpisodeUi()
    {
        FloatingEpisodeState? state = null;
        try
        {
            state = _binding?.EpisodeState();
        }
        catch
        {
        }
        var hasEpisodes = state is not null && state.Count > 0;
        var canStep = hasEpisodes && state!.Count > 1 && !_switchingEpisode;
        _prevButton.IsEnabled = canStep && state!.Index > 0;
        _nextButton.IsEnabled = canStep && state!.Index < state.Count - 1;
        _episodesButton.IsEnabled = canStep;
        _prevButton.Opacity = _prevButton.IsEnabled ? 1 : 0.35;
        _nextButton.Opacity = _nextButton.IsEnabled ? 1 : 0.35;
        _episodesButton.Opacity = _episodesButton.IsEnabled ? 1 : 0.35;
        if (_switchingEpisode && hasEpisodes && state!.Count > 1)
        {
            _episodeText.Text = "切换中…";
            ToolTipService.SetToolTip(_episodesButton, "正在切换集数…");
        }
        else if (hasEpisodes)
        {
            _episodeText.Text = state!.Count > 1 ? $"第 {state.Index + 1}/{state.Count} 集" : "";
            ToolTipService.SetToolTip(_episodesButton,
                $"选择集数（当前第 {state.Index + 1} 集 / 共 {state.Count} 集）");
        }
        else
        {
            _episodeText.Text = "";
            ToolTipService.SetToolTip(_episodesButton, "选择集数");
        }
    }

    /// <summary>拉进度：0.5 秒一次，只在控件可见时跑（隐藏时省掉 IPC）。</summary>
    private async void UpdateProgress()
    {
        try
        {
            var state = await AppServices.Core.CallAsync<PlayerStateDto>("player.state");
            if (_closed)
            {
                return;
            }
            var duration = state.Duration ?? 0;
            var position = state.TimePos ?? 0;
            _playButton.Content = new FontIcon
            {
                Glyph = state.Paused ? "\uE768" : "\uE769",
                FontSize = 14,
                FontFamily = IconFontFamily(),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 230, 214)),
            };
            _curTimeText.Text = FormatTime(position);
            _durTimeText.Text = FormatTime(duration);
            _seekSlider.Maximum = Math.Max(1, duration);
            if (!_seeking)
            {
                _seekSlider.Value = Math.Clamp(position, 0, _seekSlider.Maximum);
            }
            UpdateEpisodeUi();
        }
        catch
        {
        }
    }

    private static string FormatTime(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    private Button MakeControlButton(string glyph, string description, Action action)
    {
        var button = new Button
        {
            Width = 34,
            Height = 28,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 14,
                FontFamily = IconFontFamily(),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 230, 214)),
            },
        };
        ToolTipService.SetToolTip(button, description);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>文字按钮（如 -10s / +10s）：图标字体里没有数字，不能用 FontIcon。</summary>
    private Button MakeTextControlButton(string text, string description, Action action)
    {
        var button = new Button
        {
            Height = 28,
            MinWidth = 38,
            Padding = new Thickness(6, 0, 6, 0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 230, 214)),
            },
        };
        ToolTipService.SetToolTip(button, description);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>统一用主题里的图标字体（Win10 是 Segoe MDL2 Assets），否则图标会显示成方框。</summary>
    private static FontFamily IconFontFamily() =>
        Application.Current.Resources.TryGetValue("IconFont", out var value) && value is FontFamily family
            ? family
            : new FontFamily("Segoe MDL2 Assets");

    private static TextBlock MakeTimeText(string text) => new()
    {
        Text = text,
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 239, 230, 214)),
    };

    private void ShowTitleBar(bool show)
    {
        if (_titleVisible == show)
        {
            return;
        }
        _titleVisible = show;
        UpdateCaptionRegion();
        if (show)
        {
            _titleRow.Height = new GridLength(38);
            _titleBar.Visibility = Visibility.Visible;
            var storyboard = new Storyboard();
            var opacity = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(150),
            };
            Storyboard.SetTarget(opacity, _titleBar);
            Storyboard.SetTargetProperty(opacity, "Opacity");
            storyboard.Children.Add(opacity);
            if (_titleBar.RenderTransform is TranslateTransform translate)
            {
                var slide = new DoubleAnimation
                {
                    From = -38,
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(180),
                };
                Storyboard.SetTarget(slide, translate);
                Storyboard.SetTargetProperty(slide, "Y");
                storyboard.Children.Add(slide);
            }
            storyboard.Begin();
        }
        else
        {
            _titleBar.Visibility = Visibility.Collapsed;
            _titleRow.Height = new GridLength(0);
            if (_titleBar.RenderTransform is TranslateTransform translate)
            {
                translate.Y = -38;
            }
            _titleBar.Opacity = 0;
        }
    }

    /// <summary>
    /// 把顶部标题条登记为系统的 Caption 非客户区。
    ///
    /// <p>这样拖拽完全交给 Windows：按下即跟随、松开即停、双击最大化、拖到屏幕边缘贴边，
    /// 与资源管理器窗口手感一致。以前是 `ReleaseCapture + SendMessage(WM_NCLBUTTONDOWN,
    /// HTCAPTION)` 的老写法，它会和 XAML 的指针捕获互相打架，表现成「按住左键把窗口
    /// 粘在鼠标上直到再点一下」。</p>
    /// </summary>
    private void UpdateCaptionRegion()
    {
        if (_closed)
        {
            return;
        }
        try
        {
            var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            // 标题栏收起时不设拖动区，否则视频画面顶部会变成拖拽区、点不动
            if (!_titleVisible)
            {
                source.SetRegionRects(NonClientRegionKind.Caption, Array.Empty<RectInt32>());
                return;
            }
            var scale = _root.XamlRoot?.RasterizationScale ?? 1.0;
            var width = AppWindow.Size.Width;
            var height = (int)Math.Round(38 * scale);
            // 右侧按钮（最小化/最大化/关闭）要留出来，否则被 Caption 吃掉点不到
            var buttonsWidth = (int)Math.Round((_buttons.ActualWidth + 8) * scale);
            var captionWidth = Math.Max(0, width - buttonsWidth);
            if (captionWidth <= 0 || height <= 0)
            {
                source.SetRegionRects(NonClientRegionKind.Caption, Array.Empty<RectInt32>());
                return;
            }
            source.SetRegionRects(NonClientRegionKind.Caption, new[]
            {
                new RectInt32(0, 0, captionWidth, height),
            });
        }
        catch
        {
            // 区域 API 不可用时只失去原生拖动，不影响播放
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange || _adjusting || _closed)
        {
            return;
        }
        // 尺寸变了，Caption 区域要跟着重算，否则拖动区会错位
        UpdateCaptionRegion();
        if (_presenter?.State == OverlappedPresenterState.Maximized)
        {
            return;
        }
        var size = sender.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }
        var wantedHeight = (int)Math.Round(size.Width / _aspect);
        if (Math.Abs(wantedHeight - size.Height) <= 2)
        {
            return;
        }
        _adjusting = true;
        try
        {
            sender.Resize(new SizeInt32(size.Width, Math.Max(120, wantedHeight)));
        }
        finally
        {
            _adjusting = false;
        }
    }
}
