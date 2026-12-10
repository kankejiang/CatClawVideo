using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CatClawVideo.Win.Pages;

/// <summary>收藏独立页：打开详情、取消收藏、清空、统计。</summary>
public sealed partial class FavoritesPage : Page
{
    private bool _loading;
    private List<FavoriteItemDto> _items = new();

    public FavoritesPage()
    {
        InitializeComponent();
        Loaded += FavoritesPage_Loaded;
    }

    private async void FavoritesPage_Loaded(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async Task ReloadAsync()
    {
        if (_loading)
        {
            return;
        }
        _loading = true;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        try
        {
            _items = await PlaybackStore.ListFavoritesAsync();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            IntroText.Text = "读取收藏失败：" + ex.Message;
        }
        finally
        {
            _loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateStats()
    {
        StatCount.Text = _items.Count.ToString();
        StatSites.Text = _items.Select(f => f.SourceId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count()
            .ToString();
        IntroText.Text = _items.Count == 0
            ? "在影片详情页点心形按钮，就能把片子收进来。"
            : $"{_items.Count} 个收藏 · 来自 {StatSites.Text} 个站点";
    }

    private void Render()
    {
        RowList.Children.Clear();
        EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in _items)
        {
            RowList.Children.Add(PlaybackRowFactory.BuildFavoriteRow(entry, Open, RemoveAsync));
        }
    }

    private void Open(FavoriteItemDto entry) => PlaybackRowFactory.OpenFavorite(entry, Frame);

    private async Task RemoveAsync(FavoriteItemDto entry)
    {
        try
        {
            await PlaybackStore.RemoveFavoriteAsync(entry.SourceId, entry.ItemId);
            _items.RemoveAll(x => x.SourceId == entry.SourceId && x.ItemId == entry.ItemId);
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            IntroText.Text = "取消收藏失败：" + ex.Message;
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "清空收藏？",
            Content = "所有收藏都会移除，这个操作不能撤销。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        try
        {
            await PlaybackStore.ClearFavoritesAsync();
            _items.Clear();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            IntroText.Text = "清空失败：" + ex.Message;
        }
    }

    private void History_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateRoot("history");
}
