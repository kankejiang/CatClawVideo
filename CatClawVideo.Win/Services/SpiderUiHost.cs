using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.UI;

namespace CatClawVideo.Win.Services;

/// <summary>
/// JavaBridge 的原生设置界面宿主。
///
/// TVBox / FishConfig 的设置卡片不是普通影片：点击后爬虫调用
/// <c>Spider.action(action)</c>，由 jar 里的 Android 对话框栈（AlertDialog / Dialog /
/// 自定义 View 树）组装界面，JavaBridge 以 <c>ui-dialog</c> / <c>ui-qr</c> /
/// <c>ui-rows</c> 事件上行。这里把这些事件 1:1 渲染成 WinUI ContentDialog，
/// 用户点击再通过 <c>ui-result</c> 回传给 jar 的 listener。
///
/// 这样夸克以外的 UC / 阿里 / 115 / 百度 / 天翼 / 迅雷 / 123 / 光鸭 / B站 /
/// 弹幕 / 海报墙 / 系统设置等 action 全部由原生实现处理，宿主不再写死网盘类型。
/// </summary>
public static class SpiderUiHost
{
    private static bool _initialized;
    private static Microsoft.UI.Dispatching.DispatcherQueue? _dispatcher;
    private static int _seq = -1;
    private static ContentDialog? _dialog;
    private static bool _suppressClose;
    private static bool _answered;
    private static TextBlock? _status;
    private static string _title = "";

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;
        _dispatcher = CatClawVideo.Win.App.MainWindow?.DispatcherQueue;
        TvBoxRuntime.Instance.UiEventReceived += OnUiEvent;
        Log("initialized dispatcher=" + (_dispatcher is not null));
    }

    private static void OnUiEvent(object? sender, JsonElement ev)
    {
        var name = GetString(ev, "ev");
        Log("OnUiEvent " + name + " seq=" + GetInt(ev, "seq", -1));
        var dispatcher = _dispatcher;
        if (dispatcher is null)
        {
            Log("no dispatcher");
            return;
        }
        try
        {
            var clone = ev.Clone();
            var queued = dispatcher.TryEnqueue(async () =>
            {
                Log("ui callback start");
                try
                {
                    await HandleAsync(clone);
                }
                catch (Exception ex)
                {
                    Log("handle failed: " + ex);
                }
                Log("ui callback end");
            });
            Log("queued=" + queued);
        }
        catch (Exception ex)
        {
            // 关键：OnUiEvent 来自 JavaBridge 的读取线程，不能在这里碰 Window.Content/XamlRoot；
            // 只能把 JsonElement 丢进 UI 线程后再取 XamlRoot。
            Log("queue failed: " + ex);
        }
    }

    private static async Task HandleAsync(JsonElement ev)
    {
        if (CatClawVideo.Win.App.MainWindow?.Content?.XamlRoot is null)
        {
            Log("event without xaml root: " + Safe(ev));
            return;
        }
        var name = GetString(ev, "ev");
        Log($"event {name} seq={GetInt(ev, "seq", -1)}");
        switch (name)
        {
            case "ui-dialog":
                if (LooksLikeCloudDriveDialog(ev))
                {
                    // 片源脚本这套「云盘配置」是给手机 App 用的：里面的二维码要 Android
                    // Guard 签名，桌面端点了只会弹一个永远扫不了的框。直接换成我们自己的说明，
                    // 并且把 jar 这边按「取消」结掉，免得它一直等回包。
                    var seq = GetInt(ev, "seq", -1);
                    if (seq >= 0)
                    {
                        _ = TvBoxRuntime.Instance.SendUiResultAsync(seq, -2);
                    }
                    await ShowCloudDriveHintAsync();
                    break;
                }
                await ShowDialogAsync(ev);
                break;
            case "ui-qr":
                await UpdateQrAsync(ev);
                break;
            case "ui-rows":
                UpdateRows(ev);
                break;
            case "ui-dismiss":
                OnDismiss(ev);
                break;
            case "ui-toast":
                ShowToast(GetString(ev, "text"));
                break;
        }
    }

    /// <summary>jar 这套「云盘配置 / 我的夸父 / 我的优汐」对话框在桌面端扫不了码。</summary>
    private static bool LooksLikeCloudDriveDialog(JsonElement ev)
    {
        var raw = Safe(ev);
        return raw.Contains("我的夸父", StringComparison.Ordinal)
               || raw.Contains("我的优汐", StringComparison.Ordinal)
               || raw.Contains("我的嘟嘟", StringComparison.Ordinal)
               || raw.Contains("云盘配置", StringComparison.Ordinal)
               || raw.Contains("清除账号cookie", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task ShowCloudDriveHintAsync()
    {
        var root = new StackPanel { Width = 380, Spacing = 10 };
        root.Children.Add(new TextBlock
        {
            Text = "这是片源脚本自带的「云盘配置」页，里面的二维码要手机 App 的签名环境，桌面端点开只会得到一个扫不了的框。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(new TextBlock
        {
            Text = "夸克网盘：用本机原生扫码（设置 → 网盘 → 扫码登录）。\n优汐（UC）、嘟嘟（百度盘）、阿里：桌面端还没接，请改用「夸父」线路。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        var dialog = new ContentDialog
        {
            XamlRoot = CatClawVideo.Win.App.MainWindow?.Content?.XamlRoot,
            Title = "这个页面在桌面端扫不了码",
            Content = root,
            PrimaryButtonText = "打开夸克扫码",
            CloseButtonText = "知道了",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary &&
            CatClawVideo.Win.App.MainWindow?.Content is FrameworkElement owner)
        {
            await CloudDriveDialog.ShowScanAsync(owner);
        }
    }

    private static async Task ShowDialogAsync(JsonElement ev)
    {
        var seq = GetInt(ev, "seq", -1);
        if (seq < 0)
        {
            return;
        }
        var title = GetString(ev, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "设置项";
        }

        if (_dialog is not null)
        {
            if (_seq == seq)
            {
                _title = title;
                _dialog.Title = title;
                _dialog.Content = BuildContent(ev, seq, title);
                return;
            }
            // jar 通常会先上行旧框的 ui-dismiss；没有时也要让新框顶掉旧框。
            HideCurrent();
        }

        _seq = seq;
        _title = title;
        _answered = false;
        var dialog = new ContentDialog
        {
            XamlRoot = CatClawVideo.Win.App.MainWindow!.Content.XamlRoot,
            Title = title,
            Content = BuildContent(ev, seq, title),
            RequestedTheme = ElementTheme.Light,
            DefaultButton = ContentDialogButton.None,
        };
        ConfigureButtons(dialog, ev, seq);

        dialog.Closed += (_, _) =>
        {
            if (_suppressClose)
            {
                return;
            }
            if (!_answered && _seq == seq)
            {
                _ = TvBoxRuntime.Instance.SendUiResultAsync(seq, -2);
            }
            if (ReferenceEquals(_dialog, dialog))
            {
                _dialog = null;
                _seq = -1;
            }
        };

        _dialog = dialog;
        try
        {
            await ShowWithRetryAsync(dialog);
        }
        catch (Exception ex)
        {
            Log("ShowAsync failed: " + ex);
            if (ReferenceEquals(_dialog, dialog))
            {
                _dialog = null;
                _seq = -1;
            }
        }
    }

    private static async Task ShowWithRetryAsync(ContentDialog dialog)
    {
        // 原生框切换（列表 → 扫码）有时紧挨着 Hide()，ContentDialog 还来不及真正关闭；
        // 给它一个很短的退让窗口再重试，避免“Only one ContentDialog can be open”把扫码框吞掉。
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await dialog.ShowAsync();
                return;
            }
            catch (Exception) when (attempt < 2)
            {
                await Task.Delay(160);
            }
        }
    }

    private static void ConfigureButtons(ContentDialog dialog, JsonElement ev, int seq)
    {
        var positive = GetString(ev, "positive");
        var negative = GetString(ev, "negative");
        var neutral = GetString(ev, "neutral");
        if (positive.Length > 0)
        {
            dialog.PrimaryButtonText = positive;
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = false;
                await AnswerAsync(seq, -1);
            };
        }
        if (negative.Length > 0)
        {
            dialog.SecondaryButtonText = negative;
            dialog.SecondaryButtonClick += async (_, args) =>
            {
                args.Cancel = false;
                await AnswerAsync(seq, -2);
            };
        }
        if (neutral.Length > 0)
        {
            dialog.CloseButtonText = neutral;
            dialog.CloseButtonClick += async (_, args) =>
            {
                args.Cancel = false;
                await AnswerAsync(seq, -3);
            };
        }
        if (positive.Length == 0 && negative.Length == 0 && neutral.Length == 0)
        {
            dialog.CloseButtonText = "关闭";
            dialog.CloseButtonClick += async (_, args) =>
            {
                args.Cancel = false;
                await AnswerAsync(seq, -2);
            };
        }
    }

    private static async Task AnswerAsync(int seq, int which)
    {
        if (_seq != seq)
        {
            return;
        }
        _answered = true;
        try
        {
            await TvBoxRuntime.Instance.SendUiResultAsync(seq, which);
        }
        catch (Exception ex)
        {
            Log("SendUiResult failed: " + ex);
        }
    }

    private static async Task UpdateQrAsync(JsonElement ev)
    {
        var seq = GetInt(ev, "seq", -1);
        if (seq < 0)
        {
            return;
        }
        if (_dialog is null || _seq != seq)
        {
            await ShowDialogAsync(ev);
            return;
        }
        var title = GetString(ev, "title");
        if (title.Length == 0)
        {
            title = _title;
        }
        _title = title;
        _dialog.Title = title;
        _dialog.Content = BuildContent(ev, seq, title);
    }

    private static void UpdateRows(JsonElement ev)
    {
        var seq = GetInt(ev, "seq", -1);
        if (_dialog is null || _seq < 0 || (_seq != seq && seq > 0))
        {
            // ui-rows 是某个已有框的补发；没有框（或不是当前框）时不要凭空造框。
            return;
        }
        _dialog.Content = BuildContent(ev, seq, _title);
    }

    private static void OnDismiss(JsonElement ev)
    {
        var seq = GetInt(ev, "seq", -1);
        if (_dialog is null || _seq != seq)
        {
            return;
        }
        HideCurrent();
    }

    private static void HideCurrent()
    {
        var dialog = _dialog;
        if (dialog is null)
        {
            return;
        }
        _dialog = null;
        _seq = -1;
        _suppressClose = true;
        try
        {
            dialog.Hide();
        }
        catch
        {
        }
        finally
        {
            _suppressClose = false;
        }
    }

    private static void ShowToast(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        if (_status is not null)
        {
            _status.Text = text;
            _status.Visibility = Visibility.Visible;
            return;
        }
        CatClawVideo.Win.App.MainWindow?.ShowStatus(text);
    }

    private static ScrollViewer BuildContent(JsonElement spec, int seq, string title)
    {
        var body = new StackPanel
        {
            Spacing = 12,
            MinWidth = 520,
            MaxWidth = 680,
        };

        var qr = BuildQr(spec, seq);
        var hasTopQr = qr is not null;
        if (qr is not null)
        {
            body.Children.Add(qr);
        }

        var hasTree = spec.TryGetProperty("tree", out var tree) && tree.ValueKind == JsonValueKind.Object;
        if (hasTree)
        {
            body.Children.Add(BuildNode(tree, seq, hasTopQr));
        }
        else if (spec.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
        {
            body.Children.Add(BuildRows(rows, seq));
        }
        else if (spec.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            body.Children.Add(BuildItems(items, seq));
        }
        else
        {
            var message = GetString(spec, "message");
            if (message.Length > 0)
            {
                body.Children.Add(new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 51, 51, 51)),
                });
            }
        }

        _status = new TextBlock
        {
            Text = "",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 130, 130, 130)),
            Visibility = Visibility.Collapsed,
        };
        body.Children.Add(_status);

        return new ScrollViewer
        {
            Content = body,
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    private static FrameworkElement? BuildQr(JsonElement spec, int seq)
    {
        if (spec.TryGetProperty("qr", out var qr) && qr.ValueKind == JsonValueKind.Object)
        {
            var png = GetString(qr, "png");
            if (png.Length > 0)
            {
                var image = ImageFromBase64(png, seq);
                if (image is not null)
                {
                    return QrPanel(image);
                }
            }
        }

        var qrText = GetString(spec, "qrText");
        if (qrText.Length > 0)
        {
            var image = ImageFromQrText(qrText, seq);
            if (image is not null)
            {
                return QrPanel(image);
            }
        }
        return null;
    }

    private static FrameworkElement QrPanel(Image image)
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        panel.Children.Add(image);
        panel.Children.Add(new TextBlock
        {
            Text = "请使用手机 App 扫码（由片源原生设置提供）",
            FontSize = 12,
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 130, 130, 130)),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        return panel;
    }

    private static Image? ImageFromBase64(string base64, int seq)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            var path = Path.Combine(Path.GetTempPath(), $"catclaw-native-qr-{seq}-{Environment.TickCount}.png");
            File.WriteAllBytes(path, bytes);
            var bitmap = new BitmapImage(new Uri(path, UriKind.Absolute));
            return new Image
            {
                Source = bitmap,
                Width = 280,
                Height = 280,
                Stretch = Stretch.Uniform,
            };
        }
        catch (Exception ex)
        {
            Log("qr base64 failed: " + ex.Message);
            return null;
        }
    }

    private static Image? ImageFromQrText(string text, int seq)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(10);
            var path = Path.Combine(Path.GetTempPath(), $"catclaw-native-qr-{seq}-{Environment.TickCount}.png");
            File.WriteAllBytes(path, png);
            var bitmap = new BitmapImage(new Uri(path, UriKind.Absolute));
            return new Image
            {
                Source = bitmap,
                Width = 280,
                Height = 280,
                Stretch = Stretch.Uniform,
            };
        }
        catch (Exception ex)
        {
            Log("qr text failed: " + ex.Message);
            return null;
        }
    }

    private static FrameworkElement BuildNode(JsonElement node, int seq, bool suppressTreeImages = false)
    {
        var text = GetString(node, "t");
        var children = node.TryGetProperty("c", out var c) && c.ValueKind == JsonValueKind.Array
            ? c
            : default;

        FrameworkElement visual;
        var kind = GetString(node, "k");
        if (kind == "ScrollView")
        {
            var inner = new StackPanel { Spacing = 8 };
            if (children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    inner.Children.Add(BuildNode(child, seq, suppressTreeImages));
                }
            }
            visual = new ScrollViewer
            {
                Content = inner,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }
        else if (kind == "ImageView" && node.TryGetProperty("img", out var img))
        {
            if (suppressTreeImages)
            {
                // 原生事件同时给顶层 qr 和树里的 ImageView（同一张码）；顶层已经画过，
                // 这里不要再叠一张 160px 的小码。
                visual = new Border { Visibility = Visibility.Collapsed };
            }
            else
            {
                var png = GetString(img, "png");
                var image = ImageFromBase64(png, seq);
                visual = image is not null ? image : new Border();
            }
        }
        else if (children.ValueKind == JsonValueKind.Array && children.GetArrayLength() > 0)
        {
            visual = BuildContainer(node, children, seq, suppressTreeImages);
        }
        else if (text.Length > 0)
        {
            visual = BuildText(node, text);
        }
        else
        {
            visual = new StackPanel();
        }

        visual = ApplyBox(node, visual);

        if (node.TryGetProperty("i", out var iNode) && iNode.TryGetInt32(out var idx) && idx >= 0)
        {
            var button = new Button
            {
                Content = visual,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            button.Click += async (_, _) =>
            {
                if (_seq == seq)
                {
                    await AnswerAsync(seq, idx);
                }
            };
            return button;
        }

        return visual;
    }

    private static FrameworkElement BuildContainer(JsonElement node, JsonElement children, int seq, bool suppressTreeImages)
    {
        var orientation = GetInt(node, "o", 1);
        var horizontal = orientation == 0;
        var hasWeight = false;
        foreach (var child in children.EnumerateArray())
        {
            if (GetDouble(child, "wt", 0) > 0)
            {
                hasWeight = true;
                break;
            }
        }

        if (horizontal && hasWeight)
        {
            var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            var index = 0;
            foreach (var child in children.EnumerateArray())
            {
                var weight = GetDouble(child, "wt", 0);
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = weight > 0 ? new GridLength(weight, GridUnitType.Star) : GridLength.Auto,
                });
                var element = BuildNode(child, seq, suppressTreeImages);
                Grid.SetColumn(element, index++);
                grid.Children.Add(element);
            }
            return grid;
        }

        var panel = new StackPanel
        {
            Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
            Spacing = horizontal ? 6 : 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        foreach (var child in children.EnumerateArray())
        {
            panel.Children.Add(BuildNode(child, seq, suppressTreeImages));
        }
        return panel;
    }

    private static FrameworkElement BuildText(JsonElement node, string text)
    {
        var size = GetDouble(node, "ts", 14);
        var color = GetInt(node, "tc", -13421773);
        return new TextBlock
        {
            Text = text,
            FontSize = Math.Max(11, Math.Min(26, size * 1.15)),
            Foreground = new SolidColorBrush(FromArgb(color)),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = false,
        };
    }

    private static FrameworkElement ApplyBox(JsonElement node, FrameworkElement child)
    {
        var kind = GetString(node, "k");
        var width = GetDouble(node, "w", 0);
        var height = GetDouble(node, "h", 0);
        var hasBg = node.TryGetProperty("bg", out var bg) && bg.ValueKind == JsonValueKind.Object;
        var radius = hasBg ? GetDouble(bg, "r", 0) : 0;
        var color = hasBg ? GetInt(bg, "c", 0) : 0;

        if (kind == "View")
        {
            return new Border
            {
                Width = width > 0 ? width : double.NaN,
                Height = height > 0 ? height : double.NaN,
                Background = hasBg ? new SolidColorBrush(FromArgb(color)) : new SolidColorBrush(Colors.Transparent),
                CornerRadius = new CornerRadius(radius),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var border = new Border
        {
            Child = child,
            Background = hasBg ? new SolidColorBrush(FromArgb(color)) : new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(radius),
        };
        if (node.TryGetProperty("p", out var p) && p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 4)
        {
            var pad = p.EnumerateArray().ToArray();
            border.Padding = new Thickness(
                pad[0].GetDouble(), pad[1].GetDouble(), pad[2].GetDouble(), pad[3].GetDouble());
        }
        if (width > 0)
        {
            border.Width = width;
        }
        if (height > 0)
        {
            border.Height = height;
        }
        if (GetInt(node, "wm", 0) == 1)
        {
            border.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        if (GetInt(node, "gone", 0) == 1)
        {
            border.Visibility = Visibility.Collapsed;
        }
        return border;
    }

    private static FrameworkElement BuildRows(JsonElement rows, int seq)
    {
        var panel = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var row in rows.EnumerateArray())
        {
            var rowPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            foreach (var cell in row.EnumerateArray())
            {
                var text = GetString(cell, "t");
                var idx = GetInt(cell, "i", -1);
                var button = new Button
                {
                    Content = new TextBlock
                    {
                        Text = text,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 13,
                    },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    MinHeight = 36,
                };
                if (idx >= 0)
                {
                    button.Click += async (_, _) =>
                    {
                        if (_seq == seq)
                        {
                            await AnswerAsync(seq, idx);
                        }
                    };
                }
                rowPanel.Children.Add(button);
            }
            panel.Children.Add(rowPanel);
        }
        return panel;
    }

    private static FrameworkElement BuildItems(JsonElement items, int seq)
    {
        var panel = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.ToString();
            var idx = index++;
            var button = new Button
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 36,
            };
            button.Click += async (_, _) =>
            {
                if (_seq == seq)
                {
                    _answered = true;
                    await TvBoxRuntime.Instance.SendUiResultAsync(seq, idx);
                    HideCurrent();
                }
            };
            panel.Children.Add(button);
        }
        return panel;
    }

    private static Color FromArgb(int value)
    {
        var u = unchecked((uint)value);
        return ColorHelper.FromArgb(
            (byte)((u >> 24) & 0xFF),
            (byte)((u >> 16) & 0xFF),
            (byte)((u >> 8) & 0xFF),
            (byte)(u & 0xFF));
    }

    private static string GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int GetInt(JsonElement obj, string name, int fallback)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.TryGetInt32(out var number)
            ? number
            : fallback;

    private static double GetDouble(JsonElement obj, string name, double fallback)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.TryGetDouble(out var number)
            ? number
            : fallback;

    private static string Safe(JsonElement ev)
    {
        try { return ev.ToString().Length > 400 ? ev.ToString()[..400] : ev.ToString(); }
        catch { return ""; }
    }

    private static void Log(string text)
    {
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var path = Path.Combine(root, "CatClawVideo", "ui-host.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
