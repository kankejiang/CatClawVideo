using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 播放历史/收藏的列表行构建与跳转行为。
/// <para>历史页、收藏页、以及「我的」概览页三处展示的是同一份数据，
/// 行样式和行为必须一致，所以统一抽到这里；各页面只负责取数据 + 挂载。</para>
/// </summary>
internal static class PlaybackRowFactory
{
    /// <summary>历史行：标题 + 进度文本 + 进度条 + 「继续播放 / 删除」。</summary>
    internal static Border BuildHistoryRow(HistoryItemDto entry, Action<HistoryItemDto> resume,
        Func<HistoryItemDto, Task> delete)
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
        text.Children.Add(BuildTitleRow(title, UpdateReminderService.GetNewEpisodes(entry.SourceId, entry.ItemId)));
        text.Children.Add(sub);
        text.Children.Add(progress);

        var resumeButton = MakeRowButton("继续播放", primary: true);
        resumeButton.Click += (_, _) => resume(entry);
        var deleteButton = MakeRowButton("删除", primary: false);
        deleteButton.Click += async (_, _) => await delete(entry);

        return MakeRow(text, new UIElement[] { resumeButton, deleteButton });
    }

    /// <summary>收藏行：标题 + 年份/备注/站点 + 「打开详情 / 取消收藏」。</summary>
    internal static Border BuildFavoriteRow(FavoriteItemDto entry, Action<FavoriteItemDto> open,
        Func<FavoriteItemDto, Task> remove)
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
        text.Children.Add(BuildTitleRow(title, UpdateReminderService.GetNewEpisodes(entry.SourceId, entry.ItemId)));
        text.Children.Add(sub);

        var openButton = MakeRowButton("打开详情", primary: true);
        openButton.Click += (_, _) => open(entry);
        var removeButton = MakeRowButton("取消收藏", primary: false);
        removeButton.Click += async (_, _) => await remove(entry);

        return MakeRow(text, new UIElement[] { openButton, removeButton });
    }

    /// <summary>标题 + 可选的红色「更新 +N」徽标（该片有新增集数时显示）。</summary>
    internal static UIElement BuildTitleRow(TextBlock title, int newEpisodes)
    {
        if (newEpisodes <= 0) return title;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 0);
        grid.Children.Add(title);
        var badge = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE5, 0x48, 0x4D)),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"更新 +{newEpisodes}",
                Foreground = new SolidColorBrush(Colors.White),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
            },
        };
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);
        return grid;
    }

    internal static Button MakeRowButton(string label, bool primary)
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

    internal static Border MakeRow(UIElement content, IEnumerable<UIElement> actions)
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
        foreach (var action in actions)
        {
            buttons.Children.Add(action);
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

    /// <summary>
    /// 按历史条目续播：重建 Film 后进影片详情页，并请求详情页自动起播内嵌小窗
    /// （不再直达全屏播放页；播放位置由详情页的小窗按播放历史续上）。
    /// </summary>
    internal static void Resume(HistoryItemDto entry, Frame frame)
    {
        var film = BuildHistoryFilm(entry);
        CatalogStore.Register(film);
        AppServices.PendingDetailAutoPlay = new DetailAutoPlayRequest
        {
            FilmId = film.Id,
            LineIndex = entry.LineIndex,
            EpisodeIndex = entry.EpisodeIndex,
        };
        App.MainWindow?.OpenFilmDetail(film.Id);
    }

    /// <summary>历史条目 → 影片模型（首页「继续观看」与历史列表「继续播放」共用）。</summary>
    internal static Film BuildHistoryFilm(HistoryItemDto entry)
    {
        return new Film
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
    }

    /// <summary>打开收藏对应详情页（先回首页再进详情，保持返回栈合理）。</summary>
    internal static void OpenFavorite(FavoriteItemDto entry, Frame frame)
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
        App.MainWindow?.OpenFilmDetail(film.Id);
    }
}
