using System.Diagnostics;
using System.Text.RegularExpressions;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace CatClawVideo.Win.Pages;

public sealed partial class HomePage : Page
{
    private string _activeCategoryId = "all";
    private bool _realLoading;
    private bool _categoryLoading;
    private bool _loadingMore;
    private bool _siteSwitching;
    private List<SiteChoice> _homeSites = new();
    private Film? _heroFilm;

    // ── 多维筛选 / 分页状态（TVBox filters + page/pagecount）─────────────
    private List<FilterGroupDto> _filters = new();
    private readonly Dictionary<string, string> _activeFilters = new(StringComparer.OrdinalIgnoreCase);
    private int _page = 1;
    private int _pageCount;
    private bool _pageExhausted;

    /// <summary>筛选 chip 的载荷：属于哪一组 + 选中值（空串 = 该组「全部」）。</summary>
    private sealed record FilterSelection(string Key, string Value);

    // ── 「等待片库」进度条 / 等待动画状态 ─────────────────────────────────
    private bool _waiting;
    private bool _waitFinishing;      // 已拿到结果，正在收尾到 100%（这段时间由收尾动画驱动，定时器让位）
    private bool _homeLoadFailed;     // 首页加载失败/超时：Hero 与空态显示明确错误，而不是永远“等待片库”
    private bool _homeNoSource;
    private long _waitStartTicks;
    private long _waitStageStartTicks;
    private HomeLoadStage _waitStage = HomeLoadStage.Config;
    private double _waitPct;          // 当前显示总进度 0..100（单调不回退）
    private double _waitStageBase;    // 本阶段起点（接上一阶段显示值，避免跳变）
    private double _waitStageCeil;    // 本阶段上限
    private DispatcherTimer? _waitTimer;
    private Ellipse[] _waitStepRings = Array.Empty<Ellipse>();
    private FontIcon[] _waitStepChecks = Array.Empty<FontIcon>();
    private TextBlock[] _waitStepLabels = Array.Empty<TextBlock>();
    private Rectangle[] _waitStepSeps = Array.Empty<Rectangle>();

    /// <summary>等待阶段 → 主/侧文案。索引 = HomeLoadStage。</summary>
    private static readonly string[] WaitStageLabels =
    {
        "正在读取订阅配置",
        "正在启动播放内核",
        "正在连接订阅源",
        "正在拉取片库列表",
    };

    /// <summary>等待阶段 → 进度区间（8% / 58% / 82% 的刻度就是这三处分界）。</summary>
    private static readonly double[] WaitStageFrom = { 0, 8, 58, 82 };
    private static readonly double[] WaitStageTo = { 8, 58, 82, 100 };

    /// <summary>阶段内进度缓动的时间常数（毫秒）：1 - exp(-t/τ)，只逼近不上限，阶段推进才翻篇。</summary>
    private static readonly double[] WaitStageTauMs = { 400, 6000, 2000, 1500 };

    public HomePage()
    {
        InitializeComponent();
        _waitStepRings = new[] { HeroStepRing1, HeroStepRing2, HeroStepRing3, HeroStepRing4 };
        _waitStepChecks = new[] { HeroStepCheck1, HeroStepCheck2, HeroStepCheck3, HeroStepCheck4 };
        _waitStepLabels = new[] { HeroStepText1, HeroStepText2, HeroStepText3, HeroStepText4 };
        _waitStepSeps = new[] { HeroStepSep1, HeroStepSep2, HeroStepSep3 };
        _waitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _waitTimer.Tick += WaitTimer_Tick;
        Loaded += HomePage_Loaded;
        PageScroll.ViewChanged += PageScroll_ViewChanged;
    }

    /// <summary>首页「继续观看」卡：最近一条播放历史。</summary>
    private HistoryItemDto? _continueEntry;

    private async void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        _activeCategoryId = CatalogStore.ActiveCategoryId.Length > 0 ? CatalogStore.ActiveCategoryId : "all";
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        ShowFilms();
        _ = LoadContinueAsync();
        if (CatalogStore.Films.Count > 0)
        {
            var films = CatalogStore.Films;
            var siteName = CleanSiteName(films[0].SourceName);
            SourcePillName.Text = string.IsNullOrWhiteSpace(siteName)
                ? TvBoxConfigService.ActiveSourceLabel
                : $"{siteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = $"{films.Count} 部";
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            HomeIntro.Text = $"{films.Count} 部真实条目";
            SetHero(films[0]);
            return;
        }
        if (!_realLoading)
        {
            _realLoading = true;
            _ = LoadRealAsync();
        }
    }

    /// <summary>
    /// 订阅源经常把「第03集/周二二更」这类排期文本塞进 quote/description，
    /// 它不是简介。命中这些形状就当作没有简介。
    /// </summary>
    private static bool LooksLikeScheduleNoise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        var value = text.Trim();
        if (value.Length < 4 || value is "—" or "-")
        {
            return true;
        }
        return Regex.IsMatch(value, @"^(第\s*\d+\s*集|全\s*\d+\s*集)")
               || Regex.IsMatch(value, @"周[一二三四五六日天].{0,4}更")
               || value.Contains("更新至", StringComparison.Ordinal)
               || Regex.IsMatch(value, @"^[\d\s./:-]+$");
    }

    /// <summary>
    /// 订阅源给的站点名常带尾缀（实测「立播|不卡·饭太硬 TV 18 部」），
    /// 直接拼进「N 部真实条目，来自 X」会重复出现数量。这里只去掉尾部的「N 部」。
    /// </summary>
    private static string CleanSiteName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "";
        }
        var cleaned = Regex.Replace(name, @"\s*\d+\s*部\s*$", "").Trim();
        return cleaned.Length > 0 ? cleaned : name.Trim();
    }

    private async Task LoadRealAsync()
    {
        _homeLoadFailed = false;
        _homeNoSource = false;
        EnterWaitingState();
        HomeRetryButton.Visibility = Visibility.Collapsed;
        try
        {
            SourcePillName.Text = $"{TvBoxConfigService.ActiveSourceLabel} · 连接中";
            // 订阅源/Guard 的 homeContent 偶发长时间不返回（尤其下载盘类源）；不能让首页无限卡在加载态。
            // 正常冷启动约 20–30 秒，这里给 50 秒；超时后退出等待、明确提示并给“重新加载”按钮。
            var result = await RealCatalogService.LoadHomeAsync(onStage: OnHomeStage)
                .WaitAsync(TimeSpan.FromSeconds(50));
            await CompleteWaitingStateAsync(result.Films.Count);
            _homeLoadFailed = false;
            _homeNoSource = false;
            HomeRetryButton.Visibility = Visibility.Collapsed;
            ApplyResult(result, append: false);
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
        }
        catch (Exception ex)
        {
            var noSource = ex.Message.Contains("还没有片源", StringComparison.Ordinal);
            var timedOut = ex is TimeoutException;
            _homeLoadFailed = true;
            _homeNoSource = noSource;
            ExitWaitingState();
            SourcePillName.Text = noSource ? "还没有片源" : timedOut ? "订阅源响应超时" : "订阅源连接失败";
            SourcePillCount.Text = "0 部";
            App.MainWindow?.SetStatus(noSource ? "NO SOURCE" : "LIVE · OFFLINE");
            HomeIntro.Text = noSource
                ? "还没有接入任何订阅源，去「片源」页添加一个。"
                : timedOut
                    ? "订阅源首页 50 秒内没有响应，点「重新加载」再试一次，或去「片源」页重新检测。"
                    : "订阅源暂时连不上，点「重新加载」再试一次，或去「片源」页重新检测。";
            ClearHero();
            ShowFilms();
            HomeRetryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            _realLoading = false;
        }
    }

    // ── 「等待片库」进度条 / 等待动画 ─────────────────────────────────────

    /// <summary>RealCatalogService 的加载阶段回调（在线程池上触发）→ 切回 UI 线程。</summary>
    private void OnHomeStage(HomeLoadStage stage)
    {
        if (!_waiting)
        {
            return;
        }
        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyWaitStage(stage);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => ApplyWaitStage(stage));
        }
    }

    /// <summary>进入「等待片库」态：隐藏正常 hero 元信息，显示进度条 / 片盘占位 / 骨架卡并启动动画。</summary>
    private void EnterWaitingState()
    {
        if (_waiting)
        {
            return;
        }
        _waiting = true;
        _waitFinishing = false;
        UpdateHomeHeadline();
        HomeRetryButton.Visibility = Visibility.Collapsed;
        _waitPct = 0;
        _waitStartTicks = Stopwatch.GetTimestamp();
        _waitStageStartTicks = _waitStartTicks;
        _waitStage = HomeLoadStage.Config;
        _waitStageBase = 0;
        _waitStageCeil = WaitStageTo[0];

        ClearHero();
        HeroTitle.Text = "正在加载片库";
        HeroEn.Text = "LOADING";
        HeroTypingDots.Visibility = Visibility.Visible;
        HeroPosterSkeleton.Visibility = Visibility.Visible;
        HeroLoadingPanel.Visibility = Visibility.Visible;
        HeroBeam.Visibility = Visibility.Visible;
        HeroMetaRow.Visibility = Visibility.Collapsed;
        HeroQuote.Visibility = Visibility.Collapsed;
        SideStateDot.Visibility = Visibility.Visible;
        SideMiniTrack.Visibility = Visibility.Visible;
        SideWaitHint.Visibility = Visibility.Visible;
        SideWaitHint.Text = "冷启动 · 首次会比较慢";
        HomeSkeleton.Visibility = Visibility.Visible;
        HomeEmpty.Visibility = Visibility.Collapsed;
        HomeLoadMore.Visibility = Visibility.Collapsed;

        ApplyWaitStage(HomeLoadStage.Config);
        ApplyWaitProgress(0);
        HeroElapsedText.Text = "已等待 0.0 秒";
        HeroWaitHint.Text = "首次冷启动通常需要 10–20 秒";

        StartWaitAnimations();
        _waitTimer?.Start();
    }

    /// <summary>退出「等待片库」态：停表停动画，恢复 hero 的正常元素（内容由 ApplyResult / ClearHero 接管）。</summary>
    private void ExitWaitingState()
    {
        if (!_waiting)
        {
            return;
        }
        _waiting = false;
        _waitFinishing = false;
        UpdateHomeHeadline();
        _waitTimer?.Stop();
        StopWaitAnimations();

        HeroLoadingPanel.Visibility = Visibility.Collapsed;
        HeroTypingDots.Visibility = Visibility.Collapsed;
        HeroPosterSkeleton.Visibility = Visibility.Collapsed;
        HeroBeam.Visibility = Visibility.Collapsed;
        HeroMetaRow.Visibility = Visibility.Visible;
        HeroQuote.Visibility = Visibility.Visible;
        SideStateDot.Visibility = Visibility.Collapsed;
        SideMiniTrack.Visibility = Visibility.Collapsed;
        SideWaitHint.Visibility = Visibility.Collapsed;
        HomeSkeleton.Visibility = Visibility.Collapsed;
        HomeEmpty.Visibility = CatalogStore.Films.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 动画 Stop 之后把静态值写回默认，避免下一轮从奇怪的状态开始。
        HeroDot1.Opacity = 0.25;
        HeroDot2.Opacity = 0.25;
        HeroDot3.Opacity = 0.25;
        HeroPulseHalo.Opacity = 0;
        SideStateDot.Opacity = 1;
        HomeSkeleton.Opacity = 1;
        HeroPctNum.Text = "0";
    }

    private void ApplyWaitStage(HomeLoadStage stage)
    {
        if (!_waiting)
        {
            return;
        }
        var idx = Math.Clamp((int)stage, 0, WaitStageLabels.Length - 1);
        _waitStage = stage;
        _waitStageStartTicks = Stopwatch.GetTimestamp();
        _waitStageBase = Math.Max(_waitPct, WaitStageFrom[idx]);
        _waitStageCeil = WaitStageTo[idx];

        HeroStageText.Text = WaitStageLabels[idx];
        SideQuoteText.Text = WaitStageLabels[idx];
        SideWaitHint.Text = idx switch
        {
            0 => "读取本地配置…",
            1 => "冷启动 · 首次会比较慢",
            2 => "等待站点响应…",
            _ => "整理影片与线路…",
        };

        for (var i = 0; i < _waitStepRings.Length; i++)
        {
            SetWaitStep(i, i < idx ? 2 : i == idx ? 1 : 0);
        }
        var sepPassed = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x70, 0xE7, 0xA2, 0x3E));
        var sepPending = (Brush)Application.Current.Resources["LineBrush"];
        for (var i = 0; i < _waitStepSeps.Length; i++)
        {
            _waitStepSeps[i].Fill = i < idx ? sepPassed : sepPending;
        }
    }

    /// <summary>0 = 待办，1 = 当前，2 = 已完成。</summary>
    private void SetWaitStep(int i, int state)
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var accentSoft = (Brush)Application.Current.Resources["AccentSoftBrush"];
        var line = (Brush)Application.Current.Resources["LineStrongBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var faint = (Brush)Application.Current.Resources["FaintBrush"];
        var paper2 = (Brush)Application.Current.Resources["Paper2Brush"];
        var ring = _waitStepRings[i];
        var check = _waitStepChecks[i];
        var label = _waitStepLabels[i];
        switch (state)
        {
            case 1:
                ring.Stroke = accent;
                ring.Fill = accentSoft;
                check.Visibility = Visibility.Collapsed;
                label.Foreground = paper2;
                break;
            case 2:
                ring.Stroke = accent;
                ring.Fill = accent;
                check.Visibility = Visibility.Visible;
                label.Foreground = muted;
                break;
            default:
                ring.Stroke = line;
                ring.Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                check.Visibility = Visibility.Collapsed;
                label.Foreground = faint;
                break;
        }
    }

    private void WaitTimer_Tick(object? sender, object e)
    {
        if (!_waiting || _waitFinishing)
        {
            return;
        }
        var now = Stopwatch.GetTimestamp();
        var totalMs = (now - _waitStartTicks) * 1000.0 / Stopwatch.Frequency;
        var stageMs = (now - _waitStageStartTicks) * 1000.0 / Stopwatch.Frequency;

        var idx = Math.Clamp((int)_waitStage, 0, WaitStageLabels.Length - 1);
        var frac = 1 - Math.Exp(-stageMs / WaitStageTauMs[idx]);
        var target = _waitStageBase + (_waitStageCeil - _waitStageBase) * frac;
        ApplyWaitProgress(Math.Max(_waitPct, Math.Min(99.4, target)));

        HeroElapsedText.Text = $"已等待 {totalMs / 1000.0:0.0} 秒";
        if (totalMs >= 12000)
        {
            HeroWaitHint.Text = idx >= 2
                ? "订阅源响应较慢，仍在等待…"
                : "首次冷启动可能会久一点，请稍候…";
        }
    }

    /// <summary>
    /// 加载真正返回后「收尾」：把剩余阶段走完、进度推到 100%、停一下「片库已就绪」再切内容。
    /// <para>真实链路里 Connect / Fetch 常常只有几十毫秒（海报已缓存时），不补这一段的话，
    /// 用户会看到进度停在引擎段就直接出片 —— 体感上就是「还没到 100 就启动了」。</para>
    /// </summary>
    private async Task CompleteWaitingStateAsync(int filmCount)
    {
        if (!_waiting)
        {
            return;
        }
        _waitFinishing = true;
        _waitTimer?.Stop();
        try
        {
            var idx = Math.Clamp((int)_waitStage, 0, WaitStageLabels.Length - 1);
            for (var i = idx + 1; i < WaitStageLabels.Length; i++)
            {
                ApplyWaitStage((HomeLoadStage)i);
                await AnimateWaitToAsync(WaitStageTo[i], i == WaitStageLabels.Length - 1 ? 260 : 180);
            }
            if (idx == WaitStageLabels.Length - 1)
            {
                await AnimateWaitToAsync(100, 260);
            }

            ApplyWaitReady(filmCount);
            await Task.Delay(480);
        }
        catch
        {
            // 收尾动画出问题也要照常进内容。
        }
        finally
        {
            _waitFinishing = false;
            ExitWaitingState();
        }
    }

    /// <summary>把进度从当前值平滑推到目标值（easeOutCubic，约 60fps）。</summary>
    private async Task AnimateWaitToAsync(double target, int durationMs)
    {
        var from = _waitPct;
        if (Math.Abs(target - from) < 0.01)
        {
            ApplyWaitProgress(target);
            return;
        }
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var k = Math.Clamp(sw.ElapsedMilliseconds / (double)durationMs, 0, 1);
            var eased = 1 - Math.Pow(1 - k, 3);
            ApplyWaitProgress(from + (target - from) * eased);
            if (k >= 1)
            {
                break;
            }
            await Task.Delay(16);
        }
        ApplyWaitProgress(target);
    }

    /// <summary>100% 就绪态：四步全勾 + 「片库已就绪」。</summary>
    private void ApplyWaitReady(int filmCount)
    {
        var elapsed = (Stopwatch.GetTimestamp() - _waitStartTicks) * 1000.0 / Stopwatch.Frequency / 1000.0;
        HeroStageText.Text = "片库已就绪";
        SideQuoteText.Text = "片库内容已加载完成";
        SideWaitHint.Text = $"共 {filmCount} 部 · 可以开始观看了";
        HeroElapsedText.Text = $"共 {filmCount} 部";
        HeroWaitHint.Text = $"用时 {elapsed:0.0} 秒";
        HeroTitle.Text = "片库已就绪";
        HeroTypingDots.Visibility = Visibility.Collapsed;

        for (var i = 0; i < _waitStepRings.Length; i++)
        {
            SetWaitStep(i, 2);
        }
        var sepPassed = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x70, 0xE7, 0xA2, 0x3E));
        foreach (var sep in _waitStepSeps)
        {
            sep.Fill = sepPassed;
        }
        ApplyWaitProgress(100);
    }

    private void ApplyWaitProgress(double pct)
    {
        _waitPct = Math.Clamp(pct, 0, 100);
        var trackW = HeroProgressTrack.ActualWidth;
        if (trackW > 0)
        {
            var fillW = trackW * _waitPct / 100.0;
            HeroProgressFill.Width = fillW;
            HeroProgressDotTranslate.X = fillW - 4.5;
        }
        var sideW = SideMiniTrack.ActualWidth;
        if (sideW > 0)
        {
            SideMiniFill.Width = sideW * _waitPct / 100.0;
        }
        HeroPctNum.Text = ((int)Math.Round(_waitPct)).ToString();
    }

    private void HeroProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyWaitProgress(_waitPct);
    }

    /// <summary>
    /// 启动等待动画。
    /// 说明：这里不按 UISettings.AnimationsEnabled 关闭 —— 不少机器（远程桌面 / 最佳性能）这项是关的，
    /// 按系统设置走会让整个「等待片库」一点动效都看不到。动效只覆盖等待这一小段时间，且只动
    /// opacity / transform，不影响加载逻辑；要遵循系统设置的话，在这里加一行判断即可。
    /// </summary>
    private void StartWaitAnimations()
    {
        try
        {
            WaitingLoopStoryboard.Begin();
        }
        catch
        {
            // 动效失败不该影响加载本身。
        }
    }

    private void StopWaitAnimations()
    {
        try
        {
            WaitingLoopStoryboard.Stop();
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>
    /// 把一次加载结果落到片库与筛选/分页状态。
    /// <para>append=true 是滚动加载下一页：只追加，不重建分类/筛选（否则用户正拖着的
    /// 筛选条会被重置、滚动位置也会跳）。</para>
    /// </summary>
    private void ApplyResult(RealHomeResult result, bool append)
    {
        _homeLoadFailed = false;
        _homeNoSource = false;
        if (HomeRetryButton is not null)
        {
            HomeRetryButton.Visibility = Visibility.Collapsed;
        }
        if (append)
        {
            CatalogStore.Append(result.Films);
        }
        else
        {
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);
            _activeCategoryId = result.ActiveCategoryId.Length > 0 ? result.ActiveCategoryId : "all";
            BuildCategoryChips(result.Categories, _activeCategoryId);
            UpdateSectionTitle();
        }

        _filters = result.Filters;
        _page = result.Page <= 0 ? 1 : result.Page;
        _pageCount = result.PageCount;
        _pageExhausted = result.Films.Count == 0
                         || (_pageCount > 0 && _page >= _pageCount);
        BuildFilterChips();

        var siteName = CleanSiteName(result.SiteName);
        SourcePillName.Text = string.IsNullOrWhiteSpace(siteName)
            ? TvBoxConfigService.ActiveSourceLabel
            : $"{siteName} · {TvBoxConfigService.ActiveSourceLabel}";
        SourcePillCount.Text = $"{CatalogStore.Films.Count} 部";
        HomeIntro.Text = _activeFilters.Count > 0
            ? $"{CatalogStore.Films.Count} 部 · 已筛选 {_activeFilters.Count} 项"
            : $"{CatalogStore.Films.Count} 部真实条目";

        if (!append && result.Films.Count > 0)
        {
            SetHero(result.Films[0]);
        }
        ShowFilms();
        UpdateLoadMoreHint();
    }

    /// <summary>首页离线/超时态的「重新加载」按钮：重新向订阅源请求片库，不再只能干等“等待片库”。</summary>
    private async void HomeRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_realLoading)
        {
            return;
        }
        _realLoading = true;
        try
        {
            await LoadRealAsync();
        }
        finally
        {
            _realLoading = false;
        }
    }

    /// <summary>读最近一条历史，填「继续观看」卡。核心不可用时保持空态，不弹错。</summary>
    private async Task LoadContinueAsync()
    {
        try
        {
            var items = await PlaybackStore.ListAsync(3);
            _continueEntry = items.FirstOrDefault();
            if (_continueEntry is null)
            {
                ContinueCard.Visibility = Visibility.Collapsed;
                ContinueEmpty.Visibility = Visibility.Visible;
                ContinueMore.Text = "";
                return;
            }
            ContinueTitle.Text = _continueEntry.Title;
            ContinueSub.Text = $"{_continueEntry.EpisodeName} · {_continueEntry.PositionText}";
            ContinueProgress.Value = _continueEntry.Duration > 0
                ? Math.Clamp(_continueEntry.Position / _continueEntry.Duration, 0, 1)
                : 0;
            ContinueCard.Visibility = Visibility.Visible;
            ContinueEmpty.Visibility = Visibility.Collapsed;
            ContinueMore.Text = items.Count > 1 ? $"+{items.Count - 1}" : "";
        }
        catch
        {
            ContinueCard.Visibility = Visibility.Collapsed;
            ContinueEmpty.Visibility = Visibility.Visible;
        }
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (_continueEntry is null)
        {
            return;
        }
        var entry = _continueEntry;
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
            StartFullScreen = true,
        });
    }

    private void ShowFilms()
    {
        var films = CatalogStore.Films
            .Select((f, i) => new PosterVm(f, i + 1))
            .ToList();
        PosterRepeater.ItemsSource = films;
        HomeCount.Text = $"{films.Count} 部";
        // 等待片库时用骨架卡占位，别把「这个分类暂时没有片子」的空态提前亮出来。
        HomeEmpty.Visibility = films.Count == 0 && !_waiting ? Visibility.Visible : Visibility.Collapsed;
        if (films.Count == 0)
        {
            SourcePillName.Text = string.IsNullOrWhiteSpace(CatalogStore.SiteName)
                ? "未连接订阅源"
                : $"{CatalogStore.SiteName} · {TvBoxConfigService.ActiveSourceLabel}";
            SourcePillCount.Text = "0 部";
            ClearHero();
            if (!_waiting)
            {
                if (_homeLoadFailed)
                {
                    HomeEmptyTitle.Text = _homeNoSource ? "还没有可用片源" : "片库还没有加载出来";
                    HomeEmptySub.Text = _homeNoSource
                        ? "去「片源」页添加一个订阅源，再回来重新加载。"
                        : "订阅源响应超时或连接失败，点上方「重新加载」再试一次。";
                }
                else
                {
                    HomeEmptyTitle.Text = "这个分类暂时没有片子";
                    HomeEmptySub.Text = "换个类型，或者去检索页找找。";
                }
            }
        }
        UpdateHomeHeadline();
    }

    /// <summary>
    /// 首页大标题不再写死「今晚」等时段/场景文案：
    /// 加载中显示真实进度态，选分类时显示当前分类名，其余按当前订阅源动态生成（无源回退为「发现影片」）。
    /// </summary>
    private void UpdateHomeHeadline()
    {
        if (HomeHeadline is null)
        {
            return;
        }
        if (_waiting)
        {
            HomeHeadline.Text = "正在加载片库";
            return;
        }
        if (!string.IsNullOrWhiteSpace(_activeCategoryId) && _activeCategoryId != "all")
        {
            var category = CatalogStore.Categories.FirstOrDefault(c =>
                string.Equals(c.Id, _activeCategoryId, StringComparison.Ordinal));
            if (category is not null && !string.IsNullOrWhiteSpace(category.Name))
            {
                HomeHeadline.Text = category.Name;
                return;
            }
        }
        var site = (CatalogStore.SiteName ?? "").Trim();
        var cut = site.IndexOfAny(new[] { '┃', '|', '·', '｜' });
        if (cut > 0)
        {
            site = site[..cut].Trim();
        }
        HomeHeadline.Text = string.IsNullOrWhiteSpace(site) ? "发现影片" : $"{site} 片库";
    }

    private void ClearHero()
    {
        _heroFilm = null;
        HeroImage.Source = null;
        HeroPoster.Source = null;
        HeroTitle.Text = _homeLoadFailed
            ? (_homeNoSource ? "还没有可用片源" : "片库未连接")
            : "等待片库";
        HeroEn.Text = "LIBRARY";
        HeroNo.Text = "";
        HeroBadge.Visibility = Visibility.Collapsed;
        HeroYear.Text = "—";
        HeroGenres.Text = "—";
        HeroEpisodes.Text = "—";
        HeroDuration.Text = "—";
        HeroQuote.Text = _homeLoadFailed
            ? (_homeNoSource
                ? "还没有接入订阅源，去「片源」页添加一个订阅源。"
                : "订阅源暂时没有响应，点「重新加载」再试一次。")
            : "从订阅源加载片库后，这里会显示当前站点推荐。";
        HeroQuote.Visibility = Visibility.Visible;
        SideBigValue.Text = "—";
        SideBigLabel.Text = "YEAR";
        SideYearBlock.Visibility = Visibility.Collapsed;
        SideSlotValue.Text = "—";
        SideDurationValue.Text = "—";
        SideSlotRow.Visibility = Visibility.Collapsed;
        SideDurationRow.Visibility = Visibility.Collapsed;
        SideQuoteText.Text = _homeLoadFailed ? "订阅源暂时没有返回影片信息。" : "等待订阅源返回影片信息。";
        SideQuoteBlock.Visibility = Visibility.Visible;
        SideCurrentTotal.Text = "";
    }

    /// <summary>
    /// 订阅源经常把非时长文本塞进 duration（实测有「第03集/周二二更」这种）。
    /// 它不是时长，直接当「—」处理，别让它污染放映单。
    /// </summary>
    private static bool LooksLikeDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var value = text.Trim();
        if (value.Length == 0 || value is "—" or "-")
        {
            return false;
        }
        return !value.Contains("集", StringComparison.Ordinal)
               && !value.Contains("更", StringComparison.Ordinal)
               && !value.Contains("周", StringComparison.Ordinal)
               && !value.Contains("完结", StringComparison.Ordinal)
               && !value.Contains("连载", StringComparison.Ordinal);
    }

    private void SetHero(Film film)
    {
        _heroFilm = film;
        // 背景只做氛围（压暗），主角是比例正确的竖版海报 —— 订阅源多半只有竖版图，
        // 直接铺满横条会被放大到模糊。
        HeroImage.Source = film.PosterSource;
        HeroPoster.Source = film.PosterSource;
        HeroTitle.Text = film.Title;
        HeroEn.Text = string.IsNullOrWhiteSpace(film.En) ? film.KindEn.ToUpperInvariant() : film.En.ToUpperInvariant();

        // 序号用真实数据：当前是第一项，总数取片库实际条数。
        var total = CatalogStore.Films.Count;
        HeroNo.Text = total > 0 ? $"NO. 01 / {total:00}" : "NO. 01";

        // 规格徽章：只有订阅源真的给了可用备注才显示（原来写死 4K/HDR，对每部片子都在撒谎）。
        // 「已完结 / 1080P」这类短状态词是有效信息，不要被简介的噪声规则误伤。
        var badge = (film.Note ?? "").Trim();
        var showBadge = badge.Length is > 0 and <= 12
                        && !badge.Contains('\n')
                        && !Regex.IsMatch(badge, @"^[\d\s./:-]+$");
        HeroBadge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
        HeroBadgeText.Text = showBadge ? badge : "";

        HeroYear.Text = film.Year > 0 ? film.Year.ToString() : "—";
        HeroGenres.Text = string.IsNullOrWhiteSpace(film.Genres) ? film.Kind : film.Genres;
        HeroEpisodes.Text = film.Episodes > 0 ? $"全 {film.Episodes} 集" : "单片";
        var duration = LooksLikeDuration(film.Duration) ? film.Duration.Trim() : "—";
        HeroDuration.Text = duration;

        // 简介：quote 是排期噪声就用 description，两者都不可用就当没有简介。
        var quote = LooksLikeScheduleNoise(film.Quote) ? film.Description : film.Quote;
        if (LooksLikeScheduleNoise(quote))
        {
            quote = "";
        }
        quote = quote.Trim();
        HeroQuote.Text = quote.Length > 88 ? quote[..88] + "…" : quote;
        HeroQuote.Visibility = quote.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        // 放映单：没有数据的行直接折叠，不要留一排「—」。
        SideBigValue.Text = film.Year > 0 ? film.Year.ToString() : "—";
        SideBigLabel.Text = "YEAR";
        SideYearBlock.Visibility = film.Year > 0 ? Visibility.Visible : Visibility.Collapsed;

        var slot = film.Episodes > 0
            ? $"第 {film.CurrentEpisode} 集 / 共 {film.Episodes} 集"
            : "单片";
        SideSlotValue.Text = slot;
        SideSlotRow.Visibility = Visibility.Visible;

        SideDurationValue.Text = duration;
        SideDurationRow.Visibility = duration == "—" ? Visibility.Collapsed : Visibility.Visible;

        // 简介也折叠：订阅源没给可用文本就整块收掉，别留一片空白。
        SideQuoteText.Text = quote.Length > 48 ? quote[..48] + "…" : quote;
        SideQuoteBlock.Visibility = quote.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        SideCurrentTotal.Text = total > 0 ? $"01 / {total:00}" : "";
    }

    /// <summary>片库索引的标题跟着当前分类走，而不是永远写「片库」。</summary>
    private void UpdateSectionTitle(IReadOnlyList<CategoryDto>? categories = null)
    {
        var name = "片库";
        if (!string.IsNullOrWhiteSpace(_activeCategoryId) && _activeCategoryId != "all")
        {
            var list = categories ?? CatalogStore.Categories;
            var match = list.FirstOrDefault(c =>
                string.Equals(c.Id, _activeCategoryId, StringComparison.Ordinal));
            if (match is not null && !string.IsNullOrWhiteSpace(match.Name))
            {
                name = match.Name;
            }
        }
        HomeSectionTitle.Text = name;
    }

    private void BuildCategoryChips(IReadOnlyList<CategoryDto> categories, string activeId)
    {
        HomeCategoryChips.Children.Clear();
        var normalized = string.IsNullOrWhiteSpace(activeId) ? "all" : activeId;
        AddCategoryChip("全部", "all", normalized == "all");
        foreach (var category in categories)
        {
            AddCategoryChip(category.Name, category.Id, normalized == category.Id);
        }
        UpdateSectionTitle(categories);
    }

    private void AddCategoryChip(string label, string id, bool active)
    {
        var button = new Button
        {
            Content = label,
            Tag = id,
            Style = Application.Current.Resources["ChipButtonStyle"] as Style,
        };
        button.Click += HomeChip_Click;
        SetChipActive(button, active);
        HomeCategoryChips.Children.Add(button);
    }

    private async void HomeChip_Click(object sender, RoutedEventArgs e)
    {
        if (_categoryLoading || sender is not Button button || button.Tag is not string categoryId)
        {
            return;
        }
        if (string.Equals(categoryId, _activeCategoryId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        // 换分类 = 换一整套筛选器：旧分类的条件在新分类里没有意义，必须清空。
        _activeFilters.Clear();
        await ReloadCatalogAsync(categoryId);
    }

    /// <summary>按「分类 + 已选筛选」重载第 1 页。</summary>
    private async Task ReloadCatalogAsync(string? categoryId)
    {
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }
        if (_categoryLoading)
        {
            return;
        }

        _categoryLoading = true;
        var previousCategory = _activeCategoryId;
        _activeCategoryId = string.IsNullOrWhiteSpace(categoryId) ? _activeCategoryId : categoryId;
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        HomeIntro.Text = "正在从订阅源加载分类…";
        try
        {
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: 1)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, 1);
            ApplyResult(result, append: false);
            PageScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex)
        {
            _activeCategoryId = previousCategory;
            BuildCategoryChips(CatalogStore.Categories, previousCategory);
            HomeIntro.Text = $"加载分类失败：{ShortMessage(ex.Message)}";
        }
        finally
        {
            _categoryLoading = false;
        }
    }

    // ── 多维筛选 ─────────────────────────────────────────────────

    /// <summary>把 homeContent.filters 渲染成「每组一行 chip」；没有筛选器就整块隐藏。</summary>
    private void BuildFilterChips()
    {
        HomeFilterPanel.Children.Clear();
        if (_filters.Count == 0)
        {
            HomeFilterPanel.Visibility = Visibility.Collapsed;
            return;
        }
        HomeFilterPanel.Visibility = Visibility.Visible;

        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        foreach (var group in _filters)
        {
            var hasValue = _activeFilters.TryGetValue(group.Key, out var currentValue);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var label = new TextBlock
            {
                Text = group.Name,
                FontSize = 11,
                Foreground = muted,
                Width = 62,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            row.Children.Add(label);

            // 很多订阅自己就带一条「全部」（value 为空）。这时不要再补一个同名 chip，
            // 否则一行两个「全部」，用户分不清哪个是重置。
            var siteHasAll = group.Values.Any(v => string.IsNullOrWhiteSpace(v.Value));
            if (!siteHasAll)
            {
                row.Children.Add(MakeFilterChip("全部", group.Key, "", !hasValue));
            }
            foreach (var value in group.Values)
            {
                // 没选中任何条件时，value 为空的「全部」就是当前项
                var active = hasValue
                    ? string.Equals(currentValue, value.Value, StringComparison.Ordinal)
                    : string.IsNullOrWhiteSpace(value.Value);
                row.Children.Add(MakeFilterChip(value.Name, group.Key, value.Value, active));
            }

            HomeFilterPanel.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Enabled,
                VerticalScrollMode = ScrollMode.Disabled,
                Content = row,
            });
        }
    }

    private Button MakeFilterChip(string label, string key, string value, bool active)
    {
        var button = new Button
        {
            Content = label,
            Tag = new FilterSelection(key, value),
            Padding = new Thickness(11, 3, 11, 4),
            FontSize = 11.5,
            CornerRadius = new CornerRadius(4),
            MinHeight = 0,
        };
        button.Click += FilterChip_Click;
        SetChipActive(button, active);
        return button;
    }

    private async void FilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not FilterSelection selection)
        {
            return;
        }
        if (selection.Value.Length == 0)
        {
            _activeFilters.Remove(selection.Key);
        }
        else
        {
            _activeFilters[selection.Key] = selection.Value;
        }
        await ReloadCatalogAsync(_activeCategoryId);
    }

    // ── 分页（滚动到底加载下一页，pagecount 截止）──────────────────

    private void PageScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_pageExhausted || _loadingMore || _categoryLoading)
        {
            return;
        }
        var scroll = PageScroll;
        if (scroll.ScrollableHeight <= 0)
        {
            return;
        }
        // 距底部还有 480px 时开始预取，滚到尽头时下一页已经在了。
        if (scroll.ScrollableHeight - scroll.VerticalOffset > 480)
        {
            return;
        }
        _ = LoadMoreAsync();
    }

    private async Task LoadMoreAsync()
    {
        if (_loadingMore || _categoryLoading || _pageExhausted)
        {
            return;
        }
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }

        _loadingMore = true;
        ShowLoadMore(true, "正在加载下一页…");
        try
        {
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var next = _page + 1;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: next)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, next);
            // 服务端可能夹回同一个 page（没有下一页了）：用条数为 0 或页码没前进判定到底。
            if (result.Films.Count == 0 || result.Page <= _page)
            {
                _pageExhausted = true;
                _pageCount = _page;
                ShowLoadMore(false, "");
                ShowFilms();
                return;
            }
            ApplyResult(result, append: true);
            HomeIntro.Text = $"已加载 {CatalogStore.Films.Count} 部 · 第 {_page}/{(_pageCount > 0 ? _pageCount.ToString() : "?")} 页";
        }
        catch (Exception ex)
        {
            HomeIntro.Text = "加载下一页失败：" + ShortMessage(ex.Message);
        }
        finally
        {
            _loadingMore = false;
            ShowLoadMore(false, "");
            UpdateLoadMoreHint();
        }
    }

    private void ShowLoadMore(bool busy, string text)
    {
        HomeLoadMoreRing.IsActive = busy;
        HomeLoadMoreText.Text = text;
        HomeLoadMore.Visibility = busy || text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateLoadMoreHint()
    {
        if (_pageExhausted)
        {
            ShowLoadMore(false, CatalogStore.Films.Count > 0 ? "已经到底了" : "");
            return;
        }
        if (_pageCount > 0)
        {
            HomeLoadMoreRing.IsActive = false;
            HomeLoadMoreText.Text = $"第 {_page}/{_pageCount} 页 · 继续下滑加载";
            HomeLoadMore.Visibility = Visibility.Visible;
            return;
        }
        ShowLoadMore(false, "");
    }

    private void SetChipActive(Button button, bool active)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.Background = active ? paper : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? darkInk : muted;
        button.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void HomeSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }
        var query = HomeSearchBox.Text.Trim();
        Frame.Navigate(typeof(SearchPage), query);
    }

    private async void SourcePill_Click(object sender, RoutedEventArgs e)
    {
        if (_siteSwitching)
        {
            return;
        }
        if (SiteOverlay.Visibility == Visibility.Visible)
        {
            CloseSiteOverlay();
            return;
        }

        _homeSites = new();
        SiteSearchBox.Text = string.Empty;
        SiteStatus.Text = "正在读取站点列表…";
        SiteProgress.IsActive = true;
        SiteChoicesPanel.Children.Clear();
        SiteOverlay.Visibility = Visibility.Visible;

        try
        {
            var config = await TvBoxConfigService.LoadAsync();
            var currentKey = TvBoxConfigService.SelectedKey;
            _homeSites = config.Sites
                .Select(site => new SiteChoice
                {
                    Key = site.Key,
                    DisplayName = string.IsNullOrWhiteSpace(site.CleanName) ? site.Key : site.CleanName,
                    Subtitle = $"{site.Key} · {site.ClassName}",
                    IsCurrent = string.Equals(site.Key, currentKey, StringComparison.OrdinalIgnoreCase),
                })
                .OrderByDescending(x => x.IsCurrent)
                .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var current = _homeSites.FirstOrDefault(x => x.IsCurrent);
            SiteCurrentText.Text = $"当前站点：{current?.DisplayName ?? currentKey} · 共 {_homeSites.Count} 个";
            RenderSites(_homeSites);
            SiteProgress.IsActive = false;
            SiteStatus.Text = current is null ? "点击站点即可切换。" : $"当前：{current.DisplayName}；点击其它站点即可切换。";
        }
        catch (Exception ex)
        {
            SiteProgress.IsActive = false;
            SiteStatus.Text = $"读取站点失败：{ShortMessage(ex.Message)}";
        }
    }

    private void RenderSites(IEnumerable<SiteChoice> filtered)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        SiteChoicesPanel.Children.Clear();

        foreach (var choice in filtered)
        {
            var name = new TextBlock
            {
                Text = choice.IsCurrent ? $"{choice.DisplayName}  · 当前" : choice.DisplayName,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = choice.IsCurrent ? accent : paper,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var sub = new TextBlock
            {
                Text = choice.Subtitle,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 9,
                Foreground = muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
            content.Children.Add(name);
            content.Children.Add(sub);
            var row = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 7, 8, 7),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
            };
            AutomationProperties.SetName(row, choice.IsCurrent ? $"{choice.DisplayName} 当前" : choice.DisplayName);
            AutomationProperties.SetAutomationId(row, $"HomeSite_{choice.Key}");
            row.Click += (_, _) =>
            {
                if (_siteSwitching)
                {
                    return;
                }
                if (choice.IsCurrent)
                {
                    SiteStatus.Text = $"当前已是 {choice.DisplayName}，请选其它站点。";
                    return;
                }
                _ = SwitchSiteFromHomeAsync(choice, SiteStatus);
            };
            SiteChoicesPanel.Children.Add(row);
        }
    }

    private void SiteSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_homeSites.Count == 0)
        {
            return;
        }
        var text = SiteSearchBox.Text.Trim();
        var filtered = _homeSites
            .Where(x => text.Length == 0 ||
                        x.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                        x.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
            .ToList();
        RenderSites(filtered);
        SiteStatus.Text = filtered.Count == 0 ? "没有匹配的站点。" : "点击站点即可切换。";
    }

    private void SiteOverlayDismiss_Click(object sender, RoutedEventArgs e)
        => CloseSiteOverlay();

    private void SiteClose_Click(object sender, RoutedEventArgs e)
        => CloseSiteOverlay();

    private void CloseSiteOverlay()
    {
        if (_siteSwitching)
        {
            return;
        }
        SiteOverlay.Visibility = Visibility.Collapsed;
    }

    private async Task SwitchSiteFromHomeAsync(SiteChoice choice, TextBlock status)
    {
        _siteSwitching = true;
        SiteProgress.IsActive = true;
        status.Text = $"正在加载 {choice.DisplayName}…";
        try
        {
            // 换站点 = 换整本目录：筛选条件与分页状态全部归零。
            _activeFilters.Clear();
            _filters = new List<FilterGroupDto>();
            _page = 1;
            _pageCount = 0;
            _pageExhausted = false;
            var result = await RealCatalogService.LoadHomeAsync(choice.Key);
            ApplyResult(result, append: false);
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            SiteOverlay.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            status.Text = $"切换失败：{ShortMessage(ex.Message)}";
        }
        finally
        {
            _siteSwitching = false;
            SiteProgress.IsActive = false;
        }
    }

    private static string ShortMessage(string message)
        => message.Length > 48 ? message[..48] + "…" : message;

    private async void HeroPlay_Click(object sender, RoutedEventArgs e)
    {
        var film = _heroFilm;
        if (film is null)
        {
            return;
        }
        if (film.Action.Length > 0)
        {
            if (await CloudDriveActions.HandleAsync(this, film.Action, film.RealSiteKey))
            {
                await ReloadAfterCloudAsync();
            }
            return;
        }
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = film,
            Episode = film.CurrentEpisode,
            EpisodeName = film.Episodes > 0 ? $"第 {film.CurrentEpisode} 集" : "正片",
            SourceName = film.SourceName,
            StartFullScreen = true,
        });
    }

    private async void HeroDetail_Click(object sender, RoutedEventArgs e)
    {
        if (_heroFilm is null)
        {
            return;
        }
        if (_heroFilm.Action.Length > 0)
        {
            if (await CloudDriveActions.HandleAsync(this, _heroFilm.Action, _heroFilm.RealSiteKey))
            {
                await ReloadAfterCloudAsync();
            }
            return;
        }
        Frame.Navigate(typeof(DetailPage), _heroFilm.Id);
    }

    private async void Poster_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not PosterVm vm)
        {
            return;
        }
        if (vm.Film.Action.Length > 0)
        {
            if (await CloudDriveActions.HandleAsync(this, vm.Film.Action, vm.Film.RealSiteKey))
            {
                await ReloadAfterCloudAsync();
            }
            return;
        }
        Frame.Navigate(typeof(DetailPage), vm.Film.Id);
    }

    private async Task ReloadAfterCloudAsync()
    {
        var siteKey = CatalogStore.SiteKey;
        if (string.IsNullOrWhiteSpace(siteKey))
        {
            return;
        }
        try
        {
            HomeIntro.Text = "登录状态已更新，正在刷新设置卡片…";
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: 1)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, 1);
            ApplyResult(result, append: false);
        }
        catch (Exception ex)
        {
            HomeIntro.Text = "刷新设置卡片失败：" + ShortMessage(ex.Message);
        }
    }

    private void Poster_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetPlayBadgeOpacity(sender, 1);
    }

    private void Poster_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        SetPlayBadgeOpacity(sender, 0);
    }

    private static void SetPlayBadgeOpacity(object sender, double opacity)
    {
        if (sender is not DependencyObject root)
        {
            return;
        }
        var badge = FindByName(root, "PlayBadge");
        if (badge is Border border)
        {
            border.Opacity = opacity;
        }
    }

    private static FrameworkElement? FindByName(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && element.Name == name)
        {
            return element;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindByName(VisualTreeHelper.GetChild(root, i), name);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }
}
