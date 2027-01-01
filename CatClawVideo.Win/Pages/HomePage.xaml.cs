using System.Diagnostics;
using System.Text.RegularExpressions;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;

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
    private string _catalogSiteKey = "";
    private int _homeLoadGeneration;
    /// <summary>分类/筛选/翻页请求代次：切分类或换源后旧响应直接丢弃，避免旧页追加到新分类。</summary>
    private int _catalogGeneration;
    /// <summary>当前网格的卡片视图模型（按索引对应 PosterRepeater），用于海报懒加载完成后局部刷新。</summary>
    private List<PosterVm> _posterVms = new();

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
    private string _waitDetail = "";  // 当前阶段的真实连接目标（订阅源名 / TCG / WHPX / 端口）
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
        // 首页加载可能很慢（冷启动内核 / 站点超时）。切走再回来必须保留同一实例的
        // 等待进度或失败态，不能因为重建页面就从零再发一次加载。
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        _waitStepRings = new[] { HeroStepRing1, HeroStepRing2, HeroStepRing3, HeroStepRing4 };
        _waitStepChecks = new[] { HeroStepCheck1, HeroStepCheck2, HeroStepCheck3, HeroStepCheck4 };
        _waitStepLabels = new[] { HeroStepText1, HeroStepText2, HeroStepText3, HeroStepText4 };
        _waitStepSeps = new[] { HeroStepSep1, HeroStepSep2, HeroStepSep3 };
        _waitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _waitTimer.Tick += WaitTimer_Tick;
        Loaded += HomePage_Loaded;
        PageScroll.ViewChanged += PageScroll_ViewChanged;
        // 海报懒加载：卡片真正被 ItemsRepeater 实体化（进入可视区）时才去下载。
        PosterRepeater.ElementPrepared += PosterRepeater_ElementPrepared;
    }

    // ── 继续观看「水车五牌弧形轮」──────────────────────────────────────────
    // 最多同时展示 5 张牌，围绕正面呈竖向弧形：上方 1/2 为较新的后层，3 为正面中央，4/5 为更早的下层。
    // 初始把第 3 条放在最前；滚轮向下 → 更早一条转到正面（整摞向上轮转一格），向上回滚。
    private const int ContinueMaxItems = 20;
    private const int ContinueVisible = 5;
    private const int ContinueFocusSlot = 2; // 第 3 个位置是正面
    private const double ContinueCardHeight = 80;
    private const double ContinueArtHeight = 35;
    private const double ContinueInfoHeight = 43;
    private const double ContinueCompactHeight = 38;
    private const double ContinueDeckHeight = 204;
    // 五个位置（相对正面的偏移 -2,-1,0,+1,+2）在牌堆区里的上边缘与左缩进；3 最靠左、最前。
    private static readonly double[] ContinueSlotTops = { 0, 30, 62, 136, 166 };
    private static readonly double[] ContinueSlotLefts = { 44, 22, 0, 22, 44 };
    private static readonly (uint A, uint B, uint C)[] ContinuePalettes =
    {
        (0x8C5A2A, 0x4B2D17, 0x1B120C),
        (0x783A47, 0x3E2029, 0x180F13),
        (0x345C68, 0x1C3640, 0x0D1B20),
        (0x444F82, 0x262F52, 0x12162B),
        (0x7A432F, 0x41241A, 0x1B100C),
        (0x34587C, 0x1E344D, 0x0E1824),
        (0x6C3D62, 0x3A2236, 0x180F18),
    };
    private readonly List<HistoryItemDto> _continueItems = new();
    private int _continueFocusIndex;
    private long _lastContinueWheelTicks;

    private void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        // 页面启用了导航缓存：返回首页时会复用同一实例，Loaded 每次仍会触发。
        // 1) 片库已被其它页面（例如片源管理里换源/启用）替换：立即同步新片库，并作废
        //    还挂在旧源上的等待/加载。
        if (CatalogStore.Films.Count > 0)
        {
            if (_waiting || _realLoading)
            {
                _homeLoadGeneration++;
                _realLoading = false;
                ExitWaitingState();
            }
            _homeLoadFailed = false;
            _homeNoSource = false;
            HomeRetryButton.Visibility = Visibility.Collapsed;
            ShowCatalogFromStore();
            return;
        }
        // 2) 正在加载或上次加载失败：保留当前进度/错误页面。要重试请点「重新加载」；
        //    在片源管理里成功换源后会走 1) 自动显示新片库。
        if (_waiting || _realLoading || _homeLoadFailed)
        {
            if (_homeLoadFailed)
            {
                App.MainWindow?.SetStatus(_homeNoSource ? "NO SOURCE" : "LIVE · OFFLINE");
            }
            _ = LoadContinueAsync();
            return;
        }
        _activeCategoryId = CatalogStore.ActiveCategoryId.Length > 0 ? CatalogStore.ActiveCategoryId : "all";
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        ShowFilms();
        _ = LoadContinueAsync();
        _realLoading = true;
        _ = LoadRealAsync();
    }

    /// <summary>手机推送订阅替换 CatalogStore 后，由 MainWindow 调用来刷新首页。</summary>
    public void RefreshFromExternalCatalog()
    {
        _homeLoadGeneration++;
        _waiting = false;
        _realLoading = false;
        _homeLoadFailed = false;
        _homeNoSource = false;
        HomeRetryButton.Visibility = Visibility.Collapsed;
        ExitWaitingState();
        ShowCatalogFromStore();
    }

    /// <summary>
    /// 把 CatalogStore 里现有的片库同步到首页（首次加载成功后的返回，或别的页面换源后返回）。
    /// 片源变化时清掉上一份片库的筛选/分页状态，避免把旧站点的筛选条件带到新站点。
    /// </summary>
    private void ShowCatalogFromStore()
    {
        var films = CatalogStore.Films;
        if (films.Count == 0)
        {
            return;
        }
        var siteChanged = !string.Equals(_catalogSiteKey, CatalogStore.SiteKey, StringComparison.OrdinalIgnoreCase);
        if (siteChanged)
        {
            _catalogSiteKey = CatalogStore.SiteKey;
            _catalogGeneration++;
            _categoryLoading = false;
            _loadingMore = false;
            _activeFilters.Clear();
            _filters = new List<FilterGroupDto>();
            _page = 1;
            _pageCount = 0;
            _pageExhausted = false;
            BuildFilterChips();
        }
        _activeCategoryId = CatalogStore.ActiveCategoryId.Length > 0 ? CatalogStore.ActiveCategoryId : "all";
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        ShowFilms();
        _ = LoadContinueAsync();
        var first = films[0];
        var siteName = CleanSiteName(first.SourceName);
        SourcePillName.Text = string.IsNullOrWhiteSpace(siteName)
            ? TvBoxConfigService.ActiveSourceLabel
            : $"{siteName} · {TvBoxConfigService.ActiveSourceLabel}";
        SourcePillCount.Text = $"{films.Count} 部";
        App.MainWindow?.SetStatus("LIVE · LIBRARY");
        HomeIntro.Text = _activeFilters.Count > 0
            ? $"{films.Count} 部 · 已筛选 {_activeFilters.Count} 项"
            : $"{films.Count} 部真实条目";
        SetHero(first);
        if (siteChanged)
        {
            PageScroll.ChangeView(null, 0, null, true);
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
        var generation = ++_homeLoadGeneration;
        var catalogVersion = CatalogStore.Version;
        _homeLoadFailed = false;
        _homeNoSource = false;
        EnterWaitingState();
        HomeRetryButton.Visibility = Visibility.Collapsed;
        try
        {
            SourcePillName.Text = $"{TvBoxConfigService.ActiveSourceLabel} · 连接中";
            // 订阅源/Guard 的 homeContent 偶发长时间不返回（尤其下载盘类源）；不能让首页无限卡在加载态。
            // WHPX 冷启动约 20–30 秒；无 WHPX 时自动回退 TCG 软件模拟，冷启动实测约 1 分钟，这里给 180 秒。
            var result = await RealCatalogService.LoadHomeAsync(onStage: OnHomeStage, onDetail: OnHomeDetail,
                    lazyPosters: true)
                .WaitAsync(TimeSpan.FromSeconds(180));
            if (generation != _homeLoadGeneration)
            {
                return;
            }
            if (CatalogStore.Version != catalogVersion)
            {
                // 等待期间用户已经在片源管理里换成别的片库：旧源结果作废，不能盖掉新片库。
                ExitWaitingState();
                return;
            }
            await CompleteWaitingStateAsync(result.Films.Count);
            if (generation != _homeLoadGeneration || CatalogStore.Version != catalogVersion)
            {
                return;
            }
            _homeLoadFailed = false;
            _homeNoSource = false;
            HomeRetryButton.Visibility = Visibility.Collapsed;
            ApplyResult(result, append: false);
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            // ⚠ 不在启动时预热全站：29 站串行 load ≈ 5 分钟，期间 guest 被占满 ——
            //   playerContent 11~21s、壳流中转（19602）卡死/拒连 → 点什么都是 00:00 黑屏
            //   （2026-12-20 实测）。预热只在「打开检索页」时做（SearchPage），并会在开始播放时被 CancelWarm 取消。
        }
        catch (Exception ex)
        {
            if (generation != _homeLoadGeneration)
            {
                return;
            }
            if (CatalogStore.Version != catalogVersion)
            {
                ExitWaitingState();
                return;
            }
            var noSource = ex.Message.Contains("还没有片源", StringComparison.Ordinal);
            var timedOut = ex is TimeoutException;
            _homeLoadFailed = true;
            _homeNoSource = noSource;
            ExitWaitingState();
            SourcePillName.Text = noSource ? "还没有片源" : timedOut ? "订阅源响应超时" : "订阅源连接失败";
            SourcePillCount.Text = "0 部";
            App.MainWindow?.SetStatus(noSource ? "NO SOURCE" : "LIVE · OFFLINE");
            HomeIntro.Text = noSource
                ? "还没有接入任何订阅源，点「添加订阅源」快速接入一个。"
                : timedOut
                    ? "订阅源首页 180 秒内没有响应，点「重新加载」再试一次，或去「设置 → 片源管理」重新检测。"
                    : "订阅源暂时连不上，点「重新加载」再试一次，或去「设置 → 片源管理」重新检测。";
            ClearHero();
            ShowFilms();
            // 没有片源时「重新加载」没有意义：主操作改为「添加订阅源」按钮（ShowFilms 里控制显隐）。
            HomeRetryButton.Visibility = noSource ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            if (generation == _homeLoadGeneration)
            {
                _realLoading = false;
            }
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

    /// <summary>真实加载详情（正在连接哪个订阅源/拉取哪个片库）→ 切回 UI 线程显示。</summary>
    private void OnHomeDetail(string detail)
    {
        if (!_waiting || string.IsNullOrWhiteSpace(detail))
        {
            return;
        }
        if (DispatcherQueue.HasThreadAccess)
        {
            _waitDetail = detail;
            ApplyWaitLiveText();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_waiting)
                {
                    _waitDetail = detail;
                    ApplyWaitLiveText();
                }
            });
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
        HomeAddSourceButton.Visibility = Visibility.Collapsed;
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
        HeroStepText2.Text = "引擎";
        HeroMetaRow.Visibility = Visibility.Collapsed;
        HeroQuote.Visibility = Visibility.Collapsed;
        SideStateDot.Visibility = Visibility.Visible;
        SideMiniTrack.Visibility = Visibility.Visible;
        SideWaitHint.Visibility = Visibility.Visible;
        SideWaitHint.Text = "Tinydroid 启动中";
        StopSkeletonPulse();
        HomeLoadingRing.IsActive = false;
        HomeLoadingBanner.Visibility = Visibility.Collapsed;
        HomeSkeleton.Opacity = 1;
        HomeSkeleton.Visibility = Visibility.Visible;
        HomeEmpty.Visibility = Visibility.Collapsed;
        HomeLoadMore.Visibility = Visibility.Collapsed;

        ApplyWaitStage(HomeLoadStage.Config);
        ApplyWaitProgress(0);
        HeroElapsedText.Text = "已等待 0.0 秒";
        HeroWaitHint.Text = "Tinydroid 方案 · 首次启动需要几秒钟";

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

        _waitDetail = "";
        ApplyWaitLiveText();
        SideWaitHint.Text = idx switch
        {
            0 => "读取本地配置…",
            1 => "启动 Tinydroid…",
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

    /// <summary>
    /// 等待动画的实时文案：连接什么就显示什么。
    /// 引擎阶段读 TvBoxRuntime 的真实启动进度（探测 WHPX → 启动 WHPX / 回退 TCG → 连接 ART 桥）；
    /// 连接/片库阶段显示 RealCatalogService 传回的具体订阅源名。
    /// </summary>
    private void ApplyWaitLiveText()
    {
        if (!_waiting)
        {
            return;
        }
        var idx = Math.Clamp((int)_waitStage, 0, WaitStageLabels.Length - 1);
        var text = WaitStageLabels[idx];
        if (_waitStage == HomeLoadStage.Engine)
        {
            var live = TvBoxRuntime.Instance.ArtStartupStatus;
            if (!string.IsNullOrWhiteSpace(live))
            {
                text = live;
            }
        }
        else if (!string.IsNullOrWhiteSpace(_waitDetail))
        {
            text = _waitDetail;
        }
        if (!string.Equals(HeroStageText.Text, text, StringComparison.Ordinal))
        {
            HeroStageText.Text = text;
        }
        if (!string.Equals(SideQuoteText.Text, text, StringComparison.Ordinal))
        {
            SideQuoteText.Text = text;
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
        ApplyWaitLiveText();

        HeroElapsedText.Text = $"已等待 {totalMs / 1000.0:0.0} 秒";
        HeroWaitHint.Text = "Tinydroid 方案 · 加固源在 Tinydroid 里原生解析，首次启动稍慢";
        SideWaitHint.Text = "Tinydroid 启动中";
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
        if (HomeAddSourceButton is not null)
        {
            HomeAddSourceButton.Visibility = Visibility.Collapsed;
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
            _catalogSiteKey = CatalogStore.SiteKey;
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
        if (!append)
        {
            EndCatalogLoading();
            PlayGridEntranceAnimation();
        }
        UpdateLoadMoreHint();
    }

    // ── 分类 / 站点的加载动画 + 海报懒加载 ─────────────────────────────

    /// <summary>切站 / 切分类时的片库加载态：旧网格收起，显示转圈文案 + 呼吸骨架。</summary>
    private void BeginCatalogLoading(string text)
    {
        if (_waiting)
        {
            return;
        }
        HomeLoadingText.Text = text;
        HomeLoadingRing.IsActive = true;
        HomeLoadingBanner.Visibility = Visibility.Visible;
        PosterRepeater.Visibility = Visibility.Collapsed;
        HomeEmpty.Visibility = Visibility.Collapsed;
        HomeLoadMore.Visibility = Visibility.Collapsed;
        HomeSkeleton.Visibility = Visibility.Visible;
        StartSkeletonPulse();
    }

    private void EndCatalogLoading()
    {
        StopSkeletonPulse();
        HomeLoadingRing.IsActive = false;
        HomeLoadingBanner.Visibility = Visibility.Collapsed;
        if (_waiting)
        {
            return;
        }
        HomeSkeleton.Visibility = Visibility.Collapsed;
        HomeSkeleton.Opacity = 1;
        PosterRepeater.Visibility = Visibility.Visible;
    }

    private void StartSkeletonPulse()
    {
        try
        {
            SkeletonPulseStoryboard.Begin();
        }
        catch
        {
            // 动画失败不影响加载流程
        }
    }

    private void StopSkeletonPulse()
    {
        try
        {
            SkeletonPulseStoryboard.Stop();
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>新片库就位后的入场：整面网格淡入 + 轻微上移（只动 Opacity / Y，走合成动画）。</summary>
    private void PlayGridEntranceAnimation()
    {
        try
        {
            PosterRepeater.Opacity = 0;
            PosterRepeaterTransform.Y = 16;
            var storyboard = new Storyboard();
            var fade = new DoubleAnimation
            {
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(fade, PosterRepeater);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var slide = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(260)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(slide, PosterRepeaterTransform);
            Storyboard.SetTargetProperty(slide, "Y");
            storyboard.Children.Add(fade);
            storyboard.Children.Add(slide);
            storyboard.Begin();
        }
        catch
        {
            PosterRepeater.Opacity = 1;
            PosterRepeaterTransform.Y = 0;
        }
    }

    /// <summary>ItemsRepeater 实体化卡片（进入 / 接近可视区）→ 按需触发该片的海报下载。</summary>
    private void PosterRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        PosterVm? vm = null;
        if (args.Element is FrameworkElement element && element.DataContext is PosterVm bound)
        {
            vm = bound;
        }
        if (vm is null && args.Index >= 0 && args.Index < _posterVms.Count)
        {
            vm = _posterVms[args.Index];
        }
        if (vm is not null)
        {
            _ = LoadPosterAsync(vm);
        }
    }

    /// <summary>为单张卡片懒加载海报；落盘后只通知这一张卡片刷新封面，不重建整面网格。</summary>
    private async Task LoadPosterAsync(PosterVm vm)
    {
        var film = vm.Film;
        if (string.IsNullOrWhiteSpace(film.RemotePosterUrl))
        {
            return;
        }
        if (!string.IsNullOrWhiteSpace(film.PosterPath) && File.Exists(film.PosterPath))
        {
            return;
        }
        try
        {
            await RealCatalogService.EnsurePosterAsync(film);
        }
        catch
        {
            return;
        }
        // 同一张图可能由另一张卡片触发下载并共用落盘文件：这里补挂一次本地缓存。
        if (string.IsNullOrWhiteSpace(film.PosterPath))
        {
            RealCatalogService.AttachCachedPoster(film);
        }
        if (string.IsNullOrWhiteSpace(film.PosterPath))
        {
            return;
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            vm.RefreshCover();
            if (ReferenceEquals(_heroFilm, film))
            {
                HeroImage.Source = film.BackdropSource ?? film.PosterSource;
                HeroPoster.Source = film.PosterSource;
            }
        });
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

    /// <summary>读最近历史，初始化水车五牌弧形轮（有 3 条以上时默认第 3 条在正面最前）。</summary>
    private async Task LoadContinueAsync()
    {
        try
        {
            var items = await PlaybackStore.ListAsync(ContinueMaxItems);
            _continueItems.Clear();
            _continueItems.AddRange(items);
            _continueFocusIndex = 0;
            _lastContinueWheelTicks = 0;
            if (_continueItems.Count == 0)
            {
                ShowContinueEmpty();
                return;
            }
            _continueFocusIndex = Math.Min(ContinueFocusSlot, _continueItems.Count - 1);
            ContinueEmpty.Visibility = Visibility.Collapsed;
            RenderContinueDeck(0);
        }
        catch
        {
            _continueItems.Clear();
            _continueFocusIndex = 0;
            ShowContinueEmpty();
        }
    }

    private void ShowContinueEmpty()
    {
        ContinueDeck.Children.Clear();
        ContinueDeck.Visibility = Visibility.Collapsed;
        ContinueFooter.Visibility = Visibility.Collapsed;
        ContinueDots.Children.Clear();
        ContinueCount.Text = "";
        ContinueEmpty.Visibility = Visibility.Visible;
    }

    /// <summary>重建 5 个弧形位置：以 focus 为正面中央（第 3 个位置），向上下各排 -1/-2 与 +1/+2 两层。</summary>
    private void RenderContinueDeck(int direction)
    {
        ContinueDeck.Children.Clear();
        if (_continueItems.Count == 0)
        {
            ShowContinueEmpty();
            return;
        }
        _continueFocusIndex = Math.Clamp(_continueFocusIndex, 0, _continueItems.Count - 1);
        // 先画最远的两端，再画靠近正面的两层，最后画正面；Canvas.ZIndex 同步兜底。
        foreach (var offset in new[] { -2, 2, -1, 1, 0 })
        {
            var index = _continueFocusIndex + offset;
            if (index < 0 || index >= _continueItems.Count)
            {
                continue;
            }
            var slot = offset + 2;
            var abs = Math.Abs(offset);
            var card = offset == 0
                ? BuildContinueWheelCard(_continueItems[index], index, isFront: true)
                : BuildContinueCompactCard(_continueItems[index], index, above: offset < 0);
            card.Height = offset == 0 ? ContinueCardHeight : ContinueCompactHeight;
            card.Margin = new Thickness(ContinueSlotLefts[slot], ContinueSlotTops[slot], 0, 0);
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.VerticalAlignment = VerticalAlignment.Top;
            Canvas.SetZIndex(card, offset == 0 ? 5 : (abs == 1 ? 4 : 3));
            ContinueDeck.Children.Add(card);
        }
        ContinueDeck.Height = ContinueDeckHeight;
        ContinueDeck.Visibility = Visibility.Visible;
        ContinueFooter.Visibility = Visibility.Visible;
        ContinueEmpty.Visibility = Visibility.Collapsed;
        ContinueCount.Text = $"共 {_continueItems.Count} 条";
        UpdateContinueDeckFooter();
        if (direction != 0)
        {
            AnimateContinueDeck(direction);
        }
    }

    private void UpdateContinueDeckFooter()
    {
        var total = _continueItems.Count;
        var focus = Math.Clamp(_continueFocusIndex, 0, Math.Max(0, total - 1));
        var older = Math.Max(0, total - 1 - focus);
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var dimDot = (Brush)Application.Current.Resources["LineStrongBrush"];

        ContinueFootArrow.Visibility = total > 1 ? Visibility.Visible : Visibility.Collapsed;
        ContinueFootArrow.Glyph = older > 0 ? "\uE70D" : "\uE70E";
        ContinueDots.Children.Clear();
        if (total > 1)
        {
            for (var k = 0; k < total; k++)
            {
                ContinueDots.Children.Add(new Border
                {
                    Width = 3,
                    Height = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Background = k == focus ? accent : dimDot,
                });
            }
        }
        if (total <= 1)
        {
            ContinueHint.Text = $"共 {total} 条 · 已全部显示";
            ContinueWheelHint.Text = "无需滚动";
        }
        else if (older <= 0)
        {
            ContinueHint.Text = $"已到最早一条 · 共 {total} 条";
            ContinueWheelHint.Text = "回滚";
        }
        else if (focus == 0)
        {
            ContinueHint.Text = $"下方还有 {older} 条 · 滚轮向下转牌";
            ContinueWheelHint.Text = "滚轮";
        }
        else
        {
            ContinueHint.Text = $"下方还有 {older} 条 · 继续滚轮";
            ContinueWheelHint.Text = "滚轮";
        }
    }

    /// <summary>鼠标在右侧放映单任意位置滚轮：整圈牌子向上一格（更早一条转到中央正面）；两端放行页面滚动。</summary>
    private void SidePanel_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_continueItems.Count <= 1)
        {
            return;
        }
        var delta = e.GetCurrentPoint(SidePanel).Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }
        var direction = delta < 0 ? 1 : -1; // 滚轮向下 → 下一张更早的牌从下面转到正面；向上反向
        var next = Math.Clamp(_continueFocusIndex + direction, 0, _continueItems.Count - 1);
        if (next == _continueFocusIndex)
        {
            return; // 已到顶/底：不拦截，让页面继续滚动
        }
        e.Handled = true;
        var now = Stopwatch.GetTimestamp();
        if (now - _lastContinueWheelTicks < Stopwatch.Frequency / 12)
        {
            return; // 触控板/高回报滚轮防抖
        }
        _lastContinueWheelTicks = now;
        _continueFocusIndex = next;
        RenderContinueDeck(direction);
    }

    /// <summary>翻牌入场动画：向更早翻时从下方转上来，回滚时从上方落下来。</summary>
    private void AnimateContinueDeck(int direction)
    {
        var offsetY = direction > 0 ? 16.0 : -16.0;
        var storyboard = new Storyboard();
        foreach (var child in ContinueDeck.Children)
        {
            if (child is not FrameworkElement element)
            {
                continue;
            }
            var transform = new TranslateTransform();
            element.RenderTransform = transform;
            var animation = new DoubleAnimation
            {
                From = offsetY,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, transform);
            Storyboard.SetTargetProperty(animation, "Y");
            storyboard.Children.Add(animation);
        }
        storyboard.Begin();
    }

    private static string FormatContinueTime(double seconds)
    {
        var total = Math.Max(0, (int)Math.Floor(seconds));
        var h = total / 3600;
        var m = (total % 3600) / 60;
        var s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    private static Windows.UI.Color ContinueRgb(uint rgb) =>
        Microsoft.UI.ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>
    /// 弧形轮上的紧凑牌（上方 1/2、下方 4/5）：渐变竖封 + 标题/时间/集名/进度，高 38。
    /// 上方牌被正面压住底边，所以内容靠上排（留白 1）；下方牌被正面压住顶边，内容靠下排（顶部留白 8）。
    /// </summary>
    private Button BuildContinueCompactCard(HistoryItemDto entry, int index, bool above)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var paper2 = (Brush)Application.Current.Resources["Paper2Brush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var faint = (Brush)Application.Current.Resources["FaintBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var surface = (Brush)Application.Current.Resources["Surface2Brush"];
        var line = (Brush)Application.Current.Resources["LineBrush"];
        var lineStrong = (Brush)Application.Current.Resources["LineStrongBrush"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];
        var serif = (FontFamily)Application.Current.Resources["SerifFont"];

        var pct = entry.Duration > 0 ? Math.Clamp(entry.Position / entry.Duration * 100, 0, 100) : 0;
        var isFar = Math.Abs(index - _continueFocusIndex) >= 2;
        var (paletteA, paletteB, paletteC) = ContinuePalettes[index % ContinuePalettes.Length];
        var coverBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        coverBrush.GradientStops.Add(new GradientStop { Color = ContinueRgb(paletteA), Offset = 0 });
        coverBrush.GradientStops.Add(new GradientStop { Color = ContinueRgb(paletteB), Offset = 0.55 });
        coverBrush.GradientStops.Add(new GradientStop { Color = ContinueRgb(paletteC), Offset = 1 });

        var glyphText = string.IsNullOrWhiteSpace(entry.Title)
            ? "▶"
            : System.Globalization.StringInfo.GetNextTextElement(entry.Title.Trim());
        var swatch = new Border
        {
            Width = 34,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = coverBrush,
            CornerRadius = new CornerRadius(8, 0, 0, 8),
            Child = new TextBlock
            {
                Text = glyphText,
                FontFamily = serif,
                FontSize = 16,
                Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(245, 252, 240, 220)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var titleRow = new Grid { Height = 13 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = entry.Title,
            FontSize = 10.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = isFar ? paper2 : paper,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var time = new TextBlock
        {
            Text = $"{FormatContinueTime(entry.Position)} / {FormatContinueTime(entry.Duration)}",
            FontFamily = mono,
            FontSize = 7.5,
            Foreground = faint,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 0, 0),
            TextWrapping = TextWrapping.NoWrap,
        };
        titleRow.Children.Add(title);
        Grid.SetColumn(time, 1);
        titleRow.Children.Add(time);
        var subText = string.IsNullOrWhiteSpace(entry.EpisodeName)
            ? $"{pct:0}%"
            : $"{entry.EpisodeName} · {pct:0}%";
        var sub = new TextBlock
        {
            Text = subText,
            FontFamily = mono,
            FontSize = 7.5,
            Height = 10,
            Foreground = muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = pct / 100,
            Height = 2,
            Foreground = accent,
            Background = line,
            Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        var info = new StackPanel
        {
            Margin = new Thickness(42, above ? 1 : 8, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        info.Children.Add(titleRow);
        info.Children.Add(sub);
        info.Children.Add(progress);
        var root = new Grid { Height = ContinueCompactHeight - 2 };
        root.Children.Add(swatch);
        root.Children.Add(info);

        var button = new Button
        {
            Content = root,
            Height = ContinueCompactHeight,
            MinHeight = 0,
            MinWidth = 0,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = surface,
            BorderBrush = isFar ? line : lineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
        };
        ToolTipService.SetToolTip(button, $"{entry.Title}\n{subText}");
        AutomationProperties.SetName(button, $"继续播放 {entry.Title}（{entry.PositionText}）");
        button.Click += (_, _) => ResumeHistory(entry);
        return button;
    }

    /// <summary>单张水车卡牌：正面完整（竖版海报顶带 + 信息带）；被压住的层只露完整信息带；点整张卡续播。</summary>
    private Button BuildContinueWheelCard(HistoryItemDto entry, int index, bool isFront)
    {
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var paper2 = (Brush)Application.Current.Resources["Paper2Brush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var faint = (Brush)Application.Current.Resources["FaintBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var surface = (Brush)Application.Current.Resources["Surface2Brush"];
        var line = (Brush)Application.Current.Resources["LineBrush"];
        var lineStrong = (Brush)Application.Current.Resources["LineStrongBrush"];
        var mono = (FontFamily)Application.Current.Resources["MonoFont"];
        var serif = (FontFamily)Application.Current.Resources["SerifFont"];
        var iconFont = (FontFamily)Application.Current.Resources["IconFont"];

        var pct = entry.Duration > 0 ? Math.Clamp(entry.Position / entry.Duration * 100, 0, 100) : 0;
        var (paletteA, paletteB, paletteC) = ContinuePalettes[index % ContinuePalettes.Length];
        var artBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        artBrush.GradientStops.Add(new GradientStop { Color = ContinueRgb(paletteA), Offset = 0 });
        artBrush.GradientStops.Add(new GradientStop { Color = ContinueRgb(paletteB), Offset = 0.55 });
        artBrush.GradientStops.Add(new GradientStop { Color = ContinueRgb(paletteC), Offset = 1 });

        // ── 顶部竖版海报带：大字片名首字 + NOW PLAYING + 序号 + 续播胶囊（只有正面完整露出）──
        var glyphText = string.IsNullOrWhiteSpace(entry.Title)
            ? "▶"
            : System.Globalization.StringInfo.GetNextTextElement(entry.Title.Trim());
        var glyph = new TextBlock
        {
            Text = glyphText,
            FontFamily = serif,
            FontSize = 23,
            Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(245, 252, 240, 220)),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -3, 0, 0),
        };
        var nowLine = new Grid();
        nowLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nowLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nowText = new TextBlock
        {
            Text = "NOW PLAYING",
            FontFamily = mono,
            FontSize = 7,
            CharacterSpacing = 110,
            Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 252, 242, 226)),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var noText = new TextBlock
        {
            Text = $"NO. {index + 1:00}",
            FontFamily = mono,
            FontSize = 7.5,
            CharacterSpacing = 80,
            Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(205, 252, 242, 226)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        nowLine.Children.Add(nowText);
        Grid.SetColumn(noText, 1);
        nowLine.Children.Add(noText);

        var ctaContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        ctaContent.Children.Add(new TextBlock
        {
            Text = "继续播放",
            FontFamily = mono,
            FontSize = 7.5,
            Foreground = darkInk,
            VerticalAlignment = VerticalAlignment.Center,
        });
        ctaContent.Children.Add(new FontIcon
        {
            Glyph = "\uE768",
            FontFamily = iconFont,
            FontSize = 7,
            Foreground = darkInk,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var cta = new Border
        {
            Background = accent,
            CornerRadius = new CornerRadius(99),
            Padding = new Thickness(6, 2, 7, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = ctaContent,
        };
        var rightArt = new Grid { Margin = new Thickness(8, 0, 0, 0) };
        rightArt.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rightArt.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightArt.Children.Add(nowLine);
        Grid.SetRow(cta, 1);
        rightArt.Children.Add(cta);

        var artGrid = new Grid { Padding = new Thickness(11, 6, 10, 5) };
        artGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        artGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        artGrid.Children.Add(glyph);
        Grid.SetColumn(rightArt, 1);
        artGrid.Children.Add(rightArt);
        var art = new Border
        {
            Height = ContinueArtHeight,
            Background = artBrush,
            CornerRadius = new CornerRadius(9, 9, 0, 0),
            Child = artGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // ── 信息带（正面完整显示，后面被压住的层从下方完整露出这一带）──
        var titleRow = new Grid { Height = 17 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = entry.Title,
            FontSize = 12.5,
            FontWeight = isFront ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = isFront ? paper : paper2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 17,
        };
        var time = new TextBlock
        {
            Text = $"{FormatContinueTime(entry.Position)} / {FormatContinueTime(entry.Duration)}",
            FontFamily = mono,
            FontSize = 8,
            Foreground = isFront ? muted : faint,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 17,
            Margin = new Thickness(8, 0, 0, 0),
            TextWrapping = TextWrapping.NoWrap,
        };
        titleRow.Children.Add(title);
        Grid.SetColumn(time, 1);
        titleRow.Children.Add(time);
        var subText = string.IsNullOrWhiteSpace(entry.EpisodeName)
            ? $"{pct:0}%"
            : $"{entry.EpisodeName} · {pct:0}%";
        var sub = new TextBlock
        {
            Text = subText,
            FontFamily = mono,
            FontSize = 8.5,
            Height = 12,
            Foreground = muted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 1, 0, 0),
        };
        var progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = pct / 100,
            Height = 3,
            Foreground = accent,
            Background = line,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        var infoStack = new StackPanel();
        infoStack.Children.Add(titleRow);
        infoStack.Children.Add(sub);
        infoStack.Children.Add(progress);
        var info = new Border
        {
            Height = ContinueInfoHeight,
            Padding = new Thickness(11, 5, 12, 0),
            CornerRadius = new CornerRadius(0, 0, 9, 9),
            Child = infoStack,
        };
        var root = new StackPanel { Height = ContinueCardHeight - 2 };
        root.Children.Add(art);
        root.Children.Add(info);

        // 正面信息带用不透明底色（暗色暖褐渐变 / 浅色米白渐变），否则被压住的下一张牌会把海报带透出来。
        info.Background = isFront
            ? (Brush)Application.Current.Resources["ContinueCardFrontBrush"]
            : surface;
        var button = new Button
        {
            Content = root,
            Height = ContinueCardHeight,
            MinHeight = 0,
            MinWidth = 0,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = surface,
            BorderBrush = isFront ? accent : lineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
        };
        ToolTipService.SetToolTip(button, $"{entry.Title}\n{subText}");
        AutomationProperties.SetName(button, $"继续播放 {entry.Title}（{entry.PositionText}）");
        button.Click += (_, _) => ResumeHistory(entry);
        return button;
    }

    /// <summary>首页「继续观看」：进影片详情页并自动起播小窗（不再直达全屏播放页）。</summary>
    private void ResumeHistory(HistoryItemDto entry) => PlaybackRowFactory.Resume(entry, Frame);

    private void ShowFilms()
    {
        var films = CatalogStore.Films
            .Select((f, i) => new PosterVm(f, i + 1))
            .ToList();
        _posterVms = films;
        PosterRepeater.ItemsSource = films;
        HomeCount.Text = $"{films.Count} 部";
        // 等待片库时用骨架卡占位，别把「这个分类暂时没有片子」的空态提前亮出来。
        HomeEmpty.Visibility = films.Count == 0 && !_waiting ? Visibility.Visible : Visibility.Collapsed;
        // 无片源空态：主操作是「添加订阅源」（首页主视觉按钮 + 空态区按钮），隐藏无意义的播放入口。
        var noSourceEmpty = films.Count == 0 && !_waiting && _homeLoadFailed && _homeNoSource;
        HomeAddSourceButton.Visibility = noSourceEmpty ? Visibility.Visible : Visibility.Collapsed;
        HomeEmptyAddSourceButton.Visibility = noSourceEmpty ? Visibility.Visible : Visibility.Collapsed;
        HeroPlayButton.Visibility = noSourceEmpty ? Visibility.Collapsed : Visibility.Visible;
        HeroDetailButton.Visibility = noSourceEmpty ? Visibility.Collapsed : Visibility.Visible;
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
                        ? "点下方「添加订阅源」接入一个订阅源，接好后回到首页即可加载片库。"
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

    /// <summary>无片源空态 / 首页主视觉的「添加订阅源」：快捷进入片源管理页。</summary>
    private void HomeAddSource_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateRoot("sources");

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
                ? "还没有接入订阅源，点「添加订阅源」接入一个订阅源。"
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
        // 缺海报时背景用宽幅空背景（backdrop-empty），别把竖版空海报上的文字放大铺满主视觉。
        HeroImage.Source = film.BackdropSource ?? film.PosterSource;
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

        var gen = ++_catalogGeneration;
        _loadingMore = false;
        _categoryLoading = true;
        var previousCategory = _activeCategoryId;
        _activeCategoryId = string.IsNullOrWhiteSpace(categoryId) ? _activeCategoryId : categoryId;
        var categoryName = _activeCategoryId is "" or "all"
            ? "全部"
            : CatalogStore.Categories.FirstOrDefault(c =>
                string.Equals(c.Id, _activeCategoryId, StringComparison.OrdinalIgnoreCase))?.Name ?? "当前分类";
        BuildCategoryChips(CatalogStore.Categories, _activeCategoryId);
        HomeIntro.Text = $"正在从订阅源加载「{categoryName}」…";
        BeginCatalogLoading($"正在加载「{categoryName}」…");
        try
        {
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: 1, lazyPosters: true)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, 1, lazyPosters: true);
            if (gen != _catalogGeneration)
            {
                return;
            }
            ApplyResult(result, append: false);
            PageScroll.ChangeView(null, 0, null, true);
        }
        catch (Exception ex)
        {
            if (gen != _catalogGeneration)
            {
                return;
            }
            _activeCategoryId = previousCategory;
            BuildCategoryChips(CatalogStore.Categories, previousCategory);
            HomeIntro.Text = $"加载分类失败：{ShortMessage(ex.Message)}";
            EndCatalogLoading();
            ShowFilms();
        }
        finally
        {
            if (gen == _catalogGeneration)
            {
                _categoryLoading = false;
            }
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
        var gen = _catalogGeneration;
        ShowLoadMore(true, "正在加载下一页…");
        try
        {
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var next = _page + 1;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: next, lazyPosters: true)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, next, lazyPosters: true);
            if (gen != _catalogGeneration)
            {
                return;
            }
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
            if (gen == _catalogGeneration)
            {
                HomeIntro.Text = "加载下一页失败：" + ShortMessage(ex.Message);
            }
        }
        finally
        {
            if (gen == _catalogGeneration)
            {
                _loadingMore = false;
                ShowLoadMore(false, "");
                UpdateLoadMoreHint();
            }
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
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var selectedText = (Brush)Application.Current.Resources["SelectedTextBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.Background = active ? selected : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? selectedText : muted;
        button.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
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
                VerticalAlignment = VerticalAlignment.Center,
            };
            var sub = new TextBlock
            {
                Text = choice.Subtitle,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 9,
                Foreground = muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 0, 0, 0),
                MaxWidth = 120,
            };
            // 单行紧凑排布：名称占左侧、类型/语言信息靠右，同样高度能多看约一倍的站点。
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(name, 0);
            Grid.SetColumn(sub, 1);
            grid.Children.Add(name);
            grid.Children.Add(sub);
            var row = new Button
            {
                Content = grid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 4, 8, 4),
                MinHeight = 0,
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

    /// <summary>弹层左上角「切换片源」：收起站点列表，去片源页管理/切换订阅片源。</summary>
    private void SiteSwitchSource_Click(object sender, RoutedEventArgs e)
    {
        if (_siteSwitching)
        {
            return;
        }
        SiteOverlay.Visibility = Visibility.Collapsed;
        App.MainWindow?.NavigateRoot("sources");
    }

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
        var gen = ++_catalogGeneration;
        _categoryLoading = false;
        _loadingMore = false;
        // 切站是用户的新任务：先把旧站点仍挂着的 load/call 作废，
        // 不再让它们排在新任务前面等 28~35 秒。
        TvBoxRuntime.Instance.CancelActiveJvmWork("切换站点");
        SiteProgress.IsActive = true;
        SiteChoicesPanel.IsHitTestVisible = false;
        SiteChoicesPanel.Opacity = 0.55;
        status.Text = $"正在加载 {choice.DisplayName}…";
        try
        {
            // 换站点 = 换整本目录：筛选条件与分页状态全部归零。
            _activeFilters.Clear();
            _filters = new List<FilterGroupDto>();
            _page = 1;
            _pageCount = 0;
            _pageExhausted = false;
            HomeIntro.Text = $"正在切换到「{choice.DisplayName}」，加载片库中…";
            BeginCatalogLoading($"正在切换到「{choice.DisplayName}」…");
            var result = await RealCatalogService.LoadHomeAsync(choice.Key, lazyPosters: true);
            if (gen != _catalogGeneration)
            {
                return;
            }
            ApplyResult(result, append: false);
            App.MainWindow?.SetStatus("LIVE · LIBRARY");
            SiteOverlay.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (gen == _catalogGeneration)
            {
                status.Text = $"切换失败：{ShortMessage(ex.Message)}";
                EndCatalogLoading();
                ShowFilms();
            }
        }
        finally
        {
            _siteSwitching = false;
            SiteProgress.IsActive = false;
            SiteChoicesPanel.IsHitTestVisible = true;
            SiteChoicesPanel.Opacity = 1;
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
        // 首页推荐「播放正片」：与「继续观看」一致 → 进详情页自动起播内嵌小窗，不再直达全屏播放页。
        AppServices.PendingDetailAutoPlay = new DetailAutoPlayRequest
        {
            FilmId = film.Id,
            LineIndex = 0,
            EpisodeIndex = Math.Max(0, film.CurrentEpisode - 1),
        };
        App.MainWindow?.OpenFilmDetail(film.Id);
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
        App.MainWindow?.OpenFilmDetail(_heroFilm.Id);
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
        App.MainWindow?.OpenFilmDetail(vm.Film.Id);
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
            var gen = ++_catalogGeneration;
            _categoryLoading = false;
            _loadingMore = false;
            HomeIntro.Text = "登录状态已更新，正在刷新设置卡片…";
            var filters = _activeFilters.Count > 0
                ? new Dictionary<string, string>(_activeFilters)
                : null;
            var result = _activeCategoryId is "" or "all"
                ? await RealCatalogService.LoadHomeAsync(siteKey, filters: filters, page: 1, lazyPosters: true)
                : await RealCatalogService.LoadCategoryAsync(siteKey, _activeCategoryId, filters, 1, lazyPosters: true);
            if (gen != _catalogGeneration)
            {
                return;
            }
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
