using CatClawVideo.Win.Pages;
using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace CatClawVideo.Win;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, (Button Button, FontIcon Icon, TextBlock Text)> _railItems;
    private string _lastRailPage = "home";
    private bool _openingPlayFromPlayer;

    /// <summary>左侧灯箱栏的页面顺序：同级 Tab 切换时据此判断左滑还是右滑。</summary>
    private static readonly string[] RailOrder = { "home", "play", "live", "search", "library", "settings" };

    private static SlideNavigationTransitionInfo RailSlide(string fromPage, string toPage)
    {
        var from = Array.IndexOf(RailOrder, fromPage);
        var to = Array.IndexOf(RailOrder, toPage);
        return new SlideNavigationTransitionInfo
        {
            Effect = to >= from
                ? SlideNavigationTransitionEffect.FromRight
                : SlideNavigationTransitionEffect.FromLeft,
        };
    }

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
        AppPrefs.Current.SpiderRuntime = SpiderRuntimeMode.Tinydroid;
        AppPrefs.Current.FirstRunDone = true;
        AppPrefs.Save();
        _lastRailPage = "home";
        NavigateRoot("home");
    }

    public MainWindow()
    {
        InitializeComponent();
        // Tinydroid 运行时下载/安装完成后，立刻后台预热，用户接着导入/解析源时不用再等冷启动。
        TinydroidRuntimeService.Changed += OnTinydroidRuntimeChanged;
        // 安装包内置了 Tinydroid 运行时：启动后在后台解压到用户数据目录（无需联网）。
        _ = TinydroidRuntimeService.EnsureBundledInstalledAsync();
        RailVersionText.Text = "V " + ConfigBackupService.AppVersion;
        _railItems = new()
        {
            ["home"] = (RailHome, RailHomeIcon, RailHomeText),
            ["play"] = (RailPlay, RailPlayIcon, RailPlayText),
            ["live"] = (RailLive, RailLiveIcon, RailLiveText),
            ["search"] = (RailSearch, RailSearchIcon, RailSearchText),
            ["library"] = (RailLibrary, RailLibraryIcon, RailLibraryText),
            ["settings"] = (RailSettings, RailSettingsIcon, RailSettingsText),
        };

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        ConfigureTitleBar();
        TryResizeWindow();

        // 关闭主窗口时一并关停已移交出去的悬浮播放（窗口 / 解码），否则会残留
        Closed += (_, _) =>
        {
            UpdateReminderService.Changed -= OnUpdateReminderChanged;
            FloatingPlayback.Shutdown();
        };

        // 更新提醒：先读本地缓存显示角标，启动后由后台扫描收藏/历史刷新。
        UpdateReminderService.Initialize();
        UpdateReminderService.Changed += OnUpdateReminderChanged;
        RefreshUpdateBadge();

        // 主题与启动页都来自 prefs.json（设置页写；这里只读）。
        var prefs = AppPrefs.Current;
        var savedTheme = string.IsNullOrWhiteSpace(prefs.Theme) ? ThemeService.LoadSaved() : prefs.Theme;
        ThemeService.Apply(savedTheme);
        RefreshThemeChrome();

        // 旧版把本地 .py 包成单站订阅：先迁到独立 Python 列表，再判断是否首次启动
        TvBoxConfigService.EnsurePythonImportsMigrated();
        // 首次启动（没走过向导、且一条导入订阅都没有）直接进引导页，
        // 而不是让用户面对一个空片库自己猜下一步。
        var needsOnboarding = !prefs.FirstRunDone
                              && TvBoxConfigService.LoadImports().Count == 0
                              && TvBoxConfigService.LoadPythonSources().Count == 0;
        if (needsOnboarding)
        {
            SetOnboardingMode(true);
            ContentFrame.Navigate(typeof(OnboardingPage));
            ContentFrame.BackStack.Clear();
            return;
        }

        // 旧版本的「片源」已并入设置：旧的 StartPage=sources 自动落到设置页。
        var startPage = prefs.StartPage is "play" or "search" or "settings" or "live" or "library"
            ? prefs.StartPage
            : "home";
        _lastRailPage = startPage;
        SetRailActive(startPage);
        NavigateRoot(startPage);

        // 启动后台扫描已收藏/历史影片的更新（延后等待首屏加载，不抢占用户操作）。
        _ = UpdateReminderService.ScanOnStartupAsync();

        // 应用一启动就在后台预热 Tinydroid（即使还没添加订阅），
        // 否则首次导入订阅、打开片库时要把冷启动算进去。
        // 运行时未下载 / 首次启动向导中：PrewarmArtAsync 内部直接返回。
        _ = TvBoxRuntime.Instance.PrewarmArtAsync();

        if (prefs.CheckSourceOnStartup)
        {
            _ = ValidateSourceOnStartupAsync();
        }
    }

    private void OnUpdateReminderChanged()
    {
        DispatcherQueue.TryEnqueue(RefreshUpdateBadge);
    }

    /// <summary>刷新左侧「我的」入口的累计更新红点（数字 &gt;99 显示 99+）。</summary>
    private void RefreshUpdateBadge()
    {
        var total = UpdateReminderService.TotalNewEpisodes;
        if (total > 0)
        {
            RailLibraryBadgeText.Text = total > 99 ? "99+" : total.ToString();
            RailLibraryBadge.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(RailLibrary, $"我的 · {total} 集更新待查看");
        }
        else
        {
            RailLibraryBadge.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(RailLibrary, "我的");
        }
    }

    /// <summary>TinydroidRuntimeService.Changed 回调：运行时装好后按需预热 Tinydroid。</summary>
    private static void OnTinydroidRuntimeChanged()
    {
        try
        {
            if (TinydroidRuntimeService.Status.Stage != "idle" || !TinydroidRuntimeService.IsInstalled)
            {
                return;
            }
            _ = TvBoxRuntime.Instance.PrewarmArtAsync();
        }
        catch
        {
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
            if (!TvBoxConfigService.HasUsableSource())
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
        titleBar.ButtonForegroundColor = ResourceColor("MutedBrush");
        titleBar.ButtonInactiveForegroundColor = ResourceColor("FaintBrush");
        titleBar.ButtonHoverBackgroundColor = ResourceColor("SurfaceBrush");
        titleBar.ButtonHoverForegroundColor = ResourceColor("PaperBrush");
        titleBar.ButtonPressedBackgroundColor = ResourceColor("Surface2Brush");
        titleBar.ButtonPressedForegroundColor = ResourceColor("PaperBrush");
    }

    private static Windows.UI.Color ResourceColor(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush
            ? brush.Color
            : Colors.Transparent;

    /// <summary>主题切换后刷新：根元素明暗（原生控件跟随浅色/暗色）+ 标题栏按钮配色 + 侧栏高亮。</summary>
    public void RefreshThemeChrome()
    {
        RootGrid.RequestedTheme = ThemeService.IsLight ? ElementTheme.Light : ElementTheme.Dark;
        ConfigureTitleBar();
        SetRailActive(_lastRailPage);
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
        if (page == "play")
        {
            ShowPlayTab();
            return;
        }
        ShowContentTab();
        // 「片源」不再是顶层导航：旧入口（首页弹层「切换片源」、详情页「查看片源」等）
        // 直接进入设置下的片源管理子页，侧栏高亮「设置」，返回时回到设置首页。
        if (page == "sources")
        {
            _lastRailPage = "settings";
            SetRailActive("settings");
            if (ContentFrame.CurrentSourcePageType == typeof(SourceConfigPage))
            {
                return;
            }
            // 先压入设置页作为返回目标（静默，不播过渡），再进入片源管理子页（从右侧滑入，返回时向右滑出）。
            ContentFrame.Navigate(typeof(SettingsPage), null, new SuppressNavigationTransitionInfo());
            ContentFrame.Navigate(typeof(SourceConfigPage), null, new SlideNavigationTransitionInfo
            {
                Effect = SlideNavigationTransitionEffect.FromRight,
            });
            return;
        }
        var fromPage = _lastRailPage;
        var pageType = page switch
        {
            "search" => typeof(SearchPage),
            "settings" => typeof(SettingsPage),
            "live" => typeof(LivePage),
            "library" => typeof(LibraryPage),
            _ => typeof(HomePage),
        };
        _lastRailPage = page is "home" or "search" or "settings" or "live" or "library"
            ? page
            : _lastRailPage;
        SetRailActive(_lastRailPage);
        TitleSection.Text = pageType == typeof(SearchPage) ? "搜索 / SEARCH"
            : pageType == typeof(SettingsPage) || pageType == typeof(SourceConfigPage) ? "设置 / SETTINGS"
            : pageType == typeof(LivePage) ? "直播 / LIVE"
            : pageType == typeof(LibraryPage) ? "我的 / LIBRARY"
            : "首页 / HOME";
        if (ContentFrame.CurrentSourcePageType == pageType)
        {
            return;
        }
        // 同级 Tab 按灯箱栏顺序左右划走：点右边 Tab 从右滑入，点左边 Tab 从左滑入。
        ContentFrame.Navigate(pageType, null, RailSlide(fromPage, _lastRailPage));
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
        // 进全屏前向详情页索取小窗会话交接。注意：按钮入口可能已把交接放进 PendingFullScreenHandoff，
        // 不能在这里无条件再 Take 一次覆盖掉（第二次 Take 时小窗已交出所有权会返回 null，反而清空交接）。
        if (!request.IsLive && AppServices.PendingFullScreenHandoff is null &&
            PlayFrame.Content is DetailPage detailPage)
        {
            AppServices.PendingFullScreenHandoff = detailPage.TakePreviewHandoff(request);
        }
        SetPlaybackTabHostVisible(false);
        AppServices.PendingPlayer = request;
        if (ContentFrame.CurrentSourcePageType == typeof(PlayerPage))
        {
            return;
        }
        ContentFrame.Navigate(typeof(PlayerPage));
    }

    /// <summary>手机遥控推送关键词：切到检索页并立即搜索。</summary>
    public void OpenSearch(string query)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0)
        {
            return;
        }
        NavigateRoot("search");
        if (ContentFrame.Content is SearchPage page)
        {
            page.ApplyExternalQuery(query);
        }
    }

    /// <summary>外部（手机推送订阅）替换了 CatalogStore 后刷新首页。</summary>
    public void ShowHomeAfterExternalReplace()
    {
        NavigateRoot("home");
        if (ContentFrame.Content is HomePage page)
        {
            page.RefreshFromExternalCatalog();
        }
    }

    /// <summary>
    /// 打开影片详情到常驻「播放」Tab。首页/搜索/相关推荐都走这里，
    /// 切到其他侧栏 Tab 时 PlayFrame 只隐藏，不卸载，播放不中断。
    /// </summary>
    public void OpenFilmDetail(string? filmId)
    {
        ShowPlayTab();
        if (PlayFrame.Content is DetailPage current &&
            string.Equals(current.CurrentFilmId, filmId ?? "", StringComparison.Ordinal))
        {
            return;
        }
        PlayFrame.Navigate(typeof(DetailPage), filmId);
    }

    /// <summary>
    /// 全屏播放页退出到详情：先把详情装进播放 Tab，再导航到空白壳卸载 PlayerPage。
    /// PlayerPage 的交接标记会保证它只交付 mpv 所有权，不停止播放。
    /// </summary>
    public void OpenFilmDetailFromPlayer(string? filmId)
    {
        // 全屏页交回的 mpv 必须由一个新建/重新导航的详情页接管；
        // 即使 PlayFrame 里还是同片详情，也不能走“同片直接返回”的短路。
        ShowPlayTab();
        PlayFrame.Navigate(typeof(DetailPage), filmId);
        if (ContentFrame.Content is PlayerPage)
        {
            _openingPlayFromPlayer = true;
            try
            {
                ContentFrame.Navigate(typeof(ShellPlaceholderPage));
            }
            finally
            {
                _openingPlayFromPlayer = false;
            }
            ShowPlayTab();
        }
    }

    private void ShowPlayTab()
    {
        if (PlayFrame.Content is null)
        {
            PlayFrame.Navigate(typeof(PlayPage));
        }
        PlayFrame.Visibility = Visibility.Visible;
        ContentFrame.Visibility = Visibility.Collapsed;
        SetPlaybackTabHostVisible(true);
        RailColumn.Width = new GridLength(88);
        Rail.Visibility = Visibility.Visible;
        _lastRailPage = "play";
        SetRailActive("play");
        TitleSection.Text = "播放 / PLAY";
        StatusText.Text = "PLAYBACK · DETAIL";
    }

    private void ShowContentTab()
    {
        SetPlaybackTabHostVisible(false);
        PlayFrame.Visibility = Visibility.Collapsed;
        ContentFrame.Visibility = Visibility.Visible;
    }

    private void PlayFrame_Navigated(object sender, NavigationEventArgs e)
    {
        // 详情页/空态页都在 PlayFrame 内；只切侧栏高亮，绝不停播放。
        _lastRailPage = "play";
        SetRailActive("play");
        PlayFrame.Visibility = Visibility.Visible;
        ContentFrame.Visibility = Visibility.Collapsed;
        SetPlaybackTabHostVisible(true);
        RailColumn.Width = new GridLength(88);
        Rail.Visibility = Visibility.Visible;
        TitleSection.Text = "播放 / PLAY";
        StatusText.Text = "PLAYBACK · DETAIL";
    }

    private void SetPlaybackTabHostVisible(bool visible)
    {
        if (PlayFrame.Content is DetailPage detail)
        {
            detail.SetPlaybackTabVisible(visible);
        }
        if (!visible && !FloatingPlayback.IsActive)
        {
            // 保险：可能有刚重建/刚接管的 mpv 宿主还没绑定到当前详情页实例。
            // 悬浮窗正在播时绝不能 HideAllActive：它的宿主已经挂到悬浮窗上，
            // 一隐藏整个悬浮窗就黑屏（切到首页/直播/搜索时曾出现「悬浮窗黑屏」）。
            MpvHost.HideAllActive();
        }
    }

    private void SetRailActive(string page)
    {
        // 对齐安卓底部导航：选中项用品牌橙（图标 + 文字），未选中用弱化的次级文字色；
        // 不再用整块亮色胶囊，避免侧栏比内容区还抢眼。
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var transparent = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        var activeSoft = (Brush)Application.Current.Resources["AccentSoftBrush"];

        foreach (var (key, (button, icon, text)) in _railItems)
        {
            var active = key == page;
            button.Background = active ? activeSoft : transparent;
            button.Foreground = active ? accent : muted;
            icon.Foreground = active ? accent : muted;
            text.Foreground = active ? accent : muted;
            text.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        var pageType = e.SourcePageType;
        if (_openingPlayFromPlayer && pageType == typeof(ShellPlaceholderPage))
        {
            ContentFrame.Visibility = Visibility.Collapsed;
            PlayFrame.Visibility = Visibility.Visible;
            return;
        }
        // 播放页已移到常驻 PlayFrame；切 Home/Search/Settings 只隐藏 PlayFrame，
        // 不能在这里 StopAllPlayback / 关闭播放桥，否则切 Tab 就会中断正在播放的视频。
        // 首次启动向导：整窗独占，不显示导航栏/标题栏。
        // ⚠ 必须在这里处理：本方法对「非播放器页面」会把 rail 恢复成可见，
        // 而 Navigate(OnboardingPage) 同样会触发本方法 —— 只在构造函数里隐藏会被覆盖回来。
        if (pageType == typeof(OnboardingPage))
        {
            SetPlaybackTabHostVisible(false);
            PlayFrame.Visibility = Visibility.Collapsed;
            RailColumn.Width = new GridLength(0);
            Rail.Visibility = Visibility.Collapsed;
            AppTitleBar.Visibility = Visibility.Collapsed;
            TitleBarRow.Height = new GridLength(0);
            return;
        }
        if (pageType == typeof(PlayerPage))
        {
            PlayFrame.Visibility = Visibility.Collapsed;
            // 播放 Tab 打开时 ContentFrame 被收起；全屏播放页仍导航在 ContentFrame，
            // 不恢复可见会导致 PlayerPage 永远不 Loaded：只有窗口/标题栏，没有视频，
            // 全屏 presenter 也不会执行。
            ContentFrame.Visibility = Visibility.Visible;
            RailColumn.Width = new GridLength(0);
            Rail.Visibility = Visibility.Collapsed;
            TitleSection.Text = "放映 / PLAYER";
            StatusText.Text = "PLAYBACK · SHELL";
            return;
        }

        RailColumn.Width = new GridLength(88);
        Rail.Visibility = Visibility.Visible;
        StatusText.Text = CatalogStore.Films.Count > 0 ? "LIVE · LIBRARY" : "等待订阅源";
        ContentFrame.Visibility = Visibility.Visible;
        PlayFrame.Visibility = Visibility.Collapsed;
        SetPlaybackTabHostVisible(false);

        if (pageType == typeof(DetailPage))
        {
            TitleSection.Text = "详情 / FILM";
            SetRailActive(_lastRailPage);
            return;
        }

        var page = pageType == typeof(SearchPage) ? "search"
            : pageType == typeof(SettingsPage) || pageType == typeof(SourceConfigPage) ? "settings"
            : pageType == typeof(LivePage) ? "live"
            : pageType == typeof(LibraryPage) ? "library"
            : "home";
        _lastRailPage = page;
        SetRailActive(page);
        TitleSection.Text = page switch
        {
            "search" => "搜索 / SEARCH",
            "settings" => "设置 / SETTINGS",
            "live" => "直播 / LIVE",
            "library" => "我的 / LIBRARY",
            _ => "首页 / HOME",
        };
    }

    // ── 拖入文件 / URL 直接播放 ────────────────────────────────────

    private void Root_DragEnter(object sender, DragEventArgs e) => UpdateDropUi(e);

    private void Root_DragOver(object sender, DragEventArgs e) => UpdateDropUi(e);

    private void Root_DragLeave(object sender, DragEventArgs e) => ShowDropHint(false);

    private void UpdateDropUi(DragEventArgs e)
    {
        var accept = CanAcceptDrop(e.DataView);
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (accept && e.DragUIOverride is not null)
        {
            e.DragUIOverride.Caption = "松手播放";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = true;
        }
        ShowDropHint(accept);
    }

    private static bool CanAcceptDrop(DataPackageView data)
    {
        try
        {
            return data.Contains(StandardDataFormats.StorageItems) ||
                   data.Contains(StandardDataFormats.WebLink) ||
                   data.Contains(StandardDataFormats.Text);
        }
        catch
        {
            return false;
        }
    }

    private void ShowDropHint(bool show) =>
        DropHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        ShowDropHint(false);
        var data = e.DataView;
        try
        {
            // 1) 本地文件（资源管理器 / 桌面拖入）
            if (data.Contains(StandardDataFormats.StorageItems))
            {
                var items = await data.GetStorageItemsAsync();
                foreach (var item in items)
                {
                    if (item is Windows.Storage.StorageFile file && !string.IsNullOrWhiteSpace(file.Path))
                    {
                        DirectPlayback.PlayFile(file.Path);
                        return;
                    }
                }
                ShowStatus("拖入的内容里没有可播放的视频文件");
                return;
            }
            // 2) 浏览器里拖来的链接
            if (data.Contains(StandardDataFormats.WebLink))
            {
                var link = await data.GetWebLinkAsync();
                if (link is not null && DirectPlayback.PlayUrl(link.AbsoluteUri))
                {
                    return;
                }
            }
            // 3) 纯文本 URL（地址栏 / 文档里拖来的一条链接）
            if (data.Contains(StandardDataFormats.Text))
            {
                var text = (await data.GetTextAsync() ?? "").Trim();
                foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (DirectPlayback.PlayUrl(line.Trim()))
                    {
                        return;
                    }
                }
            }
            ShowStatus("拖入的内容无法播放：请拖本地视频文件或 http(s) 媒体直链");
        }
        catch (Exception ex)
        {
            ShowStatus("拖入播放失败：" + ex.Message);
        }
    }
}
