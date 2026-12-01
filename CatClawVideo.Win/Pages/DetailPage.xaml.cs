using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace CatClawVideo.Win.Pages;

public sealed partial class DetailPage : Page
{
    private Film _film = new();
    private int _episode = 1;
    private bool _favorite;
    private int _lineIndex;
    private bool _detailLoading;

    public DetailPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _film = CatalogStore.Get(e.Parameter is string id ? id : null) ?? new Film
        {
            Id = "",
            Title = "影片不存在",
            En = "NOT FOUND",
            Description = "当前片库中没有这部影片，可能已被站点移除。",
            SourceName = "",
        };
        _episode = _film.CurrentEpisode;
        _lineIndex = 0;
        if (_film.IsReal)
        {
            _detailLoading = true;
            ShowFilm();
            _ = LoadRealDetailAsync();
            _ = SyncFavoriteAsync();
        }
        else
        {
            ShowFilm();
        }
    }

    private async Task LoadRealDetailAsync()
    {
        try
        {
            await RealCatalogService.LoadDetailAsync(_film);
        }
        catch (Exception ex)
        {
            _film.PlayNote = $"详情加载失败：{ex.Message}";
        }
        finally
        {
            _detailLoading = false;
            ShowFilm();
        }
    }

    private void ShowFilm()
    {
        TitleText.Text = _film.Title;
        EnglishText.Text = _film.En;
        DetailCrumb.Text = $"片库 / {_film.Title}";
        KindText.Text = $"{_film.Kind} / {_film.KindEn.ToUpperInvariant()}";
        MetaText.Text = _film.Meta;
        BackdropImage.Source = _film.BackdropSource;
        PosterImage.Source = _film.PosterSource;

        DescriptionText.Text = _film.Description;
        QuoteText.Text = _film.Quote;
        DirectorText.Text = _film.Director;
        WriterText.Text = _film.Writer;
        CastText.Text = _film.Cast;
        RegionText.Text = _film.Region;
        LanguageText.Text = _film.Language;
        NoteText.Text = _film.Note;

        FactYear.Text = _film.Year.ToString();
        FactType.Text = _film.FactType;
        FactDuration.Text = _film.FactDuration;
        EpisodeCountText.Text = _film.Episodes > 0
            ? $"共 {_film.Episodes} 集 · 当前第 {_episode} 集"
            : "单片";
        DetailPlayText.Text = _film.Episodes > 0 ? $"继续播放 · 第 {_episode} 集" : "播放正片";
        var hasLines = _film.PlayLines.Count > 0;
        LineText.Text = _detailLoading && _film.IsReal
            ? "正在读取订阅源线路…"
            : hasLines
                ? _film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)].Name
                : _film.PlayNote ?? "订阅源没有返回播放线路";
        UpdateLineMenu();
        var siteName = string.IsNullOrWhiteSpace(_film.SourceName) ? "未知订阅源" : _film.SourceName;
        SourceLineText.Text = _film.IsReal ? siteName : $"{siteName} · {LineText.Text}";
        BuildEpisodes();
        BuildRelated();
    }

    private void UpdateLineMenu()
    {
        LineFlyout.Items.Clear();
        var lines = _film.PlayLines;
        LineDropDown.IsEnabled = lines.Count > 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var item = new MenuFlyoutItem
            {
                Text = lines[i].Name,
                Tag = i,
            };
            item.Click += LineOption_Click;
            LineFlyout.Items.Add(item);
        }
    }

    private void BuildEpisodes()
    {
        List<EpisodeVm> episodes;
        if (_film.PlayLines.Count > 0)
        {
            var line = _film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)];
            episodes = line.Episodes.Select((ep, i) => new EpisodeVm(ep.Name, i + 1 == _episode, _lineIndex, i)).ToList();
        }
        else if (_film.Episodes > 0)
        {
            episodes = Enumerable.Range(1, _film.Episodes)
                .Select(n => new EpisodeVm(n.ToString("00"), n == _episode, _lineIndex, n - 1)).ToList();
        }
        else
        {
            episodes = new List<EpisodeVm> { new("正片", true, _lineIndex, 0) };
        }
        EpisodeRepeater.ItemsSource = episodes;
    }

    private void BuildRelated()
    {
        var related = CatalogStore.Related(_film).Select(f => new PosterVm(f)).ToList();
        RelatedRepeater.ItemsSource = related;
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        var line = _film.PlayLines.Count > 0
            ? _film.PlayLines[Math.Min(_lineIndex, _film.PlayLines.Count - 1)]
            : null;
        var episodeIndex = Math.Max(0, _episode - 1);
        AppServices.PendingPlayer = new PlayerRequest
        {
            Film = _film,
            Episode = _episode,
            EpisodeName = line is not null && episodeIndex < line.Episodes.Count
                ? line.Episodes[episodeIndex].Name
                : _film.Episodes > 0 ? $"第 {_episode} 集" : "正片",
            SourceName = _film.SourceName,
            LineIndex = _lineIndex,
            EpisodeIndex = episodeIndex,
        };
        App.MainWindow?.OpenPlayer(AppServices.PendingPlayer);
    }

    private void Episode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not EpisodeVm vm)
        {
            return;
        }
        _lineIndex = Math.Clamp(vm.LineIndex, 0, Math.Max(0, _film.PlayLines.Count - 1));
        _episode = Math.Max(1, vm.EpisodeNumber);
        _film.CurrentEpisode = _episode;
        BuildEpisodes();
        DetailPlayText.Text = _film.Episodes > 0 ? $"继续播放 · 第 {_episode} 集" : "播放正片";
        Play_Click(sender, e);
    }

    private void LineOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item ||
            item.Tag is not int index ||
            index < 0 ||
            index >= _film.PlayLines.Count)
        {
            return;
        }
        if (index == _lineIndex)
        {
            return;
        }
        _lineIndex = index;
        _episode = 1;
        _film.CurrentEpisode = 1;
        ShowFilm();
    }

    private async void Fav_Click(object sender, RoutedEventArgs e)
    {
        if (!_film.IsReal)
        {
            App.MainWindow?.ShowStatus("演示片源不能收藏");
            return;
        }
        // 先按乐观更新点亮，落盘失败再回滚 —— 收藏是「随手点」的操作，
        // 不能让用户等一次 DLL 调用的往返才有反馈。
        var optimistic = !_favorite;
        ApplyFavoriteVisual(optimistic);
        try
        {
            var favorited = await PlaybackStore.ToggleFavoriteAsync(_film);
            ApplyFavoriteVisual(favorited);
            App.MainWindow?.ShowStatus(favorited ? "已加入片单" : "已从片单移除");
        }
        catch (Exception ex)
        {
            ApplyFavoriteVisual(!optimistic);
            App.MainWindow?.ShowStatus("收藏失败：" + ex.Message);
        }
    }

    private void ApplyFavoriteVisual(bool favorited)
    {
        _favorite = favorited;
        FavIcon.Glyph = _favorite ? "\uE73E" : "\uE710";
        FavText.Text = _favorite ? "已加入片单" : "加入片单";
        FavButton.BorderBrush = _favorite
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : (Brush)Application.Current.Resources["LineStrongBrush"];
        FavButton.Background = _favorite
            ? (Brush)Application.Current.Resources["AccentSoftBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
    }

    /// <summary>进详情时读一次收藏状态，别让心形按钮和真实数据脱节。</summary>
    private async Task SyncFavoriteAsync()
    {
        if (!_film.IsReal)
        {
            return;
        }
        try
        {
            var favorited = await PlaybackStore.IsFavoriteAsync(
                _film.RealSiteKey ?? "", _film.RealItemId ?? "");
            ApplyFavoriteVisual(favorited);
        }
        catch
        {
            // 核心不可用时保持默认未收藏外观
        }
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.NavigateRoot("sources");
    }

    private void Related_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not PosterVm vm)
        {
            return;
        }
        Frame.Navigate(typeof(DetailPage), vm.Film.Id);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
        }
        else
        {
            App.MainWindow?.NavigateRoot("home");
        }
    }
}

public sealed class EpisodeVm
{
    public EpisodeVm(string name, bool current, int lineIndex = 0, int episodeNumber = 1)
    {
        Name = name;
        LineIndex = lineIndex;
        EpisodeNumber = episodeNumber;
        Background = current
            ? (Brush)Application.Current.Resources["PaperBrush"]
            : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        Foreground = current
            ? (Brush)Application.Current.Resources["DarkInkBrush"]
            : (Brush)Application.Current.Resources["MutedBrush"];
        BorderBrush = current
            ? (Brush)Application.Current.Resources["PaperBrush"]
            : (Brush)Application.Current.Resources["LineBrush"];
    }

    public string Name { get; }
    public int LineIndex { get; }
    public int EpisodeNumber { get; }
    public Brush Background { get; }
    public Brush Foreground { get; }
    public Brush BorderBrush { get; }
}
