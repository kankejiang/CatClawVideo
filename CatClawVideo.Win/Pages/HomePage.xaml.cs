using System.Text.RegularExpressions;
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
    private bool _loadingMore;
    private bool _siteSwitching;
    private List<SiteChoice> _homeSites = new();
    private Film? _heroFilm;

    // ── 多维筛选 / 分页状态（TVBox filters + page/pagecount）─────────────
    private List<FilterGroupDto> _filters = new();
    private readonly Dictionary<string, string> _activeFilters = new(StringComparer.OrdinalIgnoreCase);
    private int _page = 1;
    private int _pageCount;
    private bool _pageExhausted;

    /// <summary>筛选 chip 的载荷：属于哪一组 + 选中值（空串 = 该组「全部」）。</summary>
    private sealed record FilterSelection(string Key, string Value);

    public HomePage()
    {
        InitializeComponent();
        Loaded += HomePage_Loaded;
        PageScroll.ViewChanged += PageScroll_ViewChanged;
    }

    /// <summary>首页「继续观看」卡：最近一条播放历史。</summary>
    private HistoryItemDto? _continueEntry;

    private async void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        _activeCategoryId = CatalogStore.ActiveCategoryId.Length > 0 ? CatalogStore.ActiveCategoryId : "all";
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        ShowFilms();
        _ = LoadContinueAsync();
        if (CatalogStore.Films.Count > 0)
        {
            var films = CatalogStore.Films;
            var siteName = CleanSiteName(films[0].SourceName);
            SourcePillName.Text = string.IsNullOrWhiteSpace(siteName)
                ? TvBoxConfigService.ActiveSourceLabel
                : $"{siteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{films.Count} 部";
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            HomeIntro.Text = $"{films.Count} 部真实条目";
            SetHero(films[0]);
            return;
        }
        if (!_realLoading)
        {
            _realLoading = true;
            _ = LoadRealAsync();
        }
    }

    /// <summary>
    /// 订阅源经常把「第03集/周二二更」这类排期文本塞进 quote/description，
    /// 它不是简介。命中这些形状就当作没有简介。
    /// </summary>
    private static bool LooksLikeScheduleNoise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        var value = text.Trim();
        if (value.Length < 4 || value is "—" or "-")
        {
            return true;
        }
        return Regex.IsMatch(value, @"^(第\s*\d+\s*集|全\s*\d+\s*集)")
               || Regex.IsMatch(value, @"周[一二三四五六日天].{0,4}更")
               || value.Contains("更新至", StringComparison.Ordinal)
               || Regex.IsMatch(value, @"^[\d\s./:-]+$");
    }

    /// <summary>
    /// 订阅源给的站点名常带尾缀（实测「立播|不卡·饭太硬 TV 18 部」），
    /// 直接拼进「N 部真实条目，来自 X」会重复出现数量。这里只去掉尾部的「N 部」。
    /// </summary>
    private static string CleanSiteName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "";
        }
        var cleaned = Regex.Replace(name, @"\s*\d+\s*部\s*$", "").Trim();
        return cleaned.Length > 0 ? cleaned : name.Trim();
    }

    private async Task LoadRealAsync()
    {
        try
        {
            SourcePillName.Text = $"{TvBoxConfigService.ActiveSourceLabel} · 连接中";
            var result = await RealCatalogService.LoadHomeAsync();
            ApplyResult(result, append: false);
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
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

    /// <summary>
    /// 把一次加载结果落到片库与筛选/分页状态。
    /// <para>append=true 是滚动加载下一页：只追加，不重建分类/筛选（否则用户正拖着的
    /// 筛选条会被重置、滚动位置也会跳）。</para>
    /// </summary>
    private void ApplyResult(RealHomeResult result, bool append)
    {
        if (append)
        {
            CatalogStore.Append(result.Films);
        }
        else
        {
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);
            _activeCategoryId = result.ActiveCategoryId.Length > 0 ? result.ActiveCategoryId : "all";
            BuildCategoryChips(result.Categories, _activeCategoryId);
            UpdateSectionTitle();
        }

        _filters = result.Filters;
        _page = result.Page <= 0 ? 1 : result.Page;
        _pageCount = result.PageCount;
        _pageExhausted = result.Films.Count == 0
                         || (_pageCount > 0 && _page >= _pageCount);
        BuildFilterChips();

        var siteName = CleanSiteName(result.SiteName);
        SourcePillName.Text = string.IsNullOrWhiteSpace(siteName)
            ? TvBoxConfigService.ActiveSourceLabel
            : $"{siteName} · {TvBoxConfigService.ActiveSourceLabel}";
        SourcePillCount.Text = $"{CatalogStore.Films.Count} 部";
        HomeIntro.Text = _activeFilters.Count > 0
            ? $"{CatalogStore.Films.Count} 部 · 已筛选 {_activeFilters.Count} 项"
            : $"{CatalogStore.Films.Count} 部真实条目";

        if (!append && result.Films.Count > 0)
        {
            SetHero(result.Films[0]);
        }
        ShowFilms();
        UpdateLoadMoreHint();
    }

    /// <summary>读最近一条历史，填「继续观看」卡。核心不可用时保持空态，不弹错。</summary>
    private async Task LoadContinueAsync()
    {
        try
        {
            var items = await PlaybackStore.ListAsync(3);
            _continueEntry = items.FirstOrDefault();
            if (_continueEntry is null)
            {
                ContinueCard.Visibility = Visibility.Collapsed;
                ContinueEmpty.Visibility = Visibility.Visible;
                ContinueMore.Text = "";
                return;
            }
            ContinueTitle.Text = _continueEntry.Title;
            ContinueSub.Text = $"{_continueEntry.EpisodeName} · {_continueEntry.PositionText}";
            ContinueProgress.Value = _continueEntry.Duration > 0
                ? Math.Clamp(_continueEntry.Position / _continueEntry.Duration, 0, 1)
                : 0;
            ContinueCard.Visibility = Visibility.Visible;
            ContinueEmpty.Visibility = Visibility.Collapsed;
            ContinueMore.Text = items.Count > 1 ? $"+{items.Count - 1}" : "";
        }
        catch
        {
            ContinueCard.Visibility = Visibility.Collapsed;
            ContinueEmpty.Visibility = Visibility.Visible;
        }
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (_continueEntry is null)
        {
            return;
        }
        var entry = _continueEntry;
        var film = new Film
        {
            Id = $"hist-{entry.SourceId}-{entry.ItemId}",
            Title = entry.Title,
            En = "CONTINUE",
            Kind = "剧集",
            KindEn = "SERIES",
            SourceName = entry.SourceId,
            RealSiteKey = entry.SourceId,
            RealItemId = entry.ItemId,
            RemotePosterUrl = entry.Cover,
            CurrentEpisode = entry.EpisodeIndex + 1,
        };
        CatalogStore.Register(film);
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = film,
            Episode = entry.EpisodeIndex + 1,
            EpisodeName = entry.EpisodeName,
            SourceName = entry.SourceId,
            LineIndex = entry.LineIndex,
            EpisodeIndex = entry.EpisodeIndex,
        });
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
        HeroPoster.Source = null;
        HeroTitle.Text = "等待片库";
        HeroEn.Text = "LIBRARY";
        HeroNo.Text = "";
        HeroBadge.Visibility = Visibility.Collapsed;
        HeroYear.Text = "—";
        HeroGenres.Text = "—";
        HeroEpisodes.Text = "—";
        HeroDuration.Text = "—";
        HeroQuote.Text = "从订阅源加载片库后，这里会显示当前站点推荐。";
        HeroQuote.Visibility = Visibility.Visible;
        SideBigValue.Text = "—";
        SideBigLabel.Text = "YEAR";
        SideYearBlock.Visibility = Visibility.Collapsed;
        SideSlotValue.Text = "—";
        SideDurationValue.Text = "—";
        SideSlotRow.Visibility = Visibility.Collapsed;
        SideDurationRow.Visibility = Visibility.Collapsed;
        SideQuoteText.Text = "等待订阅源返回影片信息。";
        SideQuoteBlock.Visibility = Visibility.Visible;
        SideCurrentTotal.Text = "";
    }

    /// <summary>
    /// 订阅源经常把非时长文本塞进 duration（实测有「第03集/周二二更」这种）。
    /// 它不是时长，直接当「—」处理，别让它污染放映单。
    /// </summary>
    private static bool LooksLikeDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var value = text.Trim();
        if (value.Length == 0 || value is "—" or "-")
        {
            return false;
        }
        return !value.Contains("集", StringComparison.Ordinal)
               && !value.Contains("更", StringComparison.Ordinal)
               && !value.Contains("周", StringComparison.Ordinal)
               && !value.Contains("完结", StringComparison.Ordinal)
               && !value.Contains("连载", StringComparison.Ordinal);
    }

    private void SetHero(Film film)
    {
        _heroFilm = film;
        // 背景只做氛围（压暗），主角是比例正确的竖版海报 —— 订阅源多半只有竖版图，
        // 直接铺满横条会被放大到模糊。
        HeroImage.Source = film.PosterSource;
        HeroPoster.Source = film.PosterSource;
        HeroTitle.Text = film.Title;
        HeroEn.Text = string.IsNullOrWhiteSpace(film.En) ? film.KindEn.ToUpperInvariant() : film.En.ToUpperInvariant();

        // 序号用真实数据：当前是第一项，总数取片库实际条数。
        var total = CatalogStore.Films.Count;
        HeroNo.Text = total > 0 ? $"NO. 01 / {total:00}" : "NO. 01";

        // 规格徽章：只有订阅源真的给了可用备注才显示（原来写死 4K/HDR，对每部片子都在撒谎）。
        // 「已完结 / 1080P」这类短状态词是有效信息，不要被简介的噪声规则误伤。
        var badge = (film.Note ?? "").Trim();
        var showBadge = badge.Length is > 0 and <= 12
                        && !badge.Contains('\n')
                        && !Regex.IsMatch(badge, @"^[\d\s./:-]+$");
        HeroBadge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
        HeroBadgeText.Text = showBadge ? badge : "";

        HeroYear.Text = film.Year > 0 ? film.Year.ToString() : "—";
        HeroGenres.Text = string.IsNullOrWhiteSpace(film.Genres) ? film.Kind : film.Genres;
        HeroEpisodes.Text = film.Episodes > 0 ? $"全 {film.Episodes} 集" : "单片";
        var duration = LooksLikeDuration(film.Duration) ? film.Duration.Trim() : "—";
        HeroDuration.Text = duration;

        // 简介：quote 是排期噪声就用 description，两者都不可用就当没有简介。
        var quote = LooksLikeScheduleNoise(film.Quote) ? film.Description : film.Quote;
        if (LooksLikeScheduleNoise(quote))
        {
            quote = "";
        }
        quote = quote.Trim();
        HeroQuote.Text = quote.Length > 88 ? quote[..88] + "…" : quote;
        HeroQuote.Visibility = quote.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        // 放映单：没有数据的行直接折叠，不要留一排「—」。
        SideBigValue.Text = film.Year > 0 ? film.Year.ToString() : "—";
        SideBigLabel.Text = "YEAR";
        SideYearBlock.Visibility = film.Year > 0 ? Visibility.Visible : Visibility.Collapsed;

        var slot = film.Episodes > 0
            ? $"第 {film.CurrentEpisode} 集 / 共 {film.Episodes} 集"
            : "单片";
        SideSlotValue.Text = slot;
        SideSlotRow.Visibility = Visibility.Visible;

        SideDurationValue.Text = duration;
        SideDurationRow.Visibility = duration == "—" ? Visibility.Collapsed : Visibility.Visible;

        // 简介也折叠：订阅源没给可用文本就整块收掉，别留一片空白。
        SideQuoteText.Text = quote.Length > 48 ? quote[..48] + "…" : quote;
        SideQuoteBlock.Visibility = quote.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        SideCurrentTotal.Text = total > 0 ? $"01 / {total:00}" : "";
    }

    /// <summary>片库索引的标题跟着当前分类走，而不是永远写「片库」。</summary>
    private void UpdateSectionTitle(IReadOnlyList<CategoryDto>? categories = null)
    {
        var name = "片库";
        if (!string.IsNullOrWhiteSpace(_activeCategoryId) && _activeCategoryId != "all")
        {
            var list = categories ?? CatalogStore.Categories;
            var match = list.FirstOrDefault(c =>
                string.Equals(c.Id, _activeCategoryId, StringComparison.Ordinal));
            if (match is not null && !string.IsNullOrWhiteSpace(match.Name))
            {
                name = match.Name;
            }
        }
        HomeSectionTitle.Text = name;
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
        UpdateSectionTitle(categories);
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
        // 换分类 = 换一整套筛选器：旧分类的条件在新分类里没有意义，必须清空。
        _activeFilters.Clear();
        await ReloadCatalogAsync(categoryId);
    }

    /// <summary>按「分类 + 已选筛选」重载第 1 页。</summary>
    private async Task ReloadCatalogAsync(string? categoryId)
    {
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }
        if (_categoryLoading)
        {
            return;
        }

        _categoryLoading = true;
        var previousCategory = _activeCategoryId;
        _activeCategoryId = string.IsNullOrWhiteSpace(categoryId) ? _activeCategoryId : categoryId;
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        HomeIntro.Text = "正在从订阅源加载分类…";
        try
        {
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: 1)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, 1);
            ApplyResult(result, append: false);
            PageScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex)
        {
            _activeCategoryId = previousCategory;
            BuildCategoryChips(CatalogStore.Categories, previousCategory);
            HomeIntro.Text = $"加载分类失败：{ShortMessage(ex.Message)}";
        }
        finally
        {
            _categoryLoading = false;
        }
    }

    // ── 多维筛选 ─────────────────────────────────────────────────

    /// <summary>把 homeContent.filters 渲染成「每组一行 chip」；没有筛选器就整块隐藏。</summary>
    private void BuildFilterChips()
    {
        HomeFilterPanel.Children.Clear();
        if (_filters.Count == 0)
        {
            HomeFilterPanel.Visibility = Visibility.Collapsed;
            return;
        }
        HomeFilterPanel.Visibility = Visibility.Visible;

        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        foreach (var group in _filters)
        {
            var hasValue = _activeFilters.TryGetValue(group.Key, out var currentValue);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var label = new TextBlock
            {
                Text = group.Name,
                FontSize = 11,
                Foreground = muted,
                Width = 62,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            row.Children.Add(label);

            // 很多订阅自己就带一条「全部」（value 为空）。这时不要再补一个同名 chip，
            // 否则一行两个「全部」，用户分不清哪个是重置。
            var siteHasAll = group.Values.Any(v => string.IsNullOrWhiteSpace(v.Value));
            if (!siteHasAll)
            {
                row.Children.Add(MakeFilterChip("全部", group.Key, "", !hasValue));
            }
            foreach (var value in group.Values)
            {
                // 没选中任何条件时，value 为空的「全部」就是当前项
                var active = hasValue
                    ? string.Equals(currentValue, value.Value, StringComparison.Ordinal)
                    : string.IsNullOrWhiteSpace(value.Value);
                row.Children.Add(MakeFilterChip(value.Name, group.Key, value.Value, active));
            }

            HomeFilterPanel.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollMode = ScrollMode.Disabled,
                Content = row,
            });
        }
    }

    private Button MakeFilterChip(string label, string key, string value, bool active)
    {
        var button = new Button
        {
            Content = label,
            Tag = new FilterSelection(key, value),
            Padding = new Thickness(11, 3, 11, 4),
            FontSize = 11.5,
            CornerRadius = new CornerRadius(4),
            MinHeight = 0,
        };
        button.Click += FilterChip_Click;
        SetChipActive(button, active);
        return button;
    }

    private async void FilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not FilterSelection selection)
        {
            return;
        }
        if (selection.Value.Length == 0)
        {
            _activeFilters.Remove(selection.Key);
        }
        else
        {
            _activeFilters[selection.Key] = selection.Value;
        }
        await ReloadCatalogAsync(_activeCategoryId);
    }

    // ── 分页（滚动到底加载下一页，pagecount 截止）──────────────────

    private void PageScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_pageExhausted || _loadingMore || _categoryLoading)
        {
            return;
        }
        var scroll = PageScroll;
        if (scroll.ScrollableHeight <= 0)
        {
            return;
        }
        // 距底部还有 480px 时开始预取，滚到尽头时下一页已经在了。
        if (scroll.ScrollableHeight - scroll.VerticalOffset > 480)
        {
            return;
        }
        _ = LoadMoreAsync();
    }

    private async Task LoadMoreAsync()
    {
        if (_loadingMore || _categoryLoading || _pageExhausted)
        {
            return;
        }
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }

        _loadingMore = true;
        ShowLoadMore(true, "正在加载下一页…");
        try
        {
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var next = _page + 1;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: next)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, next);
            // 服务端可能夹回同一个 page（没有下一页了）：用条数为 0 或页码没前进判定到底。
            if (result.Films.Count == 0 || result.Page <= _page)
            {
                _pageExhausted = true;
                _pageCount = _page;
                ShowLoadMore(false, "");
                ShowFilms();
                return;
            }
            ApplyResult(result, append: true);
            HomeIntro.Text = $"已加载 {CatalogStore.Films.Count} 部 · 第 {_page}/{(_pageCount > 0 ? _pageCount.ToString() : "?")} 页";
        }
        catch (Exception ex)
        {
            HomeIntro.Text = "加载下一页失败：" + ShortMessage(ex.Message);
        }
        finally
        {
            _loadingMore = false;
            ShowLoadMore(false, "");
            UpdateLoadMoreHint();
        }
    }

    private void ShowLoadMore(bool busy, string text)
    {
        HomeLoadMoreRing.IsActive = busy;
        HomeLoadMoreText.Text = text;
        HomeLoadMore.Visibility = busy || text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateLoadMoreHint()
    {
        if (_pageExhausted)
        {
            ShowLoadMore(false, CatalogStore.Films.Count > 0 ? "已经到底了" : "");
            return;
        }
        if (_pageCount > 0)
        {
            HomeLoadMoreRing.IsActive = false;
            HomeLoadMoreText.Text = $"第 {_page}/{_pageCount} 页 · 继续下滑加载";
            HomeLoadMore.Visibility = Visibility.Visible;
            return;
        }
        ShowLoadMore(false, "");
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
            // 换站点 = 换整本目录：筛选条件与分页状态全部归零。
            _activeFilters.Clear();
            _filters = new List<FilterGroupDto>();
            _page = 1;
            _pageCount = 0;
            _pageExhausted = false;
            var result = await RealCatalogService.LoadHomeAsync(choice.Key);
            ApplyResult(result, append: false);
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
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: 1)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, 1);
            ApplyResult(result, append: false);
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

