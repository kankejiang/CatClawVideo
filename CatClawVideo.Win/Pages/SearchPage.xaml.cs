using CatClawVideo.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace CatClawVideo.Win.Pages;

public sealed partial class SearchPage : Page
{
    private string _filter = "all";
    private string _query = "";
    /// <summary>本地片库过滤（当前选中的源）还是跨站聚合搜索。</summary>
    private bool _aggregate;
    private CancellationTokenSource? _searchCts;
    private readonly List<Film> _aggregateHits = new();
    private readonly Dictionary<string, string> _siteErrors = new(StringComparer.Ordinal);
    /// <summary>逐站摘要（命中数 + 耗时），按返回顺序展示。</summary>
    private readonly List<RealCatalogService.SiteSearchReport> _siteReports = new();

    public SearchPage()
    {
        InitializeComponent();
        Loaded += SearchPage_Loaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string query)
        {
            _query = query;
            if (SearchBox is not null && SearchBox.Text != query)
            {
                SearchBox.Text = query;
            }
        }
    }

    private void SearchPage_Loaded(object sender, RoutedEventArgs e)
    {
        SetChipActive(SearchChipAll, true);
        var siteName = CatalogStore.SiteName;
        SearchSourceName.Text = string.IsNullOrWhiteSpace(siteName) ? "当前片库" : $"{siteName} · {TvBoxConfigService.ActiveSourceLabel}";
        SearchSourceCount.Text = $"{CatalogStore.Films.Count} 部";
        ApplySearch();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = SearchBox.Text.Trim();
        DispatcherQueue.TryEnqueue(() => CollapseBuiltInClear(SearchBox));
        ApplySearch();
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || _query.Length == 0)
        {
            return;
        }
        e.Handled = true;
        // 回车行为跟设置页的「回车即全站搜索」走；关掉后回车只过滤当前站点。
        if (AppPrefs.Current.SearchAllByDefault)
        {
            _ = RunAggregateSearchAsync(_query);
        }
        else
        {
            _aggregate = false;
            ApplySearch();
        }
    }

    /// <summary>
    /// 跨站聚合搜索：对订阅里的所有站点并发搜索，结果边到边显示。
    /// 与 TVBox 一致——搜索不局限于当前站点。
    /// </summary>
    private async Task RunAggregateSearchAsync(string keyword)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;
        _aggregate = true;
        _aggregateHits.Clear();
        _siteErrors.Clear();
        lock (_siteReports)
        {
            _siteReports.Clear();
        }
        SiteReportPanel.Children.Clear();
        SiteReportScroll.Visibility = Visibility.Collapsed;
        RenderAggregate("正在搜索全部站点…");
        _searchStarted = DateTime.UtcNow;
        try
        {
            await RealCatalogService.SearchAllAsync(
                keyword,
                film =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    // 跨站结果不在首页片库里：登记进 CatalogStore，详情页才找得到这条 id。
                    CatalogStore.Register(film);
                    _aggregateHits.Add(film);
                    DispatcherQueue.TryEnqueue(() => RenderAggregate(null));
                },
                (siteKey, siteName, error) =>
                {
                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        _siteErrors[siteName] = error!;
                    }
                    DispatcherQueue.TryEnqueue(() => RenderAggregate(null));
                },
                token,
                report =>
                {
                    lock (_siteReports)
                    {
                        _siteReports.Add(report);
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        RenderSiteReport(report);
                        RenderAggregate(null);
                    });
                });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _siteErrors["搜索失败"] = ex.Message;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                DispatcherQueue.TryEnqueue(() => RenderAggregate(null, finished: true));
            }
        }
    }

    /// <summary>渲染聚合搜索结果（null=只刷新进度）。</summary>
    private void RenderAggregate(string? status, bool finished = false)
    {
        var films = _aggregateHits
            .Where(f => _filter == "all" || f.TypeFilter == _filter)
            .ToList();
        var rows = films.Select((f, i) => new ResultVm(f, i + 1)).ToList();
        ResultList.ItemsSource = rows;
        ResultList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SearchEmpty.Visibility = rows.Count == 0 && finished ? Visibility.Visible : Visibility.Collapsed;
        if (status is not null)
        {
            SearchCount.Text = status;
            return;
        }
        var errs = _siteErrors.Count;
        var seconds = (DateTime.UtcNow - _searchStarted).TotalSeconds;
        SearchCount.Text = finished
            ? $"{rows.Count} 部结果" + (errs > 0 ? $" · {errs} 站无结果" : "") + $" · {seconds:0.0}s"
            : $"{rows.Count} 部结果 · 搜索中…";
        if (finished && errs > 0)
        {
            SearchEmptyText.Text = "部分站点没有返回结果：" + string.Join("\n", _siteErrors.Take(6).Select(kv => $"· {kv.Key}：{Shorten(kv.Value, 50)}"));
            if (rows.Count == 0)
            {
                SearchEmpty.Visibility = Visibility.Visible;
            }
        }
    }

    private static string Shorten(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    private DateTime _searchStarted;

    /// <summary>逐站 chip：命中的显示条数+耗时，失败的显示原因（悬停可看完整错误）。</summary>
    private void RenderSiteReport(RealCatalogService.SiteSearchReport report)
    {
        SiteReportScroll.Visibility = Visibility.Visible;
        var ok = report.Ok;
        var chip = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources[
                ok && report.Count > 0 ? "AccentSoftBrush" : "LineBrush"],
            Padding = new Thickness(9, 4, 9, 5),
            Child = new TextBlock
            {
                Text = report.Label,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 10,
                Foreground = (Brush)Application.Current.Resources[
                    ok ? (report.Count > 0 ? "AccentBrush" : "MutedBrush") : "BadBrush"],
            },
        };
        ToolTipService.SetToolTip(chip,
            ok ? $"{report.SiteName} · {report.Count} 条 · {report.Seconds:0.00}s" : report.Error);
        SiteReportPanel.Children.Add(chip);    }

    private void ApplySearch()
    {
        if (_aggregate && _query.Length == 0)
        {
            _aggregate = false;
            _aggregateHits.Clear();
            _siteErrors.Clear();
        }
        var keyword = _query.ToLowerInvariant();
        var source = CatalogStore.Films;
        var films = source
            .Where(f => _filter == "all" || f.TypeFilter == _filter)
            .Where(f => keyword.Length == 0
                || f.Title.ToLowerInvariant().Contains(keyword)
                || f.En.ToLowerInvariant().Contains(keyword)
                || f.Director.ToLowerInvariant().Contains(keyword)
                || f.Cast.ToLowerInvariant().Contains(keyword))
            .ToList();
        var rows = films.Select((f, i) => new ResultVm(f, i + 1)).ToList();
        ResultList.ItemsSource = rows;
        SearchCount.Text = $"{rows.Count} 部结果";
        SearchEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SearchEmptyText.Text = _query.Length > 0
            ? $"没有找到「{_query}」。换个片名，或者去片源页看看当前接入的目录。"
            : "当前筛选下没有片子。换个类型试试。";
    }

    private void SearchAll_Click(object sender, RoutedEventArgs e)
    {
        if (_query.Length == 0)
        {
            SearchCount.Text = "先输入片名再全站搜索";
            SearchBox.Focus(FocusState.Programmatic);
            return;
        }
        _aggregate = false;
        _ = RunAggregateSearchAsync(_query);
    }

    private void SearchChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string filter)
        {
            return;
        }
        _filter = filter;
        SetChipActive(SearchChipAll, filter == "all");
        SetChipActive(SearchChipMovie, filter == "movie");
        SetChipActive(SearchChipSeries, filter == "series");
        SetChipActive(SearchChipDoc, filter == "doc");
        if (_aggregate && _aggregateHits.Count > 0)
        {
            RenderAggregate(null, finished: true);
            return;
        }
        ApplySearch();
    }

    private void SetChipActive(Button button, bool active)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.Background = active ? paper : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? darkInk : muted;
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SearchFrame.BorderBrush = (Brush)Application.Current.Resources["LineStrongBrush"];
        SearchFrame.Background = (Brush)Application.Current.Resources["Surface2Brush"];
    }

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

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SearchFrame.BorderBrush = (Brush)Application.Current.Resources["LineBrush"];
        SearchFrame.Background = (Brush)Application.Current.Resources["SurfaceBrush"];
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void SourcePill_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.NavigateRoot("sources");
    }

    private void Result_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ResultVm vm)
        {
            Frame.Navigate(typeof(DetailPage), vm.Film.Id);
        }
    }
}

