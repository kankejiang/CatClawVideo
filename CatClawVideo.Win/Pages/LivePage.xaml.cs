using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace CatClawVideo.Win.Pages;

public sealed partial class LivePage : Page
{
    private LiveLoadResult? _result;
    private string _activeGroup = "";
    private string _keyword = "";
    private LiveChannel? _selected;
    private List<LiveProgram> _programs = new();
    private DispatcherTimer? _epgTimer;
    private bool _loading;
    private bool _epgLoading;

    public LivePage()
    {
        InitializeComponent();
        Loaded += LivePage_Loaded;
        Unloaded += LivePage_Unloaded;
    }

    private async void LivePage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_result is null && !_loading)
        {
            await ReloadAsync();
        }
    }

    private void LivePage_Unloaded(object sender, RoutedEventArgs e)
    {
        _epgTimer?.Stop();
        _epgTimer = null;
    }

    private async Task ReloadAsync()
    {
        if (_loading)
        {
            return;
        }
        _loading = true;
        LiveIntro.Text = "正在读取直播源…";
        try
        {
            var result = await LiveService.LoadAsync();
            _result = result;
            if (!result.Ok)
            {
                LiveIntro.Text = result.Error;
                GroupList.Children.Clear();
                ChannelList.ItemsSource = null;
                ChannelCount.Text = "0";
                ChannelEmpty.Visibility = Visibility.Visible;
                SelectChannel(null);
                return;
            }
            BuildGroups(result);
            RefreshChannelList();
            // 顶部文案要先写：下面恢复上次频道的分支会提前 return
            LiveIntro.Text = $"{result.ChannelCount} 个频道 · {result.Groups.Count} 个分组 · {Shorten(result.Source, 70)}";
            App.MainWindow?.SetStatus($"LIVE · {result.ChannelCount} CH");

            // 记住上次看的频道（同一份源里按名字恢复）
            var last = AppPrefs.Current.LiveLastChannel;
            if (last.Length > 0)
            {
                var hit = result.Groups.SelectMany(g => g.Channels)
                    .FirstOrDefault(c => c.Key == last);
                if (hit is not null)
                {
                    // 恢复时把分组也切过去，否则列表里看不到这一行
                    _activeGroup = hit.Group;
                    foreach (var child in GroupList.Children.OfType<Button>())
                    {
                        ApplyGroupActive(child,
                            string.Equals(child.Tag as string, hit.Group, StringComparison.Ordinal));
                    }
                    RefreshChannelList();
                    SelectChannel(hit);
                    return;
                }
            }
            SelectChannel(FirstChannel(result));
        }
        catch (Exception ex)
        {
            LiveIntro.Text = "直播源加载失败：" + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private static LiveChannel? FirstChannel(LiveLoadResult result)
        => result.Groups.FirstOrDefault()?.Channels.FirstOrDefault();

    private void BuildGroups(LiveLoadResult result)
    {
        GroupList.Children.Clear();
        AddGroupButton("全部", "", true);
        foreach (var group in result.Groups)
        {
            AddGroupButton($"{group.Name}", group.Name, false);
        }
        _activeGroup = "";
        _keyword = "";
        ChannelSearch.Text = "";
    }

    private void AddGroupButton(string label, string group, bool active)
    {
        var button = new Button
        {
            Content = label,
            Tag = group,
            Style = Application.Current.Resources["ChipButtonStyle"] as Style,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6, 8, 7),
            FontSize = 12.5,
        };
        button.Click += Group_Click;
        ApplyGroupActive(button, active);
        GroupList.Children.Add(button);
    }

    private void ApplyGroupActive(Button button, bool active)
    {
        button.Background = active
            ? (Brush)Application.Current.Resources["PaperBrush"]
            : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active
            ? (Brush)Application.Current.Resources["DarkInkBrush"]
            : (Brush)Application.Current.Resources["MutedBrush"];
        button.FontWeight = active
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string group)
        {
            return;
        }
        _activeGroup = group;
        foreach (var child in GroupList.Children.OfType<Button>())
        {
            ApplyGroupActive(child, string.Equals(child.Tag as string, group, StringComparison.Ordinal));
        }
        RefreshChannelList();
    }

    private void ChannelSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _keyword = ChannelSearch.Text.Trim();
        RefreshChannelList();
    }

    private void RefreshChannelList()
    {
        if (_result is null)
        {
            return;
        }
        var favorites = AppPrefs.Current.LiveFavorites;
        var channels = _result.Groups
            .Where(g => _activeGroup.Length == 0 || string.Equals(g.Name, _activeGroup, StringComparison.Ordinal))
            .SelectMany(g => g.Channels)
            .Where(c => _keyword.Length == 0 || c.Name.Contains(_keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var rows = channels.Select((c, i) => new ChannelVm(
            c,
            (i + 1).ToString("00"),
            favorites.Contains(c.Key))).ToList();
        ChannelList.ItemsSource = rows;
        ChannelCount.Text = $"{rows.Count} CH";
        ChannelEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Channel_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ChannelVm vm)
        {
            SelectChannel(vm.Channel);
        }
    }

    private void SelectChannel(LiveChannel? channel)
    {
        _selected = channel;
        _programs = new List<LiveProgram>();
        NextLineButton.Visibility = channel is { Urls.Count: > 1 } ? Visibility.Visible : Visibility.Collapsed;
        if (channel is null)
        {
            ChannelName.Text = "—";
            ChannelMeta.Text = "";
            NowPlaying.Text = "未选择频道";
            EpgNowTitle.Text = "—";
            EpgNowTime.Text = "";
            EpgNext.Text = "";
            EpgProgress.Value = 0;
            EpgList.Children.Clear();
            return;
        }
        ChannelName.Text = channel.Name;
        ChannelMeta.Text = $"{channel.Group} · {channel.Urls.Count} 条线路" +
                           (channel.Epgs() ? " · 已匹配节目单" : "");
        NowPlaying.Text = "已选中 / READY";
        var favorite = AppPrefs.Current.LiveFavorites.Contains(channel.Key);
        ApplyFavoriteVisual(favorite);
        _ = LoadEpgAsync(channel);
    }

    private void ApplyFavoriteVisual(bool favorited)
    {
        FavoriteIcon.Glyph = favorited ? "\uE735" : "\uE734";
        FavoriteText.Text = favorited ? "已收藏" : "收藏";
        FavoriteIcon.Foreground = favorited
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : (Brush)Application.Current.Resources["PaperBrush"];
    }

    // ── EPG ──────────────────────────────────────────────────────

    private async Task LoadEpgAsync(LiveChannel channel)
    {
        var epgUrl = AppPrefs.Current.LiveEpgUrl;
        if (string.IsNullOrWhiteSpace(epgUrl))
        {
            EpgPillText.Text = "节目单未配置";
            EpgDot.Fill = (Brush)Application.Current.Resources["FaintBrush"];
            EpgNowTitle.Text = "没有配置节目单地址";
            EpgNext.Text = "在「直播源」里填一个 XMLTV 地址即可显示节目单。";
            EpgNowTime.Text = "";
            EpgProgress.Value = 0;
            EpgList.Children.Clear();
            return;
        }
        if (_epgLoading)
        {
            return;
        }
        _epgLoading = true;
        if (_programs.Count == 0)
        {
            EpgNowTitle.Text = "正在加载节目单…";
            EpgNext.Text = "";
        }
        try
        {
            _programs = await LiveService.LoadEpgAsync(epgUrl, channel.Name, channel.EpgId);
            if (!ReferenceEquals(_selected, channel))
            {
                return;
            }
            RenderEpg();
            StartEpgTimer();
        }
        catch (Exception ex)
        {
            EpgNowTitle.Text = "节目单加载失败";
            EpgNext.Text = ex.Message;
        }
        finally
        {
            _epgLoading = false;
        }
    }

    private void StartEpgTimer()
    {
        _epgTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _epgTimer.Tick -= EpgTimer_Tick;
        _epgTimer.Tick += EpgTimer_Tick;
        _epgTimer.Start();
    }

    private void EpgTimer_Tick(object? sender, object e) => RenderEpg();

    private void RenderEpg()
    {
        if (_selected is null || _programs.Count == 0)
        {
            EpgNowTitle.Text = "这个频道没有节目单数据";
            EpgNext.Text = "";
            EpgNowTime.Text = "";
            EpgProgress.Value = 0;
            EpgList.Children.Clear();
            EpgPillText.Text = "无节目单";
            EpgDot.Fill = (Brush)Application.Current.Resources["FaintBrush"];
            return;
        }
        var now = DateTimeOffset.Now;
        var ordered = _programs.OrderBy(p => p.Start).ToList();
        var current = ordered.FirstOrDefault(p => p.IsNow(now));
        var next = ordered.FirstOrDefault(p => p.Start > now);
        EpgPillText.Text = current is null ? "节目单" : "节目单 · 直播中";
        EpgDot.Fill = current is null
            ? (Brush)Application.Current.Resources["FaintBrush"]
            : (Brush)Application.Current.Resources["OkBrush"];

        if (current is not null)
        {
            EpgNowTitle.Text = LiveService.DisplayTitle(current);
            EpgNowTime.Text = current.RangeText;
            var total = (current.End - current.Start).TotalSeconds;
            var done = (now - current.Start).TotalSeconds;
            EpgProgress.Value = total <= 0 ? 0 : Math.Clamp(done / total, 0, 1);
        }
        else
        {
            EpgNowTitle.Text = "当前没有正在播出的节目";
            EpgNowTime.Text = "";
            EpgProgress.Value = 0;
        }
        EpgNext.Text = next is null
            ? "今天没有更多节目"
            : $"接下来 {next.RangeText} · {LiveService.DisplayTitle(next)}";

        EpgList.Children.Clear();
        foreach (var program in ordered.Where(p => p.End >= now).Take(12))
        {
            var isNow = program.IsNow(now);
            var row = new Grid { Height = 30 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var time = new TextBlock
            {
                Text = program.RangeText,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 10,
                Foreground = isNow
                    ? (Brush)Application.Current.Resources["AccentBrush"]
                    : (Brush)Application.Current.Resources["MutedBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            var title = new TextBlock
            {
                Text = LiveService.DisplayTitle(program),
                FontSize = 12.5,
                Foreground = isNow
                    ? (Brush)Application.Current.Resources["PaperBrush"]
                    : (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(time, 0);
            Grid.SetColumn(title, 1);
            row.Children.Add(time);
            row.Children.Add(title);
            EpgList.Children.Add(row);
        }
    }

    // ── 操作 ─────────────────────────────────────────────────────

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }
        PlayChannel(_selected);
    }

    private void PlayChannel(LiveChannel channel)
    {
        if (string.IsNullOrWhiteSpace(channel.PlayUrl))
        {
            App.MainWindow?.ShowStatus("这个频道没有可用地址");
            return;
        }
        var prefs = AppPrefs.Current;
        prefs.LiveLastChannel = channel.Key;
        AppPrefs.Save();
        var info = new PlayInfoDto
        {
            Title = channel.Name,
            Url = channel.PlayUrl,
            Headers = channel.Headers(),
            Note = channel.Group,
        };
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = new Film
            {
                Id = "live-" + channel.Key,
                Title = channel.Name,
                En = "LIVE",
                Kind = "直播",
                KindEn = "LIVE",
                SourceName = channel.Group,
                Duration = "LIVE",
            },
            Episode = 1,
            EpisodeName = "直播",
            SourceName = channel.Group,
            Info = info,
            IsLive = true,
            LiveChannelName = channel.Name,
            LiveGroup = channel.Group,
        });
    }

    private void NextLine_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _selected.Urls.Count <= 1)
        {
            return;
        }
        _selected.NextUrl();
        ChannelMeta.Text = $"{_selected.Group} · 线路 {_selected.CurrentUrl + 1}/{_selected.Urls.Count}";
        PlayChannel(_selected);
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }
        var favorites = AppPrefs.Current.LiveFavorites;
        if (favorites.Contains(_selected.Key))
        {
            favorites.Remove(_selected.Key);
            ApplyFavoriteVisual(false);
        }
        else
        {
            favorites.Add(_selected.Key);
            ApplyFavoriteVisual(true);
        }
        AppPrefs.Save();
        RefreshChannelList();
    }

    private void Epg_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AppPrefs.Current.LiveEpgUrl))
        {
            OpenConfig();
            return;
        }
        if (_selected is not null)
        {
            _ = LoadEpgAsync(_selected);
        }
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

    private void Configure_Click(object sender, RoutedEventArgs e) => OpenConfig();

    private void OpenConfig()
    {
        SourceBox.Text = AppPrefs.Current.LiveApiUrl;
        EpgBox.Text = AppPrefs.Current.LiveEpgUrl;
        ConfigOverlay.Visibility = Visibility.Visible;
        SourceBox.Focus(FocusState.Programmatic);
    }

    private void ConfigDismiss_Click(object sender, RoutedEventArgs e)
        => ConfigOverlay.Visibility = Visibility.Collapsed;

    private async void ConfigSave_Click(object sender, RoutedEventArgs e)
    {
        var prefs = AppPrefs.Current;
        prefs.LiveApiUrl = SourceBox.Text.Trim();
        prefs.LiveEpgUrl = EpgBox.Text.Trim();
        AppPrefs.Save();
        ConfigOverlay.Visibility = Visibility.Collapsed;
        _result = null;
        _programs = new List<LiveProgram>();
        await ReloadAsync();
    }

    private static string Shorten(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[..max] + "…";
}

/// <summary>频道列表行。</summary>
public sealed class ChannelVm
{
    public ChannelVm(LiveChannel channel, string no, bool favorite)
    {
        Channel = channel;
        No = no;
        FavoriteMark = favorite ? "★" : "";
    }

    public LiveChannel Channel { get; }
    public string No { get; }
    public string Name => Channel.Name;
    public string FavoriteMark { get; }
}

internal static class LiveChannelExtensions
{
    /// <summary>是否带了 EPG id（只影响详情里的提示文字）。</summary>
    public static bool Epgs(this LiveChannel channel) => !string.IsNullOrWhiteSpace(channel.EpgId);
}
