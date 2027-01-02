using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 搜索页：对齐安卓 SearchScreen 的 UI 与功能。
/// 空查询是「热门搜索 + 搜索历史 + 豆瓣年度热门」；回车即跨源搜索，
/// 结果支持站点筛选、列表/缩略图切换（记住偏好），folder/cover 条目可进目录，action 条目执行原生动作。
/// </summary>
public sealed partial class SearchPage : Page
{
    private sealed record SearchSiteOption(string Key, string Name);

    private static readonly string[] DefaultHotWords =
    {
        "家业", "主角", "低智商犯罪", "苏超", "书卷一梦",
        "美人余", "藏海传", "长安的荔枝", "庆余年", "凡人修仙传",
    };

    private static readonly HttpClient DoubanHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
    };

    private static string _hotWordsDay = "";
    private static IReadOnlyList<string> _hotWordsCache = Array.Empty<string>();
    private static string _doubanHotDay = "";
    private static IReadOnlyList<DoubanHotVideo> _doubanHotCache = Array.Empty<DoubanHotVideo>();

    private readonly List<SearchSiteOption> _allSearchableSites = new();
    private int _configuredSiteCount;

    private string _keyword = "";
    private string _submittedKeyword = "";
    private bool _searching;
    private bool _searched;
    private bool _gridView;
    private string? _resultSiteKey;
    private CancellationTokenSource? _searchCts;
    private readonly object _resultGate = new();
    private readonly List<Film> _results = new();
    private string _message = "";
    private string? _pendingQuery;
    private IReadOnlyList<string> _hotWords = Array.Empty<string>();
    private IReadOnlyList<DoubanHotVideo> _doubanHot = Array.Empty<DoubanHotVideo>();
    private bool _doubanHotLoading;

    private readonly List<Film> _folderTrail = new();
    private List<Film> _folderItems = new();
    private bool _folderLoading;
    private bool _folderVisible;
    private int _folderEpoch;

    private DispatcherTimer? _toastTimer;

    public SearchPage()
    {
        InitializeComponent();
        Loaded += SearchPage_Loaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string query && !string.IsNullOrWhiteSpace(query))
        {
            _pendingQuery = query.Trim();
            _keyword = _pendingQuery;
            if (SearchBox is not null && SearchBox.Text != _pendingQuery)
            {
                SearchBox.Text = _pendingQuery;
            }
        }
    }

    /// <summary>手机遥控推送关键词：已打开的检索页也要立即搜。</summary>
    public void ApplyExternalQuery(string query)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0)
        {
            return;
        }
        _pendingQuery = query;
        _keyword = query;
        if (SearchBox is not null)
        {
            SearchBox.Text = query;
        }
        if (IsLoaded)
        {
            _pendingQuery = null;
            DoSearch(query);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _searchCts?.Cancel();
        _searchCts = null;
        _folderEpoch++;
        _toastTimer?.Stop();
        base.OnNavigatedFrom(e);
    }

    private void SearchPage_Loaded(object sender, RoutedEventArgs e)
    {
        _gridView = AppPrefs.Current.SearchGridView;
        _ = LoadSearchableSitesAsync();
        _ = LoadHotWordsAsync();
        _ = LoadDoubanHotAsync();
        if (!string.IsNullOrWhiteSpace(_pendingQuery))
        {
            var query = _pendingQuery;
            _pendingQuery = null;
            DoSearch(query);
        }
        else if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            DoSearch(SearchBox.Text);
        }
        else
        {
            UpdateSearchState();
            // 打开检索页（空查询）时后台预热可搜索站点：首页已经预热过的话这里是空操作。
            _ = RealCatalogService.WarmSearchSitesAsync();
        }
    }

    // ── 搜索框 ───────────────────────────────────────────────────────────
    private void SearchBox_Loaded(object sender, RoutedEventArgs e)
    {
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SearchFrame.BorderBrush = (Brush)Application.Current.Resources["AndroidBrandBrush"];
        SearchFrame.Background = (Brush)Application.Current.Resources["AndroidSurfaceElevatedBrush"];
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SearchFrame.BorderBrush = (Brush)Application.Current.Resources["AndroidHairlineStrongBrush"];
        SearchFrame.Background = (Brush)Application.Current.Resources["AndroidSurfaceBrush"];
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var raw = SearchBox.Text ?? "";
        if (SearchButton is not null)
        {
            SearchButton.IsEnabled = raw.Trim().Length > 0;
        }
        _keyword = raw.Trim();
        if (raw.Length == 0)
        {
            ResetToDiscovery();
        }
        else
        {
            UpdateSearchState();
        }
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            DoSearch(SearchBox.Text);
        }
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        var query = (SearchBox.Text ?? "").Trim();
        if (query.Length == 0)
        {
            SearchBox.Focus(FocusState.Programmatic);
            ShowToast("先输入片名，再点搜索");
            return;
        }
        SearchBox.Focus(FocusState.Programmatic);
        DoSearch(query);
    }

    private void KeyboardHint_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus(FocusState.Programmatic);
        ShowToast("直接输入片名，按回车搜索");
    }

    // ── 可搜索站点（对齐安卓 playable && declaredSearch；不再提供站点点选过滤）──
    private async Task LoadSearchableSitesAsync()
    {
        try
        {
            var config = await TvBoxConfigService.LoadAsync();
            var list = config.Sites
                .Where(s => s.Type == 3 && s.Searchable && !string.IsNullOrWhiteSpace(s.Key))
                .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new SearchSiteOption(g.Key, string.IsNullOrWhiteSpace(g.First().CleanName) ? g.Key : g.First().CleanName))
                .ToList();
            DispatcherQueue.TryEnqueue(() =>
            {
                _configuredSiteCount = config.Sites.Count;
                _allSearchableSites.Clear();
                _allSearchableSites.AddRange(list);
                UpdateSearchState();
            });
        }
        catch
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _configuredSiteCount = 0;
                _allSearchableSites.Clear();
                UpdateSearchState();
            });
        }
    }

    private List<SearchSiteOption> ActiveSearchableSites()
    {
        return _allSearchableSites.ToList();
    }

    // ── 豆瓣热词（对齐安卓 DoubanApi.hotWords：取 subjects[].title，失败用 TVBox 兜底词）──
    private async Task LoadHotWordsAsync()
    {
        var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (_hotWordsDay == today && _hotWordsCache.Count > 0)
        {
            _hotWords = _hotWordsCache;
            RefreshDiscovery();
            return;
        }
        IReadOnlyList<string> words = DefaultHotWords;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://movie.douban.com/j/search_subjects?type=tv&tag=%E7%83%AD%E9%97%A8&sort=recommend&page_limit=20&page_start=0");
            request.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36");
            request.Headers.TryAddWithoutValidation("Referer", "https://www.douban.com/");
            using var response = await DoubanHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                var parsed = new List<string>();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("subjects", out var subjects) && subjects.ValueKind == JsonValueKind.Array)
                {
                    foreach (var subject in subjects.EnumerateArray())
                    {
                        if (subject.ValueKind == JsonValueKind.Object &&
                            subject.TryGetProperty("title", out var titleNode) &&
                            titleNode.ValueKind == JsonValueKind.String)
                        {
                            var title = (titleNode.GetString() ?? "").Trim();
                            if (title.Length > 0 && !parsed.Contains(title, StringComparer.Ordinal))
                            {
                                parsed.Add(title);
                            }
                            if (parsed.Count >= 12)
                            {
                                break;
                            }
                        }
                    }
                }
                if (parsed.Count > 0)
                {
                    words = parsed;
                    _hotWordsCache = parsed;
                    _hotWordsDay = today;
                }
            }
        }
        catch
        {
            // 热词接口失败不打断搜索，直接用 TVBox 内置兜底词。
        }
        _hotWords = words;
        DispatcherQueue.TryEnqueue(RefreshDiscovery);
    }

    // ── 豆瓣年度热门（对齐安卓 DoubanApi.yearlyHot；从「我的」页迁到搜索页）──
    private async Task LoadDoubanHotAsync()
    {
        var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (_doubanHotDay == today && _doubanHotCache.Count > 0)
        {
            _doubanHot = _doubanHotCache;
            _doubanHotLoading = false;
            DispatcherQueue.TryEnqueue(RefreshDiscovery);
            return;
        }
        _doubanHotLoading = true;
        DispatcherQueue.TryEnqueue(RefreshDiscovery);
        try
        {
            _doubanHot = await DoubanHotService.YearlyHotAsync();
            if (_doubanHot.Count > 0)
            {
                _doubanHotCache = _doubanHot;
                _doubanHotDay = today;
            }
        }
        catch
        {
            _doubanHot = _doubanHotCache;
        }
        _doubanHotLoading = false;
        DispatcherQueue.TryEnqueue(RefreshDiscovery);
    }

    // ── 搜索历史（最新在前、去重、最多 8 条，对齐安卓 search.history）──
    private void AddSearchHistory(string keyword)
    {
        var kw = keyword.Trim();
        if (kw.Length == 0)
        {
            return;
        }
        var next = new List<string> { kw };
        next.AddRange((AppPrefs.Current.SearchHistory ?? new List<string>())
            .Where(x => !string.Equals(x, kw, StringComparison.OrdinalIgnoreCase)));
        AppPrefs.Current.SearchHistory = next.Take(8).ToList();
        AppPrefs.Save();
    }

    private void RemoveSearchHistory(string keyword)
    {
        AppPrefs.Current.SearchHistory = (AppPrefs.Current.SearchHistory ?? new List<string>())
            .Where(x => !string.Equals(x, keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
        AppPrefs.Save();
        RefreshDiscovery();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.SearchHistory = new List<string>();
        AppPrefs.Save();
        RefreshDiscovery();
    }

    // ── 搜索主流程 ───────────────────────────────────────────────────────
    private void ResetToDiscovery()
    {
        _searchCts?.Cancel();
        _searchCts = null;
        _searching = false;
        _searched = false;
        _submittedKeyword = "";
        lock (_resultGate)
        {
            _results.Clear();
        }
        _resultSiteKey = null;
        _folderEpoch++;
        _folderTrail.Clear();
        _folderItems = new List<Film>();
        _folderLoading = false;
        _folderVisible = false;
        SetMessage("");
        UpdateSearchState();
    }

    private async void DoSearch(string raw)
    {
        var kw = (raw ?? "").Trim();
        if (kw.Length == 0)
        {
            return;
        }
        _searchCts?.Cancel();
        _searchCts = null;
        if (!string.Equals(SearchBox.Text, kw, StringComparison.Ordinal))
        {
            _keyword = kw;
            SearchBox.Text = kw;
        }
        _submittedKeyword = kw;
        _searched = true;
        _resultSiteKey = null;
        _folderEpoch++;
        _folderTrail.Clear();
        _folderItems = new List<Film>();
        _folderLoading = false;
        _folderVisible = false;
        lock (_resultGate)
        {
            _results.Clear();
        }

        var active = ActiveSearchableSites();
        if (active.Count == 0)
        {
            _searching = false;
            SetMessage("当前没有可搜索的站点，请先在源配置里添加订阅");
            UpdateSearchState();
            return;
        }
        SetMessage("");
        AddSearchHistory(kw);
        _gridView = AppPrefs.Current.SearchGridView;

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _searchCts = cts;
        _searching = true;
        UpdateSearchState();

        try
        {
            await RealCatalogService.SearchAllAsync(
                kw,
                film =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    // 跨站结果不在首页片库里：登记进 CatalogStore，详情页才找得到这条 id。
                    CatalogStore.Register(film);
                    lock (_resultGate)
                    {
                        _results.Add(film);
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested)
                        {
                            return;
                        }
                        UpdateSearchState();
                    });
                },
                onSiteDone: null,
                cancellationToken: token,
                onSiteReport: null,
                selectedSiteKeys: null,
                onPostersReady: _ =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            UpdateSearchState();
                        }
                    });
                });
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            _searching = false;
            _searchCts = null;
            SetMessage("搜索出错：" + ShortMessage(ex.Message));
            UpdateSearchState();
            return;
        }
        if (token.IsCancellationRequested)
        {
            return;
        }
        _searching = false;
        _searchCts = null;
        UpdateSearchState();
    }

    private void SetMessage(string? message)
    {
        _message = message ?? "";
        SearchMessage.Text = _message;
        SearchMessage.Visibility = _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ShortMessage(string? message)
    {
        var text = (message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length > 80 ? text[..80] + "…" : text;
    }

    private void UpdateSearchState()
    {
        if ((SearchBox.Text ?? "").Trim().Length == 0)
        {
            ShowDiscovery();
            return;
        }
        if (_folderVisible)
        {
            ShowFolder();
            return;
        }
        int count;
        lock (_resultGate)
        {
            count = _results.Count;
        }
        if (_searching && count == 0)
        {
            ShowSearching();
            return;
        }
        if (count > 0)
        {
            ShowResults();
            return;
        }
        if (_searching)
        {
            ShowSearching();
            return;
        }
        if (_searched)
        {
            ShowNoResults();
            return;
        }
        ShowTypingHint();
    }

    private void HideAllContent()
    {
        DiscoveryScroll.Visibility = Visibility.Collapsed;
        SearchingPanel.Visibility = Visibility.Collapsed;
        ResultsPanel.Visibility = Visibility.Collapsed;
        NoResultsPanel.Visibility = Visibility.Collapsed;
        FolderPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowDiscovery()
    {
        HideAllContent();
        DiscoveryScroll.Visibility = Visibility.Visible;
        RefreshDiscovery();
    }

    private void ShowSearching()
    {
        HideAllContent();
        SearchingPanel.Visibility = Visibility.Visible;
        SearchingText.Text = $"正在跨源检索「{_submittedKeyword}」…";
        if (SkeletonRows.Children.Count == 0)
        {
            BuildSkeletonRows();
        }
    }

    private void ShowResults()
    {
        HideAllContent();
        ResultsPanel.Visibility = Visibility.Visible;
        RenderResults();
    }

    private void ShowNoResults()
    {
        HideAllContent();
        NoResultsPanel.Visibility = Visibility.Visible;
        NoResultsTitle.Text = $"没有搜到「{_submittedKeyword}」";
        NoResultsDesc.Text = "试试片名全称，或在源配置里换一个站点";
    }

    private void ShowTypingHint()
    {
        HideAllContent();
        NoResultsPanel.Visibility = Visibility.Visible;
        NoResultsTitle.Text = "按回车搜索全站影视";
        var active = ActiveSearchableSites();
        NoResultsDesc.Text = active.Count > 0
            ? $"将在 {active.Count} 个可搜索站点中查找…"
            : "当前没有可搜索的站点，请先在源配置里添加订阅";
    }

    private void ShowFolder()
    {
        HideAllContent();
        FolderPanel.Visibility = Visibility.Visible;
        RenderFolder();
    }

    private void BuildSkeletonRows()
    {
        SkeletonRows.Children.Clear();
        var surface = (Brush)Application.Current.Resources["AndroidSurfaceBrush"];
        var surface2 = (Brush)Application.Current.Resources["AndroidSurfaceElevatedBrush"];
        var line = (Brush)Application.Current.Resources["AndroidHairlineBrush"];
        var lineStrong = (Brush)Application.Current.Resources["AndroidHairlineStrongBrush"];
        for (var i = 0; i < 5; i++)
        {
            var cover = new Border
            {
                Width = 58,
                Height = 72,
                CornerRadius = new CornerRadius(8),
                Background = surface2,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
            lines.Children.Add(new Border
            {
                Height = 12,
                Width = 240,
                CornerRadius = new CornerRadius(4),
                Background = lineStrong,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            lines.Children.Add(new Border
            {
                Height = 10,
                Width = 160,
                CornerRadius = new CornerRadius(4),
                Background = line,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            var row = new Grid { ColumnSpacing = 11 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(cover);
            Grid.SetColumn(lines, 1);
            row.Children.Add(lines);
            SkeletonRows.Children.Add(new Border
            {
                Height = 92,
                Background = surface,
                BorderBrush = line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10),
                Child = row,
            });
        }
    }

    // ── 空查询发现区 ─────────────────────────────────────────────────────
    private void RefreshDiscovery()
    {
        var paper = (Brush)Application.Current.Resources["AndroidTextPrimaryBrush"];
        var muted = (Brush)Application.Current.Resources["AndroidTextSecondaryBrush"];
        var faint = (Brush)Application.Current.Resources["AndroidTextTertiaryBrush"];
        var surface = (Brush)Application.Current.Resources["AndroidSurfaceBrush"];
        var surface2 = (Brush)Application.Current.Resources["AndroidSurfaceElevatedBrush"];
        var line = (Brush)Application.Current.Resources["AndroidHairlineBrush"];
        var sans = (FontFamily)Application.Current.Resources["SansFont"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];
        var iconFont = (FontFamily)Application.Current.Resources["IconFont"];

        // 热门搜索
        HotWordsPanel.Children.Clear();
        HotSection.Visibility = _hotWords.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var word in _hotWords.Take(12))
        {
            var label = word;
            var chip = new Button
            {
                Content = label,
                FontFamily = sans,
                FontSize = 12,
                Foreground = muted,
                Background = surface,
                BorderBrush = line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(12, 6, 12, 6),
                MinHeight = 0,
                Height = 30,
            };
            chip.Click += (_, _) =>
            {
                SearchBox.Text = label;
                DoSearch(label);
            };
            HotWordsPanel.Children.Add(chip);
        }

        // 搜索历史（标签可点搜索；右侧 × 删除单条）
        var history = AppPrefs.Current.SearchHistory ?? new List<string>();
        HistorySection.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Children.Clear();
        foreach (var item in history)
        {
            var q = item;
            var chipRow = new StackPanel { Orientation = Orientation.Horizontal };
            var textButton = new Button
            {
                Content = q,
                FontFamily = sans,
                FontSize = 12,
                Foreground = muted,
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 0, 4, 0),
                Height = 28,
                MinHeight = 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            textButton.Click += (_, _) =>
            {
                SearchBox.Text = q;
                DoSearch(q);
            };
            var removeButton = new Button
            {
                Content = new FontIcon
                {
                    Glyph = "\uE711",
                    FontFamily = iconFont,
                    FontSize = 10,
                    Foreground = faint,
                },
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 0, 2, 0),
                MinHeight = 0,
            };
            AutomationProperties.SetName(removeButton, $"删除搜索历史 {q}");
            removeButton.Click += (_, _) => RemoveSearchHistory(q);
            chipRow.Children.Add(textButton);
            chipRow.Children.Add(removeButton);
            HistoryPanel.Children.Add(new Border
            {
                Height = 30,
                Background = surface,
                BorderBrush = line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                Child = chipRow,
            });
        }

        // 豆瓣年度热门（从「我的」页迁到搜索页）
        DoubanHotPanel.Children.Clear();
        var showDouban = _doubanHotLoading || _doubanHot.Count > 0;
        DoubanHotSection.Visibility = showDouban ? Visibility.Visible : Visibility.Collapsed;
        DoubanHotLoadingText.Visibility = _doubanHotLoading ? Visibility.Visible : Visibility.Collapsed;
        if (showDouban)
        {
            RenderDoubanHot();
        }

        // 没有历史时的引导空态
        DiscoveryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_allSearchableSites.Count > 0)
        {
            DiscoveryEmptyText.Text = $"已接入 {_allSearchableSites.Count} 个站点，输入片名开始";
        }
        else if (_configuredSiteCount == 0)
        {
            DiscoveryEmptyText.Text = "先在源配置里添加 TVBox / 影视仓订阅";
        }
        else
        {
            DiscoveryEmptyText.Text = "当前没有可搜索的站点，请先在源配置里添加订阅";
        }
    }

    /// <summary>渲染豆瓣年度热门横向海报：点击片名立即跨源搜索。</summary>
    private void RenderDoubanHot()
    {
        var paper = (Brush)Application.Current.Resources["AndroidTextPrimaryBrush"];
        var muted = (Brush)Application.Current.Resources["AndroidTextSecondaryBrush"];
        var surface2 = (Brush)Application.Current.Resources["AndroidSurfaceElevatedBrush"];
        var line = (Brush)Application.Current.Resources["AndroidHairlineBrush"];
        var sans = (FontFamily)Application.Current.Resources["SansFont"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];
        DoubanHotPanel.Children.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var video in _doubanHot)
        {
            if (!seen.Add(string.IsNullOrWhiteSpace(video.Url) ? video.Title : video.Url)) continue;
            var title = video.Title;
            var button = new Button
            {
                Width = 108,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            AutomationProperties.SetName(button, title);
            var stack = new StackPanel { Spacing = 6 };
            var cover = new Grid { Height = 160 };
            cover.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = surface2,
                BorderBrush = line,
                BorderThickness = new Thickness(1),
            });
            var imageSource = LoadLocalPoster(video.PosterPath);
            if (imageSource is not null)
            {
                cover.Children.Add(new Image
                {
                    Source = imageSource,
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                });
            }
            stack.Children.Add(cover);
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontFamily = sans,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = paper,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
            });
            if (!string.IsNullOrWhiteSpace(video.Rate))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = video.Rate,
                    FontFamily = mono,
                    FontSize = 10,
                    Foreground = muted,
                });
            }
            button.Content = stack;
            button.Click += (_, _) =>
            {
                SearchBox.Text = title;
                DoSearch(title);
            };
            DoubanHotPanel.Children.Add(button);
        }
    }

    private static ImageSource? LoadLocalPoster(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            return new BitmapImage { UriSource = new Uri(path, UriKind.Absolute), DecodePixelWidth = 216 };
        }
        catch
        {
            return null;
        }
    }

    // ── 结果工具条 / 列表 / 网格 ─────────────────────────────────────────
    private List<Film> ResultsSnapshot()
    {
        lock (_resultGate)
        {
            return _results.ToList();
        }
    }

    private sealed record SiteGroup(string Key, string Name, int Count);

    private static List<SiteGroup> BuildSiteGroups(List<Film> all)
    {
        return all
            .GroupBy(f => f.RealSiteKey ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => new SiteGroup(
                g.Key,
                g.Select(f => f.SourceName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                    ?? (string.IsNullOrWhiteSpace(g.Key) ? "未知站点" : g.Key),
                g.Count()))
            .ToList();
    }

    private void RenderResults()
    {
        var all = ResultsSnapshot();
        var groups = BuildSiteGroups(all);
        if (_resultSiteKey is not null && groups.All(g => !string.Equals(g.Key, _resultSiteKey, StringComparison.OrdinalIgnoreCase)))
        {
            _resultSiteKey = null;
        }
        var visible = _resultSiteKey is null
            ? all
            : all.Where(f => string.Equals(f.RealSiteKey ?? "", _resultSiteKey, StringComparison.OrdinalIgnoreCase)).ToList();
        var vms = visible.Select(f => new SearchResultVm(f)).ToList();
        ResultList.ItemsSource = vms;
        ResultGrid.ItemsSource = vms;
        ResultList.Visibility = _gridView ? Visibility.Collapsed : Visibility.Visible;
        ResultGrid.Visibility = _gridView ? Visibility.Visible : Visibility.Collapsed;
        ViewToggleButton.Content = _gridView ? "列表" : "缩略图";

        ResultSummary.Text = _resultSiteKey is null
            ? $"找到 {all.Count} 个结果"
            : $"筛选后 {visible.Count} / {all.Count} 个结果";
        ResultProgress.IsActive = _searching;
        ResultProgress.Visibility = _searching ? Visibility.Visible : Visibility.Collapsed;

        // 横向布局对齐安卓：结果来自多个站点时，站点筛选固定在左侧栏，不再用顶部下拉。
        var showSidebar = groups.Count > 1;
        SiteFilterSidebar.Visibility = showSidebar ? Visibility.Visible : Visibility.Collapsed;
        if (showSidebar)
        {
            RenderSiteFilterSidebar(all, groups);
        }
        else
        {
            SiteFilterRows.Children.Clear();
        }
    }

    private void RenderSiteFilterSidebar(List<Film> all, List<SiteGroup> groups)
    {
        SiteFilterHeaderCount.Text = $"{groups.Count} 个站点";
        SiteFilterRows.Children.Clear();
        AddSiteFilterRow(null, "全部站点", all.Count, _resultSiteKey is null);
        foreach (var group in groups)
        {
            AddSiteFilterRow(group.Key, AndroidSiteName(group.Name), group.Count,
                string.Equals(_resultSiteKey, group.Key, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void AddSiteFilterRow(string? key, string name, int count, bool selected)
    {
        var brand = (Brush)Application.Current.Resources["AndroidBrandBrush"];
        var brandSoft = (Brush)Application.Current.Resources["AndroidBrandSoftBrush"];
        var secondary = (Brush)Application.Current.Resources["AndroidTextSecondaryBrush"];
        var tertiary = (Brush)Application.Current.Resources["AndroidTextTertiaryBrush"];
        var dotMuted = (Brush)Application.Current.Resources["AndroidHairlineStrongBrush"];
        var sans = (FontFamily)Application.Current.Resources["SansFont"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];

        var rowGrid = new Grid { ColumnSpacing = 8 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.Children.Add(new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = selected ? brand : dotMuted,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var label = new TextBlock
        {
            Text = name,
            FontFamily = sans,
            FontSize = 12.5,
            Foreground = selected ? brand : secondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        Grid.SetColumn(label, 1);
        rowGrid.Children.Add(label);
        var countText = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture),
            FontFamily = mono,
            FontSize = 10.5,
            Foreground = tertiary,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(countText, 2);
        rowGrid.Children.Add(countText);

        var row = new Button
        {
            Height = 40,
            MinHeight = 0,
            Padding = new Thickness(10, 8, 10, 8),
            Background = selected ? brandSoft : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = rowGrid,
        };
        AutomationProperties.SetName(row, $"{name}，{count} 条结果");
        row.Click += (_, _) =>
        {
            _resultSiteKey = key;
            RenderResults();
        };
        SiteFilterRows.Children.Add(row);
    }

    private void ViewToggle_Click(object sender, RoutedEventArgs e)
    {
        _gridView = !_gridView;
        AppPrefs.Current.SearchGridView = _gridView;
        AppPrefs.Save();
        RenderResults();
    }

    // ── 打开结果 / 目录 / 原生动作 ────────────────────────────────────────
    private async void Result_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchResultVm vm)
        {
            await HandleOpenAsync(vm.Film);
        }
    }

    private async Task HandleOpenAsync(Film film)
    {
        if (!string.IsNullOrWhiteSpace(film.Action))
        {
            ShowToast($"正在执行「{film.Title}」…");
            await CloudDriveActions.HandleAsync(this, film.Action, film.RealSiteKey);
            ShowToast($"已执行「{film.Title}」");
            return;
        }
        if (string.Equals(film.Tag, "folder", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(film.Tag, "cover", StringComparison.OrdinalIgnoreCase))
        {
            await OpenFolderAsync(film);
            return;
        }
        CatalogStore.Register(film);
        App.MainWindow?.OpenFilmDetail(film.Id);
    }

    private async Task OpenFolderAsync(Film folder)
    {
        _folderTrail.Add(folder);
        _folderVisible = true;
        _folderItems = new List<Film>();
        _folderLoading = true;
        UpdateSearchState();
        await LoadFolderAsync(folder);
    }

    private async Task LoadFolderAsync(Film folder)
    {
        var epoch = ++_folderEpoch;
        _folderLoading = true;
        _folderItems = new List<Film>();
        if (_folderVisible)
        {
            UpdateSearchState();
        }
        if (string.IsNullOrWhiteSpace(folder.RealSiteKey) || string.IsNullOrWhiteSpace(folder.RealItemId))
        {
            _folderLoading = false;
            ShowToast($"找不到目录「{folder.Title}」所属的站点");
            return;
        }
        try
        {
            var result = await RealCatalogService.LoadCategoryAsync(folder.RealSiteKey!, folder.RealItemId!, null, 1);
            if (epoch != _folderEpoch)
            {
                return;
            }
            foreach (var film in result.Films)
            {
                CatalogStore.Register(film);
            }
            _folderItems = result.Films.ToList();
            _folderLoading = false;
            UpdateSearchState();
            if (_folderItems.Count == 0)
            {
                ShowToast($"「{folder.Title}」为空或需要登录");
            }
        }
        catch (Exception ex)
        {
            if (epoch != _folderEpoch)
            {
                return;
            }
            _folderItems = new List<Film>();
            _folderLoading = false;
            UpdateSearchState();
            ShowToast($"「{folder.Title}」加载失败：{ShortMessage(ex.Message)}");
        }
    }

    private void RenderFolder()
    {
        var folder = _folderTrail.LastOrDefault();
        FolderTitle.Text = folder?.Title ?? "";
        FolderSubtitle.Text = _folderLoading ? "加载中…" : $"共 {_folderItems.Count} 项";
        FolderProgress.IsActive = _folderLoading;
        var vms = _folderItems.Select(f => new SearchResultVm(f)).ToList();
        FolderList.ItemsSource = vms;
        FolderList.Visibility = vms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var showEmpty = _folderLoading || vms.Count == 0;
        FolderEmptyPanel.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (showEmpty)
        {
            FolderEmptyTitle.Text = _folderLoading ? "正在加载目录…" : "目录为空";
            FolderEmptyDesc.Text = _folderLoading ? "稍候…" : "该目录没有内容，或需要先在对应站点登录";
        }
    }

    private async void FolderBack_Click(object sender, RoutedEventArgs e)
    {
        await FolderBackAsync();
    }

    private async Task FolderBackAsync()
    {
        if (_folderTrail.Count == 0)
        {
            return;
        }
        _folderEpoch++;
        _folderTrail.RemoveAt(_folderTrail.Count - 1);
        if (_folderTrail.Count == 0)
        {
            _folderItems = new List<Film>();
            _folderLoading = false;
            _folderVisible = false;
            UpdateSearchState();
            return;
        }
        await LoadFolderAsync(_folderTrail[^1]);
    }

    private async void Folder_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchResultVm vm)
        {
            await HandleOpenAsync(vm.Film);
        }
    }

    /// <summary>安卓站点展示名：🍓糯米 | 秒播（Windows CleanName 的「 · 」统一还原成「 | 」）。</summary>
    internal static string AndroidSiteName(string? sourceName)
    {
        var raw = (sourceName ?? "").Trim();
        raw = raw.Replace("┃", " | ").Replace("｜", " | ").Replace(" · ", " | ");
        return raw;
    }

    // ── 轻提示 ──────────────────────────────────────────────────────────
    private void ShowToast(string text)
    {
        SearchToastText.Text = text;
        SearchToast.Visibility = Visibility.Visible;
        if (_toastTimer is null)
        {
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2300) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer?.Stop();
                SearchToast.Visibility = Visibility.Collapsed;
            };
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }
}

/// <summary>搜索结果视图模型（列表行与缩略图卡片共用，字段对齐安卓 VodItem 的展示字段）。</summary>
public sealed class SearchResultVm
{
    public SearchResultVm(Film film)
    {
        Film = film;
        Cover = film.PosterSource;
        Title = film.Title;

        var metaParts = new List<string>();
        if (film.Year > 0)
        {
            metaParts.Add(film.Year.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(film.Region))
        {
            metaParts.Add(film.Region.Trim());
        }
        if (!string.IsNullOrWhiteSpace(film.CategoryName))
        {
            metaParts.Add(film.CategoryName.Trim());
        }
        if (!string.IsNullOrWhiteSpace(film.Remarks))
        {
            metaParts.Add(film.Remarks.Trim());
        }
        Meta = string.Join(" · ", metaParts);
        MetaVisibility = Meta.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        Site = SearchPage.AndroidSiteName(film.SourceName);
        SiteVisibility = string.IsNullOrWhiteSpace(Site) ? Visibility.Collapsed : Visibility.Visible;
        ScoreText = film.Score > 0 ? film.Score.ToString("0.0", CultureInfo.InvariantCulture) : "";
        ScoreVisibility = film.Score > 0 ? Visibility.Visible : Visibility.Collapsed;

        var cardParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(film.Remarks))
        {
            cardParts.Add(film.Remarks.Trim());
        }
        if (!string.IsNullOrWhiteSpace(film.SourceName))
        {
            cardParts.Add(SearchPage.AndroidSiteName(film.SourceName));
        }
        CardMeta = string.Join(" · ", cardParts);
        CardMetaVisibility = CardMeta.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public Film Film { get; }
    public ImageSource? Cover { get; }
    public string Title { get; }
    public string Meta { get; }
    public Visibility MetaVisibility { get; }
    public string Site { get; }
    public Visibility SiteVisibility { get; }
    public string ScoreText { get; }
    public Visibility ScoreVisibility { get; }
    public string CardMeta { get; }
    public Visibility CardMetaVisibility { get; }
}
