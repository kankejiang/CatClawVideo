using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace CatClawVideo.Win.Pages;

public sealed partial class HomePage : Page
{
    private string _activeCategoryId = "all";
    private bool _realLoading;
    private bool _categoryLoading;
    private bool _siteSwitching;
    private List<SiteChoice> _homeSites = new();
    private Film? _heroFilm;

    public HomePage()
    {
        InitializeComponent();
        Loaded += HomePage_Loaded;
    }

    private void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        _activeCategoryId = CatalogStore.ActiveCategoryId.Length > 0 ? CatalogStore.ActiveCategoryId : "all";
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        ShowFilms();
        if (CatalogStore.Films.Count > 0)
        {
            var films = CatalogStore.Films;
            SourcePillName.Text = $"{films[0].SourceName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{films.Count} 部";
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            HomeIntro.Text = $"{films.Count} 部真实条目，来自 {films[0].SourceName}。";
            SetHero(films[0]);
            return;
        }
        if (!_realLoading)
        {
            _realLoading = true;
            _ = LoadRealAsync();
        }
    }

    private async Task LoadRealAsync()
    {
        try
        {
            SourcePillName.Text = $"{TvBoxConfigService.ActiveSourceLabel} · 连接中";
            var result = await RealCatalogService.LoadHomeAsync();
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);
            _activeCategoryId = result.ActiveCategoryId.Length > 0 ? result.ActiveCategoryId : "all";
            BuildCategoryChips(result.Categories, _activeCategoryId);
            SourcePillName.Text = $"{result.SiteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{result.Films.Count} 部";
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            HomeIntro.Text = $"{result.Films.Count} 部真实条目，来自 {result.SiteName}。";
            if (result.Films.Count > 0)
            {
                SetHero(result.Films[0]);
            }
            ShowFilms();
        }
        catch (Exception ex)
        {
            var noSource = ex.Message.Contains("还没有片源", StringComparison.Ordinal);
            SourcePillName.Text = noSource ? "还没有片源" : "订阅源连接失败";
            SourcePillCount.Text = "0 部";
            App.MainWindow?.SetStatus(noSource ? "NO SOURCE" : "LIVE · OFFLINE");
            HomeIntro.Text = noSource
                ? "还没有接入任何订阅源，去「片源」页添加一个。"
                : "订阅源暂时连不上，稍后可在「片源」页重新检测。";
            ClearHero();
            ShowFilms();
        }
        finally
        {
            _realLoading = false;
        }
    }

    private void ShowFilms()
    {
        var films = CatalogStore.Films
            .Select((f, i) => new PosterVm(f, i + 1))
            .ToList();
        PosterRepeater.ItemsSource = films;
        HomeCount.Text = $"{films.Count} 部";
        HomeEmpty.Visibility = films.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (films.Count == 0)
        {
            SourcePillName.Text = string.IsNullOrWhiteSpace(CatalogStore.SiteName)
                ? "未连接订阅源"
                : $"{CatalogStore.SiteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = "0 部";
            ClearHero();
        }
    }

    private void ClearHero()
    {
        _heroFilm = null;
        HeroImage.Source = null;
        HeroTitle.Text = "等待片库";
        HeroEn.Text = "LIBRARY";
        HeroYear.Text = "—";
        HeroGenres.Text = "—";
        HeroEpisodes.Text = "—";
        HeroDuration.Text = "—";
        HeroQuote.Text = "从订阅源加载片库后，这里会显示当前站点推荐。";
        SideBigValue.Text = "—";
        SideBigLabel.Text = "年份";
        SideSlotValue.Text = "—";
        SideDurationValue.Text = "—";
        SideAspectValue.Text = "—";
        SideQuoteText.Text = "等待订阅源返回影片信息。";
    }

    private void SetHero(Film film)
    {
        _heroFilm = film;
        HeroImage.Source = film.BackdropSource;
        HeroTitle.Text = film.Title;
        HeroEn.Text = string.IsNullOrWhiteSpace(film.En) ? film.KindEn.ToUpperInvariant() : film.En.ToUpperInvariant();
        HeroYear.Text = film.Year > 0 ? film.Year.ToString() : "—";
        HeroGenres.Text = string.IsNullOrWhiteSpace(film.Genres) ? film.Kind : film.Genres;
        HeroEpisodes.Text = film.Episodes > 0 ? $"全 {film.Episodes} 集" : "单片";
        HeroDuration.Text = film.Duration;
        var quote = film.Quote;
        if (quote.Contains("帧", StringComparison.OrdinalIgnoreCase) ||
            quote.Contains("更新", StringComparison.OrdinalIgnoreCase) ||
            quote.Length < 4)
        {
            quote = film.Description;
        }
        HeroQuote.Text = quote.Length > 88 ? quote[..88] + "…" : quote;
        SideBigValue.Text = film.Year > 0 ? film.Year.ToString() : "—";
        SideBigLabel.Text = "年份";
        SideSlotValue.Text = film.Episodes > 0
            ? $"第 {film.CurrentEpisode} 集 / 共 {film.Episodes} 集"
            : "单片";
        SideDurationValue.Text = string.IsNullOrWhiteSpace(film.Duration) ? "—" : film.Duration;
        SideAspectValue.Text = "—";
        SideQuoteText.Text = quote.Length > 48 ? quote[..48] + "…" : quote;
    }

    private void BuildCategoryChips(IReadOnlyList<CategoryDto> categories, string activeId)
    {
        HomeCategoryChips.Children.Clear();
        var normalized = string.IsNullOrWhiteSpace(activeId) ? "all" : activeId;
        AddCategoryChip("全部", "all", normalized == "all");
        foreach (var category in categories)
        {
            AddCategoryChip(category.Name, category.Id, normalized == category.Id);
        }
    }

    private void AddCategoryChip(string label, string id, bool active)
    {
        var button = new Button
        {
            Content = label,
            Tag = id,
            Style = Application.Current.Resources["ChipButtonStyle"] as Style,
        };
        button.Click += HomeChip_Click;
        SetChipActive(button, active);
        HomeCategoryChips.Children.Add(button);
    }

    private async void HomeChip_Click(object sender, RoutedEventArgs e)
    {
        if (_categoryLoading || sender is not Button button || button.Tag is not string categoryId)
        {
            return;
        }
        if (string.Equals(categoryId, _activeCategoryId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }

        _categoryLoading = true;
        var previous = _activeCategoryId;
        _activeCategoryId = categoryId;
        BuildCategoryChips(CatalogStore.Categories, categoryId);
        HomeIntro.Text = "正在从订阅源加载分类…";
        try
        {
            var result = categoryId == "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, allowFallback: false)
                : await RealCatalogService.LoadCategoryAsync(siteKey, categoryId);
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);
            _activeCategoryId = result.ActiveCategoryId.Length > 0 ? result.ActiveCategoryId : "all";
            BuildCategoryChips(result.Categories, _activeCategoryId);
            SourcePillName.Text = $"{result.SiteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{result.Films.Count} 部";
            HomeIntro.Text = $"{result.Films.Count} 部真实条目，来自 {result.SiteName}。";
            if (result.Films.Count > 0)
            {
                SetHero(result.Films[0]);
            }
            ShowFilms();
            PageScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex)
        {
            _activeCategoryId = previous;
            BuildCategoryChips(CatalogStore.Categories, previous);
            HomeIntro.Text = $"加载分类失败：{ShortMessage(ex.Message)}";
        }
        finally
        {
            _categoryLoading = false;
        }
    }

    private void SetChipActive(Button button, bool active)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.Background = active ? paper : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? darkInk : muted;
        button.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void HomeSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }
        var query = HomeSearchBox.Text.Trim();
        Frame.Navigate(typeof(SearchPage), query);
    }

    private async void SourcePill_Click(object sender, RoutedEventArgs e)
    {
        if (_siteSwitching)
        {
            return;
        }
        if (SiteOverlay.Visibility == Visibility.Visible)
        {
            CloseSiteOverlay();
            return;
        }

        _homeSites = new();
        SiteSearchBox.Text = string.Empty;
        SiteStatus.Text = "正在读取站点列表…";
        SiteProgress.IsActive = true;
        SiteChoicesPanel.Children.Clear();
        SiteOverlay.Visibility = Visibility.Visible;

        try
        {
            var config = await TvBoxConfigService.LoadAsync();
            var currentKey = TvBoxConfigService.SelectedKey;
            _homeSites = config.Sites
                .Select(site => new SiteChoice
                {
                    Key = site.Key,
                    DisplayName = string.IsNullOrWhiteSpace(site.CleanName) ? site.Key : site.CleanName,
                    Subtitle = $"{site.Key} · {site.ClassName}",
                    IsCurrent = string.Equals(site.Key, currentKey, StringComparison.OrdinalIgnoreCase),
                })
                .OrderByDescending(x => x.IsCurrent)
                .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var current = _homeSites.FirstOrDefault(x => x.IsCurrent);
            SiteCurrentText.Text = $"当前站点：{current?.DisplayName ?? currentKey} · 共 {_homeSites.Count} 个";
            RenderSites(_homeSites);
            SiteProgress.IsActive = false;
            SiteStatus.Text = current is null ? "点击站点即可切换。" : $"当前：{current.DisplayName}；点击其它站点即可切换。";
        }
        catch (Exception ex)
        {
            SiteProgress.IsActive = false;
            SiteStatus.Text = $"读取站点失败：{ShortMessage(ex.Message)}";
        }
    }

    private void RenderSites(IEnumerable<SiteChoice> filtered)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        SiteChoicesPanel.Children.Clear();

        foreach (var choice in filtered)
        {
            var name = new TextBlock
            {
                Text = choice.IsCurrent ? $"{choice.DisplayName}  · 当前" : choice.DisplayName,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = choice.IsCurrent ? accent : paper,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var sub = new TextBlock
            {
                Text = choice.Subtitle,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 9,
                Foreground = muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
            content.Children.Add(name);
            content.Children.Add(sub);
            var row = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 7, 8, 7),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
            };
            AutomationProperties.SetName(row, choice.IsCurrent ? $"{choice.DisplayName} 当前" : choice.DisplayName);
            AutomationProperties.SetAutomationId(row, $"HomeSite_{choice.Key}");
            row.Click += (_, _) =>
            {
                if (_siteSwitching)
                {
                    return;
                }
                if (choice.IsCurrent)
                {
                    SiteStatus.Text = $"当前已是 {choice.DisplayName}，请选其它站点。";
                    return;
                }
                _ = SwitchSiteFromHomeAsync(choice, SiteStatus);
            };
            SiteChoicesPanel.Children.Add(row);
        }
    }

    private void SiteSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_homeSites.Count == 0)
        {
            return;
        }
        var text = SiteSearchBox.Text.Trim();
        var filtered = _homeSites
            .Where(x => text.Length == 0 ||
                        x.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                        x.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        RenderSites(filtered);
        SiteStatus.Text = filtered.Count == 0 ? "没有匹配的站点。" : "点击站点即可切换。";
    }

    private void SiteOverlayDismiss_Click(object sender, RoutedEventArgs e)
        => CloseSiteOverlay();

    private void SiteClose_Click(object sender, RoutedEventArgs e)
        => CloseSiteOverlay();

    private void CloseSiteOverlay()
    {
        if (_siteSwitching)
        {
            return;
        }
        SiteOverlay.Visibility = Visibility.Collapsed;
    }

    private async Task SwitchSiteFromHomeAsync(SiteChoice choice, TextBlock status)
    {
        _siteSwitching = true;
        SiteProgress.IsActive = true;
        status.Text = $"正在加载 {choice.DisplayName}…";
        try
        {
            var result = await RealCatalogService.LoadHomeAsync(choice.Key, allowFallback: false);
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);
            _activeCategoryId = result.ActiveCategoryId.Length > 0 ? result.ActiveCategoryId : "all";
            BuildCategoryChips(result.Categories, _activeCategoryId);
            SourcePillName.Text = $"{result.SiteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{result.Films.Count} 部";
            HomeIntro.Text = $"{result.Films.Count} 部真实条目，来自 {result.SiteName}。";
            if (result.Films.Count > 0)
            {
                SetHero(result.Films[0]);
            }
            ShowFilms();
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            SiteOverlay.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            status.Text = $"切换失败：{ShortMessage(ex.Message)}";
        }
        finally
        {
            _siteSwitching = false;
            SiteProgress.IsActive = false;
        }
    }

    private static string ShortMessage(string message)
        => message.Length > 48 ? message[..48] + "…" : message;

    private async void HeroPlay_Click(object sender, RoutedEventArgs e)
    {
        var film = _heroFilm;
        if (film is null)
        {
            return;
        }
        if (film.Action.Length > 0)
        {
            if (await CloudDriveActions.HandleAsync(this, film.Action, film.RealSiteKey))
            {
                await ReloadAfterCloudAsync();
            }
            return;
        }
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = film,
            Episode = film.CurrentEpisode,
            EpisodeName = film.Episodes > 0 ? $"第 {film.CurrentEpisode} 集" : "正片",
            SourceName = film.SourceName,
        });
    }

    private async void HeroDetail_Click(object sender, RoutedEventArgs e)
    {
        if (_heroFilm is null)
        {
            return;
        }
        if (_heroFilm.Action.Length > 0)
        {
            if (await CloudDriveActions.HandleAsync(this, _heroFilm.Action, _heroFilm.RealSiteKey))
            {
                await ReloadAfterCloudAsync();
            }
            return;
        }
        Frame.Navigate(typeof(DetailPage), _heroFilm.Id);
    }

    private async void Poster_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not PosterVm vm)
        {
            return;
        }
        if (vm.Film.Action.Length > 0)
        {
            if (await CloudDriveActions.HandleAsync(this, vm.Film.Action, vm.Film.RealSiteKey))
            {
                await ReloadAfterCloudAsync();
            }
            return;
        }
        Frame.Navigate(typeof(DetailPage), vm.Film.Id);
    }

    private async Task ReloadAfterCloudAsync()
    {
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }
        try
        {
            HomeIntro.Text = "登录状态已更新，正在刷新设置卡片…";
            var result = _activeCategoryId == "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, allowFallback: false)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId);
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);
            _activeCategoryId = result.ActiveCategoryId.Length > 0 ? result.ActiveCategoryId : "all";
            BuildCategoryChips(result.Categories, _activeCategoryId);
            SourcePillName.Text = $"{result.SiteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{result.Films.Count} 部";
            HomeIntro.Text = $"{result.Films.Count} 部真实条目，来自 {result.SiteName}。";
            ShowFilms();
        }
        catch (Exception ex)
        {
            HomeIntro.Text = "刷新设置卡片失败：" + ShortMessage(ex.Message);
        }
    }

    private void Poster_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetPlayBadgeOpacity(sender, 1);
    }

    private void Poster_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        SetPlayBadgeOpacity(sender, 0);
    }

    private static void SetPlayBadgeOpacity(object sender, double opacity)
    {
        if (sender is not DependencyObject root)
        {
            return;
        }
        var badge = FindByName(root, "PlayBadge");
        if (badge is Border border)
        {
            border.Opacity = opacity;
        }
    }

    private static FrameworkElement? FindByName(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && element.Name == name)
        {
            return element;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindByName(VisualTreeHelper.GetChild(root, i), name);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }
}

