using CatClawVideo.Win.Pages;
using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;

namespace CatClawVideo.Win;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, (Button Button, FontIcon Icon, TextBlock Text)> _railItems;
    private string _lastRailPage = "home";

    public Frame RootFrame => ContentFrame;

    public void SetStatus(string text)
    {
        StatusText.Text = text;
    }

    public void SetPlayerFullScreen(bool fullScreen)
    {
        ExtendsContentIntoTitleBar = !fullScreen;
        TitleBarRow.Height = new GridLength(fullScreen ? 0 : 38);
        AppTitleBar.Visibility = fullScreen ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// 首次启动向导模式：隐藏左侧导航栏和标题栏，让引导页占满整个窗口。
    /// 向导结束后必须调用一次 <c>SetOnboardingMode(false)</c> 恢复。
    /// </summary>
    public void SetOnboardingMode(bool on)
    {
        RailColumn.Width = new GridLength(on ? 0 : 88);
        Rail.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        AppTitleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        TitleBarRow.Height = new GridLength(on ? 0 : 38);
        ExtendsContentIntoTitleBar = !on;
    }

    /// <summary>向导完成：恢复导航栏、标记首次运行结束，然后进首页。</summary>
    public void FinishOnboarding()
    {
        SetOnboardingMode(false);
        AppPrefs.Current.FirstRunDone = true;
        AppPrefs.Save();
        _lastRailPage = "home";
        NavigateRoot("home");
    }

    public MainWindow()
    {
        InitializeComponent();
        RailVersionText.Text = "V " + ConfigBackupService.AppVersion;
        _railItems = new()
        {
            ["home"] = (RailHome, RailHomeIcon, RailHomeText),
            ["search"] = (RailSearch, RailSearchIcon, RailSearchText),
            ["sources"] = (RailSources, RailSourcesIcon, RailSourcesText),
            ["live"] = (RailLive, RailLiveIcon, RailLiveText),
            ["library"] = (RailLibrary, RailLibraryIcon, RailLibraryText),
            ["settings"] = (RailSettings, RailSettingsIcon, RailSettingsText),
        };

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        ConfigureTitleBar();
        TryResizeWindow();

        // 主题与启动页都来自 prefs.json（设置页写；这里只读）。
        var prefs = AppPrefs.Current;
        var savedTheme = string.IsNullOrWhiteSpace(prefs.Theme) ? ThemeService.LoadSaved() : prefs.Theme;
        ThemeService.Apply(savedTheme);

        // 首次启动（没走过向导、且一条导入订阅都没有）直接进引导页，
        // 而不是让用户面对一个空片库自己猜下一步。
        var needsOnboarding = !prefs.FirstRunDone
                              && TvBoxConfigService.LoadImports().Count == 0;
        if (needsOnboarding)
        {
            SetOnboardingMode(true);
            ContentFrame.Navigate(typeof(OnboardingPage));
            ContentFrame.BackStack.Clear();
            return;
        }

        var startPage = prefs.StartPage is "search" or "sources" or "settings" or "live" or "library"
            ? prefs.StartPage
            : "home";
        _lastRailPage = startPage;
        SetRailActive(startPage);
        NavigateRoot(startPage);

        if (prefs.CheckSourceOnStartup)
        {
            _ = ValidateSourceOnStartupAsync();
        }
    }

    /// <summary>
    /// 启动自检：只校验「订阅快照是否还在、能不能解析出站点」，不打网络、不拉 ART。
    /// 真正的内容加载仍然由首页自己做 —— 启动时多拉一次站点会让冷启动多等 20 秒。
    /// </summary>
    private async Task ValidateSourceOnStartupAsync()
    {
        try
        {
            var path = TvBoxConfigService.CurrentImportPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                ShowStatus("还没有片源");
                return;
            }
            var doc = await TvBoxConfigService.LoadAsync();
            ShowStatus(doc.Sites.Count > 0
                ? $"片源就绪 · {doc.Sites.Count} 个站点"
                : "订阅里没有可用站点");
        }
        catch (Exception ex)
        {
            ShowStatus("片源自检失败：" + Shorten(ex.Message, 40));
        }
    }

    private static string Shorten(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "…";

    private void ConfigureTitleBar()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = ColorHelper.FromArgb(0, 0, 0, 0);
        titleBar.ButtonInactiveBackgroundColor = ColorHelper.FromArgb(0, 0, 0, 0);
        titleBar.ButtonForegroundColor = ColorHelper.FromArgb(255, 163, 152, 138);
        titleBar.ButtonInactiveForegroundColor = ColorHelper.FromArgb(255, 117, 108, 97);
        titleBar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(255, 26, 22, 18);
        titleBar.ButtonHoverForegroundColor = ColorHelper.FromArgb(255, 239, 230, 214);
        titleBar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(255, 34, 28, 22);
        titleBar.ButtonPressedForegroundColor = ColorHelper.FromArgb(255, 239, 230, 214);
    }

    private void TryResizeWindow()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var width = Math.Min(1400, Math.Max(1080, work.Width - 48));
            var height = Math.Min(820, Math.Max(700, work.Height - 40));
            var x = work.X + Math.Max(0, (work.Width - width) / 2);
            var y = work.Y + Math.Max(0, (work.Height - height) / 2);
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        catch
        {
            // 运行在特殊 DPI/小屏时让 Windows 自行处理
        }
    }

    private void Rail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string page)
        {
            return;
        }
        NavigateRoot(page);
    }

    public void NavigateRoot(string page)
    {
        var pageType = page switch
        {
            "search" => typeof(SearchPage),
            "sources" => typeof(SourceConfigPage),
            "settings" => typeof(SettingsPage),
            "live" => typeof(LivePage),
            "library" => typeof(LibraryPage),
            _ => typeof(HomePage),
        };
        _lastRailPage = page is "home" or "search" or "sources" or "settings" or "live" or "library"
            ? page
            : _lastRailPage;
        SetRailActive(_lastRailPage);
        if (ContentFrame.CurrentSourcePageType == pageType)
        {
            return;
        }
        ContentFrame.Navigate(pageType);
        ContentFrame.BackStack.Clear();
    }

    /// <summary>原生设置/toast 的轻提示。设置项本身由 SpiderUiHost 弹原生对话框。</summary>
    public void ShowStatus(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = text;
        }
    }

    public void OpenPlayer(PlayerRequest request)
    {
        AppServices.PendingPlayer = request;
        if (ContentFrame.CurrentSourcePageType == typeof(PlayerPage))
        {
            return;
        }
        ContentFrame.Navigate(typeof(PlayerPage));
    }

    private void SetRailActive(string page)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var transparent = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));

        foreach (var (key, (button, icon, text)) in _railItems)
        {
            var active = key == page;
            button.Background = active ? paper : transparent;
            button.Foreground = active ? darkInk : muted;
            icon.Foreground = active ? darkInk : muted;
            text.Foreground = active ? darkInk : muted;
        }
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        var pageType = e.SourcePageType;
        if (pageType != typeof(PlayerPage) && pageType != typeof(DetailPage))
        {
            // 兜底清理：离开播放器/预览页（Home、Detail、搜索、片源、直播等）时停掉全局唯一 mpv 并释放宿主窗口。
            // 之前返回首页后详情预览或播放器页面卸载不彻底时，音频会继续在后台播；这里统一收口，确保任何非播放页都无声。
            // DetailPage 自己在 OnNavigatedTo/OnNavigatedFrom 管交接与释放：全屏返回时播放器要原样交给小窗，
            // 不能在这里先 stop/destroy（否则返回必定暂停/黑屏，重新加载会打断播放）。
            AppServices.StopAllPlayback();
        }
        // 首次启动向导：整窗独占，不显示导航栏/标题栏。
        // ⚠ 必须在这里处理：本方法对「非播放器页面」会把 rail 恢复成可见，
        // 而 Navigate(OnboardingPage) 同样会触发本方法 —— 只在构造函数里隐藏会被覆盖回来。
        if (pageType == typeof(OnboardingPage))
        {
            RailColumn.Width = new GridLength(0);
            Rail.Visibility = Visibility.Collapsed;
            AppTitleBar.Visibility = Visibility.Collapsed;
            TitleBarRow.Height = new GridLength(0);
            return;
        }
        if (pageType == typeof(PlayerPage))
        {
            RailColumn.Width = new GridLength(0);
            Rail.Visibility = Visibility.Collapsed;
            TitleSection.Text = "放映 / PLAYER";
            StatusText.Text = "PLAYBACK · SHELL";
            return;
        }

        RailColumn.Width = new GridLength(88);
        Rail.Visibility = Visibility.Visible;
        StatusText.Text = CatalogStore.Films.Count > 0 ? "LIVE · LIBRARY" : "等待订阅源";

        if (pageType == typeof(DetailPage))
        {
            TitleSection.Text = "详情 / FILM";
            SetRailActive(_lastRailPage);
            return;
        }

        var page = pageType == typeof(SearchPage) ? "search"
            : pageType == typeof(SourceConfigPage) ? "sources"
            : pageType == typeof(SettingsPage) ? "settings"
            : pageType == typeof(LivePage) ? "live"
            : pageType == typeof(LibraryPage) ? "library"
            : "home";
        _lastRailPage = page;
        SetRailActive(page);
        TitleSection.Text = page switch
        {
            "search" => "检索 / SEARCH",
            "sources" => "片源 / SOURCES",
            "settings" => "设置 / SETTINGS",
            "live" => "直播 / LIVE",
            "library" => "我的 / LIBRARY",
            _ => "片库 / LIBRARY",
        };
    }
}
