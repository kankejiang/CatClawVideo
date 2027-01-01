using System.Globalization;
using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Text;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 直播页（横屏 / 电视三栏演播台）：
/// 左 = 频道栏（搜索 + 只看收藏 + 分组 chips + 频道列表）；
/// 中 = 直播舞台 + 观看直播 / 节目单 / 切台；
/// 右 = 今日节目单 + 底部台号。
/// </summary>
public sealed partial class LivePage : Page
{
    private const string DefaultNowTitle = "正在播出 · 暂无节目单";

    private LiveLoadResult? _result;
    private List<LiveChannel> _all = new();
    private Dictionary<LiveChannel, int> _numberOf = new();
    private List<ChannelVm> _rows = new();
    private ChannelVm? _selectedVm;

    private string _activeGroup = "";
    private string _keyword = "";
    private bool _favoritesOnly;
    private LiveChannel? _selected;

    private List<LiveProgram> _programs = new();
    private string _epgForChannel = "";
    private readonly Dictionary<string, List<LiveProgram>> _epgCache = new(StringComparer.Ordinal);
    private DispatcherTimer? _epgTimer;
    private bool _epgLoading;
    private int _epgRequestId;
    private bool _guideScrollToTop;
    /// <summary>节目单查看日期相对今天的偏移（-7..+7），切频道/重载时归零。</summary>
    private int _epgDayOffset;

    private bool _loading;
    private bool _syncingUi;
    private bool _stageSized;

    public LivePage()
    {
        InitializeComponent();
        Loaded += LivePage_Loaded;
        Unloaded += LivePage_Unloaded;
        // PreviewKeyDown（带 handledEventsToo）保证 ListView 等控件先处理完方向键后我们仍然能接管。
        AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(Page_PreviewKeyDown), true);
    }

    private async void LivePage_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateSourceButton();
        GuideDate.Text = FormatGuideDate(DateTimeOffset.Now);
        if (_result is null && !_loading)
        {
            await ReloadAsync();
        }
    }

    private void LivePage_Unloaded(object sender, RoutedEventArgs e)
    {
        _epgTimer?.Stop();
        _epgTimer = null;
        _epgRequestId++;
    }

    // ── 直播源装载 ────────────────────────────────────────────────

    private async Task ReloadAsync()
    {
        if (_loading)
        {
            return;
        }
        _loading = true;
        var hadContent = _result is { Ok: true };
        UpdateSourceButton();
        if (!hadContent)
        {
            ShowLoadingState();
        }
        else
        {
            RefreshButton.IsEnabled = false;
            ChannelCount.Text = "正在刷新直播源…";
        }
        try
        {
            var result = await LiveService.LoadAsync();
            _result = result;
            _epgCache.Clear();
            _epgRequestId++;
            _epgTimer?.Stop();
            _epgLoading = false;
            _epgForChannel = "";
            _epgDayOffset = 0;
            _programs = new List<LiveProgram>();

            if (!result.Ok || result.ChannelCount == 0)
            {
                ClearLoadedUi();
                UpdateSourceButton();
                if (string.IsNullOrWhiteSpace(result.Error))
                {
                    ShowEmptyState();
                }
                else
                {
                    ShowErrorState(result.Error);
                }
                return;
            }

            _all = result.Groups.SelectMany(g => g.Channels).ToList();
            _numberOf = new Dictionary<LiveChannel, int>();
            for (var i = 0; i < _all.Count; i++)
            {
                _numberOf[_all[i]] = i + 1;
            }

            _selected = null;
            _selectedVm = null;
            _activeGroup = "";
            _keyword = "";
            _favoritesOnly = false;
            if (ChannelSearch.Text.Length > 0)
            {
                _syncingUi = true;
                ChannelSearch.Text = "";
                _syncingUi = false;
            }

            // 恢复上次频道：命中则选中它并切到它所在的分组。
            var last = AppPrefs.Current.LiveLastChannel;
            if (last.Length > 0)
            {
                var hit = _all.FirstOrDefault(c => string.Equals(c.Key, last, StringComparison.Ordinal));
                if (hit is not null)
                {
                    _selected = hit;
                    _activeGroup = hit.Group;
                }
            }
            _selected ??= _all.FirstOrDefault();

            BuildGroupChips();
            UpdateFavOnlyVisual();
            UpdateSourceButton();
            Console.Visibility = Visibility.Visible;
            StatePanel.Visibility = Visibility.Collapsed;
            ChannelCount.Text = $"{result.ChannelCount} 个频道 · {result.Groups.Count} 个分组";
            App.MainWindow?.SetStatus($"LIVE · {result.ChannelCount} CH");
            RefreshChannelList();
            FocusChannelList();
        }
        catch (Exception ex)
        {
            _result = null;
            _epgCache.Clear();
            ClearLoadedUi();
            UpdateSourceButton();
            ShowErrorState("直播源加载失败：" + ex.Message);
        }
        finally
        {
            _loading = false;
            RefreshButton.IsEnabled = true;
        }
    }

    private void UpdateSourceButton()
    {
        var url = AppPrefs.Current.LiveApiUrl;
        if (string.IsNullOrWhiteSpace(url) && _result is { Ok: true })
        {
            url = _result.Source;
        }
        var has = !string.IsNullOrWhiteSpace(url);
        SourceSummary.Text = has ? "直播源 · 1 个源" : "直播源 · 未配置";
        SourceHost.Text = has ? HostOf(url) : "";
        ToolTipService.SetToolTip(SourceButton,
            has ? $"{url}\n点按配置直播源" : "还没有配置直播源，点按配置");
    }

    private static string HostOf(string url)
    {
        var text = (url ?? "").Trim();
        var cut = text.IndexOf('（');
        if (cut > 0)
        {
            text = text[..cut].Trim();
        }
        var lineBreak = text.IndexOfAny(new[] { '\r', '\n' });
        if (lineBreak >= 0)
        {
            text = text[..lineBreak].Trim();
        }
        if (text.Length == 0)
        {
            return "";
        }
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return uri.Host;
        }
        return text.Length > 26 ? text[..26] + "…" : text;
    }

    private void ClearLoadedUi()
    {
        _epgTimer?.Stop();
        _epgRequestId++;
        _all = new List<LiveChannel>();
        _numberOf = new Dictionary<LiveChannel, int>();
        _rows = new List<ChannelVm>();
        _selected = null;
        _selectedVm = null;
        _programs = new List<LiveProgram>();
        _epgForChannel = "";
        _epgLoading = false;
        _activeGroup = "";
        _keyword = "";
        _favoritesOnly = false;
        if (ChannelSearch.Text.Length > 0)
        {
            _syncingUi = true;
            ChannelSearch.Text = "";
            _syncingUi = false;
        }
        ChannelList.ItemsSource = null;
        GroupChips.Children.Clear();
        ChannelEmpty.Visibility = Visibility.Collapsed;
        GuideList.ItemsSource = null;
        AllGuideList.ItemsSource = null;
        GuideFooter.Text = "";
        GuideDate.Text = FormatGuideDate(DateTimeOffset.Now);
        UpdateFavOnlyVisual();
    }

    private void ShowLoadingState()
    {
        Console.Visibility = Visibility.Collapsed;
        StatePanel.Visibility = Visibility.Visible;
        StateRing.Visibility = Visibility.Visible;
        StateRing.IsActive = true;
        StateTitle.Text = "正在准备直播源";
        LiveIntro.Text = "正在读取直播源…";
        StateRetryButton.Visibility = Visibility.Collapsed;
        StateConfigButton.Visibility = Visibility.Collapsed;
        ChannelCount.Text = "正在读取直播源…";
    }

    private void ShowErrorState(string message)
    {
        Console.Visibility = Visibility.Collapsed;
        StatePanel.Visibility = Visibility.Visible;
        StateRing.IsActive = false;
        StateRing.Visibility = Visibility.Collapsed;
        StateTitle.Text = "直播源没有就绪";
        LiveIntro.Text = message;
        StateRetryButton.Visibility = Visibility.Visible;
        StateConfigButton.Visibility = Visibility.Visible;
        ChannelCount.Text = "直播源读取失败";
    }

    private void ShowEmptyState()
    {
        Console.Visibility = Visibility.Collapsed;
        StatePanel.Visibility = Visibility.Visible;
        StateRing.IsActive = false;
        StateRing.Visibility = Visibility.Collapsed;
        StateTitle.Text = "这个直播源里没有频道";
        LiveIntro.Text = "没有解析出可播放的频道。\n确认地址指向 TXT（分组,#genre#）或 M3U（#EXTM3U）直播源，或换一个源再试。";
        StateRetryButton.Visibility = Visibility.Visible;
        StateConfigButton.Visibility = Visibility.Visible;
        ChannelCount.Text = "0 个频道 · 0 个分组";
    }

    // ── 分组 chips ───────────────────────────────────────────────

    private void BuildGroupChips()
    {
        GroupChips.Children.Clear();
        if (_result is null)
        {
            return;
        }
        AddGroupChip("全部", "", _all.Count);
        foreach (var group in _result.Groups)
        {
            AddGroupChip(group.Name, group.Name, group.Channels.Count);
        }
        UpdateGroupChipVisuals();
    }

    private void AddGroupChip(string label, string group, int count)
    {
        var name = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var number = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture),
            FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
            FontSize = 9.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(name);
        content.Children.Add(number);

        var button = new Button
        {
            Content = content,
            Tag = group,
            Style = Application.Current.Resources["ChipButtonStyle"] as Style,
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += GroupChip_Click;
        AutomationProperties.SetName(button,
            group.Length == 0 ? $"全部分组，{count} 个频道" : $"分组：{group}，{count} 个频道");
        GroupChips.Children.Add(button);
    }

    private void UpdateGroupChipVisuals()
    {
        foreach (var button in GroupChips.Children.OfType<Button>())
        {
            var group = button.Tag as string ?? "";
            ApplyGroupChipState(button, string.Equals(group, _activeGroup, StringComparison.Ordinal));
        }
    }

    private static void ApplyGroupChipState(Button button, bool active)
    {
        button.Background = active ? LivePagePalette.Paper : LivePagePalette.Clear;
        if (button.Content is StackPanel { Children.Count: >= 2 } panel &&
            panel.Children[0] is TextBlock name &&
            panel.Children[1] is TextBlock number)
        {
            name.Foreground = active ? LivePagePalette.DarkInk : LivePagePalette.Muted;
            name.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            number.Foreground = active ? LivePagePalette.DarkInk : LivePagePalette.Faint;
            number.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void GroupChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }
        var group = button.Tag as string ?? "";
        if (string.Equals(group, _activeGroup, StringComparison.Ordinal))
        {
            return;
        }
        _activeGroup = group;
        UpdateGroupChipVisuals();
        RefreshChannelList();
    }

    private void ChannelSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingUi)
        {
            return;
        }
        _keyword = ChannelSearch.Text.Trim();
        RefreshChannelList();
    }

    private void FavOnly_Click(object sender, RoutedEventArgs e)
    {
        _favoritesOnly = !_favoritesOnly;
        UpdateFavOnlyVisual();
        RefreshChannelList();
    }

    private void UpdateFavOnlyVisual()
    {
        var count = AppPrefs.Current.LiveFavorites.Count;
        FavOnlyCount.Text = count.ToString(CultureInfo.InvariantCulture);
        FavOnlyButton.Background = _favoritesOnly ? LivePagePalette.Accent : LivePagePalette.Surface;
        FavOnlyButton.BorderBrush = _favoritesOnly ? LivePagePalette.Accent : LivePagePalette.Line;
        FavOnlyIcon.Text = _favoritesOnly ? "\uE735" : "\uE734";
        FavOnlyIcon.Foreground = _favoritesOnly ? LivePagePalette.DarkInk : LivePagePalette.Accent;
        FavOnlyCount.Foreground = _favoritesOnly ? LivePagePalette.DarkInk : LivePagePalette.Muted;
        AutomationProperties.SetHelpText(FavOnlyButton,
            _favoritesOnly ? "已开启：只显示收藏频道" : "未开启：显示全部频道");
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _activeGroup = "";
        _keyword = "";
        _favoritesOnly = false;
        if (ChannelSearch.Text.Length > 0)
        {
            _syncingUi = true;
            ChannelSearch.Text = "";
            _syncingUi = false;
        }
        UpdateGroupChipVisuals();
        UpdateFavOnlyVisual();
        RefreshChannelList();
        FocusChannelList();
    }

    // ── 频道列表与选中 ────────────────────────────────────────────

    /// <summary>按「分组 / 搜索 / 只看收藏」重算可见频道，并尽量保留原选中；否则选第一个可见频道。</summary>
    private void RefreshChannelList()
    {
        if (_result is null)
        {
            return;
        }
        var favorites = AppPrefs.Current.LiveFavorites;
        var keyword = _keyword;
        var filtered = _all
            .Where(c => _activeGroup.Length == 0 || string.Equals(c.Group, _activeGroup, StringComparison.Ordinal))
            .Where(c => keyword.Length == 0 ||
                        c.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        c.Group.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Where(c => !_favoritesOnly || favorites.Contains(c.Key))
            .ToList();

        var rows = filtered
            .Select(c => new ChannelVm(c, _numberOf.TryGetValue(c, out var no) ? no : 0, favorites.Contains(c.Key)))
            .ToList();
        _rows = rows;
        ChannelList.ItemsSource = rows;
        ChannelEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateChannelEmptyText();

        var target = _selected is not null && filtered.Any(c => ReferenceEquals(c, _selected))
            ? _selected
            : filtered.FirstOrDefault();
        SelectChannel(target);

        if (target is not null)
        {
            var vm = _rows.FirstOrDefault(r => ReferenceEquals(r.Channel, target));
            _selectedVm = vm;
            if (vm is not null)
            {
                var snapshot = rows;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (ReferenceEquals(ChannelList.ItemsSource, snapshot))
                    {
                        ChannelList.ScrollIntoView(vm);
                    }
                });
            }
        }
        else
        {
            _selectedVm = null;
        }
    }

    private void UpdateChannelEmptyText()
    {
        if (_rows.Count > 0)
        {
            return;
        }
        if (_favoritesOnly && _keyword.Length > 0)
        {
            ChannelEmptyHint.Text = $"收藏里没有包含「{_keyword}」的频道";
        }
        else if (_favoritesOnly)
        {
            ChannelEmptyHint.Text = "还没有收藏频道，点频道上的星标收藏";
        }
        else if (_keyword.Length > 0)
        {
            ChannelEmptyHint.Text = $"没有找到包含「{_keyword}」的频道";
        }
        else
        {
            ChannelEmptyHint.Text = "当前分组下没有频道";
        }
    }

    private void Channel_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ChannelVm vm)
        {
            SelectChannel(vm.Channel);
            FocusChannelList();
        }
    }

    /// <summary>唯一选中入口：同步行高亮、舞台、右栏节目单；EPG 命中缓存时立即出。</summary>
    private void SelectChannel(LiveChannel? channel)
    {
        var changed = !ReferenceEquals(_selected, channel);
        _selected = channel;
        _selectedVm = channel is null
            ? null
            : _rows.FirstOrDefault(r => ReferenceEquals(r.Channel, channel));

        foreach (var row in _rows)
        {
            row.IsSelected = ReferenceEquals(row.Channel, channel);
        }

        if (channel is null)
        {
            _epgRequestId++;
            _epgTimer?.Stop();
            _epgForChannel = "";
            _epgLoading = false;
            _programs = new List<LiveProgram>();
            ShowEmptyStage();
            GuideFooter.Text = "";
            GuideList.ItemsSource = null;
            ShowGuideEmpty(loading: false, noUrl: false, noChannel: true);
            return;
        }

        ShowStageFor(channel);
        GuideFooter.Text = $"CH {NoOf(channel)} · {channel.Group}";

        if (changed || !string.Equals(_epgForChannel, channel.Key, StringComparison.Ordinal))
        {
            _programs = new List<LiveProgram>();
            _epgForChannel = channel.Key;
            _epgDayOffset = 0;
            _epgTimer?.Stop();
            _guideScrollToTop = true;
            if (_epgCache.TryGetValue(channel.Key, out var cached))
            {
                _programs = cached;
                _epgLoading = false;
                RenderEpg();
            }
            else
            {
                _epgLoading = true;
                RenderEpg();
                _ = LoadEpgAsync(channel);
            }
        }
        else
        {
            RenderEpg();
        }
    }

    private void ShowStageFor(LiveChannel channel)
    {
        var spec = LiveVisuals.Emblem(channel.Name, channel.Group);
        StageContent.Visibility = Visibility.Visible;
        StagePlaceholder.Visibility = Visibility.Collapsed;
        StagePlayButton.Visibility = Visibility.Visible;
        StageFavoriteButton.Visibility = Visibility.Visible;
        StageCard.Background = LiveVisuals.StageGradient(channel.Name, channel.Group);
        StageCard.BorderBrush = LivePagePalette.LineStrong;
        StageGhost.Text = spec.Main;
        StageEmblem.Background = LiveVisuals.EmblemBackground(channel.Name, channel.Group);
        StageEmblemTop.Text = spec.Top;
        StageEmblemTop.Visibility = string.IsNullOrEmpty(spec.Top) ? Visibility.Collapsed : Visibility.Visible;
        StageEmblemMain.Text = spec.Main;
        StageEmblemMain.FontSize = LiveEmblemText.MainSize(spec.Top, spec.Main, large: true);
        ChannelName.Text = channel.Name;
        ChannelMeta.Text = $"CH {NoOf(channel)} · {channel.Group}";
        ApplyStageFavorite(AppPrefs.Current.LiveFavorites.Contains(channel.Key));
        WatchButton.IsEnabled = true;
        GuideButton.IsEnabled = true;
        PrevChannelButton.IsEnabled = true;
        NextChannelButton.IsEnabled = true;
        WatchButton.Opacity = 1;
        GuideButton.Opacity = 1;
        PrevChannelButton.Opacity = 1;
        NextChannelButton.Opacity = 1;
    }

    private void ShowEmptyStage()
    {
        var noRows = _result is { Ok: true } && _rows.Count == 0;
        StageContent.Visibility = Visibility.Collapsed;
        StagePlaceholder.Visibility = Visibility.Visible;
        StagePlayButton.Visibility = Visibility.Collapsed;
        StageFavoriteButton.Visibility = Visibility.Collapsed;
        StageCard.Background = LivePagePalette.Surface;
        StageCard.BorderBrush = LivePagePalette.Line;
        StageGhost.Text = "";
        StagePlaceholderTitle.Text = noRows ? "没有可显示的频道" : "未选择频道";
        StagePlaceholderHint.Text = noRows ? "调整搜索或清空筛选后再选台" : "从左侧列表挑一个频道开始";
        ChannelName.Text = "—";
        ChannelMeta.Text = "";
        WatchButton.IsEnabled = false;
        GuideButton.IsEnabled = false;
        PrevChannelButton.IsEnabled = false;
        NextChannelButton.IsEnabled = false;
        WatchButton.Opacity = 0.45;
        GuideButton.Opacity = 0.45;
        PrevChannelButton.Opacity = 0.45;
        NextChannelButton.Opacity = 0.45;
    }

    private string NoOf(LiveChannel channel)
        => _numberOf.TryGetValue(channel, out var no) ? no.ToString("00", CultureInfo.InvariantCulture) : "--";

    private void StageHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width <= 0)
        {
            return;
        }
        var height = Math.Clamp(width * 9 / 16, 220, 380);
        if (!_stageSized || Math.Abs(StageHost.Height - height) > 0.5)
        {
            StageHost.Height = height;
            _stageSized = true;
        }
        StageGhost.MaxWidth = Math.Max(120, width - 28);
    }

    private void FocusChannelList()
    {
        if (Console.Visibility == Visibility.Visible)
        {
            ChannelList.Focus(FocusState.Programmatic);
        }
    }

    private void MoveSelection(int delta)
    {
        if (_rows.Count == 0)
        {
            return;
        }
        var index = _selected is null ? -1 : _rows.FindIndex(r => ReferenceEquals(r.Channel, _selected));
        var next = index < 0
            ? (delta > 0 ? 0 : _rows.Count - 1)
            : Math.Clamp(index + delta, 0, _rows.Count - 1);
        if (next == index && _selected is not null)
        {
            ChannelList.Focus(FocusState.Programmatic);
            return;
        }
        var vm = _rows[next];
        SelectChannel(vm.Channel);
        ChannelList.ScrollIntoView(vm);
        ChannelList.Focus(FocusState.Programmatic);
    }

    // ── 收藏 ────────────────────────────────────────────────────

    private void ToggleFavorite(LiveChannel channel)
    {
        var favorites = AppPrefs.Current.LiveFavorites;
        bool nowFavorite;
        if (favorites.Contains(channel.Key))
        {
            favorites.Remove(channel.Key);
            nowFavorite = false;
        }
        else
        {
            favorites.Add(channel.Key);
            nowFavorite = true;
        }
        AppPrefs.Save();

        // 不重建 ItemsSource：行内星标 + 舞台星标即时更新，滚动位置保持不变。
        foreach (var row in _rows)
        {
            if (ReferenceEquals(row.Channel, channel))
            {
                row.IsFavorite = nowFavorite;
            }
        }
        UpdateFavOnlyVisual();
        if (ReferenceEquals(_selected, channel))
        {
            ApplyStageFavorite(nowFavorite);
        }
        if (_favoritesOnly)
        {
            RefreshChannelList();
        }
    }

    private void ApplyStageFavorite(bool favorite)
    {
        StageFavoriteIcon.Text = favorite ? "\uE735" : "\uE734";
        StageFavoriteIcon.Foreground = favorite ? LivePagePalette.Accent : LivePagePalette.Paper;
        StageFavoriteButton.BorderBrush = favorite ? LivePagePalette.Accent : LivePagePalette.LineStrong;
        AutomationProperties.SetHelpText(StageFavoriteButton,
            favorite ? "已收藏，点按取消收藏" : "未收藏，点按收藏");
    }

    private void RowFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChannelVm vm })
        {
            ToggleFavorite(vm.Channel);
        }
    }

    private void StageFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not null)
        {
            ToggleFavorite(_selected);
        }
    }

    // ── EPG（按频道缓存 + 防串台） ────────────────────────────────

    private async Task LoadEpgAsync(LiveChannel channel)
    {
        var key = channel.Key;
        var token = ++_epgRequestId;
        var epgUrl = AppPrefs.Current.LiveEpgUrl;

        if (string.IsNullOrWhiteSpace(epgUrl))
        {
            _epgCache[key] = new List<LiveProgram>();
            if (IsCurrentEpgRequest(token, channel, key))
            {
                _epgLoading = false;
                _programs = _epgCache[key];
                RenderEpg();
            }
            return;
        }

        try
        {
            var list = await LiveService.LoadEpgAsync(epgUrl, channel.Name, channel.EpgId);
            _epgCache[key] = list;
            if (!IsCurrentEpgRequest(token, channel, key))
            {
                return;
            }
            _epgLoading = false;
            _programs = list;
            RenderEpg();
            StartEpgTimer();
        }
        catch
        {
            _epgCache[key] = new List<LiveProgram>();
            if (!IsCurrentEpgRequest(token, channel, key))
            {
                return;
            }
            _epgLoading = false;
            _programs = new List<LiveProgram>();
            RenderEpg();
        }
    }

    private bool IsCurrentEpgRequest(int token, LiveChannel channel, string key)
        => token == _epgRequestId &&
           ReferenceEquals(_selected, channel) &&
           string.Equals(_epgForChannel, key, StringComparison.Ordinal);

    private void StartEpgTimer()
    {
        _epgTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _epgTimer.Tick -= EpgTimer_Tick;
        _epgTimer.Tick += EpgTimer_Tick;
        _epgTimer.Start();
    }

    private void EpgTimer_Tick(object? sender, object e) => RenderEpg();

    private void GuideReload_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || _epgLoading)
        {
            return;
        }
        _epgCache.Remove(_selected.Key);
        _programs = new List<LiveProgram>();
        _epgForChannel = _selected.Key;
        _epgLoading = true;
        _guideScrollToTop = true;
        RenderEpg();
        _ = LoadEpgAsync(_selected);
    }

    /// <summary>重画舞台底部「正在播出」与右侧今日节目单；弹层打开时一并刷新。</summary>
    private void RenderEpg()
    {
        var now = DateTimeOffset.Now;
        var viewDay = now.Date.AddDays(_epgDayOffset);
        GuideDate.Text = FormatGuideDay(viewDay, _epgDayOffset);
        var ordered = _programs.OrderBy(p => p.Start).ToList();
        var hasUrl = !string.IsNullOrWhiteSpace(AppPrefs.Current.LiveEpgUrl);

        if (_selected is not null)
        {
            if (_epgLoading)
            {
                StageNowPill.Visibility = Visibility.Collapsed;
                StageNowTitle.Text = "节目单加载中…";
                StageProgressRow.Visibility = Visibility.Collapsed;
                StageNextRow.Visibility = Visibility.Collapsed;
            }
            else
            {
                var current = ordered.FirstOrDefault(p => p.IsNow(now));
                var next = ordered.FirstOrDefault(p => p.Start > now);
                if (current is not null)
                {
                    StageNowPill.Visibility = Visibility.Visible;
                    StageNowTitle.Text = LiveService.DisplayTitle(current);
                    StageProgressRow.Visibility = Visibility.Visible;
                    var total = (current.End - current.Start).TotalSeconds;
                    var done = (now - current.Start).TotalSeconds;
                    StageProgress.Value = total <= 0 ? 0 : Math.Clamp(done / total, 0, 1);
                    StageNowTime.Text = current.RangeText;
                }
                else
                {
                    StageNowPill.Visibility = Visibility.Collapsed;
                    StageNowTitle.Text = ordered.Count == 0
                        ? DefaultNowTitle
                        : (hasUrl ? "正在播出 · 当前没有节目" : DefaultNowTitle);
                    StageProgressRow.Visibility = Visibility.Collapsed;
                }
                if (next is not null)
                {
                    StageNextRow.Visibility = Visibility.Visible;
                    StageNextText.Text = $"{next.Start:HH:mm} {LiveService.DisplayTitle(next)}";
                }
                else
                {
                    StageNextRow.Visibility = Visibility.Collapsed;
                }
            }
        }

        if (_selected is null)
        {
            GuideList.ItemsSource = null;
            ShowGuideEmpty(loading: false, noUrl: false, noChannel: true);
        }
        else if (_epgLoading)
        {
            ShowGuideEmpty(loading: true, noUrl: false, noChannel: false);
        }
        else if (!hasUrl)
        {
            GuideList.ItemsSource = null;
            ShowGuideEmpty(loading: false, noUrl: true, noChannel: false);
        }
        else
        {
            var window = BuildGuideForDay(ordered, now, viewDay, _epgDayOffset);
            if (window.Count == 0)
            {
                GuideList.ItemsSource = null;
                ShowGuideEmpty(loading: false, noUrl: false, noChannel: false);
            }
            else
            {
                var offset = GuideScroll.VerticalOffset;
                GuideEmpty.Visibility = Visibility.Collapsed;
                GuideRing.IsActive = false;
                GuideRing.Visibility = Visibility.Collapsed;
                GuideScroll.Visibility = Visibility.Visible;
                GuideList.ItemsSource = BuildEpgRows(window, now);
                var top = _guideScrollToTop ? 0 : offset;
                DispatcherQueue.TryEnqueue(() => GuideScroll.ChangeView(null, top, null, true));
                _guideScrollToTop = false;
            }
        }

        if (GuideOverlay.Visibility == Visibility.Visible)
        {
            RenderAllGuide();
        }
    }

    private void ShowGuideEmpty(bool loading, bool noUrl, bool noChannel)
    {
        GuideScroll.Visibility = Visibility.Collapsed;
        GuideEmpty.Visibility = Visibility.Visible;
        GuideRing.IsActive = loading;
        GuideRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        GuideConfigButton.Visibility = !loading && noUrl ? Visibility.Visible : Visibility.Collapsed;
        GuideReloadButton.Visibility = !loading && !noUrl && !noChannel ? Visibility.Visible : Visibility.Collapsed;
        if (loading)
        {
            GuideEmptyTitle.Text = "节目单加载中…";
            GuideEmptyHint.Text = "";
        }
        else if (noChannel)
        {
            GuideEmptyTitle.Text = "暂无节目单";
            GuideEmptyHint.Text = "从左侧选择一个频道后查看今日节目单。";
        }
        else if (noUrl)
        {
            GuideEmptyTitle.Text = "暂无节目单";
            GuideEmptyHint.Text = "还没有配置节目单地址\n在「直播源」里填写 XMLTV / EPG 地址后即可显示。";
        }
        else
        {
            GuideEmptyTitle.Text = "暂无节目单";
            GuideEmptyHint.Text = _epgDayOffset == 0
                ? "这个频道暂时没有节目单数据\n可以稍后重新加载，或换一个频道。"
                : "这一天没有节目单数据\n可以切换其它日期，或换一个频道。";
        }
    }

    /// <summary>今天窗口：最近 2 档已播 + 正在播 + 后续 4 档；其它日期返回当天全部节目。</summary>
    private static List<LiveProgram> BuildGuideForDay(
        List<LiveProgram> ordered, DateTimeOffset now, DateTimeOffset day, int dayOffset)
    {
        var dayStart = new DateTimeOffset(day.Year, day.Month, day.Day, 0, 0, 0, now.Offset);
        var dayEnd = dayStart.AddDays(1);
        var list = ordered.Where(p => p.End > dayStart && p.Start < dayEnd).ToList();
        if (dayOffset != 0)
        {
            return list;
        }
        var window = new List<LiveProgram>();
        window.AddRange(list.Where(p => p.End <= now).TakeLast(2));
        window.AddRange(list.Where(p => p.IsNow(now)).Take(1));
        window.AddRange(list.Where(p => p.Start > now).Take(4));
        return window;
    }

    private LiveCatchup.Config? CurrentCatchup(LiveChannel channel)
        => LiveCatchup.Current(channel.CatchupConfig, _result?.Catchup);

    private List<EpgRowVm> BuildEpgRows(IEnumerable<LiveProgram> programs, DateTimeOffset now)
    {
        var rows = new List<EpgRowVm>();
        var channel = _selected;
        var catchup = channel is null ? null : CurrentCatchup(channel);
        foreach (var program in programs)
        {
            var live = program.IsNow(now);
            var past = program.End <= now;
            var title = LiveService.DisplayTitle(program);
            var progress = 0d;
            if (live)
            {
                var total = (program.End - program.Start).TotalSeconds;
                progress = total <= 0 ? 0 : Math.Clamp((now - program.Start).TotalSeconds / total, 0, 1);
            }
            var canCatchup = false;
            if (channel is not null && past)
            {
                var replay = LiveCatchup.Build(channel.PlayUrl, catchup, program.Start, program.End);
                canCatchup = replay.Length > 0;
            }
            var badge = live ? "直播中" : past ? (canCatchup ? "回看" : "已播") : "";
            var state = live ? "，直播中" : past ? (canCatchup ? "，可回看" : "，已播") : "";
            rows.Add(new EpgRowVm
            {
                StartText = program.Start.ToString("HH:mm", CultureInfo.InvariantCulture),
                EndText = program.End.ToString("HH:mm", CultureInfo.InvariantCulture),
                Title = title,
                AutomationName = $"{(canCatchup ? "回看节目" : "查看节目单")}：{title}，{program.Start:HH:mm} 至 {program.End:HH:mm}{state}",
                RowBackground = live ? LivePagePalette.AccentSoft : LivePagePalette.Clear,
                RowBorderBrush = live ? LivePagePalette.AccentBorder : LivePagePalette.Clear,
                StartBrush = live ? LivePagePalette.Accent : LivePagePalette.Muted,
                EndBrush = LivePagePalette.Faint,
                TitleBrush = live ? LivePagePalette.Paper : (past ? LivePagePalette.Muted : LivePagePalette.Paper2),
                TitleWeight = live ? FontWeights.SemiBold : FontWeights.Normal,
                BadgeText = badge,
                BadgeVisibility = live || past ? Visibility.Visible : Visibility.Collapsed,
                BadgeBackground = live ? LivePagePalette.AccentSoft : LivePagePalette.Clear,
                BadgeBorderBrush = live ? LivePagePalette.AccentBorderSoft : LivePagePalette.Clear,
                BadgeForeground = live ? LivePagePalette.Accent : (canCatchup ? LivePagePalette.Accent : LivePagePalette.Faint),
                ProgressVisibility = live ? Visibility.Visible : Visibility.Collapsed,
                ProgressValue = progress,
                Program = program,
                CanCatchup = canCatchup,
            });
        }
        return rows;
    }

    private static string FormatGuideDay(DateTimeOffset day, int offset)
    {
        var week = day.DayOfWeek switch
        {
            DayOfWeek.Monday => "周一",
            DayOfWeek.Tuesday => "周二",
            DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四",
            DayOfWeek.Friday => "周五",
            DayOfWeek.Saturday => "周六",
            _ => "周日",
        };
        var label = offset switch
        {
            0 => "今天 · ",
            -1 => "昨天 · ",
            1 => "明天 · ",
            _ => "",
        };
        return $"{label}{day.Month}月{day.Day}日 · {week}";
    }

    private static string FormatGuideDate(DateTimeOffset now) => FormatGuideDay(now, 0);

    private void GuidePrevDay_Click(object sender, RoutedEventArgs e) => ShiftGuideDay(-1);
    private void GuideNextDay_Click(object sender, RoutedEventArgs e) => ShiftGuideDay(1);

    private void ShiftGuideDay(int delta)
    {
        var next = Math.Clamp(_epgDayOffset + delta, -7, 7);
        if (next == _epgDayOffset)
        {
            return;
        }
        _epgDayOffset = next;
        _guideScrollToTop = true;
        RenderEpg();
    }

    // ── 全部节目单弹层 ────────────────────────────────────────────

    private void OpenGuide()
    {
        if (_selected is null)
        {
            return;
        }
        GuideOverlay.Visibility = Visibility.Visible;
        RenderAllGuide();
        GuideCloseButton.Focus(FocusState.Programmatic);
    }

    private void OpenGuide_Click(object sender, RoutedEventArgs e) => OpenGuide();

    private void GuideRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EpgRowVm row } &&
            row.CanCatchup && row.Program is not null)
        {
            PlayCatchup(row.Program);
            return;
        }
        if (GuideOverlay.Visibility != Visibility.Visible)
        {
            OpenGuide();
        }
    }

    private void GuideDismiss_Click(object sender, RoutedEventArgs e)
    {
        GuideOverlay.Visibility = Visibility.Collapsed;
        FocusChannelList();
    }

    private void RenderAllGuide()
    {
        if (_selected is null)
        {
            return;
        }
        var now = DateTimeOffset.Now;
        var viewDay = now.Date.AddDays(_epgDayOffset);
        var ordered = _programs.OrderBy(p => p.Start).ToList();
        var hasUrl = !string.IsNullOrWhiteSpace(AppPrefs.Current.LiveEpgUrl);
        AllGuideMeta.Text = $"{FormatGuideDay(viewDay, _epgDayOffset)} · {_selected.Name}";

        if (_epgLoading)
        {
            ShowAllGuideEmpty("节目单加载中…", "", showConfig: false);
            return;
        }
        if (!hasUrl)
        {
            ShowAllGuideEmpty("暂无节目单",
                "还没有配置节目单地址。\n在「直播源」里填写 XMLTV / EPG 地址后即可查看今日节目单。",
                showConfig: true);
            return;
        }

        // 「当天」= 与选中日期 0–24 点有交集的节目（含跨零点的）。
        var dayStart = new DateTimeOffset(viewDay.Year, viewDay.Month, viewDay.Day, 0, 0, 0, now.Offset);
        var dayEnd = dayStart.AddDays(1);
        var today = ordered.Where(p => p.End > dayStart && p.Start < dayEnd).ToList();
        if (today.Count == 0)
        {
            ShowAllGuideEmpty("暂无节目单",
                _epgDayOffset == 0 ? "这个频道今天没有节目单数据。" : "这一天没有节目单数据，可以切换其它日期。",
                showConfig: false);
            return;
        }

        var offset = AllGuideScroll.VerticalOffset;
        AllGuideEmpty.Visibility = Visibility.Collapsed;
        AllGuideScroll.Visibility = Visibility.Visible;
        AllGuideList.ItemsSource = BuildEpgRows(today, now);
        AllGuideCount.Text = $"{today.Count} 档节目";
        DispatcherQueue.TryEnqueue(() => AllGuideScroll.ChangeView(null, offset, null, true));
    }

    private void ShowAllGuideEmpty(string title, string hint, bool showConfig)
    {
        AllGuideScroll.Visibility = Visibility.Collapsed;
        AllGuideEmpty.Visibility = Visibility.Visible;
        AllGuideEmptyTitle.Text = title;
        AllGuideEmptyHint.Text = hint;
        AllGuideConfigButton.Visibility = showConfig ? Visibility.Visible : Visibility.Collapsed;
        AllGuideCount.Text = "";
    }

    // ── 直播源配置弹层（保留旧逻辑） ──────────────────────────────

    private void Configure_Click(object sender, RoutedEventArgs e) => OpenConfig();

    private void OpenConfig()
    {
        SourceBox.Text = AppPrefs.Current.LiveApiUrl;
        EpgBox.Text = AppPrefs.Current.LiveEpgUrl;
        ConfigOverlay.Visibility = Visibility.Visible;
        SourceBox.Focus(FocusState.Programmatic);
    }

    private void ConfigDismiss_Click(object sender, RoutedEventArgs e)
    {
        ConfigOverlay.Visibility = Visibility.Collapsed;
        FocusChannelList();
    }

    private void GuideConfig_Click(object sender, RoutedEventArgs e)
    {
        GuideOverlay.Visibility = Visibility.Collapsed;
        OpenConfig();
    }

    private async void ConfigSave_Click(object sender, RoutedEventArgs e)
    {
        var prefs = AppPrefs.Current;
        prefs.LiveApiUrl = SourceBox.Text.Trim();
        prefs.LiveEpgUrl = EpgBox.Text.Trim();
        AppPrefs.Save();
        ConfigOverlay.Visibility = Visibility.Collapsed;

        _result = null;
        _epgCache.Clear();
        _programs = new List<LiveProgram>();
        _epgForChannel = "";
        _epgRequestId++;
        _epgTimer?.Stop();
        _epgLoading = false;
        await ReloadAsync();
    }

    // ── 播放 / 切台 ──────────────────────────────────────────────

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not null)
        {
            PlayChannel(_selected);
        }
    }

    private void PlayChannel(LiveChannel channel)
    {
        if (string.IsNullOrWhiteSpace(channel.PlayUrl))
        {
            App.MainWindow?.ShowStatus("这个频道没有可用地址");
            return;
        }
        OpenLivePlayer(channel, channel.PlayUrl, "直播", channel.Name);
    }

    private void PlayCatchup(LiveProgram program)
    {
        var channel = _selected;
        if (channel is null)
        {
            return;
        }
        var url = LiveCatchup.Build(channel.PlayUrl, CurrentCatchup(channel), program.Start, program.End);
        if (string.IsNullOrWhiteSpace(url))
        {
            App.MainWindow?.ShowStatus("这个频道不支持回看");
            return;
        }
        GuideOverlay.Visibility = Visibility.Collapsed;
        var title = LiveService.DisplayTitle(program);
        OpenLivePlayer(channel, url, $"回看 · {title}", $"{channel.Name} · {title}");
    }

    private void OpenLivePlayer(LiveChannel channel, string url, string episodeName, string title)
    {
        var prefs = AppPrefs.Current;
        prefs.LiveLastChannel = channel.Key;
        AppPrefs.Save();

        // 展平后的全频道列表 + 当前下标，供播放页内换台。
        var channels = _all;
        var index = channels.FindIndex(c => ReferenceEquals(c, channel));
        if (index < 0)
        {
            channels = new List<LiveChannel> { channel };
            index = 0;
        }

        var info = new PlayInfoDto
        {
            Title = title,
            Url = url,
            Headers = channel.Headers(),
            Note = channel.Group,
        };
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = new Film
            {
                Id = "live-" + channel.Key,
                Title = title,
                En = "LIVE",
                Kind = "直播",
                KindEn = "LIVE",
                SourceName = channel.Group,
                Duration = "LIVE",
            },
            Episode = 1,
            EpisodeName = episodeName,
            SourceName = channel.Group,
            Info = info,
            IsLive = true,
            LiveChannelName = channel.Name,
            LiveGroup = channel.Group,
            LiveChannels = channels,
            LiveChannelIndex = index,
        });
    }

    private void PrevChannel_Click(object sender, RoutedEventArgs e) => MoveSelection(-1);

    private void NextChannel_Click(object sender, RoutedEventArgs e) => MoveSelection(1);

    private void Reload_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

    // ── 键盘：↑↓ 选台 · Enter 播放 · F 收藏 · E 节目单 · Esc 关弹层 ──

    private void Page_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (XamlRoot is null)
        {
            return;
        }
        var key = e.Key;

        // 弹层优先：配置弹层只接管 Esc，把输入留给输入框。
        if (ConfigOverlay.Visibility == Visibility.Visible)
        {
            if (key == VirtualKey.Escape)
            {
                e.Handled = true;
                ConfigOverlay.Visibility = Visibility.Collapsed;
                FocusChannelList();
            }
            return;
        }
        if (GuideOverlay.Visibility == Visibility.Visible)
        {
            if (key == VirtualKey.Escape || key == VirtualKey.E)
            {
                e.Handled = true;
                GuideOverlay.Visibility = Visibility.Collapsed;
                FocusChannelList();
            }
            return;
        }

        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (focused is TextBox)
        {
            // 搜索框内不抢方向键 / 字符；Esc 清空搜索，空搜索时退回列表。
            if (key == VirtualKey.Escape)
            {
                e.Handled = true;
                if (ChannelSearch.Text.Length > 0)
                {
                    ChannelSearch.Text = "";
                }
                else
                {
                    FocusChannelList();
                }
            }
            return;
        }

        switch (key)
        {
            case VirtualKey.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case VirtualKey.Down:
                e.Handled = true;
                MoveSelection(1);
                break;
            case VirtualKey.Enter:
                // 焦点在按钮上时让按钮自己响应 Enter（观看直播 / 节目单 / 星标…）。
                if (focused is Button)
                {
                    return;
                }
                e.Handled = true;
                if (_selected is not null)
                {
                    PlayChannel(_selected);
                }
                break;
            case VirtualKey.F:
                e.Handled = true;
                if (_selected is not null)
                {
                    ToggleFavorite(_selected);
                    FocusChannelList();
                }
                break;
            case VirtualKey.E:
                e.Handled = true;
                OpenGuide();
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                if (ChannelSearch.Text.Length > 0)
                {
                    _syncingUi = true;
                    ChannelSearch.Text = "";
                    _syncingUi = false;
                    _keyword = "";
                    RefreshChannelList();
                }
                FocusChannelList();
                break;
        }
    }
}
