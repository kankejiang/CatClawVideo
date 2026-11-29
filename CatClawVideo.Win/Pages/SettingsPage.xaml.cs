using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;

namespace CatClawVideo.Win.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly string[] LineOptions =
    {
        "自动 · 跟随订阅源线路",
    };

    private static readonly string[] SubtitleOptions =
    {
        "标准 · 22 px",
        "较大 · 28 px",
        "较小 · 18 px",
    };

    private int _lineIndex;
    private int _subtitleIndex;
    private string _theme = "theater";

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
    }

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _theme = ThemeService.Current;
        ThemeService.Apply(_theme);
        UpdateThemeButtons();
        SavedLabel.Text = "";
        CacheSizeText.Text = "0 B";
        RefreshQuarkStatus();
    }

    private void RefreshQuarkStatus()
    {
        var account = QuarkLoginService.Load();
        QuarkStatusText.Text = account is null
            ? "登录与网盘由片源的原生设置管理"
            : $"桌面缓存 · {account.DisplayName} · {account.SavedAt:MM-dd HH:mm}";
    }

    private async void QuarkLogin_Click(object sender, RoutedEventArgs e)
    {
        // 不再由桌面自绘二维码：直接调用 FishConfig 的原生 action，
        // 由 SpiderUiHost 渲染 jar 自带的扫码/登录对话框。
        await CloudDriveActions.HandleAsync(this, "quark_scan", "FishConfig");
        SavedLabel.Text = "已打开片源原生设置";
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string theme)
        {
            return;
        }
        _theme = theme;
        ThemeService.Apply(theme);
        UpdateThemeButtons();
        SavedLabel.Text = "主题已应用";
    }

    private void UpdateThemeButtons()
    {
        ApplyThemeButton(ThemeTheater, ThemeTheaterText, _theme == "theater");
        ApplyThemeButton(ThemeBlack, ThemeBlackText, _theme == "black");
        ApplyThemeButton(ThemeWarm, ThemeWarmText, _theme == "warm");
    }

    private void ApplyThemeButton(Button button, TextBlock text, bool active)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var accentSoft = (Brush)Application.Current.Resources["AccentSoftBrush"];
        var line = (Brush)Application.Current.Resources["LineBrush"];
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.BorderBrush = active ? accent : line;
        button.Background = active ? accentSoft : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        text.Foreground = active ? paper : muted;
    }

    private void CycleLine_Click(object sender, RoutedEventArgs e)
    {
        _lineIndex = (_lineIndex + 1) % LineOptions.Length;
        LineSelectText.Text = LineOptions[_lineIndex];
    }

    private void CycleSubtitle_Click(object sender, RoutedEventArgs e)
    {
        _subtitleIndex = (_subtitleIndex + 1) % SubtitleOptions.Length;
        SubtitleText.Text = SubtitleOptions[_subtitleIndex];
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ThemeService.Apply(_theme);
        SavedLabel.Text = $"已保存 · {DateTime.Now:HH:mm}";
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _theme = "theater";
        ThemeService.Apply(_theme);
        UpdateThemeButtons();
        HardwareToggle.IsOn = true;
        MemoryToggle.IsOn = true;
        StartupCheckToggle.IsOn = true;
        _lineIndex = 0;
        _subtitleIndex = 0;
        LineSelectText.Text = LineOptions[0];
        SubtitleText.Text = SubtitleOptions[0];
        SavedLabel.Text = "已恢复默认";
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo");
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch
        {
            SavedLabel.Text = "目录打开失败";
        }
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        CacheSizeText.Text = "0 B";
        SavedLabel.Text = "索引缓存已清理（演示）";
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        SavedLabel.Text = "已是最新版本（演示）";
    }
}
