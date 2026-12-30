using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CatClawVideo.Win.Pages;

/// <summary>「我的」：播放历史（续看/删除/清空）+ 收藏 + 统计 + 配置备份。</summary>
public sealed partial class LibraryPage : Page
{
    private string _tab = "history";
    private bool _loading;
    private List<HistoryItemDto> _history = new();
    private List<FavoriteItemDto> _favorites = new();

    public LibraryPage()
    {
        InitializeComponent();
        Loaded += LibraryPage_Loaded;
        Unloaded += (_, _) => UpdateReminderService.Changed -= OnUpdatesChanged;
    }

    private async void LibraryPage_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateReminderService.Changed -= OnUpdatesChanged;
        UpdateReminderService.Changed += OnUpdatesChanged;
        ApplyTabVisual();
        await ReloadAsync();
    }

    private void OnUpdatesChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_loading) return;
            UpdateStats();
            Render();
        });
    }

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
            var limit = AppPrefs.Current.HistoryLimit;
            _history = await PlaybackStore.ListAsync(limit);
            _favorites = await PlaybackStore.ListFavoritesAsync();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            LibraryIntro.Text = "读取历史失败：" + ex.Message;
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
        StatHistory.Text = _history.Count.ToString();
        StatFavorites.Text = _favorites.Count.ToString();
        var seconds = _history.Sum(h => h.Position);
        StatHours.Text = seconds >= 3600
            ? $"{seconds / 3600:0.#}h"
            : $"{Math.Max(0, (int)seconds / 60)}m";
        var sites = _history.Select(h => h.SourceId)
            .Concat(_favorites.Select(f => f.SourceId))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        StatSites.Text = sites.ToString();
        LibraryIntro.Text = _history.Count == 0 && _favorites.Count == 0
            ? "播放历史与收藏都落在本机；看过什么会自动记下来。"
            : $"{_history.Count} 条记录 · {_favorites.Count} 个收藏 · 共 {sites} 个来源站点";
        var updateTotal = UpdateReminderService.TotalNewEpisodes;
        var updatedFilms = UpdateReminderService.UpdatedFilmCount;
        if (updateTotal > 0)
        {
            UpdateNoticeText.Text = $"● {updatedFilms} 部影片有更新 · 共 {updateTotal} 集待看（打开详情查看后清除提醒）";
            UpdateNoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateNoticeText.Visibility = Visibility.Collapsed;
        }
    }

    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string tab)
        {
            return;
        }
        _tab = tab;
        ApplyTabVisual();
        Render();
    }

    private void ApplyTabVisual()
    {
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var selectedText = (Brush)Application.Current.Resources["SelectedTextBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var transparent = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        var historyActive = _tab == "history";
        TabHistory.Background = historyActive ? selected : transparent;
        TabHistory.Foreground = historyActive ? selectedText : muted;
        TabFavorites.Background = historyActive ? transparent : selected;
        TabFavorites.Foreground = historyActive ? muted : selectedText;
        ClearText.Text = historyActive ? "清空历史" : "清空收藏";
    }

    private void Render()
    {
        RowList.Children.Clear();
        if (_tab == "history")
        {
            RenderHistory();
        }
        else
        {
            RenderFavorites();
        }
    }

    private void RenderHistory()
    {
        EmptyState.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = "还没有观看记录";
        EmptyHint.Text = "随便点开一部片子，这里就会记下进度。";
        foreach (var entry in _history)
        {
            RowList.Children.Add(PlaybackRowFactory.BuildHistoryRow(entry, Resume, DeleteHistoryAsync));
        }
    }

    private void RenderFavorites()
    {
        EmptyState.Visibility = _favorites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = "还没有收藏";
        EmptyHint.Text = "在影片详情页点心形按钮，就能把片子收进来。";
        foreach (var entry in _favorites)
        {
            RowList.Children.Add(PlaybackRowFactory.BuildFavoriteRow(entry, OpenFavorite, RemoveFavoriteAsync));
        }
    }

    // 行构建与跳转行为统一在 PlaybackRowFactory（历史页/收藏页/本概览页三处共用）。
    private void Resume(HistoryItemDto entry) => PlaybackRowFactory.Resume(entry, Frame);

    private void OpenFavorite(FavoriteItemDto entry) => PlaybackRowFactory.OpenFavorite(entry, Frame);

    private async Task DeleteHistoryAsync(HistoryItemDto entry)
    {
        try
        {
            await PlaybackStore.RemoveAsync(entry.SourceId, entry.ItemId);
            _history.RemoveAll(x => x.SourceId == entry.SourceId && x.ItemId == entry.ItemId);
            await UpdateReminderService.PruneAsync();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            LibraryIntro.Text = "删除失败：" + ex.Message;
        }
    }

    private async Task RemoveFavoriteAsync(FavoriteItemDto entry)
    {
        try
        {
            await PlaybackStore.RemoveFavoriteAsync(entry.SourceId, entry.ItemId);
            _favorites.RemoveAll(x => x.SourceId == entry.SourceId && x.ItemId == entry.ItemId);
            await UpdateReminderService.PruneAsync();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            LibraryIntro.Text = "取消收藏失败：" + ex.Message;
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = _tab == "history" ? "清空播放历史？" : "清空收藏？",
            Content = _tab == "history"
                ? "所有续看进度都会丢失，这个操作不能撤销。"
                : "所有收藏都会移除，这个操作不能撤销。",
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
            if (_tab == "history")
            {
                await PlaybackStore.ClearHistoryAsync();
                _history.Clear();
            }
            else
            {
                await PlaybackStore.ClearFavoritesAsync();
                _favorites.Clear();
            }
            await UpdateReminderService.PruneAsync();
            UpdateStats();
            Render();
        }
        catch (Exception ex)
        {
            LibraryIntro.Text = "清空失败：" + ex.Message;
        }
    }

    private void LocalFiles_Click(object sender, RoutedEventArgs e)
        => Frame.Navigate(typeof(LocalFilesPage));

    private void Diagnostic_Click(object sender, RoutedEventArgs e)
        => Frame.Navigate(typeof(DiagnosticPage));

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        BackupStatus.Text = "正在打包…";
        try
        {
            var path = await ConfigBackupService.ExportAsync();
            BackupStatus.Text = $"已导出：{path}";
            App.MainWindow?.ShowStatus("配置已导出");
        }
        catch (Exception ex)
        {
            BackupStatus.Text = "导出失败：" + ex.Message;
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        BackupStatus.Text = "正在选择备份文件…";
        try
        {
            var restored = await ConfigBackupService.ImportAsync();
            if (restored is null)
            {
                BackupStatus.Text = "";
                return;
            }
            BackupStatus.Text = restored;
            AppPrefs.Reload();
            await ReloadAsync();
            App.MainWindow?.ShowStatus("配置已恢复，重启后全部生效");
        }
        catch (Exception ex)
        {
            BackupStatus.Text = "恢复失败：" + ex.Message;
        }
    }
}
