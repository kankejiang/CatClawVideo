using CatClawVideo.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawVideo.Win.Pages;

public sealed partial class SearchPage : Page
{
    private string _filter = "all";
    private string _query = "";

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

    private void ApplySearch()
    {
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

