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

    public MainWindow()
    {
        InitializeComponent();
        _railItems = new()
        {
            ["home"] = (RailHome, RailHomeIcon, RailHomeText),
            ["search"] = (RailSearch, RailSearchIcon, RailSearchText),
            ["sources"] = (RailSources, RailSourcesIcon, RailSourcesText),
            ["live"] = (RailLive, RailLiveIcon, RailLiveText),
            ["library"] = (RailLibrary, RailLibraryIcon, RailLibraryText),
            ["history"] = (RailHistory, RailHistoryIcon, RailHistoryText),
            ["favorites"] = (RailFavorites, RailFavoritesIcon, RailFavoritesText),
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

        var startPage = prefs.StartPage is "search" or "sources" or "settings" or "live"
            or "library" or "history" or "favorites"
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
            "history" => typeof(HistoryPage),
            "favorites" => typeof(FavoritesPage),
            _ => typeof(HomePage),
        };
        _lastRailPage = page is "home" or "search" or "sources" or "settings" or "live"
            or "library" or "history" or "favorites"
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

