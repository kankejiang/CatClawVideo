using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;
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
    private const uint WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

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
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverTimer;
    private readonly OverlappedPresenter? _presenter;
    private readonly IntPtr _hwnd;
    private double _aspect;
    private bool _titleVisible;
    private bool _closed;
    private bool _returned;
    private bool _adjusting;

    public FloatingPlayerWindow(
        MpvHost host,
        IntPtr ownerWindow,
        double videoAspect,
        string title,
        Action onReturn)
    {
        _host = host;
        _onReturn = onReturn;
        _aspect = videoAspect > 0.1 && videoAspect < 10 ? videoAspect : 16.0 / 9.0;
        _hwnd = WindowNative.GetWindowHandle(this);
        Title = title;
        ExtendsContentIntoTitleBar = true;

        _root = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0)) };
        _root.RowDefinitions.Add(_titleRow = new RowDefinition { Height = new GridLength(0) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _videoHost = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0)),
        };
        Grid.SetRow(_videoHost, 1);
        _root.Children.Add(_videoHost);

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
        dragArea.PointerPressed += (_, _) =>
        {
            ReleaseCapture();
            SendMessage(_hwnd, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
        };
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

    private void UpdateHoverState()
    {
        if (_closed)
        {
            return;
        }
        if (_presenter?.State == OverlappedPresenterState.Minimized)
        {
            ShowTitleBar(false);
            return;
        }
        if (!GetWindowRect(_hwnd, out var rect) || !GetCursorPos(out var cursor))
        {
            return;
        }
        var inside = cursor.X >= rect.Left && cursor.X < rect.Right &&
                     cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        ShowTitleBar(inside);
    }

    private void ShowTitleBar(bool show)
    {
        if (_titleVisible == show)
        {
            return;
        }
        _titleVisible = show;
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

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange || _adjusting || _closed)
        {
            return;
        }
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
