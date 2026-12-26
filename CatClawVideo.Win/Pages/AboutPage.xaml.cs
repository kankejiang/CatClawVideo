using System.Diagnostics;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 关于页 —— 按猫爪音乐 AboutScreen 的版式与交互移植到 WinUI：
/// 纯排版主体、分组信息卡、更新状态行、打赏弹层（微信 / 支付宝收款码与保存）。
/// </summary>
public sealed partial class AboutPage : Page
{
    private enum RewardKind { WeChat, Alipay }

    private RewardKind? _selectedReward;
    private bool _savingReward;
    private bool _updateChecking;
    private bool _updateAvailable;
    private string? _latestReleaseUrl;

    public AboutPage()
    {
        InitializeComponent();
        var version = "v" + AboutUpdateService.CurrentVersion;
        VersionSubtitle.Text = version;
        VersionRowValue.Text = version;
        RuntimeValue.Text = AboutUpdateService.RuntimeLabel();
        PackageValue.Text = "CatClawVideo.exe";
        CopyrightText.Text = AboutUpdateService.Copyright();
    }

    private static Brush ResourceBrush(string key) => (Brush)Application.Current.Resources[key];

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(SettingsPage));
    }

    private static async Task OpenUrlAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try { await Windows.System.Launcher.LaunchUriAsync(uri); }
        catch (Exception ex) { Debug.WriteLine($"Open about url failed: {ex.Message}"); }
    }

    private async void License_Click(object sender, RoutedEventArgs e) =>
        await OpenUrlAsync(AboutUpdateService.LicenseUrl);

    private async void Group_Click(object sender, RoutedEventArgs e) =>
        await OpenUrlAsync(AboutUpdateService.GroupUrl);

    private async void QqChannel_Click(object sender, RoutedEventArgs e) =>
        await OpenUrlAsync(AboutUpdateService.QqChannelUrl);

    private async void GitHub_Click(object sender, RoutedEventArgs e) =>
        await OpenUrlAsync(AboutUpdateService.RepoUrl);

    private async void Licenses_Click(object sender, RoutedEventArgs e)
    {
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = "本应用使用以下主要开源组件，感谢它们的作者。",
            FontSize = 12,
            Foreground = ResourceBrush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        foreach (var component in ThirdPartyNotices.Components)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x1A, 0xEF, 0xE6, 0xD6)),
                BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x28, 0xEF, 0xE6, 0xD6)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 10, 12, 10),
            };
            var stack = new StackPanel { Spacing = 3 };
            var header = new Grid();
            header.Children.Add(new TextBlock
            {
                Text = component.Name,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ResourceBrush("PaperBrush"),
            });
            header.Children.Add(new TextBlock
            {
                Text = component.License,
                FontSize = 11,
                Foreground = ResourceBrush("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
            });
            stack.Children.Add(header);
            stack.Children.Add(new TextBlock
            {
                Text = $"{component.Version} · {component.Usage}",
                FontSize = 11,
                Foreground = ResourceBrush("MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
            });
            stack.Children.Add(new TextBlock
            {
                Text = component.Url,
                FontSize = 10,
                Foreground = ResourceBrush("AccentBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            card.Child = stack;
            content.Children.Add(card);
        }
        content.Children.Add(new TextBlock
        {
            Text = ThirdPartyNotices.ModificationNote + "\n" + ThirdPartyNotices.NoticeLocation,
            FontSize = 11,
            Foreground = ResourceBrush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        var dialog = new ContentDialog
        {
            Title = "开源许可",
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        try { await dialog.ShowAsync(); }
        catch (Exception ex) { Debug.WriteLine($"Show licenses failed: {ex.Message}"); }
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_updateChecking) return;
        if (_updateAvailable)
        {
            await OpenUrlAsync(_latestReleaseUrl ?? AboutUpdateService.ReleasesPageUrl);
            return;
        }
        _updateChecking = true;
        UpdateStatusText.FontSize = 12;
        UpdateStatusText.Foreground = ResourceBrush("MutedBrush");
        UpdateStatusText.Text = "正在检查更新…";
        try
        {
            var result = await AboutUpdateService.CheckAsync();
            switch (result.Status)
            {
                case AboutUpdateStatus.Available:
                    _updateAvailable = true;
                    _latestReleaseUrl = result.ReleaseUrl;
                    UpdateStatusText.Text = $"发现新版本 v{result.LatestVersion}";
                    UpdateStatusText.Foreground = ResourceBrush("AccentBrush");
                    break;
                case AboutUpdateStatus.UpToDate:
                    _updateAvailable = false;
                    _latestReleaseUrl = null;
                    UpdateStatusText.Text = $"已是最新版本 v{result.CurrentVersion}";
                    break;
                default:
                    _updateAvailable = false;
                    _latestReleaseUrl = null;
                    UpdateStatusText.Text = "暂时连不上更新服务器";
                    break;
            }
        }
        finally
        {
            _updateChecking = false;
        }
    }

    private void Reward_Click(object sender, RoutedEventArgs e)
    {
        RewardOverlay.Visibility = Visibility.Visible;
    }

    private void CloseReward_Click(object sender, RoutedEventArgs e)
    {
        if (_savingReward) return;
        RewardOverlay.Visibility = Visibility.Collapsed;
    }

    private void SelectWeChat_Click(object sender, RoutedEventArgs e) => SelectReward(RewardKind.WeChat);

    private void SelectAlipay_Click(object sender, RoutedEventArgs e) => SelectReward(RewardKind.Alipay);

    private void SelectReward(RewardKind kind)
    {
        if (_savingReward) return;
        _selectedReward = kind;
        var wechat = kind == RewardKind.WeChat;
        QrPanel.Visibility = Visibility.Visible;
        var fileName = wechat ? "reward_wechat.png" : "reward_alipay.jpg";
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
        if (File.Exists(path))
        {
            QrImage.Source = new BitmapImage(new Uri(path, UriKind.Absolute));
        }
        AutomationProperties.SetName(QrImage, wechat ? "微信打赏收款码" : "支付宝打赏收款码");
        SaveStatusText.Text = "";
        SaveQrLabel.Text = "保存";
        ApplyProviderVisual(WeChatProviderButton, wechat);
        ApplyProviderVisual(AlipayProviderButton, !wechat);
    }

    private static void ApplyProviderVisual(Button button, bool selected)
    {
        button.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(
            selected ? (byte)0x2E : (byte)0x0F, 0xEF, 0xE6, 0xD6));
        button.BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(
            selected ? (byte)0x73 : (byte)0x24, 0xEF, 0xE6, 0xD6));
    }

    private async void SaveReward_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedReward is not RewardKind kind || _savingReward) return;
        _savingReward = true;
        SaveQrLabel.Text = "保存中…";
        SaveStatusText.Text = "";
        try
        {
            var wechat = kind == RewardKind.WeChat;
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = $"CatClaw_Reward_{(wechat ? "WeChat" : "Alipay")}_{DateTime.Now:yyyyMMdd_HHmmss}",
            };
            picker.FileTypeChoices.Add(wechat ? "PNG 图片" : "JPEG 图片", new List<string> { wechat ? ".png" : ".jpg" });
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!));
            var file = await picker.PickSaveFileAsync();
            if (file is not null)
            {
                var sourcePath = Path.Combine(AppContext.BaseDirectory, "Assets", wechat ? "reward_wechat.png" : "reward_alipay.jpg");
                using var source = File.OpenRead(sourcePath);
                using var target = await file.OpenStreamForWriteAsync();
                target.SetLength(0);
                await source.CopyToAsync(target);
                await target.FlushAsync();
                SaveStatusText.Text = "收款码已保存到图片";
                SaveStatusText.Foreground = ResourceBrush("AccentBrush");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Save reward QR failed: {ex.Message}");
            SaveStatusText.Text = "保存失败，请重试";
            SaveStatusText.Foreground = ResourceBrush("BadBrush");
        }
        finally
        {
            _savingReward = false;
            SaveQrLabel.Text = "保存";
        }
    }
}
