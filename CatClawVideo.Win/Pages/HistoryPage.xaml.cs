using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CatClawVideo.Win.Pages;

/// <summary>播放历史独立页：续看、单条删除、清空、统计。</summary>
public sealed partial class HistoryPage : Page
{
    private bool _loading;
    private List<HistoryItemDto> _items = new();

    public HistoryPage()
    {
        InitializeComponent();
        Loaded += HistoryPage_Loaded;
    }

    private async void HistoryPage_Loaded(object sender, RoutedEventArgs e) => await ReloadAsync();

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
            _items = await PlaybackStore.ListAsync(AppPrefs.Current.HistoryLimit);
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            IntroText.Text = "读取历史失败：" + ex.Message;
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
        var seconds = _items.Sum(h => h.Position);
        StatHours.Text = seconds >= 3600
            ? $"{seconds / 3600:0.#}h"
            : $"{Math.Max(0, (int)seconds / 60)}m";
        StatSites.Text = _items.Select(h => h.SourceId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count()
            .ToString();
        IntroText.Text = _items.Count == 0
            ? "播放进度会自动记在本机。"
            : $"{_items.Count} 条记录 · 共 {StatSites.Text} 个来源站点";
    }

    private void Render()
    {
        RowList.Children.Clear();
        EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in _items)
        {
            RowList.Children.Add(PlaybackRowFactory.BuildHistoryRow(entry, Resume, DeleteAsync));
        }
    }

    private void Resume(HistoryItemDto entry) => PlaybackRowFactory.Resume(entry);

    private async Task DeleteAsync(HistoryItemDto entry)
    {
        try
        {
            await PlaybackStore.RemoveAsync(entry.SourceId, entry.ItemId);
            _items.RemoveAll(x => x.SourceId == entry.SourceId && x.ItemId == entry.ItemId);
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            IntroText.Text = "删除失败：" + ex.Message;
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "清空播放历史？",
            Content = "所有续看进度都会丢失，这个操作不能撤销。",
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
            await PlaybackStore.ClearHistoryAsync();
            _items.Clear();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            IntroText.Text = "清空失败：" + ex.Message;
        }
    }

    private void Favorites_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateRoot("favorites");
}
