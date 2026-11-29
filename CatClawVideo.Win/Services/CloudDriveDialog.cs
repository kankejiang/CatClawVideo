using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 设置中心的网盘扫码对话框。二维码直接来自夸克网页登录协议，
/// 不经过 Android Guard，因此桌面 WinUI 可以独立完成扫码。
/// </summary>
internal static class CloudDriveDialog
{
    public static async Task<bool> ShowScanAsync(FrameworkElement owner)
    {
        var root = new StackPanel
        {
            Width = 380,
            Spacing = 12,
        };
        var title = new TextBlock
        {
            Text = "使用夸克 App 扫码",
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("PaperBrush"),
        };
        var hint = new TextBlock
        {
            Text = "打开夸克 App → 右上角扫一扫；登录态只保存在本机。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("MutedBrush"),
        };
        var qr = new Image
        {
            Width = 260,
            Height = 260,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var ring = new ProgressRing
        {
            IsActive = true,
            Width = 22,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var status = new TextBlock
        {
            Text = "正在向夸克请求二维码…",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        root.Children.Add(title);
        root.Children.Add(hint);
        root.Children.Add(qr);
        root.Children.Add(ring);
        root.Children.Add(status);

        var dialog = new ContentDialog
        {
            Title = "夸克网盘登录",
            Content = root,
            PrimaryButtonText = "关闭",
            SecondaryButtonText = "刷新二维码",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = owner.XamlRoot,
            Background = Brush("SurfaceBrush"),
            Foreground = Brush("PaperBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };

        var cts = new CancellationTokenSource();
        var success = false;
        QuarkLoginSession? session = null;

        async Task LoadQrAsync()
        {
            try
            {
                status.Text = "正在向夸克请求二维码…";
                ring.IsActive = true;
                session = QuarkLoginService.Start();
                var bytes = QuarkLoginService.CreateQrPng(session.QrUrl, 9);
                qr.Source = await ToBitmapAsync(bytes);
                status.Text = "等待扫码…";
            }
            catch (Exception ex)
            {
                status.Text = "二维码生成失败：" + Short(ex.Message);
                ring.IsActive = false;
            }
        }

        async void PollAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested && !success && session is not null)
                {
                    await Task.Delay(2000, cts.Token);
                    var result = await QuarkLoginService.PollAsync(session, cts.Token);
                    if (result.State == QuarkPollState.Expired)
                    {
                        status.Text = "二维码已过期，正在刷新…";
                        await LoadQrAsync();
                        continue;
                    }
                    if (result.State != QuarkPollState.Scanned || string.IsNullOrWhiteSpace(result.ServiceTicket))
                    {
                        continue;
                    }

                    status.Text = "已扫码，正在确认登录…";
                    ring.IsActive = true;
                    var account = await QuarkLoginService.CompleteAsync(result.ServiceTicket, cts.Token);
                    success = true;
                    ring.IsActive = false;
                    status.Text = string.IsNullOrWhiteSpace(account.DisplayName)
                        ? "登录成功，播放线路会在刷新后使用夸克账号。"
                        : $"登录成功：{account.DisplayName}";
                    await Task.Delay(900, cts.Token);
                    dialog.Hide();
                    return;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ring.IsActive = false;
                status.Text = "登录失败：" + Short(ex.Message);
            }
        }

        dialog.Opened += async (_, _) =>
        {
            await LoadQrAsync();
            PollAsync();
        };
        dialog.SecondaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await LoadQrAsync();
        };
        dialog.Closed += (_, _) => cts.Cancel();
        await dialog.ShowAsync();
        cts.Cancel();
        return success;
    }

    public static async Task ShowStatusAsync(FrameworkElement owner)
    {
        var account = QuarkLoginService.Load();
        var status = account is null
            ? "未登录"
            : $"已登录 · {account.DisplayName}";
        var detail = account is null
            ? "尚未登录夸克网盘。点「扫码登录」后，用夸克 App 扫一扫即可。"
            : $"登录时间：{account.SavedAt:yyyy-MM-dd HH:mm}\n扫码登录后，玩偶详情的夸克线路会优先使用这个账号。";
        var dialog = new ContentDialog
        {
            Title = "夸克网盘 · 当前状态",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = status,
                        FontSize = 18,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = Brush("PaperBrush"),
                    },
                    new TextBlock
                    {
                        Text = detail,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Brush("MutedBrush"),
                    },
                },
            },
            PrimaryButtonText = "关闭",
            XamlRoot = owner.XamlRoot,
            Background = Brush("SurfaceBrush"),
            Foreground = Brush("PaperBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };
        await dialog.ShowAsync();
    }

    public static async Task<bool> ShowClearAsync(FrameworkElement owner)
    {
        var dialog = new ContentDialog
        {
            Title = "清除夸克账号",
            Content = new TextBlock
            {
                Text = "只会删除本机保存的扫码登录态，不会动夸克网盘里的文件。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("MutedBrush"),
            },
            PrimaryButtonText = "清除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = owner.XamlRoot,
            Background = Brush("SurfaceBrush"),
            Foreground = Brush("PaperBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return false;
        }
        QuarkLoginService.Clear();
        return true;
    }

    public static async Task ShowInfoAsync(FrameworkElement owner, string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("MutedBrush"),
            },
            PrimaryButtonText = "关闭",
            XamlRoot = owner.XamlRoot,
            Background = Brush("SurfaceBrush"),
            Foreground = Brush("PaperBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };
        await dialog.ShowAsync();
    }

    private static async Task<ImageSource> ToBitmapAsync(byte[] png)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    private static Brush Brush(string key)
        => Application.Current.Resources[key] as Brush ?? new SolidColorBrush(Colors.Transparent);

    private static string Short(string message)
        => message.Length <= 120 ? message : message[..120] + "…";
}
