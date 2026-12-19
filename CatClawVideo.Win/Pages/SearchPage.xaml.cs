using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 搜索页：对齐安卓 SearchScreen 的 UI 与功能。
/// 空查询是「豆瓣热门搜索 + 搜索历史 + 可搜索站点」；回车即跨源搜索，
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

    private readonly List<SearchSiteOption> _allSearchableSites = new();
    private readonly HashSet<string> _selectedSiteKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _configuredSiteCount;
    private bool _configuredStateLoaded;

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
        DispatcherQueue.TryEnqueue(() => CollapseBuiltInClear(SearchBox));
        _ = LoadSearchableSitesAsync();
        _ = LoadHotWordsAsync();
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
        DispatcherQueue.TryEnqueue(() => CollapseBuiltInClear(SearchBox));
    }

    private static void CollapseBuiltInClear(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && button.Name == "DeleteButton")
            {
                button.Visibility = Visibility.Collapsed;
                return;
            }
            CollapseBuiltInClear(child);
        }
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SearchFrame.BorderBrush = (Brush)Resources["AndroidBrandBrush"];
        SearchFrame.Background = (Brush)Resources["AndroidSurfaceElevatedBrush"];
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SearchFrame.BorderBrush = (Brush)Resources["AndroidHairlineStrongBrush"];
        SearchFrame.Background = (Brush)Resources["AndroidSurfaceBrush"];
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var raw = SearchBox.Text ?? "";
        ClearButton.Visibility = raw.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DispatcherQueue.TryEnqueue(() => CollapseBuiltInClear(SearchBox));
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

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void KeyboardHint_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus(FocusState.Programmatic);
        ShowToast("直接输入片名，按回车搜索");
    }

    // ── 可搜索站点（对齐安卓 playable && declaredSearch + search.siteKeys 偏好）──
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
                _configuredStateLoaded = true;
                _allSearchableSites.Clear();
                _allSearchableSites.AddRange(list);
                var allKeys = _allSearchableSites.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _selectedSiteKeys.Clear();
                foreach (var key in AppPrefs.Current.SearchSiteKeys)
                {
                    if (allKeys.Contains(key))
                    {
                        _selectedSiteKeys.Add(key);
                    }
                }
                if (_selectedSiteKeys.Count >= allKeys.Count && allKeys.Count > 0)
                {
                    _selectedSiteKeys.Clear();
                    AppPrefs.Current.SearchSiteKeys = new List<string>();
                    AppPrefs.Save();
                }
                else if (!_selectedSiteKeys.SetEquals(AppPrefs.Current.SearchSiteKeys))
                {
                    AppPrefs.Current.SearchSiteKeys = _selectedSiteKeys.ToList();
                    AppPrefs.Save();
                }
                UpdateSearchState();
            });
        }
        catch
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _configuredSiteCount = 0;
                _configuredStateLoaded = true;
                _allSearchableSites.Clear();
                _selectedSiteKeys.Clear();
                UpdateSearchState();
            });
        }
    }

    private List<SearchSiteOption> ActiveSearchableSites()
    {
        if (_selectedSiteKeys.Count == 0)
        {
            return _allSearchableSites.ToList();
        }
        var picked = _allSearchableSites.Where(s => _selectedSiteKeys.Contains(s.Key)).ToList();
        return picked.Count > 0 ? picked : _allSearchableSites.ToList();
    }

    private void ToggleSearchSite(string key)
    {
        if (_allSearchableSites.Count == 0)
        {
            return;
        }
        var allKeys = _allSearchableSites.Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var current = _selectedSiteKeys.Count == 0
            ? new HashSet<string>(allKeys, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(_selectedSiteKeys.Where(allKeys.Contains), StringComparer.OrdinalIgnoreCase);
        if (!current.Add(key))
        {
            current.Remove(key);
        }
        if (current.Count == 0)
        {
            ShowToast("至少保留一个搜索站点");
            return;
        }
        _selectedSiteKeys.Clear();
        if (current.Count == allKeys.Count)
        {
            AppPrefs.Current.SearchSiteKeys = new List<string>();
        }
        else
        {
            foreach (var k in current)
            {
                _selectedSiteKeys.Add(k);
            }
            AppPrefs.Current.SearchSiteKeys = _selectedSiteKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        }
        AppPrefs.Save();
        RefreshDiscovery();
    }

    private void SelectAllSites_Click(object sender, RoutedEventArgs e)
    {
        _selectedSiteKeys.Clear();
        AppPrefs.Current.SearchSiteKeys = new List<string>();
        AppPrefs.Save();
        RefreshDiscovery();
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
                selectedSiteKeys: _selectedSiteKeys.Count == 0 ? null : _selectedSiteKeys.ToList(),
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
        var surface = (Brush)Resources["AndroidSurfaceBrush"];
        var surface2 = (Brush)Resources["AndroidSurfaceElevatedBrush"];
        var line = (Brush)Resources["AndroidHairlineBrush"];
        var lineStrong = (Brush)Resources["AndroidHairlineStrongBrush"];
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
        var paper = (Brush)Resources["AndroidTextPrimaryBrush"];
        var muted = (Brush)Resources["AndroidTextSecondaryBrush"];
        var faint = (Brush)Resources["AndroidTextTertiaryBrush"];
        var surface = (Brush)Resources["AndroidSurfaceBrush"];
        var surface2 = (Brush)Resources["AndroidSurfaceElevatedBrush"];
        var line = (Brush)Resources["AndroidHairlineBrush"];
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

        // 可搜索站点（点击切换是否参与搜索；所选集合等于全部时存空 = 全选）
        var active = ActiveSearchableSites();
        SitesSection.Visibility = _configuredStateLoaded ? Visibility.Visible : Visibility.Collapsed;
        SearchableSitesCount.Text = _selectedSiteKeys.Count == 0
            ? $"{_allSearchableSites.Count} SOURCES"
            : $"{active.Count}/{_allSearchableSites.Count} SOURCES";
        SearchableSitesCount.FontFamily = mono;
        SelectAllSitesButton.Visibility = _selectedSiteKeys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchSitesPanel.Children.Clear();
        var activeBorder = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x99, 0xFF, 0x6B, 0x35));
        // 与安卓一致：站点多时不铺整面 chip 墙，最多展示前 16 个。
        foreach (var site in _allSearchableSites.Take(16))
        {
            var key = site.Key;
            var isActive = _selectedSiteKeys.Count == 0 || _selectedSiteKeys.Contains(key);
            var chip = new Button
            {
                Content = AndroidSiteName(site.Name),
                FontFamily = sans,
                FontSize = 10.5,
                Foreground = isActive ? paper : faint,
                Background = isActive ? surface2 : surface,
                BorderBrush = isActive ? activeBorder : line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 5, 9, 5),
                MinHeight = 0,
            };
            chip.Click += (_, _) => ToggleSearchSite(key);
            SearchSitesPanel.Children.Add(chip);
        }
        if (_allSearchableSites.Count == 0)
        {
            SitesHintText.Text = "当前订阅没有声明站内搜索接口，仍可尝试搜索（部分站点会兜底检索）。";
        }
        else
        {
            SitesHintText.Text = "点击站点可切换是否参与本次搜索";
        }

        // 没有历史时的引导空态
        DiscoveryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (active.Count > 0)
        {
            DiscoveryEmptyText.Text = $"已接入 {active.Count} 个可搜索站点，输入片名开始";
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
        var brand = (Brush)Resources["AndroidBrandBrush"];
        var brandSoft = (Brush)Resources["AndroidBrandSoftBrush"];
        var secondary = (Brush)Resources["AndroidTextSecondaryBrush"];
        var tertiary = (Brush)Resources["AndroidTextTertiaryBrush"];
        var dotMuted = (Brush)Resources["AndroidHairlineStrongBrush"];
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
        Frame.Navigate(typeof(DetailPage), film.Id);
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
    public ImageSource Cover { get; }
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
