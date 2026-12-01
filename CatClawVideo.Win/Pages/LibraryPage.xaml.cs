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
    }

    private async void LibraryPage_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyTabVisual();
        await ReloadAsync();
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
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var transparent = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        var historyActive = _tab == "history";
        TabHistory.Background = historyActive ? paper : transparent;
        TabHistory.Foreground = historyActive ? darkInk : muted;
        TabFavorites.Background = historyActive ? transparent : paper;
        TabFavorites.Foreground = historyActive ? muted : darkInk;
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
            RowList.Children.Add(BuildHistoryRow(entry));
        }
    }

    private void RenderFavorites()
    {
        EmptyState.Visibility = _favorites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = "还没有收藏";
        EmptyHint.Text = "在影片详情页点心形按钮，就能把片子收进来。";
        foreach (var entry in _favorites)
        {
            RowList.Children.Add(BuildFavoriteRow(entry));
        }
    }

    private Border BuildHistoryRow(HistoryItemDto entry)
    {
        var title = new TextBlock
        {
            Text = entry.Title,
            FontFamily = (FontFamily)Application.Current.Resources["SerifFont"],
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["PaperBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var sub = new TextBlock
        {
            Text = $"{entry.ProgressText} · {entry.PositionText}" +
                   (string.IsNullOrWhiteSpace(entry.SourceId) ? "" : $" · {entry.SourceId}"),
            FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
            FontSize = 10,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = entry.Duration > 0 ? Math.Clamp(entry.Position / entry.Duration, 0, 1) : 0,
            Height = 3,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            Background = (Brush)Application.Current.Resources["LineBrush"],
        };
        var text = new StackPanel();
        text.Children.Add(title);
        text.Children.Add(sub);
        text.Children.Add(progress);

        var resume = MakeRowButton("继续播放", true);
        resume.Click += (_, _) => Resume(entry);
        var delete = MakeRowButton("删除", false);
        delete.Click += async (_, _) => await DeleteHistoryAsync(entry);

        return MakeRow(text, new[] { resume, delete });
    }

    private Border BuildFavoriteRow(FavoriteItemDto entry)
    {
        var title = new TextBlock
        {
            Text = entry.Title,
            FontFamily = (FontFamily)Application.Current.Resources["SerifFont"],
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["PaperBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.Year))
        {
            bits.Add(entry.Year!);
        }
        if (!string.IsNullOrWhiteSpace(entry.Remarks))
        {
            bits.Add(entry.Remarks!);
        }
        if (!string.IsNullOrWhiteSpace(entry.SiteName))
        {
            bits.Add(entry.SiteName);
        }
        var sub = new TextBlock
        {
            Text = string.Join(" · ", bits),
            FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
            FontSize = 10,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var text = new StackPanel();
        text.Children.Add(title);
        text.Children.Add(sub);

        var open = MakeRowButton("打开详情", true);
        open.Click += (_, _) => OpenFavorite(entry);
        var remove = MakeRowButton("取消收藏", false);
        remove.Click += async (_, _) => await RemoveFavoriteAsync(entry);

        return MakeRow(text, new[] { open, remove });
    }

    private static Button MakeRowButton(string label, bool primary)
    {
        return new Button
        {
            Content = label,
            Style = Application.Current.Resources[
                primary ? "SmallGhostButtonStyle" : "TextButtonStyle"] as Style,
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static Border MakeRow(UIElement content, IEnumerable<Button> actions)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn((FrameworkElement)content, 0);
        grid.Children.Add(content);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var button in actions)
        {
            buttons.Children.Add(button);
        }
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);

        return new Border
        {
            Background = (Brush)Application.Current.Resources["SurfaceBrush"],
            BorderBrush = (Brush)Application.Current.Resources["LineBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 14, 16, 14),
            Child = grid,
        };
    }

    // ── 行为 ─────────────────────────────────────────────────────

    private void Resume(HistoryItemDto entry)
    {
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

    private void OpenFavorite(FavoriteItemDto entry)
    {
        var film = new Film
        {
            Id = $"fav-{entry.SourceId}-{entry.ItemId}",
            Title = entry.Title,
            En = "FAVORITE",
            Kind = "电影",
            KindEn = "FILM",
            SourceName = entry.SiteName,
            RealSiteKey = entry.SourceId,
            RealItemId = entry.ItemId,
            RemotePosterUrl = entry.Cover,
        };
        CatalogStore.Register(film);
        App.MainWindow?.NavigateRoot("home");
        Frame.Navigate(typeof(DetailPage), film.Id);
    }

    private async Task DeleteHistoryAsync(HistoryItemDto entry)
    {
        try
        {
            await PlaybackStore.RemoveAsync(entry.SourceId, entry.ItemId);
            _history.RemoveAll(x => x.SourceId == entry.SourceId && x.ItemId == entry.ItemId);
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
