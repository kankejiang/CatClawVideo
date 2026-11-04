using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.Maui.Controls.Shapes;
using CatClawVideo.Core.Interfaces;
using CatClawVideo.Core.Models;
using CatClawVideo.Core.Services;
using CatClawVideo.Data;
using CatClawVideo.Maui.Controls;
using CatClawVideo.Maui.Services;

namespace CatClawVideo.Maui.Pages;

/// <summary>
/// 观看页（主流播放器布局）：播放器 + 右侧选集栏（等高滚动）+ 底部信息区。
/// 路由携带 sourceKey/type/api/itemId，进入后拉播放线路与选集；
/// 播放统一走 ResolvePlayUrlAsync（web 源实时解析直链、磁力拦截、防盗链参数）。
/// </summary>
public partial class WatchPage : ContentPage, IQueryAttributable, IRemoteKeyHandler, Services.IWindowDragArea
{
    private readonly IVodSourceProvider _provider;
    private readonly VideoDatabase _db;

    private VodSiteInfo _site = new();
    private VodItem _item = new();
    private List<VodPlaySource> _sources = [];
    private VodEpisode? _currentEpisode;
    private int _currentSourceIndex;
    private int _autoSwitchOnFail;   // 播放失败自动换线次数（≤2，防止在坏线之间来回跳）
    private int _currentEpisodeIndex = -1;
    private readonly List<EpisodeRow> _episodeRows = [];

    /// <summary>选集分页：每页 20 集（2 列 × 10 行）/ 当前页（0 基）/ 当前页已渲染格的可视件（高亮用）</summary>
    /// <summary>选集列数按集数自适应：少→1 列大按钮，中→2 列，多→3 列密排（每列 10 行）</summary>
    private static int EpisodeColumnsFor(int episodeCount) =>
        episodeCount <= 10 ? 1 : episodeCount <= 40 ? 2 : 3;

    /// <summary>每页行数按选集框**可视高度**铺满（单行 ≈40dp：格子 36 + 行距 4），
    /// 不再固定 10 行——面板多高就排多少行，一页正好铺满（2026-09-11 用户要求）。
    /// 注：46dp 估值偏保守会少排一行（真机实测 28 集只排到 8 集/页），取 40dp。</summary>
    private int RowsPerPage()
    {
        double h = EpisodeScroll.Height;
        int rows = h > 80 ? (int)Math.Floor(h / 40.0) : 10;   // 未布局时先按 10 行兜底，布局完成会重排
        return Math.Clamp(rows, 3, 20);
    }

    private int PerPageFor(int episodeCount) => RowsPerPage() * EpisodeColumnsFor(episodeCount);

    private int _lastRowsPerPage;
    private int _episodePage;
    private readonly List<(Border Border, Label Name, Border Num, EpisodeRow Row)> _pageVisuals = [];

    private bool _playing;
    private bool _seeking;
    private bool _loaded;
    private bool _descExpanded;
    private string _descFull = string.Empty;

    /// <summary>最近一次成功解析的播放请求（全屏复用解析结果；原始 episode.Url 未必可播）</summary>
    private PlayRequest? _resolvedPlay;

    /// <summary>播放代次：快速切集/切线路时废弃过期解析结果，防止旧响应覆盖新播放</summary>
    private int _playGeneration;

    /// <summary>最近一次 MediaOpened 的时刻（过滤"起播瞬间的伪 ended"，见 MediaEnded 守卫）</summary>
    private DateTime _mediaOpenedUtc;

    /// <summary>线路收纳：RouteBar 只展示当前线路，其余经切换弹窗选择（17 条全铺太乱）</summary>
    private readonly List<Border> _lineChips = [];

    /// <summary>播放历史会话（观看页播放也落库，海报墙封面来自 _item.Cover）</summary>
    private readonly VideoPlaybackManager _playback;

    /// <summary>网速徽章：刷新定时器</summary>
    private IDispatcherTimer? _speedTimer;

    /// <summary>控制层自动隐藏：鼠标移出播放框（或手指离开）后 3s 隐藏；播放中且非拖动时才生效</summary>
    private IDispatcherTimer? _controlsHideTimer;
    private const double ControlsHideSeconds = 3.0;

    /// <summary>原地全屏：同一播放器实例放大铺满，不新开页面/不重新拉流</summary>
    private bool _isFullscreen;

    /// <summary>播放历史跳转携带的续看定位：选集加载后自动选该集，MediaOpened 后 seek</summary>
    private string? _resumeEpisodeName;
    private string? _resumeRouteName;

    /// <summary>查询参数就绪信号：Shell 在不同入口下 ApplyQueryAttributes 与 OnAppearing/Load 的
    /// 先后顺序不保证——若 Load 先跑，续看上下文与 item 身份都还没有，会回落默认线路并覆盖历史。</summary>
    private readonly TaskCompletionSource _argsReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private double _resumePosition;

    public WatchPage(IVodSourceProvider provider, VideoDatabase db, VideoPlaybackManager playback)
    {
        InitializeComponent();
        _provider = provider;
        _db = db;
        _playback = playback;

        // 控件条随播放框尺寸自适应：手机端内嵌小窗里，桌面尺寸的按钮会占掉大半个画面。
        // 用控件条自身宽度（= 播放框宽度）推算，缩放不会反向影响宽度，故不会触发循环。
        ControlBar.SizeChanged += (_, _) =>
            ControlBar.UiScale = Controls.PlaybackControlBar.ScaleFor(ControlBar.Width);

#if ANDROID
        // 顶栏避开状态栏：Edge-to-Edge 下页面从 y=0 起绘，返回按钮会顶进状态栏
        // （2026-09-11 真机实测）。状态栏高度动态取自 SafeAreaHelper；
        // 原地全屏隐藏 TopBarGrid 时边距随之消失，不留缝。
        ApplyTopBarInset();
        SafeAreaHelper.SafeAreaChanged += (_, _) =>
            MainThread.BeginInvokeOnMainThread(ApplyTopBarInset);
#endif

        ContentStack.Padding = NormalContentPadding;

        // 控件条（方案 B）：接线到本页已有的操作，保持行为不变
        ControlBar.ShowEpisodesButton = true;
        ControlBar.ShowEpisodeStepButtons = true;
        ControlBar.PlayPauseRequested += (_, _) => OnPlayPauseClicked(this, EventArgs.Empty);
        ControlBar.PrevEpisodeRequested += (_, _) => SkipEpisode(-1);
        ControlBar.NextEpisodeRequested += (_, _) => SkipEpisode(1);
        ControlBar.RewindRequested += (_, _) => SeekRelative(-10);
        ControlBar.ForwardRequested += (_, _) => SeekRelative(10);
        ControlBar.EpisodesRequested += (_, _) => ToggleFullscreenForEpisodes();
        ControlBar.FullscreenRequested += (_, _) => OnToggleFullscreenClicked(this, EventArgs.Empty);
        ControlBar.SeekStarted += (_, _) => OnSeekStarted(this, EventArgs.Empty);
        ControlBar.SeekCompleted += (_, _) => OnSeekCompleted(this, EventArgs.Empty);
        ControlBar.SeekRequested += (_, seconds) => OnSeekRequested(seconds);
        ControlBar.SpeedRequested += (_, _) => CycleSpeed();
        ControlBar.SubtitleRequested += (_, _) => _ = ShowSubtitleSheetAsync();
        ControlBar.MuteChanged += (_, muted) => ApplyMute(muted);

        Player.PositionChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            StartStallWatchdog();       // 幂等：首次收到位置事件即挂上"卡死自动换线"看门狗
            UpdateProgress();
            TickBufferingIndicator();   // 先在「真的在播」时收起指示器（MF 会误报 Buffering）
            UpdateBufferProgress();     // 仍在缓冲：刷新百分比
            // 弹幕钟跟真实进度走：能收到 PositionChanged 就说明在推进
            Danmaku.SetPlaying(true);
            Danmaku.SyncPosition(Player.Position.TotalSeconds);
        });

        // 首帧布局后把面板高度对齐到播放框实际高度
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(600), () => { SyncSidebarHeight(); return false; });

        // 选集框尺寸就绪/变化后按实际高度重排每页集数（一页铺满面板）
        EpisodeScroll.SizeChanged += (_, _) =>
        {
            int rows = RowsPerPage();
            if (rows == _lastRowsPerPage) return;
            _lastRowsPerPage = rows;
            MainThread.BeginInvokeOnMainThread(() => { try { RenderEpisodePage(); } catch { } });
        };
        Player.MediaOpened += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            _mediaOpenedUtc = DateTime.UtcNow;
            UpdateProgress();
            ReportNowPlaying();   // 电脑端 GET /rc/media 看的就是这里

            // 播放历史续看：媒体就绪（时长已知）后 seek 到上次位置。
            // 刚 Open 的瞬间部分后端尚不可 seek（Windows 实测直接 Seek 会被丢弃），
            // 故首次失败后 300ms/900ms 各重试一次（位置明显偏离目标才重试）。
            if (_resumePosition > 0)
            {
                var pos = _resumePosition;
                _resumePosition = 0;
                _resumeEpisodeName = null;
                TrySeekToResume(pos, retry: 0);
            }
        });
        Player.StateChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
        {
            UpdatePlayIcon();

            // 缓冲态变化：进入缓冲显示指示器，恢复播放收起。
            var state = Player.CurrentState;
            if (state == VideoPlayerState.Buffering)
            {
                // ⚠ MF 对磁力流会在**正常播放时反复报 Buffering**：位置已在推进的话
                //   （_playbackAdvancing）不得重新唤起指示器，否则会「收起→又弹出」闪烁。
                if (!_playbackAdvancing) BeginBuffering();
            }
            else if (state == VideoPlayerState.Playing)
            {
                ShowBuffering(false);
            }
            else if (state is VideoPlayerState.Paused or VideoPlayerState.Stopped)
            {
                _playbackAdvancing = false;     // 暂停/停止：下次缓冲仍需重新判定
            }
        });
        // 自然播完 → 自动连播下一集。⚠ 提示不能用 ShowTipAsync（模态弹窗会卡住流程，
        // 用户点确定才换集——2026-09-17 用户实测反馈），静默 3s 后直接换，期间手动换集则放弃。
        // ⚠ 换集/重开瞬间会收到旧流拆除的残留 MediaEnded（实测引发连环跳集）：
        //   播放位置离片尾超过 15s 的 "ended" 一律忽略。
        // ⚠ Duration 未知（≤0）也忽略：MP4 的 moov / MKV 的 Cues 在文件尾，起播探测拿不到时
        //   FFmpeg frames:0 → 播放器报时长 0 → 刚挂上就 "ended"（进度条满格 + 秒跳下一集，实测）。
        // ⚠ 起播后 10s 内的 ended 一律忽略（2026-09-17 实测真凶）：Cues 探测失败被代理回 416 时
        //   FFmpeg 把 MKV 解封装视作 EOF（"File ended prematurely"）→ MediaEnded 立刻到达，
        //   而 Position/Duration 都是小值、守卫 `Position >= Duration-15s` 天然成立 → 每 30s 跳一集连环换集。
        //   自然播完绝不可能发生在起播 10s 内，故以此为准入门槛。
        Player.MediaEnded += (_, _) => MainThread.BeginInvokeOnMainThread(async () =>
        {
            // ⚠ 先判守卫再改状态：此前无条件 `_playing = false; UpdatePlayIcon();` 写在守卫之前，
            //   导致被忽略的伪 MediaEnded 仍把 UI 钉在暂停态、进度条停在假片尾（2026-09-17 压测实测）。
            if (Player.Duration <= TimeSpan.Zero) return;          // 时长未知：起播失败态，绝非自然播完
            if (_mediaOpenedUtc != default && (DateTime.UtcNow - _mediaOpenedUtc).TotalSeconds < 10)
            {
                BtFileLog.Write($"[player] 忽略起播 {(DateTime.UtcNow - _mediaOpenedUtc).TotalSeconds:F1}s 的伪 MediaEnded（Position={Player.Position.TotalSeconds:F1}s Duration={Player.Duration.TotalSeconds:F1}s）");
                return;
            }
            if (Player.Position < Player.Duration - TimeSpan.FromSeconds(15))
                return;   // 残留事件：位置远未到片尾
            _playing = false;
            UpdatePlayIcon();
            if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;
            var endedIndex = _currentEpisodeIndex;
            var next = endedIndex + 1;
            if (next < 0 || next >= _sources[_currentSourceIndex].Episodes.Count)
            {
                try { await ShowTipAsync("已经是最后一集了"); } catch { }
                return;
            }
            await Task.Delay(3000);
            if (_currentEpisodeIndex != endedIndex || _currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;
            SkipEpisode(1);
        });
        // 播放失败必须有可见反馈（此前磁力/解析失败静默，用户以为"没反应"）
        Player.MediaFailed += (_, _) => MainThread.BeginInvokeOnMainThread(async () =>
        {
            ShowBuffering(false);
            _playing = false;
            UpdatePlayIcon();
            try
            {
                // ★ 2026-11-04：已经真正播起来（位置推进过 15 秒）之后的失败，不再自动换线 ——
                //   用户反馈「明明在播的视频也会自动换线路」，这类误判最伤人（画面正放着突然被切走）。
                //   起播阶段（位置 < 15s）仍保留自动换线（那才是"这条线根本播不了"）。
                var playedSeconds = Player.Position.TotalSeconds;
                if (playedSeconds > 15)
                {
                    WatchLog($"[换线] 已播放 {playedSeconds:F0}s 后失败 → 不自动换线（当前线路保持，提示用户）");
                    var why0 = _resolvedPlay?.Message;
                    await ShowTipAsync(string.IsNullOrEmpty(why0)
                        ? $"播放中断：{Player.ErrorMessage ?? "网络或格式错误"}（已停在当前线路，可手动换线）"
                        : $"播放中断：{why0}（已停在当前线路，可手动换线）");
                    return;
                }

                // ★ 失败自动换线（2026-10-19）：夸克原画这类线路经常"首帧 20 秒不来 / 直接没数据"，
                //   与其让用户对着「播放失败」点确定后自己去翻线路，不如自动试下一条（最多 2 次）。
                if (_sources.Count > 1 && _currentSourceIndex >= 0)
                {
                    var nextSource = NextAliveSource();
                    if (nextSource < 0)
                    {
                        if (await MaybeAutoSwitchSourceAsync(force: true)) return;
                        await ShowTipAsync($"这部片 {_sources.Count} 条线路都播不了。建议换个站点或用「换源」。");
                        return;
                    }
                    _autoSwitchOnFail++;
                    WatchLog($"[换线] 播放失败 → 自动切到「{_sources[nextSource].Name}」（第 {_autoSwitchOnFail} 次，已试 {_deadSources.Count}/{_sources.Count} 条）");
                    await SelectSourceAsync(nextSource);
                    return;
                }

                // 协议侧给过原因时优先用它，比 ExoPlayer 的 "Source error" 有用得多
                var why = _resolvedPlay?.Message;
                await ShowTipAsync(string.IsNullOrEmpty(why)
                    ? $"播放失败：{Player.ErrorMessage ?? "格式或网络错误"}"
                    : $"播放失败：{why}");
            }
            catch { }
        });

        // 网速徽章：鼠标移入播放画面显示（BT 播放时），0.8s 刷新
        // 指针手势挂在 ControlsOverlay 上：该层本身**常驻不隐藏**（隐藏的是它的子元素），
        // 否则控制层一旦隐藏，其自身手势失效，控件就再也唤不出来。
        // ⚠ 2026-10-03 用户要求：**鼠标移入/移动不再唤出控件条**（"太激进了"）。
        //   控件条的显隐改为「单击画面 → 唤出，再次单击 → 收起」（见 OnSurfaceTapped）。
        //   指针手势保留给网速/倍速徽章与长按加速，不再碰显隐。
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += OnPlayerPointerEntered;
        pointer.PointerExited += OnPlayerPointerExited;
        // 按住画面 = 临时 3× 快进，松手回原倍速（对位 TVBox VodController 的长按提速）
        pointer.PointerPressed += OnScreenPressed;
        pointer.PointerReleased += OnScreenReleased;
        pointer.PointerMoved += OnScreenMoved;   // 长按中横向滑动：右滑快进 / 左滑快退（2026-10-20 用户需求）
        ControlsOverlay.GestureRecognizers.Add(pointer);

        // A-B 区间循环（对位 play_time_start / play_time_end）：越过 B 点就回到 A 点
        Player.PositionChanged += (_, _) => MainThread.BeginInvokeOnMainThread(EnforceAbLoop);
        _speedTimer = Dispatcher.CreateTimer();
        _speedTimer.Interval = TimeSpan.FromMilliseconds(800);
        _speedTimer.IsRepeating = true;
        _speedTimer.Tick += (_, _) => UpdateSpeedBadge();

        // 锁定后画面中央偏右的解锁角标：锁上时它是唯一还能点的东西
        _unlockChip = new Border
        {
            IsVisible = false,
            Padding = new Thickness(12, 7),
            BackgroundColor = Color.FromArgb("#99000000"),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 0, 14, 0),
            ZIndex = 60,
            Content = new Label { Text = "🔒 已锁定", FontSize = 12.5, TextColor = Colors.White },
        };
        _unlockChip.GestureRecognizers.Add(new TapGestureRecognizer
        { Command = new Command(() => SetLocked(false)) });
        ControlsOverlay.Children.Add(_unlockChip);

        // 控制层自动隐藏：鼠标移出播放框 / 手指离开后 3s 隐藏
        _controlsHideTimer = Dispatcher.CreateTimer();
        _controlsHideTimer.Interval = TimeSpan.FromSeconds(ControlsHideSeconds);
        _controlsHideTimer.IsRepeating = false;
        _controlsHideTimer.Tick += (_, _) => HideControlsIfIdle();
    }

    private void OnPlayerPointerEntered(object? sender, PointerEventArgs e)
    {
        // 鼠标进入播放框：**不再唤出控件条**（2026-10-03 用户要求，见构造函数里的说明）。
        // 内置 BT 已移除 → 网速徽章暂无数据源（磁力改走迅雷引擎；引擎本身有 speed 上报，后续接上即可）
        SpeedBadge.IsVisible = false;
    }

    /// <summary>顶栏避开状态栏：Edge-to-Edge 下页面从 y=0 起绘。取状态栏高度再上收 12dp——
    /// 完整 inset 会显得过低（用户实测反馈），留一点与状态栏的呼吸感更自然。
    /// 原地全屏隐藏 TopBarGrid 时边距随之消失，不留缝。</summary>
#if ANDROID
    /// <summary>顶栏避开状态栏：Edge-to-Edge 下页面从 y=0 起绘。取状态栏高度再上收 12dp——
    /// 完整 inset 会显得过低（用户实测反馈），留一点与状态栏的呼吸感更自然。
    /// 原地全屏隐藏 TopBarGrid 时边距随之消失，不留缝。</summary>
    private void ApplyTopBarInset() =>
        TopBarGrid.Margin = new Thickness(0, Math.Max(0, SafeAreaHelper.TopInset - 12), 0, 0);
#endif

    /// <summary>非全屏时的内容内边距。Windows 顶栏必须落在窗口标题栏按钮行（最小化/最大化/关闭，
    /// 绘制在内容之上、约占顶部 32px）之下，故顶部多留 30px，避免返回键/线路芯片与按钮重叠
    /// （2026-09-11 真机截图核对；同时使播放框与选集框整体下移）。</summary>
    private static Thickness NormalContentPadding =>
#if WINDOWS
        new(24, 44, 24, 28);
#else
        new(24, 14, 24, 28);
#endif

    /// <summary>
    /// 本页自管窗口拖拽区（<c>App.SyncTitleBarDrag</c> 在每次导航后调用）。
    ///
    /// <para>返回 <c>true</c> = 已接管。不接管的话 App 会把拖拽区**清零** ——
    /// 播放页不在它的默认分支里（那里只认主页），所以在 OnAppearing 里设是白设。</para>
    ///
    /// <para>⚠ 本方法**不能**放进 <c>#if WINDOWS</c>：接口是全平台编译的，
    /// Android 下缺实现会直接编译失败（2026-09-19 实测）。平台判定放在方法体里。</para>
    /// </summary>
    public bool ApplyWindowDragArea()
    {
#if WINDOWS
        // 全屏选集模式下顶栏被隐藏：此时不声明拖拽区，交回 App 默认规则
        if (!TopBarVisible) return false;

        AttachTitleBarDragArea();
        return true;
#else
        return false;
#endif
    }

#if WINDOWS
    /// <summary>把顶栏的空白段声明为窗口拖拽区（整条顶栏按横向补集切段）：
    /// 只有空白参与拖拽，返回键/标题/线路芯片照常可点，顶栏保持沉浸式。</summary>
    private void AttachTitleBarDragArea()
    {
        try
        {
            // 整条顶栏的空白段都可拖（含返回按钮上方、线路芯片上下的留白），
            // 控件本身（返回 / 标题 / 线路芯片）仍归客户区、照常可点。
            // ⚠ 2026-10-20 结论：MAUI 里 Window.SetTitleBar + Passthrough 的坐标对不上（实测透传区偏 20px，
            //   按钮点不动），所以仍用"横向补集算拖拽矩形"的做法 —— 它点得动、也拖得动。
            Services.WindowDragHelper.AttachStrip(
                TopBarGrid?.Handler?.PlatformView as Microsoft.UI.Xaml.FrameworkElement,
                TitleBarDragArea?.Handler?.PlatformView as Microsoft.UI.Xaml.FrameworkElement,
                BackButtonHost?.Handler?.PlatformView as Microsoft.UI.Xaml.FrameworkElement,
                TopBarTitle?.Handler?.PlatformView as Microsoft.UI.Xaml.FrameworkElement,
                RouteBar?.Handler?.PlatformView as Microsoft.UI.Xaml.FrameworkElement);
        }
        catch { }
    }
#endif

    /// <summary>临时诊断：续看链路关键决策写文件（Windows 无控制台输出），
    /// 路径 %APPDATA%/CatClawVideo/watch-debug.log</summary>
    private static void WatchLog(string msg)
    {
        try
        {
            var dir = CatClawVideo.Core.AppPaths.DataRoot;
            Directory.CreateDirectory(dir);
            File.AppendAllText(System.IO.Path.Combine(dir, "watch-debug.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {msg}{Environment.NewLine}");
        }
        catch { }
    }

    /// <summary>续看定位：seek 到上次位置；若后端尚未可 seek（位置未生效）则按 300/900/1800ms 重试。</summary>
    private void TrySeekToResume(double pos, int retry)
    {
        var delay = retry switch { 0 => 300, 1 => 900, 2 => 1800, _ => 0 };
        if (delay == 0) return;
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(delay), () =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    if (Player.Duration > TimeSpan.Zero && pos > Player.Duration.TotalSeconds - 1) return;
                    // 已在目标附近（±15s）视为成功，不再重试
                    if (Math.Abs(Player.Position.TotalSeconds - pos) <= 15) return;
                    Player.Seek(TimeSpan.FromSeconds(pos));
                    TrySeekToResume(pos, retry + 1);
                }
                catch { }
            });
            return false;
        });
    }

    /// <summary>从历史读取本片续播点（首页/收藏等入口进入时也用）：
    /// 已看完（距结尾 &lt;20s）或位置过短不续；集名不同则仍按集恢复、位置交给 MediaOpened 校验。</summary>
    private async Task ApplyHistoryResumeAsync()
    {
        try
        {
            var h = await _db.FindHistoryAsync(_item.SourceKey, _item.Id);
            WatchLog($"[history] 查到={(h == null ? "无" : $"{h.Title}/{h.EpisodeName}/{h.RouteName}/{h.PositionSeconds:F0}s")}");
            if (h == null) return;
            if (h.PositionSeconds < 10) return;
            if (h.DurationSeconds > 0 && h.PositionSeconds > h.DurationSeconds - 20) return;
            _resumeEpisodeName = string.IsNullOrEmpty(h.EpisodeName) ? null : h.EpisodeName;
            _resumePosition = h.PositionSeconds;
            if (!string.IsNullOrEmpty(h.RouteName)) _resumeRouteName = h.RouteName;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Watch] 读取续播点失败: {ex.Message}");
        }
    }

    /// <summary>上一集/下一集：沿当前线路按索引跳集；越界提示。</summary>
    private void OnPrevEpisodeClicked(object? sender, EventArgs e) => SkipEpisode(-1);

    private void OnNextEpisodeClicked(object? sender, EventArgs e) => SkipEpisode(1);

    private void SkipEpisode(int delta)
    {
        if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;
        var episodes = _sources[_currentSourceIndex].Episodes;
        var target = _currentEpisodeIndex + delta;
        if (target < 0 || target >= episodes.Count)
        {
            _ = ShowTipAsync(delta < 0 ? "已经是第一集了" : "已经是最后一集了");
            return;
        }
        PlayEpisodeByRow(_episodeRows[target]);
    }

    private void SeekRelative(double deltaSeconds)
    {
        var from = Player.Position.TotalSeconds;
        var target = Player.Position + TimeSpan.FromSeconds(deltaSeconds);
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (Player.Duration > TimeSpan.Zero && target > Player.Duration)
            target = Player.Duration - TimeSpan.FromSeconds(1);
        if (target < TimeSpan.Zero) return;

        // 前进到**未缓冲**区域才提示缓冲进度（后退/已在缓冲区内由播放器瞬时完成，
        // 弹指示器反而闪一下）；判断用未抬升的原始前沿。
        var targetSec = target.TotalSeconds;
        if (deltaSeconds > 0 && targetSec > Player.BufferedFrontier.TotalSeconds + 0.5)
        {
            _playbackAdvancing = false;     // 跳到新区间：需要重新判定是否已在播
            BeginBuffering(from, targetSec);
        }

        Player.Seek(target);
        ShowControls();
        RestartControlsHideTimer();
    }

    private void OnPlayerPointerExited(object? sender, PointerEventArgs e)
    {
        SpeedBadge.IsVisible = false;
        _speedTimer?.Stop();

        // 鼠标移出播放框：3s 后隐藏控制层（暂停/拖动中不隐藏）—— 自动隐藏保留，
        // 2026-10-03 改的只是"鼠标移入不再弹出"，不是"不自动隐藏"。
        RestartControlsHideTimer();
    }

    private void UpdateSpeedBadge()
    {
        // 网速数据源（内置 BT）已移除：该位置改用于**倍速提示**（非 1.0 时常驻）。
        // 兜底：若已不在提速状态，「长按快进」气泡一律收掉（防止松手事件丢失时赖着）
        if (_badgeIsBoost && !_boosting) ClearBoostBadge();
        if (DateTime.UtcNow < _badgeUntilUtc) return;   // 临时提示（A-B 标记 / 长按快进）先占着徽章
        SpeedBadge.IsVisible = _playing && Math.Abs(Player.Speed - 1.0) > 0.01;
        if (SpeedBadge.IsVisible) SpeedLabel.Text = $"{Player.Speed:0.0#}× 播放";
    }

    /// <summary>
    /// 循环切换播放速率（0.5 → 0.75 → 1.0 → 1.25 → 1.5 → 2.0 → 3.0 → 0.5…）。
    ///
    /// <para>用「按钮点击循环」而不是弹菜单：遥控器上左右键即可调，无需进入二级面板
    /// （见设置页那套遥控优先原则）。速率显示在按钮上（倍速时同时浮一个徽章提示）。</para>
    /// </summary>
    private void CycleSpeed()
    {
        var presets = VideoPlayerView.SpeedPresets;
        var idx = Array.FindIndex(presets, p => Math.Abs(p - Player.Speed) < 0.01);
        var next = presets[(idx + 1) % presets.Length];   // idx = -1（非档位值）→ 回到首档

        Player.Speed = next;
        ControlBar.SpeedValue = next;

        // 非 1.0 时浮一下倍数提示，让用户确认已生效
        if (_playing && next != 1.0) ShowSpeedBadge(next);
        else HideSpeedBadge();
    }

    /// <summary>上次落地到播放器里的「默认倍速」，用来区分「用户在播放中改的」和「设置页改的默认值」。</summary>
    private double _appliedDefaultSpeed = double.NaN;

    /// <summary>
    /// 把设置页的默认值（画面比例 / 倍速 / 解码模式）落到当前播放器上。
    /// <para>倍速只在<b>默认值本身变了</b>时才覆盖 —— 否则用户在播放中手动调的倍速会被
    /// 一次「去设置页看一眼再回来」冲掉。</para>
    /// </summary>
    void ApplyPlaybackDefaults()
    {
        try
        {
            var aspect = Services.AspectPrefs.Load();
            if (Player.Aspect != aspect) Player.Aspect = aspect;

            var mode = Services.DecoderModePrefs.Load();
            if (Player.DecoderMode != mode) Player.DecoderMode = mode;

            var speed = Services.SpeedPrefs.Load();
            if (Math.Abs(_appliedDefaultSpeed - speed) > 0.001)
            {
                _appliedDefaultSpeed = speed;
                Player.Speed = speed;
                ControlBar.SpeedValue = speed;
            }
        }
        catch (Exception ex)
        {
            DiagLog.Write($"[prefs] 应用播放默认值失败: {ex.Message}");
        }
    }

    // ═══════════════════ 外挂字幕 ═══════════════════

    /// <summary>
    /// 字幕菜单（MVP 形态：用系统 action sheet 而不是自绘面板）。
    /// <para>偏移步进 ±0.5s 与 TVBox 字幕面板一致。选文件走 <see cref="FilePicker"/> 后**复制到缓存目录**
    /// 再交给播放器 —— Android 上 <c>FileResult.FullPath</c> 可能是 content:// 包装，播放器不认；
    /// 而且偏移重写需要在旁边写一份临时字幕。</para>
    /// </summary>
    private async Task ShowSubtitleSheetAsync()
    {
        var file = Player.SubtitlePath;
        var state = string.IsNullOrEmpty(file) ? "未加载字幕" : $"{System.IO.Path.GetFileName(file)}";
        var offset = Player.SubtitleOffsetSeconds;
        // 2026-10-19：改用自绘面板（分组 + 当前值 + 按钮化偏移），系统 action sheet 无法美化。
        var key = await PlaybackOptionsPage.ShowAsync(
            this, $"字幕 · {state} · 偏移 {offset:+0.##;-0.##;0}s", _locked);
        var choice = key switch
        {
            "pick-subtitle" => "选择字幕文件…",
            "sub-delay" => "字幕延后 0.5s",
            "sub-advance" => "字幕提前 0.5s",
            "sub-reset" => "偏移归零",
            "sub-off" => "关闭字幕",
            "audio-track" => "切换音轨…",
            "embedded-sub" => "切换内嵌字幕轨…",
            "aspect" => "画面比例…",
            "ab-loop" => "A-B 区间循环…",
            "orientation" => "屏幕方向…",
            "external-player" => "外部播放器打开…",
            "danmaku" => "弹幕…",
            "cast" => "投屏…",
            "lock" => _locked ? "解除锁定" : "锁定画面",
            _ => null,
        };
        if (choice is null) return;
        switch (choice)
        {
            case "选择字幕文件…":
                await PickSubtitleFileAsync();
                break;
            case "字幕延后 0.5s":
                Player.SubtitleOffsetSeconds = offset + 0.5;
                break;
            case "字幕提前 0.5s":
                Player.SubtitleOffsetSeconds = offset - 0.5;
                break;
            case "偏移归零":
                Player.SubtitleOffsetSeconds = 0;
                break;
            case "关闭字幕":
                Player.SubtitlePath = null;
                break;
            case "切换音轨…":
                await ShowTrackSheetAsync(VideoTrackKind.Audio);
                break;
            case "切换内嵌字幕轨…":
                await ShowTrackSheetAsync(VideoTrackKind.Subtitle);
                break;
            case "画面比例…":
                await ShowAspectSheetAsync();
                break;
            case "A-B 区间循环…":
                await ShowAbLoopSheetAsync();
                break;
            case "弹幕…":
                await ShowDanmakuSheetAsync();
                break;
            case "投屏…":
                await ShowCastSheetAsync();
                break;
            case "屏幕方向…":
                await ShowOrientationSheetAsync();
                break;
            case "外部播放器打开…":
                await ShowExternalPlayerSheetAsync();
                break;
            case "锁定画面":
                SetLocked(true);
                break;
            case "解除锁定":
                SetLocked(false);
                break;
        }
        ControlBar.SetSubtitleOn(!string.IsNullOrEmpty(Player.SubtitlePath));
        if (Player.SubtitleError is { Length: > 0 } err)
            await DisplayAlertAsync("字幕", err, "好");
    }

    private async Task PickSubtitleFileAsync()
    {
        try
        {
            var picked = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "选择字幕文件",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.WinUI] = new[] { ".srt", ".vtt", ".ass", ".ssa", ".ttml" },
                    [DevicePlatform.Android] = new[] { "*/*" },
                }),
            });
            if (picked is null) return;
            if (SubtitleSupport.InferMime(picked.FileName) is null)
            {
                await DisplayAlertAsync("字幕", "只支持 .srt / .vtt / .ass / .ssa / .ttml", "好");
                return;
            }
            var target = System.IO.Path.Combine(FileSystem.CacheDirectory, "catclaw-subtitle" + System.IO.Path.GetExtension(picked.FileName));
            await using (var src = await picked.OpenReadAsync())
            await using (var dst = File.Create(target))
                await src.CopyToAsync(dst);
            Player.SubtitlePath = target;
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("字幕", "挑选或复制字幕文件失败：" + ex.Message, "好");
        }
    }

    /// <summary>
    /// 轨道选择面板（音轨 / 内嵌字幕轨）。
    /// <para>用 action sheet 而不是自绘面板：TVBox 那边是自绘 dialog，但一次能列出的轨道通常 ≤ 5 条，
    /// 两级 sheet 已经够用。取不到轨道时**明确说明原因**，不要给一个空列表让用户以为功能坏了。</para>
    /// </summary>
    private async Task ShowTrackSheetAsync(VideoTrackKind kind)
    {
        var title = kind == VideoTrackKind.Audio ? "音轨" : "内嵌字幕轨";
        var tracks = Player.GetTracks(kind);
        if (tracks.Count == 0)
        {
            await DisplayAlertAsync(title, "这条源没有可读到的" + title + "（源未内嵌，或播放器尚未就绪）", "好");
            return;
        }

        var names = tracks.Select(t => (t.Active ? "✓ " : "") + t.Display).ToList();
        // 空 id 在两端语义不同：字幕是「整类关掉」，音轨是「交回系统自动选」—— 文案要跟着变
        var tail = kind == VideoTrackKind.Subtitle ? "全部关闭" : "自动选择";
        names.Add(tail);

        var choice = await DisplayActionSheetAsync(title, "取消", null, names.ToArray());
        if (string.IsNullOrEmpty(choice) || choice == "取消") return;
        var idx = names.IndexOf(choice);
        if (idx < 0) return;
        Player.SelectTrack(kind, idx == tracks.Count ? null : tracks[idx].Id);
    }

    /// <summary>
    /// 把当前播放写进 <see cref="Core.Services.RemoteControlHub.CurrentMedia"/>，
    /// 电脑端 <c>GET /rc/media</c> 就能看到（对位 TVBox RemoteServer 的 /media 取当前播放 JSON）。
    /// </summary>
    private void ReportNowPlaying()
    {
        try
        {
            var url = Player.Source?.ToString() ?? "";
            Core.Services.RemoteControlHub.CurrentMedia = System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, string>
                {
                    ["title"] = _item.Title,
                    ["site"] = Core.Models.SiteRegistry.Find(_item.SourceKey)?.Name ?? "",
                    ["sourceKey"] = _item.SourceKey,
                    ["url"] = url,
                    ["position"] = ((long)Player.Position.TotalSeconds) + "",
                });
        }
        catch { /* 透不出去不该影响播放 */ }
    }

    /// <summary>
    /// 应用静音（音量归零 / 恢复）。
    /// <para>记住静音前的音量：直接置 0 再置 1.0 会丢失用户原本的音量设置，
    /// 且从静音恢复时若原本就是 0 会「恢复后仍然没声音」。</para>
    /// </summary>
    private void ApplyMute(bool muted)
    {
        if (muted)
        {
            if (Player.Volume > 0) _volumeBeforeMute = Player.Volume;
            Player.Volume = 0;
        }
        else
        {
            Player.Volume = _volumeBeforeMute > 0 ? _volumeBeforeMute : 1.0;
        }
        ControlBar.IsMuted = muted;   // 回填，保证按钮文案与实际一致
    }

    /// <summary>静音前的音量（恢复用）。</summary>
    private double _volumeBeforeMute = 1.0;

    /// <summary>显示倍速徽章（如「1.5×」）。</summary>
    private void ShowSpeedBadge(double speed)
    {
        SpeedLabel.Text = $"{speed:0.0#}× 播放";
        SpeedBadge.IsVisible = true;
    }

    private void HideSpeedBadge() => SpeedBadge.IsVisible = false;

    // ═══════════════════ 临时徽章 / 长按快进 / A-B 循环 ═══════════════════

    private DateTime _badgeUntilUtc;
    /// <summary>当前徽章是否是「长按快进」那条 —— 它必须在松手瞬间消失，不能等有效期。</summary>
    private bool _badgeIsBoost;

    /// <summary>借用倍速徽章的位置闪一条提示。<see cref="UpdateSpeedBadge"/> 在有效期内不覆盖它。</summary>
    private void FlashBadge(string text, int ms = 1800, bool boostBadge = false)
    {
        _badgeUntilUtc = DateTime.UtcNow.AddMilliseconds(ms);
        _badgeIsBoost = boostBadge;
        SpeedLabel.Text = text;
        SpeedBadge.IsVisible = true;
    }

    /// <summary>立刻收掉「长按快进」气泡（松手时调用）。</summary>
    private void ClearBoostBadge()
    {
        if (!_badgeIsBoost) return;
        _badgeIsBoost = false;
        _badgeUntilUtc = DateTime.MinValue;
        SpeedBadge.IsVisible = false;
    }

    private IDispatcherTimer? _pressTimer;
    private bool _boosting;
    private double _speedBeforeBoost = 1.0;

    // ─────────── 长按提速 + 左右分区 + 按住横滑（2026-10-20 用户需求）───────────
    //   右半屏长按 = 3× 快进；左半屏长按 = 3× 快退（周期回退 Seek，不依赖负倍速）；
    //   按住时横向滑动 = 以按下点为基准的拖动定位：每 12px ≈ 1 秒，右滑快进、左滑快退。
    private bool _boostForward = true;
    private double _boostStartX;
    private TimeSpan _boostStartPos;
    private bool _boostDragging = false;
    private long _boostLastSeekMs;
    private IDispatcherTimer? _boostRewindTimer;

    /// <summary>按住画面 450ms 起算提速。没到时长就松手 → 停定时器，不影响"单击唤出控制层"。</summary>
    private void OnScreenPressed(object? sender, PointerEventArgs e)
    {
        _pressTimer ??= Dispatcher.CreateTimer();
        _pressTimer.Interval = TimeSpan.FromMilliseconds(450);
        _pressTimer.IsRepeating = false;
        _pressTimer.Tick -= OnPressHoldElapsed;
        _pressTimer.Tick += OnPressHoldElapsed;
        _pressTimer.Stop();
        _pressTimer.Start();

        // 记录按下点：① 决定左右分区（快进/快退）② 作为拖动定位的基准
        var p = e.GetPosition(ControlsOverlay);
        if (p is not null) _boostStartX = p.Value.X;
    }

    private void OnPressHoldElapsed(object? sender, EventArgs e)
    {
        // 进度条拖动中不提速：按住 slider 是「找位置」，不是"按住画面快进"
        if (!_playing || _boosting || _seeking || _locked) return;
        var width = ControlsOverlay?.Width ?? 0;
        var rightHalf = width <= 0 || _boostStartX >= width / 2;
        StartBoost(rightHalf);
    }

    /// <summary>开始长按提速：右半屏 3× 快进；左半屏 3× 快退（每 200ms 回退 0.6s ≈ 3×）。</summary>
    private void StartBoost(bool forward)
    {
        _boosting = true;
        _boostForward = forward;
        _boostDragging = false;
        _boostStartPos = Player.Position;
        _speedBeforeBoost = Player.Speed;

        if (forward)
        {
            Player.Speed = 3.0;
            FlashBadge("» 3× 快进（右滑加速 / 松手恢复）", 8_000, boostBadge: true);
        }
        else
        {
            Player.Speed = 1.0;
            _boostRewindTimer ??= Dispatcher.CreateTimer();
            _boostRewindTimer.Interval = TimeSpan.FromMilliseconds(200);
            _boostRewindTimer.Tick -= OnBoostRewindTick;
            _boostRewindTimer.Tick += OnBoostRewindTick;
            _boostRewindTimer.Start();
            FlashBadge("« 3× 快退（左滑加速 / 松手恢复）", 8_000, boostBadge: true);
        }
        WatchLog($"[手势] 长按{(forward ? "右" : "左")}半屏 → 3× {(forward ? "快进" : "快退")}");
    }

    private void OnBoostRewindTick(object? sender, EventArgs e)
    {
        try
        {
            var t = Player.Position - TimeSpan.FromSeconds(0.6);
            Player.Seek(t < TimeSpan.Zero ? TimeSpan.Zero : t);
        }
        catch { }
    }

    /// <summary>按住时横向滑动：以按下点为基准拖动定位（12px ≈ 1s），右滑快进、左滑快退。</summary>
    private void OnScreenMoved(object? sender, PointerEventArgs e)
    {
        if (!_boosting) return;
        try
        {
            var p = e.GetPosition(ControlsOverlay);
            if (p is null) return;

            var dx = p.Value.X - _boostStartX;
            if (!_boostDragging && Math.Abs(dx) < 24) return;   // 小于 24px 仍算"长按提速"，防手抖

            _boostDragging = true;
            var now = Environment.TickCount64;
            if (now - _boostLastSeekMs < 80) return;            // Seek 限频（≈12 次/秒）
            _boostLastSeekMs = now;

            var deltaSec = dx / 12.0;
            var target = _boostStartPos + TimeSpan.FromSeconds(deltaSec);
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;
            if (Player.Duration > TimeSpan.Zero && target > Player.Duration) target = Player.Duration;

            if (Math.Abs(Player.Speed - 1.0) > 0.01) Player.Speed = 1.0;   // 拖动定位时不加速
            Player.Seek(target);
            FlashBadge($"{(deltaSec >= 0 ? "» 快进" : "« 快退")} {deltaSec:+0.0;-0.0}s", 8_000, boostBadge: true);
        }
        catch { }
    }

    private void OnScreenReleased(object? sender, PointerEventArgs e)
    {
        _pressTimer?.Stop();
        // 松手**立刻**收气泡（2026-10-20 用户反馈"松手后不消失"）
        ClearBoostBadge();
        _boostRewindTimer?.Stop();
        if (!_boosting) return;
        _boosting = false;
        _boostDragging = false;
        Player.Speed = _speedBeforeBoost;
        UpdateSpeedBadge();
        WatchLog($"[手势] 松手：回到 {_speedBeforeBoost:0.##}×（当前 {FormatTime(Player.Position)}）");
    }

    private TimeSpan? _loopA;
    private TimeSpan? _loopB;
    private bool _loopSeeking;

    /// <summary>位置越过 B 点就回跳 A 点。Seek 有延迟，用 <c>_loopSeeking</c> 挡住同一圈的重复触发。</summary>
    private void EnforceAbLoop()
    {
        if (_loopA is not { } a || _loopB is not { } b || b <= a || _loopSeeking) return;
        if (Player.Position < b) return;
        _loopSeeking = true;
        try { Player.Seek(a); } catch { }
        FlashBadge("A-B 循环 · " + FormatTime(a) + " → " + FormatTime(b), 2000);
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(700), () => { _loopSeeking = false; return false; });
    }

    /// <summary>
    /// 用外部播放器打开当前这条流（对位 TVBox 的 PLAY_TYPE 10–14）。
    /// <para>请求头是这里的重点：MX/Kodi 能把头拼在 URI 上、Reex 收 JSON extra，
    /// <c>VLC 收不了头</c> —— 所以推给 VLC 时明确说明「403 不是唤起失败」。</para>
    /// </summary>
    // ═══════════════ 弹幕（对位 TVBox player/danmu 的装载面）═══════════════

    private static readonly HttpClient DanmuHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private string? _danmuUrl;

    /// <summary>
    /// 载入本集弹幕。<b>只在开关已开时发这个请求</b>：Guard 系网盘源的 <c>danmaku</c> 字段指向本地
    /// <c>do=danmu</c> 宿主钩子，GET 它会回调 jar 弹「云盘配置」对话框（见 SpiderVodProvider），
    /// 默认关 = 不会因为渲染弹幕而二次弹窗。
    /// </summary>
    private async Task LoadDanmakuAsync(string? url)
    {
        _danmuUrl = url;
        Danmaku.SetCues([]);
        // ★ 入口日志（2026-10-19）：之前这里静默返回，导致"弹幕为什么没出来"完全无法判断。
        var srcCfg = Services.DanmakuSourcePrefs.Url;
        WatchLog($"[弹幕] 入口 siteUrl={(string.IsNullOrEmpty(url) ? "无" : url)} IsOn={Danmaku.IsOn} 配置源={(srcCfg.Length == 0 ? "关" : srcCfg)}");
        if (!Danmaku.IsOn) return;

        var cues = new List<CatClawVideo.Core.Services.DanmuCue>();
        if (!string.IsNullOrWhiteSpace(url))
        {
            try { cues = await CatClawVideo.Core.Services.DanmuParser.LoadAsync(url, DanmuHttp); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[弹幕] 站点弹幕载入失败: {ex.Message}"); }
        }

        // ★ P3（2026-10-19）：站点没给弹幕 / 取失败时，走用户配置的"弹弹play 兼容"源。
        //   默认关（地址为空）；env CATCLAW_DANDANPLAY_URL 可覆盖，便于自动化验证。
        if (cues.Count == 0)
        {
            var baseUrl = Services.DanmakuSourcePrefs.Url;
            if (baseUrl.Length > 0)
            {
                var fileName = _currentSourceIndex >= 0 && _currentSourceIndex < _sources.Count
                    && _currentEpisodeIndex >= 0 && _currentEpisodeIndex < _sources[_currentSourceIndex].Episodes.Count
                    ? _sources[_currentSourceIndex].Episodes[_currentEpisodeIndex].Name ?? ""
                    : (_item?.Title ?? "");
                cues = await CatClawVideo.Core.Services.DandanplayDanmaku.LoadAsync(
                    baseUrl, Services.DanmakuSourcePrefs.AppId, Services.DanmakuSourcePrefs.Secret,
                    fileName, 0, DanmuHttp);
                WatchLog($"[弹幕] 弹弹play 源({baseUrl}) fileName=「{fileName}」→ {cues.Count} 条");
            }
        }

        if (cues.Count == 0) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Danmaku.SetCues(cues);
            Danmaku.SyncPosition(Player.Position.TotalSeconds);
        });
    }

    private async Task ShowDanmakuSheetAsync()
    {
        var on = Danmaku.IsOn;
        var choice = await DisplayActionSheetAsync(
            $"弹幕 · {(on ? "开" : "关")} · 密度 {Danmaku.Density:P0} · 字号 {Danmaku.FontScale:0.#}x",
            "取消", null,
            on ? "关闭弹幕" : "开启弹幕", "重新载入本集弹幕",
            "密度 25%", "密度 50%", "密度 75%", "密度 100%", "字号 0.8x", "字号 1.2x");
        switch (choice)
        {
            case "关闭弹幕":
            case "开启弹幕":
                Danmaku.IsOn = !on;
                await LoadDanmakuAsync(_danmuUrl);
                break;
            case "重新载入本集弹幕":
                await LoadDanmakuAsync(_danmuUrl);
                break;
            case "密度 25%": Danmaku.Density = 0.25; break;
            case "密度 50%": Danmaku.Density = 0.5; break;
            case "密度 75%": Danmaku.Density = 0.75; break;
            case "密度 100%": Danmaku.Density = 1.0; break;
            case "字号 0.8x": Danmaku.FontScale = 0.8; break;
            case "字号 1.2x": Danmaku.FontScale = 1.2; break;
        }
        Preferences.Default.Set("catclaw.danmu_density", Danmaku.Density);
        Preferences.Default.Set("catclaw.danmu_fontscale", Danmaku.FontScale);
    }

    // ═══════════════ DLNA 投屏（对位 osc/dlna/DLNACastManager.cast）═══════════════

    private static readonly HttpClient CastHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// 发现 → 列设备 → 投。地址一律先过 <see cref="CatClawVideo.Core.Services.Dlna.BuildCastUrl"/>
    /// 挂到本机内置代理，这样防盗链源在接收端也拉得动（TVBox 用转发服务实现同一件事）。
    /// </summary>
    private async Task ShowCastSheetAsync()
    {
        var raw = Player.Source?.ToString() ?? "";
        if (raw.Length == 0)
        {
            await DisplayAlertAsync("投屏", "还没有可投的地址，先起播再试。", "好");
            return;
        }

#if ANDROID
        // 不加组播锁 = 一条 SSDP 应答都收不到，而且不报错，只是「搜不到设备」
        Platforms.Android.WifiMulticast.Acquire();
#endif
        var devices = new List<CatClawVideo.Core.Services.DlnaDevice>();
        foreach (var loc in await CatClawVideo.Core.Services.Dlna.SearchLansAsync())
        {
            var d = await CatClawVideo.Core.Services.Dlna.FetchDeviceAsync(loc, CastHttp);
            if (d is not null && !devices.Any(x => x.Udn == d.Udn)) devices.Add(d);
        }
#if ANDROID
        Platforms.Android.WifiMulticast.Release();
#endif
        if (devices.Count == 0)
        {
            await DisplayAlertAsync("投屏", "没找到 DLNA 接收端。\n确认电视与本设备在同一局域网、且已开启 DLNA / 多屏互动。", "好");
            return;
        }

        var names = devices.Select(d => d.Name).ToArray();
        var choice = await DisplayActionSheetAsync("投屏到", "取消", null, names);
        int idx = Array.IndexOf(names, choice);
        if (idx < 0) return;

        var baseHint = CatClawVideo.Core.Services.Dlna.LocalLanIp() is { } ip &&
                       CatClawVideo.Core.Services.SpiderProxyServer.ActivePort > 0
            ? $"http://{ip}:{CatClawVideo.Core.Services.SpiderProxyServer.ActivePort}" : "";
        var target = new CatClawVideo.Core.Services.DlnaCastTarget(
            baseHint.Length > 0 ? CatClawVideo.Core.Services.Dlna.BuildCastUrl(raw, Player.Headers, baseHint) : raw,
            Title, Player.Headers, (long)Player.Position.TotalMilliseconds);
        var (ok, err) = await CatClawVideo.Core.Services.Dlna.CastAsync(devices[idx], target, CastHttp);
        await DisplayAlertAsync(ok ? "已投屏" : "投屏失败", ok ? devices[idx].Name : err, "好");
    }

    private async Task ShowExternalPlayerSheetAsync()
    {
        if (!Services.ExternalPlayerService.Supported)
        {
            await DisplayAlertAsync("外部播放器",
                "桌面端做不到：系统只肯收一个 URI，传不出 Referer/UA，防盗链源交出去必然 403。", "好");
            return;
        }
        var url = Player.Source?.ToString();
        if (string.IsNullOrEmpty(url))
        {
            await DisplayAlertAsync("外部播放器", "现在没有在播的地址。", "好");
            return;
        }
        var players = Services.ExternalPlayerService.Detect();
        if (players.Count == 0)
        {
            await DisplayAlertAsync("外部播放器",
                "没检测到 MX Player / Reex / Kodi / VLC 中任何一个。" + System.Environment.NewLine
                + "（装了却没认出来，通常是系统没授权查询已装应用）", "好");
            return;
        }
        var names = players.Select(p => p.Display).ToArray();
        var choice = await DisplayActionSheetAsync("用哪个播放器打开", "取消", null, names);
        var idx = Array.IndexOf(names, choice);
        if (idx < 0) return;

        var ok = Services.ExternalPlayerService.Launch(players[idx].Id, url, _item.Title,
            Player.SubtitlePath, Player.Headers, (long)Player.Position.TotalMilliseconds);
        if (!ok)
        {
            await DisplayAlertAsync("外部播放器", "唤起失败（诊断日志里有「外播」那一行）。", "好");
            return;
        }
        if (players[idx].Id == "vlc" && Player.Headers is { Count: > 0 })
            await DisplayAlertAsync("外部播放器",
                "已交给 VLC，但它没有接收请求头的入口 —— 防盗链源报 403 不是唤起失败，换 MX/Kodi 才有头。", "好");
    }

    private Border? _unlockChip;
    private bool _locked;

    /// <summary>
    /// 播放器锁（对位 <c>play_lock</c>）：锁上后控件层不再出现，方向键与长按快进全部吃掉，
    /// 只留一枚解锁角标。收口在 <see cref="SetControlsVisible"/>，所以不用去改每条显隐路径。
    /// </summary>
    private void SetLocked(bool on)
    {
        _locked = on;
        if (on)
        {
            _controlsHideTimer?.Stop();
            FlashBadge("已锁定：点右下角解锁", 2400);
        }
        else ShowControls();
        SetControlsVisible(!on);
    }

    /// <summary>屏幕方向（对位 <c>landscape_portrait</c>）。桌面端没有设备方向可锁，直接说明。</summary>
    private async Task ShowOrientationSheetAsync()
    {
#if ANDROID
        if (Application.Current is not App app) return;
        var names = new[]
        {
            (app.ManualLandscape ? "✓ " : "") + "锁定横屏",
            (!app.ManualLandscape ? "✓ " : "") + "跟随系统旋转",
        };
        var choice = await DisplayActionSheetAsync("屏幕方向", "取消", null, names);
        var idx = Array.IndexOf(names, choice);
        if (idx < 0) return;
        if (idx == 0) app.ForceLandscape();
        else app.ReleaseLandscape();
#else
        await DisplayAlertAsync("屏幕方向", "桌面端请直接用全屏（控制条「全屏」按钮）；设备方向锁定只在手机上有效。", "好");
#endif
    }

    /// <summary>画面比例（对位 PLAY_SCALE 面板）。持久化到与设置页同一个键，别造第二份状态。</summary>
    private async Task ShowAspectSheetAsync()
    {
        var table = new (VideoAspect Aspect, string Name)[]
        {
            (VideoAspect.Original, "原始比例（1:1 像素）"),
            (VideoAspect.AspectFit, "等比适配（保留黑边）"),
            (VideoAspect.AspectFill, "等比填满（裁掉边缘）"),
            (VideoAspect.Fill, "拉伸填满（会变形）"),
        };
        var names = table.Select(t => (t.Aspect == Player.Aspect ? "✓ " : "") + t.Name).ToArray();
        var choice = await DisplayActionSheetAsync("画面比例", "取消", null, names);
        var idx = Array.IndexOf(names, choice);
        if (idx < 0) return;
        Player.Aspect = table[idx].Aspect;
        Services.AspectPrefs.Save(table[idx].Aspect);
        FlashBadge(table[idx].Name);
    }

    /// <summary>A-B 区间循环的设置面板（标记 / 改点 / 停止 / 清除）。</summary>
    private async Task ShowAbLoopSheetAsync()
    {
        var pos = Player.Position;
        var labels = new List<string>
        {
            (_loopA is null ? "标记 A 点 · " : "把 A 点改到 · ") + FormatTime(pos),
            (_loopB is null ? "标记 B 点 · " : "把 B 点改到 · ") + FormatTime(pos),
        };
        if (_loopA is not null && _loopB is not null) labels.Add("停止循环（保留标记）");
        if (_loopA is not null || _loopB is not null) labels.Add("清除 A/B 标记");

        var head = _loopA is { } pa && _loopB is { } pb
            ? $"A-B 循环 · {FormatTime(pa)} → {FormatTime(pb)}"
            : "A-B 区间循环";
        var choice = await DisplayActionSheetAsync(head, "取消", null, labels.ToArray());
        if (string.IsNullOrEmpty(choice) || choice == "取消") return;

        if (choice.StartsWith("标记 A") || choice.StartsWith("把 A")) _loopA = pos;
        else if (choice.StartsWith("标记 B") || choice.StartsWith("把 B")) _loopB = pos;
        else if (choice == "停止循环（保留标记）") _loopB = null;
        else { _loopA = null; _loopB = null; }

        // B 必须晚于 A，否则循环条件永远成立、每帧都在 Seek
        if (_loopA is { } aa && _loopB is { } bb && bb <= aa)
        {
            _loopB = null;
            FlashBadge("B 点必须晚于 A 点", 2400);
        }
    }

    private static string FormatSpeed(long bps) =>
        bps >= 1048576 ? $"{bps / 1048576.0:F1} MB/s"
        : bps >= 1024 ? $"{bps / 1024.0:F0} KB/s"
        : $"{bps} B/s";

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("title", out var t) && t is string title) _item.Title = title;
        // ⚠️ 路由只带 Key/Type/Api 三个字段，而 spider 站点能否被路由**取决于
        // VodSiteInfo.SpiderKind + Jar**（SpiderVodProvider.CanHandle）。用路由参数重拼
        // 站点对象会让所有 type=3 爬虫站恒判定为「无可用适配器」，详情页必然报
        // 「线路加载失败」——所以优先从站点仓库取回订阅解析出的**完整**站点对象。
        // 取不到（订阅被删/历史残留）才退回路由参数拼装。
        if (query.TryGetValue("sourceKey", out var sk) && sk is string sourceKey && sourceKey.Length > 0)
        {
            var fromRegistry = SiteRegistry.Find(sourceKey);
            if (fromRegistry is not null)
                _site = fromRegistry;
            else
            {
                _site.Key = sourceKey;
                if (query.TryGetValue("type", out var tp0) && tp0 is string ts0 && int.TryParse(ts0, out var t0))
                    _site.Type = t0;
                if (query.TryGetValue("api", out var api0) && api0 is string a0) _site.Api = a0;
            }
            _item.SourceKey = sourceKey;
        }
        if (query.TryGetValue("itemId", out var idObj) && idObj is string itemId) _item.Id = itemId;
        if (query.TryGetValue("cover", out var cv) && cv is string cover && cover.Length > 0) _item.Cover = cover;
        if (query.TryGetValue("year", out var y) && y is string year && year.Length > 0) _item.Year = year;
        if (query.TryGetValue("remarks", out var r) && r is string remarks && remarks.Length > 0) _item.Remarks = remarks;
        if (query.TryGetValue("desc", out var d) && d is string desc && desc.Length > 0) _item.Description = desc;

        // 播放历史跳转携带的续看定位（选集名 + 上次位置）
        if (query.TryGetValue("resumeEp", out var re) && re is string resumeEp && resumeEp.Length > 0)
            _resumeEpisodeName = resumeEp;
        if (query.TryGetValue("pos", out var posObj) && posObj is string posStr &&
            double.TryParse(posStr, System.Globalization.CultureInfo.InvariantCulture, out var pos) && pos > 0)
            _resumePosition = pos;
        // 上次线路（续看优先恢复该线路；找不到则回退第一条）
        if (query.TryGetValue("route", out var rt) && rt is string routeName && routeName.Length > 0)
            _resumeRouteName = routeName;

        WatchLog($"[args] title={_item.Title} sourceKey={_item.SourceKey} itemId={_item.Id} " +
                 $"route={_resumeRouteName ?? "<null>"} ep={_resumeEpisodeName ?? "<null>"} pos={_resumePosition:F0}");

        TitleLabel.Text = _item.Title;
        TopBarTitle.Text = _item.Title;
        ControlBar.Title = _item.Title;

        // ★ 跨源并行预取：聚合网盘源的选集解析很慢（实测玩偶 71~90s，jar 内部串行探测多网盘），
        //   当前源在解析的同时让其它候选源也在后台解析（结果落 detail 缓存）——当前源超时/
        //   用户换源时，其它源已就绪，秒开。全程静默，不影响当前源路径；同一部片只预取一轮。
        StartCrossSourcePrefetch(_item.Title);

        // 徽章：清晰度 / 年份 / 分类（无则隐藏）
        SetBadge(RemarksBadge, RemarksBadgeLabel, _item.Remarks);
        SetBadge(YearBadge, YearBadgeLabel, _item.Year);
        SetBadge(CategoryBadge, CategoryBadgeLabel, _item.Category);
        _argsReady.TrySetResult();

        MetaLabel.Text = $"来源：{_site.Name}{(_site.Name.Length > 0 ? " · " : "")}{_site.Key}";
        _descFull = _item.Description is { Length: > 0 } raw ? CleanDesc(raw) : "";
        _descExpanded = false;
        DescToggle.IsVisible = false;
        DescLabel.MaxLines = 2;
        DescLabel.Text = _descFull.Length > 0 ? _descFull : "暂无简介";

        // 回显收藏状态（收藏表查重）
        _ = LoadFavoriteStateAsync();
    }

    private static void SetBadge(Border badge, Label label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) { badge.IsVisible = false; return; }
        label.Text = text;
        badge.IsVisible = true;
    }

    /// <summary>
    /// 播放器高度自适应：全屏 = 撑满整页（此时顶栏隐藏、ContentStack padding 为 0）；
    /// 常规 = 按播放器实际宽度取 16:9（clamp 200~560）。
    ///
    /// ⚠️ 必须能被显式调用：进入/退出全屏本身**不改变页面尺寸**（Android 基准方向即横屏，
    /// 全屏不再切方向），所以 OnSizeAllocated 不会触发 —— 只靠它会导致全屏后播放器仍是
    /// 16:9 高度、屏幕底部留出大片背景色（全屏没铺满）。
    /// </summary>
    /// <summary>上次已应用的播放器高度（避免同值重复赋值触发无谓的布局往返）。</summary>
    private double _appliedPlayerHeight = -1;

    /// <summary>上次已钉死的内容宽度（-1 = 尚未设置）。</summary>
    private double _appliedContentWidth = -1;

    /// <summary>播放器下方信息区占用的垂直空间估算（顶栏 + 信息区 + 各段间距）。</summary>
    private const double ReservedVerticalSpace = 300;

    /// <summary>
    /// 把页面内容的宽度**钉死**到视口宽度（ContentStack = ScrollView 的内容）。
    ///
    /// <para><b>为什么必须显式钉</b>：全屏时 <c>ContentScroll.Orientation = Neither</c>（禁用滚动），
    /// 内容按**无界宽度**测量，而视频平台视图（WinUI <c>MediaPlayerElement</c>）会把自己上一次的
    /// 实际宽度当作期望宽度报回来。于是窗口从宽屏搬到窄屏（例如 2560 超宽屏 → 1920 屏）后，
    /// 内容会一直沿用旧宽度：整个播放区（视频 + 控件条）都比窗口宽，右侧整块被窗口裁掉 ——
    /// 表现为「21:9 视频被裁掉右边」且「控件条的按钮 / 时长 / 全屏键全部消失」，
    /// 而进度条却一直拖到画面右缘（2026-10-03 实测：面板右缘越过 1920 无收边）。
    /// 钉死宽度后，无论测量约束多宽，内容都不会超过视口。</para>
    /// </summary>
    private void PinContentWidth()
    {
        var w = Width;
        if (w <= 100) return;                        // 尺寸还没量准：保持原值
        if (Math.Abs(w - _appliedContentWidth) < 0.5) return;
        _appliedContentWidth = w;

        // 内容根：修复整页（顶栏、播放区、信息区、控件条）一起出屏
        ContentStack.WidthRequest = w;

        // 全屏是单列布局，播放区就是整页宽 —— 再显式钉一次，保证视频/控件条一定在窗口内；
        // 退出全屏交还给「星列 + 选集栏」的列定义（-1 = 不限制）。
        if (_isFullscreen) PlayerHost.WidthRequest = w;
        else if (PlayerHost.WidthRequest != -1) PlayerHost.WidthRequest = -1;

        Services.BtFileLog.Write(
            $"[player-layout] 内容宽度钉死 {w:F0}（视口 {ContentScroll.Width:F0}，全屏 {_isFullscreen}）");
    }

    private void ApplyPlayerHeight()
    {
        // ⚠ 必须在高度守卫**之前**执行：宽度与高度是两条独立的失效路径
        //   （高度没变不代表宽度没变），守卫提前 return 会把宽度修复一起漏掉。
        PinContentWidth();

        double target;
        if (_isFullscreen)
        {
            // ⚠ 必须扣掉播放器在页面里的上边距（WinUI 下 MainArea 有 14 的顶距、ContentStack
            //   padding 全屏时为 0）：全屏时内容高度 = 整页高度，而播放器并不从 y=0 起算 ——
            //   直接把整页高度给它，会让播放区底部约 14px 落到窗口外，控件条的 20px 下边距
            //   被压成贴边、看着就是「底部控件被裁」（2026-10-03 实测：面板下缘 y≈1073、
            //   窗口内容下缘 ≈1077）。
            var topOffset = ContentStack.Padding.Top + MainArea.Margin.Top;
            target = Math.Max(200, Height - topOffset);
        }
        else
        {
            // 页面宽 - 左右 padding(48) - 选集栏(300) - 列间距(16)
            var playerWidth = Width - 48 - 300 - 16;
            if (playerWidth <= 100) return;                     // 尺寸还没就绪：保持原值

            // ⚠ 这里**不能**用固定上限（原为 clamp(…, 200, 560)，2026-09-19 用户实测
            //   「窗口最大化后比例很怪」）：1920 宽时播放器可用宽约 1556，16:9 理想高度
            //   应为 ~875，被压到 560 后 AspectFit 只能按高度适配 —— 视频缩成中间窄条、
            //   左右各留一大片黑边，看着就是「比例不对」。
            //
            //   正确做法：优先保证 16:9（无黑边），只在「窗口太矮、放不下」时才收缩；
            //   放不下时页面本来就可滚动，不必为了塞进视口而牺牲画面比例。
            var ideal = playerWidth * 9.0 / 16.0;
            var available = Height - ReservedVerticalSpace;
            target = available > 240
                ? Math.Clamp(ideal, 200, available)     // 视口够：取 16:9，但不超出可视高度
                : ideal;                                // 视口还没量准 / 窗口很矮：直接 16:9（靠滚动查看）
        }

        // ⚠ 同值不重复赋值：HeightRequest 变化会反过来触发 OnSizeAllocated → 再次进入本方法，
        //   不加这道守卫就可能形成「布局 → 改高度 → 再布局」的抖动循环。这类窗口/画面帧的
        //   持续抖动会被 GPU 覆盖层（NVIDIA 等）当作全屏状态变化，导致其提示浮窗反复闪烁
        //   （2026-09-19 用户实测）。
        if (Math.Abs(target - _appliedPlayerHeight) < 0.5) return;
        _appliedPlayerHeight = target;
        PlayerHost.HeightRequest = target;
        Services.BtFileLog.Write(
            $"[player-layout] H={Height:F0} W={Width:F0} fullscreen={_isFullscreen} -> PlayerHost={target:F0}" +
            $"，内容宽={ContentStack.Width:F0}，播放区宽={PlayerHost.Width:F0}");

        // 播放器高度变了 → 选集栏必须跟着等高，否则窗口放大后选集框还是旧高度、明显不齐。
        // 延后一拍：此刻新高度尚未完成布局，Border 的 Height 还是旧值。
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(50), () => { SyncSidebarHeight(); return false; });
    }

    /// <summary>布局完成/窗口缩放时重算播放器高度</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        ApplyPlayerHeight();
    }

    /// <summary>简介清洗：HTML 实体解码 + <c>&amp;nbsp;</c> 空段/连续空白折叠为单空格</summary>
    private static string CleanDesc(string text)
    {
        var decoded = System.Net.WebUtility.HtmlDecode(text);
        var cleaned = System.Text.RegularExpressions.Regex.Replace(decoded, @"[\s\u00a0\u3000]+", " ").Trim();
        return cleaned;
    }

    private bool _nativeSizeHooked;

#if WINDOWS
    private void OnNativeWindowSizeChanged(object? sender, Microsoft.UI.Xaml.WindowSizeChangedEventArgs e)
    {
        // 窗口被外部改变（跨屏钳制/用户拉伸）：MAUI 的 OnSizeAllocated 偶发不跟（实测控制条
        // 被裁在窗口外一半），这里强制立即重算播放器高度。
        Dispatcher.Dispatch(ApplyPlayerHeight);
    }
#endif

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if WINDOWS
        if (!_nativeSizeHooked && App.CurrentNativeWindow is Microsoft.UI.Xaml.Window win)
        {
            _nativeSizeHooked = true;
            win.SizeChanged += OnNativeWindowSizeChanged;
        }
#endif

        // 接管方向键（本页是整窗推送页，键盘栈顶只它一个消费者）
        RemoteKeyRouter.Push(this);

        ApplyPlaybackDefaults();

#if WINDOWS
        HookEscKey(attach: true);
        // 顶栏拖拽区（SetTitleBar 指定元素；延迟到 Handler 就绪后再挂）
        AttachTitleBarDragArea();
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(250), () => { AttachTitleBarDragArea(); return false; });
#endif
        // ★ 看门狗必须在这里启动（2026-10-19 定位）：原来挂在 Player.PositionChanged 里启动，
        //   而故障场景恰恰是"位置一直不动"⇒ 事件永不来 ⇒ 看门狗从未启动 ⇒ 自动换线形同虚设。
        StartStallWatchdog();

        if (!_loaded)
        {
            _loaded = true;
            _ = LoadSourcesAsync();
        }
        else if (_playing)
        {
            Player.Play();
        }
    }

    // ═══════════ 卡死自动换线（2026-10-19 用户反馈"播二十秒必卡"的根治项）═══════════
    private IDispatcherTimer? _stallTimer;
    private int _stallDeadTicks;
    private int _stallSwitchCount;
    private TimeSpan _stallLastPos;
    private TimeSpan _stallLastBuf;
    private readonly HashSet<int> _deadSources = [];   // 本次进入播放页后已确认"取不到可播地址/播放失败"的线路

    /// <summary>挑下一条**没被判死**的线路；全死了返回 -1（调用方据此收手并提示，别再来回跳）。</summary>
    private int NextAliveSource()
    {
        _deadSources.Add(_currentSourceIndex);
        for (var step = 1; step <= _sources.Count; step++)
        {
            var i = (_currentSourceIndex + step) % _sources.Count;
            if (!_deadSources.Contains(i)) return i;
        }
        return -1;
    }

    private void StartStallWatchdog()
    {
        if (_stallTimer is not null) return;
        _stallDeadTicks = 0;
        _stallSwitchCount = 0;
        _stallLastPos = Player.Position;
        _stallLastBuf = Player.BufferedPosition;
        _stallTimer = Dispatcher.CreateTimer();
        _stallTimer.Interval = TimeSpan.FromSeconds(1);
        _stallTimer.Tick += OnStallTick;
        _stallTimer.Start();
    }

    private void StopStallWatchdog()
    {
        if (_stallTimer is null) return;
        _stallTimer.Stop();
        _stallTimer.Tick -= OnStallTick;
        _stallTimer = null;
    }

    /// <summary>每秒一次：只有「在等数据 **且** demuxer 缓存里几乎是 0」才累计，连续 20 秒才换线。
    /// <para>为什么不按"位置不动"判断：正常缓冲会停在上一帧、缓存里仍有数据 —— 那样换线会误伤；
    /// 而真死的流是 <c>paused-for-cache=yes</c> + <c>demuxer-cache-duration≈0</c>，这才是该换的。
    /// 换线最多 2 次，之后提示用户手动换（避免在几条坏线之间来回跳）。</para></summary>
    private async void OnStallTick(object? sender, EventArgs e)
    {
        try
        {
            // ⚠ 2026-10-20 修正：原来这里 "if (_sources.Count < 2) return;" —— 而实测有些站点
            //   detailContent 只合成出**一条**线路（如「玩偶|4K」的骤雨2026），此时看门狗直接摆烂，
            //   既不换线也不跨站换源，用户看到的就是"永远卡在 0:00"。现在只有一条也照常判定：
            //   卡住 → 没有别的线可换 → 直接跨站换源。
            if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;

            // 判据**不依赖任何内核**（2026-10-19 实测：死线常表现为"黑屏 + 无失败事件 + mpv 已回落"）：
            //   播放位置 OR 缓冲前沿，只要有一个在推进 ⇒ 数据还在来，不换（慢线会继续缓冲，不算死）；
            //   两者都 25 秒没动 ⇒ 这条线真的没料了。
            // ★ 2026-11-04：暂停/停止时位置和缓冲当然都不动 —— 以前照样累计 25 秒后换线，
            //   用户暂停去干别的事，回来发现线路已经被切了。状态不对就重置计数。
            //   ⚠ Failed **不**跳过：那正是"这条线根本没起来"，25 秒后该换（第一版连 Failed 也跳过，
            //    结果黑屏卡死的线路再也不换线 —— 2026-11-04 实测「无间兄弟情」卡在 00:00 不动）。
            var st = Player.CurrentState;
            if (st is VideoPlayerState.Paused or VideoPlayerState.Stopped)
            {
                _stallLastPos = Player.Position;
                _stallLastBuf = Player.BufferedPosition;
                _stallDeadTicks = 0;
                return;
            }

            var pos = Player.Position;
            var buf = Player.BufferedPosition;
            if ((pos - _stallLastPos).TotalSeconds > 0.4 || (buf - _stallLastBuf).TotalSeconds > 0.4)
            {
                _stallLastPos = pos;
                _stallLastBuf = buf;
                _stallDeadTicks = 0;
                return;
            }

            // 起播阶段 25s 判死；已经播起来（>15s）的卡顿给 60s 宽限 —— 网络抖一下不该换线
            var stallLimit = pos.TotalSeconds > 15 ? 60 : 25;
            if (++_stallDeadTicks < stallLimit) return;
            _stallDeadTicks = 0;

            // ★ 反复卡住（已经换过 2 条线路、同样卡）⇒ 问题在"这个站点的镜像"，直接跨站换源。
            //   实测「骤雨2026」6 条线路全卡，挨个试要 6×26s≈2.6 分钟；而换站点立刻能播。
            if (_stallSwitchCount >= 2)
            {
                if (await MaybeAutoSwitchSourceAsync(force: true)) return;
                _ = ShowTipAsync($"本站 {_sources.Count} 条线路都卡，其他站点也没找到同名可播内容。");
                return;
            }

            // 只有一条线路时，没必要"换线"这一步，直接跨站换源。
            if (_sources.Count < 2)
            {
                if (await MaybeAutoSwitchSourceAsync(force: true)) return;
                _ = ShowTipAsync("这条线路一直取不到数据，其他站点也没找到同名可播内容。");
                return;
            }

            var next = NextAliveSource();
            if (next < 0)
            {
                if (await MaybeAutoSwitchSourceAsync(force: true)) return;
                _ = ShowTipAsync($"这部片 {_sources.Count} 条线路都取不到数据。建议换个站点或用「换源」。");
                return;   // 全死了就一直保持这个提示，不再来回跳
            }
            _stallSwitchCount++;
            WatchLog($"[换线] 位置与缓冲 25s 都没动（pos={pos.TotalSeconds:F0}s buf={buf.TotalSeconds:F0}s）→ 自动切到「{_sources[next].Name}」");
            await SelectSourceAsync(next);
            _stallLastPos = TimeSpan.Zero;   // 新线路从零开始计时
            _stallLastBuf = TimeSpan.Zero;
            _stallDeadTicks = 0;
        }
        catch (Exception ex) { WatchLog("[换线] 异常: " + ex.Message); }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        StopStallWatchdog();
        RemoteKeyRouter.Pop(this);

#if WINDOWS
        HookEscKey(attach: false);
        // 离开本页：解绑拖拽元素即可。
        //
        // ⚠ 不要再在这里延迟重算标题栏拖拽区（2026-10-03 移除）：导航过程中调用
        //   AppWindow.TitleBar.SetDragRectangles 会在 WinUI 输入组件里抛**原生** stowed
        //   exception（0xc000027b / E_ABORT，崩溃模块 CoreMessagingXP.dll），进程直接消失，
        //   且 try/catch 与全局异常钩子都抓不到（日志里没有任何托管异常）。
        //   实测：退出播放页 ≈19:52:18.7 + 350ms → 19:52:19 崩溃，时间严丝合缝。
        //   返回主页后 MainPage 自己会 SyncTitleBarDrag（SizeChanged + 自己的 timer），
        //   由目标页面负责即可，本页不需要抢跑。
        Services.WindowDragHelper.Detach();
        DiagLog.Write("[drag] 离开播放页：解绑拖拽区（不再延迟重算，交给目标页面）");
#endif
        // 切后台 + 开了「后台继续播放」→ 什么都不敢动，让声音继续（对位 TVBox MusicPlaybackService）。
        // 导航离开（回主页/返回）仍然照旧停：那时 IsInBackground 是 false。
        var keepPlaying = Services.BgPlayPrefs.ShouldKeepPlaying();
        DiagLog.Write($"[drag→] 退出开始 keepPlaying={keepPlaying} fullscreen={_isFullscreen}");
        if (!keepPlaying)
        {
            // ★ 复位「正在播放」标志：后台预热（PreloadSitesAsync）据此完全停车，
            //   不再与播放/扫码抢同一座桥（2026-10-11 用户反馈「预热让我播放卡顿」）。
            Core.Services.PlaybackContext.Clear();
            if (_isFullscreen) { DiagLog.Write("[drag→] SetFullscreen(false) 前"); SetFullscreen(false); DiagLog.Write("[drag→] SetFullscreen(false) 后"); }
            DiagLog.Write("[drag→] Player.Pause() 前");
            Player.Pause();
            DiagLog.Write("[drag→] Player.Pause() 后");
            EpisodesOverlay.IsVisible = false;   // 离开页面：浮层复位（页面实例可能被复用）
            _playing = false;
            UpdatePlayIcon();
            _speedTimer?.Stop();
            SpeedBadge.IsVisible = false;
        }

        // 播放历史落库（观看页会话收尾）。后台继续放时**不能**收尾：
        // 那会把「此刻位置」写进历史，用户回来看到的是切后台前的进度而不是实际看到的进度。
        try { DiagLog.Write("[drag→] EndSession 前"); if (!keepPlaying) _playback.EndSession(Player.Position.TotalSeconds, Player.Duration.TotalSeconds); DiagLog.Write("[drag→] EndSession 后"); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Watch] 历史记录失败: {ex.Message}"); }

        // 退出播放页 = 本次播放结束：通知磁力引擎收尾。
        // 迅雷 P2SP 任务交完播放地址后仍会自己下个不停，宿主只能靠「页面退出」这个信号叫停；
        // QEMU 引擎收到后冻结 VM（下载立刻停，任务与已下载数据保留，回来点同一剧可续）。
        // 地址不匹配（非磁力播放 / 已被别的页面接管）时引擎内部会自行忽略。
        try
        {
            if (!keepPlaying)
                (MagnetEngines.Thunder as IPlaybackSessionLease)?.ReleasePlaybackSession(_resolvedPlay?.Url);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Watch] 磁力会话收尾失败: {ex.Message}"); }
    }

    /// <summary>拉播放线路与选集（真数据），默认播第一线路第一集。
    /// <para>磁力站走**流式**加载：先上屏未展开选集，随后每条磁力展开完成再刷新，
    /// 避免「8 条打包磁力全串行探测 ~8s 期间选集栏空白」的慢感。</para></summary>
    private async Task LoadSourcesAsync()
    {
        BufferingIndicator.IsVisible = true;
        try
        {
            if (_provider is IProgressiveVodSourceProvider progressive)
            {
                await LoadSourcesProgressiveAsync(progressive);
                return;
            }

            _sources = await _provider.GetPlaySourcesAsync(_site, _item);

            // 兜底：旧源（v1 静态快照，id 为哈希）与现行 web 源（id 为文章 URL）的
            // id 方案不兼容，历史/收藏卡跳转会解析为空 → 按标题跨分类找回影片，
            // 用新 id 重新定位线路（源切换后的老记录自愈）
            if (_sources.Count == 0 && !string.IsNullOrWhiteSpace(_item.Title))
            {
                var found = await FindItemByTitleAsync(_item.Title);
                if (found is not null)
                {
                    _item = found;
                    _sources = await _provider.GetPlaySourcesAsync(_site, _item);
                }
            }

            await ApplySourcesAsync();
        }
        catch (Exception ex)
        {
            // 不要静默：这里的异常通常是「站点不可播 / 爬虫运行时缺失 / 详情解析炸了」，
            // 吞掉后只剩一句「线路加载失败」，无法判断是哪一类（2026-09-14 真机排查成本极高）。
            WatchLog($"[load-fail] site={_site.Key} type={_site.Type} api={_site.Api} " +
                     $"spiderKind={_site.SpiderKind} jar={(string.IsNullOrEmpty(_site.Jar) ? "<null>" : "有")} " +
                     $"item={_item.Id} → {ex.GetType().Name}: {ex.Message}\n{ex}");
            // ★ 失败给「重试」（2026-10-18 自测：桥被系统重启时用户只看到一个「确定」，
            //   必须退回去自己再点一次 —— 而底层已经能自愈，界面应该直接给一次性重试）。
            if (await DisplayAlertAsync("线路加载失败",
                    $"{ex.Message}\n\n（爬虫桥可能刚被系统重启；底层已会自动把它拉回来，直接重试通常就好了）",
                    "重试", "取消"))
            {
                await LoadSourcesAsync();
                return;
            }
            await ShowTipAsync($"线路加载失败：{ex.Message}");
        }
        finally
        {
            BufferingIndicator.IsVisible = false;
        }
    }

    /// <summary>
    /// 磁力站流式加载：首个批次立即上屏并起播，后续批次只刷新选集栏。
    /// 用户几百毫秒内就能看到选集并听到声音，剩余打包磁力在后台继续展开。
    /// </summary>
    private async Task LoadSourcesProgressiveAsync(IProgressiveVodSourceProvider progressive)
    {
        var first = true;
        await foreach (var batch in progressive.StreamPlaySourcesAsync(_site, _item))
        {
            if (batch.Count == 0 && first)
            {
                await ShowTipAsync("该影片暂无可播放线路");
                return;
            }
            if (batch.Count == 0) return;

            _sources = batch;
            if (first)
            {
                first = false;
                await ApplySourcesAsync();          // 建线路芯片 + 续看 + 起播
        }
            else
            {
                RefreshEpisodesKeepPlayback();      // 只更新集名（打包名 → 真实文件名）
            }
        }
        if (first) await ShowTipAsync("该影片暂无可播放线路");
    }

    /// <summary>线路切换弹窗：列出全部线路（当前打勾），选中即切线路并重载选集</summary>
    private async void OnSwitchRouteClicked(object? sender, EventArgs e)
    {
        if (_sources.Count == 0)
        {
            await ShowTipAsync("该影片暂无可播放线路");
            return;
        }
        ToggleRouteDropdown();
    }

    /// <summary>线路下拉遮罩：点空白收起</summary>
    private void OnRouteOverlayTapped(object? sender, TappedEventArgs e)
    {
        try { RouteOverlay.IsVisible = false; } catch { }
    }

    /// <summary>线路下拉面板：展开/收起；展开时重建 17 条选项（当前高亮），点选即切线路</summary>
    private void ToggleRouteDropdown()
    {
        try
        {
            if (RouteOverlay.IsVisible) { RouteOverlay.IsVisible = false; return; }
            RouteDropdownHost.Children.Clear();
            for (int i = 0; i < _sources.Count; i++)
            {
                var index = i;
                var isCur = i == _currentSourceIndex;
                var row = new Border
                {
                    StrokeThickness = 0,
                    StrokeShape = new RoundRectangle { CornerRadius = 8 },
                    Padding = new Thickness(12, 8),
                    BackgroundColor = isCur
                        ? (Color)Application.Current!.Resources["PrimaryColor"]
                        : Colors.Transparent,
                    Content = new Label
                    {
                        Text = isCur ? $"● {DisplayNameFor(_sources[i].Name)}" : DisplayNameFor(_sources[i].Name),
                        FontSize = 12.5,
                        TextColor = isCur ? Colors.White : (Color)Application.Current!.Resources["TextPrimaryColor"],
                    },
                };
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) =>
                {
                    RouteOverlay.IsVisible = false;
                    if (index != _currentSourceIndex) await SelectSourceAsync(index);
                };
                row.GestureRecognizers.Add(tap);
                RouteDropdownHost.Children.Add(row);
            }
            RouteOverlay.IsVisible = true;
        }
        catch { }
    }

    /// <summary>刷新 RouteBar 下拉按钮："切换线路"前缀 + 当前路线 +（总数）</summary>
    private void RefreshRouteBar()
    {
        try
        {
            string cur;
            if (_currentSourceIndex >= 0 && _currentSourceIndex < _sources.Count)
                cur = DisplayNameFor(_sources[_currentSourceIndex].Name);
            else if (_sources.Count > 0)
                cur = DisplayNameFor(_sources[0].Name);
            else
                cur = "—";
            CurrentRouteLabel.Text = cur;
            RouteCountLabel.Text = _sources.Count > 1 ? $"（{_sources.Count}）" : "";
            try { if (RouteOverlay.IsVisible) RouteOverlay.IsVisible = false; } catch { }
        }
        catch { }
    }

    /// <summary>重建线路展示、应用续看上下文并选中线路（两条加载路径共用）。</summary>
    private async Task ApplySourcesAsync()
    {
        // 收纳模式：RouteBar 只展示当前线路 + 切换按钮，不再全量铺芯片
        _lineChips.Clear();

        if (_sources.Count == 0)
        {
            await ShowTipAsync("该影片暂无可播放线路");
            return;
        }

        // 等参数就绪再决定续看（顺序无关；2s 兜底防死等）
        await Task.WhenAny(_argsReady.Task, Task.Delay(2000));

        WatchLog($"[load] sources={string.Join(",", _sources.Select(s => s.Name))} " +
                 $"before: route={_resumeRouteName ?? "<null>"} ep={_resumeEpisodeName ?? "<null>"} pos={_resumePosition:F0}");

        // 续看上下文（线路/集/位置）必须在选中线路之前解析：
        // 否则会先默认播线路1并把历史里的线路覆盖掉（2026-09-11 用户实测）
        if (_resumeRouteName is null && _resumeEpisodeName is null && _resumePosition <= 0)
            await ApplyHistoryResumeAsync();

        // 续看优先恢复上次线路（按线路名匹配；找不到回退第一条）
        int startIndex = 0;
        if (_resumeRouteName is { Length: > 0 })
        {
            var idx = _sources.FindIndex(s => string.Equals(s.Name.Trim(), _resumeRouteName.Trim(), StringComparison.Ordinal));
            if (idx >= 0) startIndex = idx;
        }
        WatchLog($"[pick] startIndex={startIndex} name={_sources[startIndex].Name} applyResume=true");
        await SelectSourceAsync(startIndex, applyResume: true);
    }

    /// <summary>
    /// 流式加载的后续批次：只把当前线路的集名刷新掉（打包名 → 种子内真实文件名），
    /// **不打断正在进行的播放** —— 按集名匹配找回当前集，找不到则维持原高亮。
    /// </summary>
    private void RefreshEpisodesKeepPlayback()
    {
        if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;

        var currentName = _currentEpisodeIndex >= 0 && _currentEpisodeIndex < _episodeRows.Count
            ? _episodeRows[_currentEpisodeIndex].Name
            : null;

        var source = _sources[_currentSourceIndex];
        _episodeRows.Clear();
        for (int i = 0; i < source.Episodes.Count; i++)
        {
            var row = new EpisodeRow(i, source.Episodes[i].Name);
            row.CurrentChanged += () => ApplyRowHighlight(row);
            _episodeRows.Add(row);
        }

        // 找回当前集（集名可能从打包名变成了真实文件名，故用「包含」松散匹配）
        int keep = currentName is null ? -1 : _episodeRows.FindIndex(r =>
            string.Equals(r.Name.Trim(), currentName.Trim(), StringComparison.Ordinal));
        if (keep < 0 && currentName is not null)
            keep = _episodeRows.FindIndex(r =>
                r.Name.Contains(currentName, StringComparison.OrdinalIgnoreCase) ||
                currentName.Contains(r.Name, StringComparison.OrdinalIgnoreCase));

        if (keep >= 0)
        {
            _episodeRows[keep].IsCurrent = true;
            _currentEpisodeIndex = keep;
        }
        else if (_currentEpisodeIndex >= 0 && _currentEpisodeIndex < _episodeRows.Count)
        {
            _episodeRows[_currentEpisodeIndex].IsCurrent = true;
        }

        // 当前集可能翻到了别的页，跟着切过去
        _episodePage = _currentEpisodeIndex >= 0
            ? _currentEpisodeIndex / PerPageFor(source.Episodes.Count)
            : 0;
        RenderEpisodePage();

        EpisodeCountLabel.Text = source.Episodes.Count > 1
            ? $"共 {source.Episodes.Count} 集 · {DisplayNameFor(source.Name)}"
            : DisplayNameFor(source.Name);
    }

    /// <summary>
    /// 按标题跨分类查找影片（历史/收藏的旧 id 与现行源 id 方案不兼容时兜底）。
    /// 每分类最多翻 3 页，找到即返回；找不到返回 null。
    /// </summary>
    private async Task<VodItem?> FindItemByTitleAsync(string title)
    {
        try
        {
            var key = title.Replace(" ", "");
            foreach (var cat in await _provider.GetCategoriesAsync(_site))
            {
                for (var page = 1; page <= 3; page++)
                {
                    var items = await _provider.GetItemsAsync(_site, cat, page);
                    if (items.Count == 0) break;
                    var hit = items.FirstOrDefault(x =>
                        x.Title.Replace(" ", "").Contains(key, StringComparison.OrdinalIgnoreCase));
                    if (hit is not null) return hit;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>切换播放线路：重建右侧选集栏并播第一集</summary>
    /// <param name="applyResume">true = 页面首次加载：套用续看集/位置；
    /// false = 用户手动切线路：从该线路第一集起播，且不套用其它线路的续看进度。</param>
    private async Task SelectSourceAsync(int index, bool applyResume = false)
    {
        if (index < 0 || index >= _sources.Count) return;
        _currentSourceIndex = index;
        var source = _sources[index];

        // ⚠️ 仅在**手动切线路**时记忆/落库：首次加载（applyResume=true）不得落库，
        // 否则进页面瞬间会把历史记录覆盖成「默认集 @ 0s」，续看还没来得及应用。
        int keepIndex = -1;
        double keepPos = 0;
        if (!applyResume)
        {
            // 不同线路是**同一集的不同源**，位置仍然有效
            keepIndex = _currentEpisodeIndex;
            keepPos = _playing ? Player.Position.TotalSeconds : 0;

            // 立即落库（新线路 + 同序号集 + 原位置）：切完就走也不会留下旧线路
            _playback.SetRouteName(source.Name);
            _playback.SetEpisodeName(keepIndex >= 0 && keepIndex < source.Episodes.Count
                ? source.Episodes[keepIndex].Name
                : source.Episodes.FirstOrDefault()?.Name ?? string.Empty);
            _playback.SaveProgress(keepPos, Player.Duration.TotalSeconds);
        }

        // 收纳模式：刷新 RouteBar 当前线路展示（芯片已收进切换弹窗）
        RefreshRouteBar();

        // 重建选集模型：全量行模型各挂一次高亮回调，可视件按当前页渲染（一页 20 集，2 列）
        EpisodeListHost.Children.Clear();
        _episodeRows.Clear();
        _episodePage = 0;
        for (int i = 0; i < source.Episodes.Count; i++)
        {
            var row = new EpisodeRow(i, source.Episodes[i].Name);
            row.CurrentChanged += () => ApplyRowHighlight(row);
            _episodeRows.Add(row);
        }
        RenderEpisodePage();

        EpisodeCountLabel.Text = source.Episodes.Count > 1
            ? $"共 {source.Episodes.Count} 集 · {DisplayNameFor(source.Name)}"
            : DisplayNameFor(source.Name);

        // 控件条副标题：线路名（集名在换集时另行更新，见 UpdateControlBarSubtitle）
        ControlBar.Subtitle = DisplayNameFor(source.Name);

        if (source.Episodes.Count > 0)
        {
            if (applyResume)
            {
                // 首次加载：套用续看集与位置
                var resumeRow = _resumeEpisodeName is { Length: > 0 }
                    ? _episodeRows.FirstOrDefault(r =>
                          string.Equals(r.Name.Trim(), _resumeEpisodeName.Trim(), StringComparison.Ordinal))
                    : null;
                PlayEpisodeByRow(resumeRow ?? _episodeRows[0]);
                if (resumeRow == null)
                {
                    // 找不到续看集（换线路选集名不同）：作废续看位置，避免误 seek
                    _resumeEpisodeName = null;
                    _resumePosition = 0;
                }
            }
            else
            {
                // 切线路：优先播同序号的集，并沿用上一个线路的播放位置（同一集的不同源）
                var sameIndexRow = keepIndex >= 0 && keepIndex < _episodeRows.Count
                    ? _episodeRows[keepIndex]
                    : null;
                _resumeEpisodeName = null;
                _resumePosition = keepPos > 10 ? keepPos : 0;
                PlayEpisodeByRow(sameIndexRow ?? _episodeRows[0]);
            }
        }
        else
            _ = ShowTipAsync("该线路暂无选集");
    }

    /// <summary>
    /// 选集行样式：底色 = 「正在播放的那一集」，描边环 = 「遥控器焦点」，两者互不覆盖
    /// （焦点可能停在别的集上，此时两格要能同时区分出来）。
    /// </summary>
    private void HighlightRow(Border border, Label name, Border num, EpisodeRow row)
    {
        var res = Application.Current!.Resources;
        bool focused = _episodeFocusEngaged && row.Index == _episodeFocusIndex;

        border.BackgroundColor = row.IsCurrent
            ? (Color)res["PrimaryColor"]
            : (Color)res["CardBackgroundColor"];
        name.TextColor = row.IsCurrent ? Colors.White : (Color)res["TextSecondaryColor"];
        num.BackgroundColor = row.IsCurrent
            ? (Color)res["PrimaryColor"]
            : Color.FromArgb("#14FFFFFF");
        if (num.Content is Label numLabel)
            numLabel.TextColor = row.IsCurrent ? Colors.White : (Color)res["TextSecondaryColor"];

        border.Stroke = focused ? (Color)res["PrimaryColor"] : Colors.Transparent;
        border.StrokeThickness = focused ? 2.5 : 0;
    }

    // ═══════════════════════ 遥控器焦点（选集栏） ═══════════════════════

    /// <summary>
    /// 本页的焦点区。几何顺序与界面一致：控制条（画面下方）→ 收藏/分享（信息区）→ 选集栏（右侧）。
    /// 方向键在区内移动，越界则按这个顺序换区，不会出现「怎么按都没反应」的死角。
    /// </summary>
    private enum WatchZone { None, TopBar, Controls, Episodes, Actions }

    private WatchZone _zone = WatchZone.None;

    /// <summary>焦点是否在选集栏（<see cref="HighlightRow"/> 据此决定是否画焦点环）。</summary>
    private bool _episodeFocusEngaged => _zone == WatchZone.Episodes;

    /// <summary>收藏 / 分享 的焦点下标（0 = 收藏，1 = 分享）。</summary>
    private int _actionIndex;

    /// <summary>顶栏焦点下标：0 = 返回按钮，1..N = 线路芯片。</summary>
    private int _topBarIndex;

    /// <summary>顶栏是否可见（全屏选集模式下顶栏被隐藏，此时不能把焦点送过去）。</summary>
    private bool TopBarVisible => TopBarGrid.IsVisible;

    /// <summary>顶栏（返回 / 线路芯片）的焦点环。</summary>
    private void RenderTopBarFocus()
    {
        var primary = Application.Current!.Resources["PrimaryColor"] as Color ?? Colors.Purple;
        bool on = _zone == WatchZone.TopBar;

        void Apply(Border b, bool focused)
        {
            b.Stroke = focused ? primary : Colors.Transparent;
            b.StrokeThickness = focused ? 2.5 : 0;
            b.Scale = focused ? 1.08 : 1.0;
        }

        Apply(BackButtonHost, on && _topBarIndex == 0);
        for (int i = 0; i < _lineChips.Count; i++)
            Apply(_lineChips[i], on && _topBarIndex == i + 1);
    }

    /// <summary>顶栏内左右移动（返回 ↔ 线路芯片）。返回 false = 到头。</summary>
    private bool MoveTopBarFocus(int dir)
    {
        int next = _topBarIndex + dir;
        if (next < 0 || next >= 1 + _lineChips.Count) return false;

        _topBarIndex = next;
        RenderTopBarFocus();
        return true;
    }

    /// <summary>焦点所在集（全局下标，对应 <c>_episodeRows</c>）。</summary>
    private int _episodeFocusIndex = -1;

    /// <summary>外层把焦点送进来（顶栏 ↓ 等）：落在选集栏正在播放的那一集上。</summary>
    public void FocusContent() => SetZone(WatchZone.Episodes);

    /// <summary>外层把焦点收走：全页熄灯（正在播放那一集的底色保留）。</summary>
    public void BlurContent() => SetZone(WatchZone.None);

    /// <summary>
    /// 切换焦点区：先给旧区「熄灯」，再点亮新区。
    /// 所有换区都走这里，保证任何时刻只有一个区亮着（顶栏与内容双高亮就是这个页面踩过的坑）。
    /// </summary>
    private void SetZone(WatchZone zone)
    {
        var old = _zone;
        _zone = zone;   // 先切换：下面重画时旧区自然不再点亮

        if (old == WatchZone.Episodes) RefreshEpisodeVisuals();
        if (old == WatchZone.Controls) ControlBar.Blur();
        if (old == WatchZone.Actions) RenderActionFocus();
        if (old == WatchZone.TopBar) RenderTopBarFocus();

        switch (zone)
        {
            case WatchZone.TopBar:
                _topBarIndex = Math.Clamp(_topBarIndex, 0, _lineChips.Count);
                RenderTopBarFocus();
                break;

            case WatchZone.Controls:
                ControlBar.FocusFirst();
                break;

            case WatchZone.Episodes:
                if (_episodeRows.Count == 0) { SetZone(WatchZone.Controls); return; }
                FocusEpisodes(_episodeFocusIndex >= 0 ? _episodeFocusIndex : _currentEpisodeIndex);
                break;

            case WatchZone.Actions:
                _actionIndex = Math.Clamp(_actionIndex, 0, 2);
                RenderActionFocus();
                break;
        }
    }

    /// <summary>操作按钮的焦点环：换源 / 收藏 / 分享（Button 用描边 + 微放大）。</summary>
    private void RenderActionFocus()
    {
        var primary = Application.Current!.Resources["PrimaryColor"] as Color ?? Colors.Purple;
        bool on = _zone == WatchZone.Actions;

        void Apply(Button b, bool focused)
        {
            b.BorderColor = focused ? primary : Colors.Transparent;
            b.BorderWidth = focused ? 2.5 : 0;
            b.Scale = focused ? 1.06 : 1.0;
        }

        Apply(SwitchSourceButton, on && _actionIndex == 0);
        Apply(FavoriteButton, on && _actionIndex == 1);
        Apply(ShareButton, on && _actionIndex == 2);
    }

    /// <summary>把焦点送进选集栏（本方法只做定位，「换区」由 <see cref="SetZone"/> 负责）。</summary>
    private void FocusEpisodes(int index)
    {
        if (_episodeRows.Count == 0) return;

        _episodeFocusIndex = Math.Clamp(index < 0 ? 0 : index, 0, _episodeRows.Count - 1);
        EnsureEpisodePageOf(_episodeFocusIndex);
        RefreshEpisodeVisuals();
        ScrollEpisodeIntoView();
    }

    /// <summary>重画当前页全部选集格（焦点切换时整页状态都可能变）。</summary>
    private void RefreshEpisodeVisuals()
    {
        foreach (var v in _pageVisuals) HighlightRow(v.Border, v.Name, v.Num, v.Row);
    }

    /// <summary>焦点所在集不在当前页时先翻页（选集分页显示，跨页必须跟着翻）。</summary>
    private void EnsureEpisodePageOf(int index)
    {
        int perPage = PerPageFor(_episodeRows.Count);
        if (perPage <= 0) return;

        int page = index / perPage;
        if (page == _episodePage) return;
        _episodePage = page;
        RenderEpisodePage();
    }

    /// <summary>把焦点格滚进可视区（每页 10 行，不滚会跑到视野外）。</summary>
    private void ScrollEpisodeIntoView()
    {
        try
        {
            foreach (var v in _pageVisuals)
            {
                if (v.Row.Index != _episodeFocusIndex) continue;
                _ = EpisodeScroll.ScrollToAsync(v.Border, ScrollToPosition.MakeVisible, animated: false);
                return;
            }
        }
        catch { }
    }

    /// <summary>方向键移动焦点。返回 <c>false</c> = 该方向已到头（交还外层）。</summary>
    private bool MoveEpisodeFocus(RemoteKey dir)
    {
        int total = _episodeRows.Count;
        if (total == 0) return false;

        int cols = Math.Max(1, EpisodeColumnsFor(total));
        int perPage = Math.Max(1, PerPageFor(total));
        int start = _episodePage * perPage;
        int slot = _episodeFocusIndex - start;
        if (slot < 0) { FocusEpisodes(start); return true; }

        int? target = dir switch
        {
            RemoteKey.Left => slot % cols == 0 ? null : _episodeFocusIndex - 1,
            RemoteKey.Right => (slot % cols == cols - 1 || _episodeFocusIndex >= total - 1) ? null : _episodeFocusIndex + 1,
            RemoteKey.Up => _episodeFocusIndex - cols < 0 ? null : _episodeFocusIndex - cols,
            RemoteKey.Down => _episodeFocusIndex + cols > total - 1 ? null : _episodeFocusIndex + cols,
            _ => null,
        };
        if (target is not { } idx) return false;

        _episodeFocusIndex = idx;
        EnsureEpisodePageOf(idx);
        RefreshEpisodeVisuals();
        ScrollEpisodeIntoView();
        return true;
    }

    public bool Handle(RemoteKey key)
    {
        // 锁定中：按键只用于解锁，别的都不生效（否则看不见控件还在盲操作）
        if (_locked)
        {
            if (key == RemoteKey.Back || key == RemoteKey.Enter) SetLocked(false);
            return true;
        }
        switch (key)
        {
            case RemoteKey.Left:
            case RemoteKey.Right:
            case RemoteKey.Up:
            case RemoteKey.Down:
                return MoveZone(key);

            case RemoteKey.Enter:
                return ActivateZone();

            case RemoteKey.Back:
                // 先退焦点，再按一次才返回上一页（避免误触把播放页关掉）
                if (_zone != WatchZone.None) { SetZone(WatchZone.None); return true; }
                return false;
        }
        return false;
    }

    /// <summary>
    /// 方向键：区内移动，越界按**界面几何顺序**换区
    /// （控制条 → 收藏/分享 → 选集栏），所以任何一个方向都不会按了没反应。
    /// </summary>
    private bool MoveZone(RemoteKey dir)
    {
        switch (_zone)
        {
            case WatchZone.None:
                // 第一下就有反应：↓/→ 落控制条，↑ 落顶栏（返回 / 线路）
                if (dir is RemoteKey.Down or RemoteKey.Right) { SetZone(WatchZone.Controls); return true; }
                if (dir == RemoteKey.Up && TopBarVisible) { SetZone(WatchZone.TopBar); return true; }
                return false;

            case WatchZone.TopBar:
                if (dir is RemoteKey.Left or RemoteKey.Right)
                    return MoveTopBarFocus(dir == RemoteKey.Right ? 1 : -1);
                if (dir == RemoteKey.Down) { SetZone(WatchZone.Controls); return true; }
                return false;   // ↑ 已在最顶：交还外层

            case WatchZone.Controls:
                if (dir is RemoteKey.Left or RemoteKey.Right)
                {
                    if (ControlBar.MoveFocus(dir == RemoteKey.Right ? 1 : -1)) return true;
                    // 右端出头 → 进右侧选集栏；左端到头 → 交还外层
                    if (dir == RemoteKey.Right) { SetZone(WatchZone.Episodes); return true; }
                    return false;
                }
                if (dir == RemoteKey.Down) { SetZone(WatchZone.Actions); return true; }
                // ↑ 回顶栏（返回 / 线路）；顶栏不可见（全屏选集）则退出焦点
                if (dir == RemoteKey.Up)
                {
                    if (TopBarVisible) { SetZone(WatchZone.TopBar); return true; }
                    SetZone(WatchZone.None);
                    return false;
                }
                return false;

            case WatchZone.Actions:
                if (dir is RemoteKey.Left or RemoteKey.Right)
                {
                    _actionIndex = Math.Clamp(_actionIndex + (dir == RemoteKey.Right ? 1 : -1), 0, 2);
                    RenderActionFocus();
                    return true;
                }
                if (dir == RemoteKey.Up) { SetZone(WatchZone.Controls); return true; }
                if (dir == RemoteKey.Down) { SetZone(WatchZone.Episodes); return true; }
                return false;

            case WatchZone.Episodes:
                if (MoveEpisodeFocus(dir)) return true;
                // 到边界：左 → 控制条；下 → 收藏/分享；上 → 顶栏（返回 / 线路）
                if (dir == RemoteKey.Left) { SetZone(WatchZone.Controls); return true; }
                if (dir == RemoteKey.Down) { SetZone(WatchZone.Actions); return true; }
                if (dir == RemoteKey.Up && TopBarVisible) { SetZone(WatchZone.TopBar); return true; }
                return false;
        }
        return false;
    }

    /// <summary>回车：按当前区触发（控制条按钮 / 收藏分享 / 播放该集）。</summary>
    private bool ActivateZone()
    {
        switch (_zone)
        {
            case WatchZone.TopBar:
                if (_topBarIndex == 0) OnBackTapped(this, new TappedEventArgs(null));
                else if (_topBarIndex - 1 < _lineChips.Count) _ = SelectSourceAsync(_topBarIndex - 1);
                return true;

            case WatchZone.Controls:
                ControlBar.ActivateFocus();
                return true;

            case WatchZone.Actions:
                if (_actionIndex == 0) OnSwitchSourceClicked(this, EventArgs.Empty);
                else if (_actionIndex == 1) OnFavoriteClicked(this, EventArgs.Empty);
                else OnShareClicked(this, EventArgs.Empty);
                return true;

            case WatchZone.Episodes:
                if (_episodeFocusIndex >= 0 && _episodeFocusIndex < _episodeRows.Count)
                    PlayEpisodeByRow(_episodeRows[_episodeFocusIndex]);
                return true;

            default:
                SetZone(WatchZone.Controls);   // 无焦点时回车 = 从控制条开始
                return true;
        }
    }

    /// <summary>渲染当前分页的选集格（列数按集数自适应：1-3 列 × 10 行）并刷新翻页条可见性</summary>
    private void RenderEpisodePage()
    {
        if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;
        var source = _sources[_currentSourceIndex];
        int count = source.Episodes.Count;
        int cols = EpisodeColumnsFor(count);
        int perPage = PerPageFor(count);
        int totalPages = (int)Math.Ceiling(count / (double)perPage);

        EpisodeListHost.Children.Clear();
        EpisodeListHost.RowDefinitions.Clear();
        EpisodeListHost.ColumnDefinitions.Clear();
        for (int c = 0; c < cols; c++)
            EpisodeListHost.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _pageVisuals.Clear();

        int start = _episodePage * perPage;
        int end = Math.Min(count, start + perPage);
        for (int i = start; i < end; i++)
        {
            var row = _episodeRows[i];
            int slot = i - start;
            int r = slot / cols, c = slot % cols;
            if (c == 0) EpisodeListHost.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var (border, name, num) = BuildEpisodeCell(i, source.Episodes[i], row, cols);
            EpisodeListHost.Add(border, c, r);
            _pageVisuals.Add((border, name, num, row));
            HighlightRow(border, name, num, row);
        }

        // 翻页条：≤1 页整条隐藏；首页无上一页、末页无下一页
        bool multi = totalPages > 1;
        EpisodePager.IsVisible = multi;
        if (multi)
        {
            PagerPrev.IsVisible = _episodePage > 0;
            PagerNext.IsVisible = _episodePage < totalPages - 1;
            PagerLabel.Text = $"{_episodePage + 1}/{totalPages}";
        }
    }

    /// <summary>构建单个选集格：卡片（序号块 + 集名，**点卡片即播放**）。
    /// <paramref name="cols"/> 用于按列数收敛字号，避免文案横向溢出压到邻列。</summary>
    private (Border Border, Label Name, Border Num) BuildEpisodeCell(
        int index, VodEpisode episode, EpisodeRow row, int cols)
    {
        var border = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(8, 8),
            BindingContext = row,
        };
        // 宽列（1~2 列）用 28dp 序号块；3 列时每列仅约 88dp，序号块收窄给集名留出空间
        var numWidth = cols >= 3 ? 22 : 28;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitionCollection
        {
            new ColumnDefinition(numWidth), new ColumnDefinition(GridLength.Star),
        }, ColumnSpacing = cols >= 3 ? 6 : 8 };
        var numSize = cols >= 3 ? 22 : 26;
        var num = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            BackgroundColor = Color.FromArgb("#14FFFFFF"),
            WidthRequest = numSize, HeightRequest = numSize, VerticalOptions = LayoutOptions.Center,
        };
        num.Content = new Label
        {
            Text = (index + 1).ToString(),
            FontSize = cols >= 3 ? 10 : 11,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalOptions = LayoutOptions.Center,
            TextColor = (Color)Application.Current!.Resources["TextSecondaryColor"],
        };
        var nameLabel = new Label
        {
            FontSize = cols >= 3 ? 11.5 : 12.5,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            Text = episode.Name,
            TextColor = (Color)Application.Current.Resources["TextSecondaryColor"],
        };
        grid.Add(num, 0);
        grid.Add(nameLabel, 1);
        border.Content = grid;
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => PlayEpisodeByRow(row);
        border.GestureRecognizers.Add(tap);

        // ⚠ 2026-09-22：磁力行原先在卡片下方再挂一枚「▶ 播放」chip（更早还有「⬇ 下载」），
        //   与「点卡片即播放」（见上面的 tap → PlayEpisodeByRow）功能完全重复，按用户要求移除。
        //   连带去掉当时为放 chip 而包的那层 VerticalStackLayout wrapper（故不再需要 Cell 别名）。
        return (border, nameLabel, num);
    }

    /// <summary>行高亮刷新入口：仅当前页已渲染的行有可视件（不在本页的行事件静默）</summary>
    private void ApplyRowHighlight(EpisodeRow row)
    {
        foreach (var v in _pageVisuals)
        {
            if (!ReferenceEquals(v.Row, row)) continue;
            HighlightRow(v.Border, v.Name, v.Num, row);
            return;
        }
    }

    private void OnPrevPageTapped(object? sender, EventArgs e)
    {
        if (_episodePage > 0)
        {
            _episodePage--;
            RenderEpisodePage();
        }
    }

    private void OnNextPageTapped(object? sender, EventArgs e)
    {
        if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;
        int totalPages = (int)Math.Ceiling(_sources[_currentSourceIndex].Episodes.Count / (double)PerPageFor(_sources[_currentSourceIndex].Episodes.Count));
        if (_episodePage < totalPages - 1)
        {
            _episodePage++;
            RenderEpisodePage();
        }
    }

    /// <summary>选集行点击</summary>
    private async void PlayEpisodeByRow(EpisodeRow row)
    {
        if (_currentSourceIndex < 0 || _currentSourceIndex >= _sources.Count) return;
        var episodes = _sources[_currentSourceIndex].Episodes;
        if (row.Index < 0 || row.Index >= episodes.Count) return;

        // 行高亮切换
        foreach (var r in _episodeRows) r.IsCurrent = false;
        row.IsCurrent = true;
        _currentEpisodeIndex = row.Index;

        // 当前集不在本页时自动翻页（重渲染时按 IsCurrent 应用高亮）
        int target = row.Index / PerPageFor(episodes.Count);
        if (target != _episodePage)
        {
            _episodePage = target;
            RenderEpisodePage();
        }

        await PlayEpisodeAsync(episodes[row.Index]);
    }

    /// <summary>小窗播放指定集：统一走 ResolvePlayUrlAsync（web 源实时解析直链/BT 流式代理）</summary>
    private async Task PlayEpisodeAsync(VodEpisode episode)
    {
        // 播放历史续看：只有播的正是续看集才应用上次位置；换集则作废
        if (_resumeEpisodeName is { Length: > 0 } &&
            !string.Equals(episode.Name.Trim(), _resumeEpisodeName.Trim(), StringComparison.Ordinal))
        {
            _resumeEpisodeName = null;
            _resumePosition = 0;
        }

        _currentEpisode = episode;
        // TVBox App.getVodInfo() 对等：记下「当前片 / 第几集」，供本地 /proxy?do=danmu 补齐
        // vodName / vodIndex（对等 RemoteServer.normalizeDanmuParams，见 SpiderProxyServer）。
        Core.Services.PlaybackContext.Set(Title, _currentEpisodeIndex, episode.Name);
        UpdateControlBarSubtitle(episode);
        var generation = ++_playGeneration;
        // ★ 换集立即掐灭旧画面（2026-09-17 用户反馈）：Stop 暂停旧会话 + Source=null 卸载
        //   FFmpeg interop（画面立即变黑），解析期间不再继续播旧视频、也不再白白拉旧流数据。
        //   buffering 转圈立刻可见，新流就绪后自动接管。
        try { Player.Stop(); } catch { }
        try { Player.Headers = null; Player.Source = null; } catch { }
        // 解析阶段还拿不到时长/缓冲前沿 → 用旋转弧表示「在忙」，
        // 起播（Buffering 且时长已知）后自动切到圆环百分比。
        ShowBufferingIndeterminate(true);
        try
        {
            CatClawVideo.Core.Models.PlayRequest play;
            try
            {
                play = await _provider.ResolvePlayUrlAsync(_site, episode);
            }
            catch (InvalidOperationException bridgeEx) when (bridgeEx.Message.Contains("桥崩溃"))
            {
                // 2026-10-03 用户实测场景：第一次点某集时 ART guest 里的桥 SIGSEGV 崩了、引擎随即重置；
                // 此时**立刻重试就能成功**（用户点第 2 集即正常播放）。这里自动等新桥起来再试一次，
                // 省掉「再手动点一次」这个动作。第二次仍失败则照常抛出，交给外层 catch 显示提示。
                DiagLog.Write("[播放] 桥刚被引擎重置 → 等 16s 让新桥起来，自动重试一次");
                await Task.Delay(TimeSpan.FromSeconds(16));
                if (generation != _playGeneration) return;   // 已被后续点击取代
                play = await _provider.ResolvePlayUrlAsync(_site, episode);
            }
            if (generation != _playGeneration) return; // 已被后续点击取代，丢弃过期解析

            // 解析结果不是可播地址、又没有站点说明 → 多半是刚走过的桥故障留下的坏结果
            // （用户实测：第 1 次点某集崩过之后，再点会拿到网盘复合 id「413589ce…++25ff8074…」）。
            // 这里重试一次解析；仍不可播就交给下面的闸门按原有文案提示。
            if (!play.IsHtmlPage && string.IsNullOrEmpty(play.Message)
                && !CatClawVideo.Core.Services.PlayAddress.IsPlayable(play.Url))
            {
                DiagLog.Write($"[播放] 解析结果不可播（{CatClawVideo.Core.Services.PlayAddress.Brief(play.Url)}）→ 重试一次");
                await Task.Delay(TimeSpan.FromSeconds(3));
                if (generation != _playGeneration) return;
                play = await _provider.ResolvePlayUrlAsync(_site, episode);
            }
            _resolvedPlay = play;

            // ★ 2026-10-27：站点 jar 的「本地播放代理」返回的是**模拟器内回环**地址
            //   （http://127.0.0.1:<port>?do=proxy&key=…）。宿主的播放器在 Windows 上，
            //   直连 → Connection failed（实测 36309 端口就是这个原因）。
            //   播放前把该端口 adb forward 到宿主同端口即可（幂等、失败不影响播放）。
            try
            {
                if (Uri.TryCreate(play.Url, UriKind.Absolute, out var loopUri)
                    && (loopUri.Host == "127.0.0.1" || loopUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
                {
                    var guestPort = loopUri.Port;
                    if (guestPort > 0 && guestPort is not (9978 or 9997 or 9998 or 9999))
                        CatClawVideo.Core.Providers.SpiderBridgeClient.EnsureGuestLoopbackForward(guestPort, WatchLog);
                }
            }
            catch { }

            // ── Guard 系「云盘配置」卡片：返回的是宿主本地 proxy 的 HTML 配置页（非视频流）──
            // 用 WebView 打开让用户完成网盘登录/启停（对齐 TVBox 嗅探后渲染网页的行为）；
            // 喂给播放器只会 Source error（2026-09-24 真机实测）。
            // 若 jar 侧弹出对话框/二维码（UiBridge 事件）会由 SpiderUiHost 自动渲染。
            if (play.IsHtmlPage)
            {
                ShowBufferingIndeterminate(false);
                await Shell.Current.GoToAsync(
                    $"webpage?title={Uri.EscapeDataString(episode.Name)}&url={Uri.EscapeDataString(play.Url)}");
                return;
            }

            // ── 解析失败但协议带了原因（playerContent 的 msg/errMsg）──
            // 例：网盘容量不足 / 未登录 / 需要会员。直接抛给播放器只会 Source error，
            // 用户看不到是订阅侧拒绝的（2026-09-24 真机实测「夸克盘容量不足」被吞成 Source error）。
            if (string.IsNullOrEmpty(play.Url) && play.Message.Length > 0)
            {
                ShowBufferingIndeterminate(false);
                // ★ 2026-10-27 用户实测「画面停在片头 + 一直加载中 + 弹『本地播放代理正在准备，请稍后重试』」：
                //   这条提示是**站点 jar（playerContent）自己返回的**（夸克云盘线要求它那边的播放代理就绪），
                //   不是宿主的 SpiderProxyServer（宿主代理每次启动都打印「本地代理就绪」）。
                //   以前这里直接弹窗停住，而同一部片的其它线路往往能播 —— 现在先自动换线（≤2 次，与其它
                //   失败路径共用额度），全部换完仍不行才把站点原话带线路名弹给用户。
                if (_sources.Count > 1 && _currentSourceIndex >= 0 && _autoSwitchOnFail < 2)
                {
                    var nextByMsg = NextAliveSource();
                    if (nextByMsg >= 0)
                    {
                        _autoSwitchOnFail++;
                        WatchLog($"[换线] 「{_sources[_currentSourceIndex].Name}」返回站点提示「{play.Message}」→ 自动切到「{_sources[nextByMsg].Name}」（第 {_autoSwitchOnFail} 次）");
                        await SelectSourceAsync(nextByMsg);
                        return;
                    }
                }
                var lineName = _currentSourceIndex >= 0 && _currentSourceIndex < _sources.Count
                    ? _sources[_currentSourceIndex].Name : "当前线路";
                await ShowTipAsync($"「{lineName}」：{play.Message}");
                return;
            }

            // ── 喂播放器前的最后一道闸：地址必须是绝对 URI ──
            // 站点回落链路会把 vod_id/相对路径当播放地址交上来（如 /dianshiju/guoju/29659.html），
            // 播放器只会炸 `Invalid URI: The format of the URI could not be determined.`，
            // 用户看到的是一个 .NET 内部异常而不是「该源这条集没给可播地址」
            // （2026-09-30 磁力链路报告 T3）。磁力/电驴在这之前已被 provider 拦截或拒绝。
            if (!CatClawVideo.Core.Services.PlayAddress.IsPlayable(play.Url, out var notPlayableWhy))
            {
                ShowBufferingIndeterminate(false);
                CatClawVideo.Core.Providers.CatClawLog.Write(
                    $"[播放] 丢弃不可播地址 {play.Url}（{notPlayableWhy}）");
                // ★ 线路级故障 ⇒ 自动换下一条（2026-10-19，用户目标 P1）：
                //   实测「玩偶|4K」这类站点的 6 条线路只有第一条偶发可用，其余在 jar 的 playerContent
                //   阶段就返回未解码 token（形如 xxx++yyy++zzz），根本组不出 URL。
                //   以前这里直接弹窗让用户自己翻线路；现在自动换（≤2 次，与失败/卡死换线共用额度），
                //   换完仍不行才弹窗 —— 换线日志会写明这一条为什么被跳过。
                if (_sources.Count > 1 && _currentSourceIndex >= 0)
                {
                    var nextSource = NextAliveSource();
                    if (nextSource < 0)
                    {
                        if (await MaybeAutoSwitchSourceAsync(force: true)) return;
                        await ShowTipAsync($"这部片 {_sources.Count} 条线路都取不到可播地址（最后一条：{notPlayableWhy}）。建议换个站点或用「换源」。");
                        return;
                    }
                    _autoSwitchOnFail++;
                    WatchLog($"[换线] 「{_sources[_currentSourceIndex].Name}」无可播地址（{notPlayableWhy}）→ 自动切到「{_sources[nextSource].Name}」（第 {_autoSwitchOnFail} 次，已试 {_deadSources.Count}/{_sources.Count} 条）");
                    await SelectSourceAsync(nextSource);
                    return;
                }

                await ShowTipAsync($"这条没有可播地址：{notPlayableWhy}（拿到的是「{play.Url}」）。"
                    + (play.Message.Length > 0 ? $"\n站点说明：{play.Message}" : ""));
                return;
            }

            UpdateControlBarSubtitle(episode, play.Title);
            // 防盗链头透传播放器（spider header 全量；此前 Referer/UA 在此被丢弃导致部分源 403）
            Player.Headers = play.Headers ??
                (play.Referer is { Length: > 0 } || play.UserAgent is { Length: > 0 }
                    ? PlayRequestHeaders(play)
                    : null);
            Player.Source = play.Url;
            // 只记键名不记值：Cookie / token 进日志等于把网盘凭据落盘。
            // 有这条才能区分「源没给头」与「给了但被并成非法 UA」（真机 400 那次两者都可能）。
            var urlBrief = play.Url.Length > 110 ? play.Url[..110] : play.Url;
            var headerKeys = Player.Headers is { Count: > 0 } hdr
                ? "[" + string.Join(",", hdr.Keys) + "]"
                : "[无]";
            CatClawVideo.Core.Providers.CatClawLog.Write($"[播放] {urlBrief} … 头={headerKeys}");
            _ = LoadDanmakuAsync(play.DanmakuUrl);
            Player.Play();
            _playing = true;

            // 起播即落库一次：最后播放的影片立刻置顶历史第一位。
            // 带续播位置时先记该位置（避免 seek 生效前退出被记成 0s）
            _playback.SaveProgress(_resumePosition > 0 ? _resumePosition : 0, 0);
            StartProgressAutoSave();

            // 起播后唤出控制层；鼠标离开播放框（或手指离开）即 3s 后自动隐藏
            ShowControls();
            RestartControlsHideTimer();

            // 同步控制条状态（换集会重建媒体，音量可能被重置）
            ControlBar.IsMuted = Player.Volume <= 0;
            ControlBar.SpeedValue = Player.Speed;

            // 播放历史落库（BT 代理地址是会话内瞬态链接，重启后失效，不落库）。
            // 带上来源定位与集名：历史卡才能跳回观看页详情并自动选中该集续看。
            // 标题只存影片名（不含集名）——历史按影片合并，集名单独落 EpisodeName 列。
            if (!play.Url.Contains("/stream/", StringComparison.OrdinalIgnoreCase))
                _playback.BeginSession(_item.Title, play.Url, _item.Cover,
                    sourceKey: _site.Key, itemType: _site.Type, itemApi: _site.Api,
                    itemId: _item.Id, episodeName: episode.Name,
                    category: _item.Category, year: _item.Year,
                    remarks: _item.Remarks, description: _item.Description,
                    routeName: _sources[_currentSourceIndex].Name);
        }
        catch (NotSupportedException ex)
        {
            // 这类异常的消息本身就是给人看的（如「BT 引擎未初始化」「该集为电驴链接」），
            // 原样提示；同时落盘，方便事后对照桥日志查因。
            DiagLog.Write($"[播放] 不支持 {_item.Title} / {episode.Name}: {ex.Message}");
            if (generation == _playGeneration) await ShowTipAsync(ex.Message);
            _ = MaybeAutoSwitchSourceAsync();
        }
        catch (Exception ex)
        {
            // ⚠ 绝不能静默吞：只显示一句「解析失败」的话，Guard 包缺类、BT 无节点、
            // 嗅探失败、防盗链 403 全都长得一模一样，排障只能靠猜
            // （2026-09-15 实测：「新6V 剧集解析失败」真因是 playerContent 抛
            //   ClassNotFoundException: android.view.View$OnTouchListener，全被这里吃掉）。
            DiagLog.Write($"[播放] 解析失败 {_item.Title} / {episode.Name}"
                          + $"（源 {_site.Name} / 线路 {episode.Flag}）: {ex.GetType().Name}: {ex.Message}");
            if (generation == _playGeneration)
                await ShowTipAsync("该集解析失败：" + ReasonOf(ex.Message));
            _ = MaybeAutoSwitchSourceAsync();
        }
        finally
        {
            if (generation == _playGeneration)
            {
                // 不要无条件收起：解析成功后播放器已进入 Buffering/Preparing，
                // 此时正是「起播缓冲」阶段，指示器应由 StateChanged 接管；
                // 只有解析失败（没有 Source）才收起。
                if (string.IsNullOrEmpty(Player.Source)) ShowBuffering(false);
                UpdatePlayIcon();
            }
        }
    }

    // ═══════════ 磁力兜底：自动换源 ═══════════

    private bool _autoSwitching;

    /// <summary>当前影片的全部剧集都是磁力/电驴（即「磁力站」）</summary>
    private bool CurrentItemIsMagnetOnly() =>
        _sources.SelectMany(s => s.Episodes).Any()
        && _sources.SelectMany(s => s.Episodes).All(e =>
            e.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            e.Url.StartsWith("ed2k:", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 磁力兜底：磁力站的剧集起播失败时，用标题在**同订阅的其他可播站点**里找同名内容，
    /// 找到一个「有非磁力剧集」的站点/条目后直接跳过去续播同集。
    /// 给最终用户用的：不要求任何账号、零配置 —— 磁力起不来就自动落到能播的源上。
    /// <para>只对「整部片都是磁力」的影片触发；混合线路里换一条线路就够了。</para>
    /// </summary>
    private static long _lastAutoSiteSwitchMs;   // 跨页限频：一次跳转一个新页面，防止 A→B→A 来回弹

    /// <summary>
    /// 跨站换源：按标题在其他站点找同名、且有可播直链的内容并跳转续播。
    /// <para>2026-10-20 扩展：不再只服务"磁力站起播失败" —— 实测有些片（如「骤雨2026」）**本站 6 条线路全卡**
    /// （同一部片都走夸克镜像，卡法一致），而**换站点就能播**。所以线路全死/反复卡住时也强制走这条路径。</para>
    /// <returns>true = 已跳转到别的站点；false = 没找到可播的同名内容。</returns>
    /// </summary>
    private async Task<bool> MaybeAutoSwitchSourceAsync(bool force = false)
    {
        if (_autoSwitching) return false;
        if (!force && !CurrentItemIsMagnetOnly()) return false;
        if (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond - _lastAutoSiteSwitchMs < 60_000) return false;
        _lastAutoSiteSwitchMs = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;

        _autoSwitching = true;
        try
        {
            var title = Core.Services.TitleNormalizer.ForSearchQuery(_item.Title);
            if (title.Length < 2) return false;

            WatchLog($"[换源] 开始跨站搜索：{title}（原因：{(force ? "本站线路已全部失败" : "磁力站起播失败")}）");
            // ★ 并发搜（2026-10-20 修正）：原来串行最多 20 站 ⇒ 又慢又容易"没找到"就放弃。
            //   反证：用户手搜同一关键词能出 400+ 条结果（成功 44 站），说明站点**有**，
            //   是自动路径搜得太窄。这里改成 40 站 × 12 并发 + 25s 总超时。
            var candidates = SiteRegistry.Playable.Where(s => s.Key != _site.Key).Take(40).ToList();
            var gate = new SemaphoreSlim(12);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var tasks = candidates.Select(async site =>
            {
                await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if (cts.IsCancellationRequested) return ((VodSiteInfo?)null, (VodItem?)null, (VodSiteInfo?)null);
                    var hits = await _provider.SearchAsync(site, title).ConfigureAwait(false);
                    var m = hits.FirstOrDefault(h => Core.Services.TitleNormalizer.Matches(h.Title, title));
                    return m is null ? (((VodSiteInfo?)null, (VodItem?)null, (VodSiteInfo?)null))
                                     : ((VodSiteInfo?)site, (VodItem?)m, (VodSiteInfo?)null);
                }
                catch { return ((VodSiteInfo?)null, (VodItem?)null, (VodSiteInfo?)null); }
                finally { gate.Release(); }
            }).ToList();
            var found = (await Task.WhenAll(tasks).ConfigureAwait(false))
                .Where(x => x.Item1 is not null)
                .Select(x => (site: x.Item1!, item: x.Item2!))
                .ToList();
            WatchLog($"[换源] 并发搜 {candidates.Count} 站，同名命中 {found.Count} 站");

            // 逐个验证"有可播直链"（最多 8 个，防太慢）
            int verified = 0, noDirect = 0;
            foreach (var (site, match) in found.Take(8))
            {
                verified++;
                List<VodPlaySource> srcs;
                try { srcs = await _provider.GetPlaySourcesAsync(site, match).ConfigureAwait(false); }
                catch { continue; }

                // 必须确认有非磁力剧集，否则换过去还是播不了
                var hasDirect = srcs.SelectMany(s => s.Episodes).Any(e =>
                    !e.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) &&
                    !e.Url.StartsWith("ed2k:", StringComparison.OrdinalIgnoreCase));
                if (!hasDirect) { noDirect++; continue; }

                var ep = _currentEpisode?.Name;
                WatchLog($"[换源] 命中 {site.Name}/{site.Key}《{match.Title}》，跳转续播 {ep}");
                var q = "watch?sourceKey=" + Uri.EscapeDataString(site.Key)
                      + "&itemId=" + Uri.EscapeDataString(match.Id)
                      + "&title=" + Uri.EscapeDataString(match.Title);
                if (!string.IsNullOrEmpty(match.Cover)) q += "&cover=" + Uri.EscapeDataString(match.Cover);
                if (!string.IsNullOrEmpty(ep)) q += "&resumeEp=" + Uri.EscapeDataString(ep);
                // ⚠ 2026-10-20 实测：换源搜索跑在后台线程，直接 GoToAsync 会抛
                //   COMException 0x8001010E（RPC_E_WRONG_THREAD，应用程序调用一个已为另一线程整理的接口），
                //   结果被 catch 成"没找到"、还弹了错误提示。导航必须回 UI 线程。
                await MainThread.InvokeOnMainThreadAsync(async () => await Shell.Current.GoToAsync(q));
                WatchLog($"[换源] 已跳转 {site.Key}/{match.Id}");
                return true;
            }
            WatchLog($"[换源] 未找到：同名 {found.Count} 站、验证 {verified} 个（其中 {noDirect} 个无直链）");
            return false;
        }
        catch (Exception ex)
        {
            WatchLog($"[换源] 失败：{ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally { _autoSwitching = false; }
    }

    // ═══════════ 跨源并行预取（多线路同时解析） ═══════════
    //
    // 聚合网盘源的选集解析是慢大头（实测玩偶 detailContent 71~90s+：jar 内部串行探测
    // 夸克/UC/阿里/百度），而其它候选源的解析与它毫无依赖——完全可以同时跑。
    // 播放页打开即后台预取：其它可播站点搜同片名 → 命中即解析选集（结果落
    // JavaSpiderRuntime 的 detail 缓存）。当前源超时/用户换源时，其它源已就绪，秒开。

    private static readonly SemaphoreSlim PrefetchGate = new(2);   // 与当前源操作共享桥（4 槽），预取最多占 2
    private static readonly HashSet<string> PrefetchedTitles = new(StringComparer.Ordinal);
    private static readonly object PrefetchSync = new();

    private void StartCrossSourcePrefetch(string title)
    {
        var norm = Core.Services.TitleNormalizer.ForSearchQuery(title);
        if (norm.Length < 2) return;
        lock (PrefetchSync)
        {
            if (!PrefetchedTitles.Add(norm)) return;   // 同一部片只预取一轮
        }
        var currentKey = _site?.Key;
        var currentJar = _site?.Jar;
        var candidates = SiteRegistry.Playable
            .Where(x => x.Key != currentKey && x.Searchable)
            // ⚠ 排除与当前源同 jar 的兄弟源（2026-09-27 端口抢占实锤）：csp_*Guard 同 jar 家族的
            //   多个源共享壳内部的约定流服务端口（6678）——预取装载兄弟源会把当前源的流服务顶掉，
            //   播放时其 6678 地址全 0B（播放器「源不受支持」）。兄弟站内容同壳同质、预取收益低；
            //   换源到兄弟站时它自己的装载会抢回端口，无需预取。Jar 字段同 jar 站点为同一 md5 串。
            .Where(x => string.IsNullOrEmpty(x.Jar) || string.IsNullOrEmpty(currentJar) || x.Jar != currentJar)
            // 快源先跑（搜索速度档案）：慢源延后，避免占住预取名额
            .OrderBy(x => CatClawVideo.Core.Providers.JavaSpiderRuntime.LastSearchMs(x.Key) is { } ms
                ? (ms > 8000 ? ms + 30_000 : ms) : 0)
            .Take(8)
            .ToList();
        if (candidates.Count == 0) return;
        DiagLog.Write($"[prefetch] 《{norm}》跨源并行预取启动：{candidates.Count} 站");
        _ = Task.Run(async () =>
        {
            var tasks = candidates.Select(async site =>
            {
                await PrefetchGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var hits = await _provider.SearchAsync(site, norm).ConfigureAwait(false);
                    var match = hits.FirstOrDefault(h => Core.Services.TitleNormalizer.Matches(h.Title, norm));
                    if (match is null) return;
                    var srcs = await _provider.GetPlaySourcesAsync(site, match).ConfigureAwait(false);
                    var eps = srcs.Sum(s => s.Episodes.Count);
                    DiagLog.Write($"[prefetch] {site.Name}《{match.Title}》就绪：{eps} 集，{sw.ElapsedMilliseconds}ms（换源/换线路可秒开）");
                }
                catch { /* 预取失败静默：超时/无结果都不影响当前源 */ }
                finally { PrefetchGate.Release(); }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
            DiagLog.Write($"[prefetch] 《{norm}》跨源预取全部完成");
        });
    }

    // ═══════════════════════ 换源（跨站点搜索同名片） ═══════════════════════

    private bool _switchingSource;

    /// <summary>
    /// 「换源」：拿当前片名去**其它站点**搜一遍，列出搜到的站点供选择；
    /// 选中后跳一个新的 watch 路由（新实例）用那个站点的资源播放。
    ///
    /// <para>为什么用 GoToAsync 而不是在本页就地替换 <c>_site</c>/<c>_item</c>：
    /// 本页的状态全绑在「当前影片 + 当前线路 + 当前集」上（<c>_sources</c> / <c>_episodeRows</c> /
    /// <c>_argsReady</c> 一次性信号 / <c>_loaded</c> 标志 / 播放器实例），
    /// 就地换片要手工重置这些，漏一个就是诡异状态。新开一个实例最干净 ——
    /// 项目里既有的自动换源（<see cref="MaybeAutoSwitchSourceAsync"/>）走的也是这条路。</para>
    /// </summary>
    private async void OnSwitchSourceClicked(object? sender, EventArgs e)
    {
        if (_switchingSource) return;

        var title = (TitleLabel.Text ?? string.Empty).Trim();
        if (title.Length == 0) { await ShowTipAsync("还没有片名，无法换源"); return; }

        _switchingSource = true;
        try
        {
            // 直接跳搜索页做跨站搜索（URL 里带 q，页面会自动开搜）。
            //
            // 为什么不自建搜索 + 选站点弹窗：搜索页本来就有跨站并行搜索、站点筛选条、
            // 结果分站显示、点结果即进观看页 —— 一套能力重写一遍只会更差，
            // 而且用户对那个界面已经熟（2026-09-19 用户明确要求「还不如直接跳转搜索页」）。
            // 查询词清洗过再带过去：年份/括号备注/更新集数都会让跨站搜索一条不中。
            // 清洗后太短就退回原标题（别把「2012」这种纯数字片名搜成空）。
            var q = Core.Services.TitleNormalizer.ForSearchQuery(title);
            if (q.Length < 2) q = title;
            await Shell.Current.GoToAsync($"search?q={Uri.EscapeDataString(q)}");
        }
        catch (Exception ex)
        {
            await ShowTipAsync($"打开搜索失败：{ex.Message}");
        }
        finally
        {
            _switchingSource = false;
        }
    }

    /// <summary>把异常消息压成一行可读原因（VerifyError 之类自带多行字节码 dump，不能整段进提示）</summary>
    private static string ReasonOf(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "请换集或换线路";
        var line = message.Split('\n')[0].Trim();
        return line.Length > 80 ? line[..80] + "…" : line;
    }

    /// <summary>把 Referer/UA 兜底成播放器请求头字典（Headers 未提供时）</summary>
    private static Dictionary<string, string>? PlayRequestHeaders(PlayRequest play)
    {
        var h = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(play.Referer)) h["Referer"] = play.Referer;
        if (!string.IsNullOrEmpty(play.UserAgent)) h["User-Agent"] = play.UserAgent;
        return h.Count > 0 ? h : null;
    }

    private void ShowBuffering(bool on) => BufferingIndicator.IsVisible = on;

    // ═══════════ 缓冲进度指示（圆环 + 中央百分比） ═══════════
    //
    // 语义（用户确认）：百分比 = 「从起点到目标位置」的缓冲完成度。
    //   · 快进到未缓冲区域：起点 = 快进前的位置，目标 = 快进后的位置，
    //     前沿（BufferedFrontier，**未**与播放位置取 max 的原始值）从起点往后追 → 0%→100%。
    //     若用 BufferedPosition（已抬到 position）会恒等 100%，指示器立刻消失，故必须用前沿。
    //   · 进入页面/起播：没有明确的「目标位置」（播放器自己的缓冲策略决定何时开播），
    //     按「起播所需的典型缓冲量」推进；这个是启发式，见 StartupBufferSeconds。
    //   · 解析中 / 时长未知 / 拿不到前沿：退化为不确定态旋转弧（原转圈行为）。

    /// <summary>本次缓冲的开始时刻（用于「等太久就切旋转弧」的判定）。</summary>
    private DateTime _bufferStartUtc = DateTime.UtcNow;

    /// <summary>起播缓冲的参考量：进度环的分母（只用于显示，不影响播放时机）。</summary>
    private const double StartupBufferSeconds = 8.0;

    /// <summary>超过这个时长且连续可播量几乎没涨 → 切回旋转弧，避免挂着不动的数字像死机。</summary>
    private const double LongWaitSeconds = 25.0;

    /// <summary>上次采样的播放位置（判断「是否真的在播」）。</summary>
    private double _bufferLastPos = -1;

    /// <summary>已确认播放位置在推进（画面真的在播）。用于压制 MF 对磁力流的 Buffering 误报。</summary>
    private bool _playbackAdvancing;

    /// <summary>把缓冲指示切到不确定态（解析中 / 时长未知：画旋转弧、不显示百分比）。</summary>
    private void ShowBufferingIndeterminate(bool on)
    {
        if (on) BufferRing.IsIndeterminate = true;
        ShowBuffering(on);
    }

    /// <summary>声明「即将开始一次缓冲」：显示指示器并把进度归零重新计时。</summary>
    private void BeginBuffering(double anchorSeconds = -1, double targetSeconds = -1)
    {
        _ = anchorSeconds;
        _ = targetSeconds;
        _bufferStartUtc = DateTime.UtcNow;
        _playbackAdvancing = false;
        _bufferLastPos = -1;          // 重置采样哨兵：重新积累「位置推进」证据
        BufferRing.IsIndeterminate = false;
        BufferRing.Progress = 0;
        ShowBuffering(true);
    }

    /// <summary>
    /// 裁决缓冲指示器的显隐。
    ///
    /// <para><b>判据一（磁力路，权威）</b>：<see cref="VideoPlayerView.IsWaitingForData"/> ——
    /// 磁力流经宿主的读前缓存代理，代理精确知道「有没有读者顶到缓存前沿等数据」。这是真正
    /// 的「在缓冲」，不需要任何估算。</para>
    ///
    /// <para><b>判据二（兜底）</b>：位置推进。直链路没有代理信号；且磁力路上 MF 的
    /// <c>PlaybackState</c> 会在**画面正常播放时仍报 Buffering**（2026-09-18 用户实测：
    /// 视频在播、中央却一直挂「91%」），所以不能用它。</para>
    /// </summary>
    private void TickBufferingIndicator()
    {
        var pos = Player.Position.TotalSeconds;
        var dur = Player.Duration.TotalSeconds;

        // 判据一（权威，磁力路）：代理说读者顶到缓存前沿等数据 = 确凿地在缓冲。
        // ⚠ 这一条必须**无条件**检查（不能因为指示器当前隐藏就跳过）：播放中途断粮
        //   正是磁力最常见的情形，那时指示器需要被**重新唤起**。
        var waiting = Player.IsWaitingForData;

        // 判据二（兜底）：位置真的往前走了（且不是拖动引起的跳变）→ 已经在播。
        // ⚠ `_bufferLastPos >= 0` 不可省：初值是 -1（哨兵），否则首帧 pos=0 会被当成
        //   「从 -1 推进到 0」而误判为已在播放，起播指示器瞬间消失。
        var advancing = dur > 0 && _bufferLastPos >= 0
                        && pos > _bufferLastPos + 0.15
                        && pos - _bufferLastPos < 5.0      // 排除 seek 跳变
                        && !_seeking;
        _bufferLastPos = pos;

        if (waiting)
        {
            _playbackAdvancing = false;
            if (!BufferingIndicator.IsVisible) BeginBuffering();   // 中途断粮 → 重新显示
            return;
        }

        if (advancing)
        {
            _playbackAdvancing = true;          // 压制 MF 的 Buffering 误报
            if (BufferingIndicator.IsVisible)
            {
                BufferRing.IsIndeterminate = false;
                BufferRing.Progress = 1;
                ShowBuffering(false);
            }
        }
    }

    /// <summary>
    /// 刷新缓冲百分比 = 「播放点往后还有多少**连续可播**数据」朝起播所需量推进。
    ///
    /// <para><b>为什么是这个量（2026-09-18~19 用户实测，连续踩了三个坑）</b>：</para>
    /// <list type="number">
    /// <item>最初用「已下载字节比例 × 总时长」——磁力是**乱序 P2P 下载**，整片下到 95%
    ///   也不代表当前位置往后连续可播，实测快进后百分比直接跳到 100% 卡死。</item>
    /// <item>改用「等待时长」估算——数字在动但与实际无关，仅供观感。</item>
    /// <item>最终：改用读前缓存代理的 <c>ReaderAheadBytes</c>（从最慢读者位置到缓存前沿的
    ///   连续字节数，见 <see cref="VideoPlayerView.BufferedFrontier"/>）。
    ///   它是**诚实且单调**的：引擎供得上就涨，供不上就停 —— 这才是「还要缓冲多久」的真答案。
    ///   直链路也走同一公式（MF 的 BufferedRanges 同样是连续可播末端）。</item>
    /// </list>
    ///
    /// <para>等太久（>25s）说明引擎抢不到数据，再挂个不动的百分比只会像死机 → 切旋转弧。</para>
    /// </summary>
    private void UpdateBufferProgress()
    {
        if (!BufferingIndicator.IsVisible) return;

        var dur = Player.Duration.TotalSeconds;
        if (dur <= 0)
        {
            BufferRing.IsIndeterminate = true;   // 还没读到元数据
            return;
        }

        var pos = Player.Position.TotalSeconds;
        var frontier = Player.BufferedFrontier.TotalSeconds;

        // 播放点往后的连续可播时长（magnet 走 ReaderAheadBytes、直链走 BufferedRanges，
        // 平台层已统一成「连续可播末端」，这里不区分）
        var ahead = frontier - pos;
        if (ahead < 0) ahead = 0;

        // 等太久且几乎没有前进 → 引擎抢不到数据，切旋转弧（别挂着不动的数字）
        var waited = (DateTime.UtcNow - _bufferStartUtc).TotalSeconds;
        if (waited > LongWaitSeconds && ahead < 1.0)
        {
            BufferRing.IsIndeterminate = true;
            return;
        }

        // 分母：起播所需典型缓冲量（只用于显示，不影响播放时机）
        var need = Math.Max(1.0, Math.Min(dur, StartupBufferSeconds));
        BufferRing.IsIndeterminate = false;
        BufferRing.Progress = Math.Clamp(ahead / need, 0, 0.99);
    }

    /// <summary>线路展示名兼容映射：存量静态源数据里的"磁力下载"统一显示为"磁力播放"（点击即 BT 流式播放）</summary>
    private static string DisplayNameFor(string name) =>
        name == "磁力下载" ? "磁力播放" : name;

    private void OnBackTapped(object? sender, TappedEventArgs e) => Shell.Current.GoToAsync("..");

    private DateTime _lastSurfaceTapTime = DateTime.MinValue;
    private System.Threading.CancellationTokenSource? _singleTapCts;

    private void OnSurfaceTapped(object? sender, TappedEventArgs e)
    {
        // 单击 = 控制条显隐切换（延迟 300ms 执行，给双击留判定窗口）；
        // 双击 = 取消单击动作，切换播放/暂停（2026-09-11 用户要求：
        // 原先单击即切播放，翻控制层时总误触暂停）。
        var now = DateTime.Now;
        if ((now - _lastSurfaceTapTime).TotalMilliseconds <= 300)
        {
            _lastSurfaceTapTime = DateTime.MinValue;
            _singleTapCts?.Cancel();
            _singleTapCts = null;
            OnPlayPauseClicked(sender, e);
            return;
        }

        _lastSurfaceTapTime = now;
        _singleTapCts?.Cancel();
        _singleTapCts = new System.Threading.CancellationTokenSource();
        var cts = _singleTapCts;
        Task.Run(async () =>
        {
            try { await Task.Delay(300, cts.Token); }
            catch (TaskCanceledException) { return; }
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (cts.IsCancellationRequested) return;
                // 单击 = 显隐**切换**（2026-10-03 用户要求）：可见则收起，隐藏则唤出。
                // 唤出后的自动隐藏（播放中 3s）保持不变；只是不再由鼠标移动触发唤出。
                ToggleControls();
            });
        });
    }

    private IDispatcherTimer? _progressSaveTimer;

    /// <summary>播放中每 5s 兜底落库一次（切线路/切集/拖进度条/暂停均已即时保存）</summary>
    private void StartProgressAutoSave()
    {
        _progressSaveTimer ??= Dispatcher.CreateTimer();
        _progressSaveTimer.Interval = TimeSpan.FromSeconds(5);
        _progressSaveTimer.Tick -= OnProgressSaveTick;
        _progressSaveTimer.Tick += OnProgressSaveTick;
        _progressSaveTimer.Start();
    }

    private void OnProgressSaveTick(object? sender, EventArgs e)
    {
        if (!_playing) return;
        _playback.SaveProgress(Player.Position.TotalSeconds, Player.Duration.TotalSeconds);
    }

    private void OnPlayPauseClicked(object? sender, EventArgs e)
    {
        if (_playing)
        {
            Player.Pause();
            _playing = false;
            // 暂停即落库：切走/杀进程也不丢进度
            _playback.SaveProgress(Player.Position.TotalSeconds, Player.Duration.TotalSeconds);
        }
        else
        {
            Player.Play();
            _playing = true;
        }
        UpdatePlayIcon();

        // 动作后控制层保持可见：暂停时常驻，播放中则 3s 后隐藏
        ShowControls();
        RestartControlsHideTimer();
    }

    /// <summary>简介展开/收起</summary>
    private void OnDescToggleTapped(object? sender, TappedEventArgs e)
    {
        _descExpanded = !_descExpanded;
        DescLabel.MaxLines = _descExpanded ? int.MaxValue : 2;
        DescToggle.Text = _descExpanded ? "收起 ▴" : "展开 ▾";
    }

    /// <summary>收藏/取消收藏（VideoDatabase favorites 表，按 sourceKey+itemId 查重）</summary>
    private async void OnFavoriteClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(_item.SourceKey) || string.IsNullOrEmpty(_item.Id))
        {
            await ShowTipAsync("该影片暂不支持收藏");
            return;
        }
        try
        {
            var existing = await _db.FindFavoriteAsync(_item.SourceKey, _item.Id);
            if (existing != null)
            {
                await _db.RemoveFavoriteAsync(existing);
                FavoriteButton.Text = "收藏";
                await ShowTipAsync("已取消收藏");
            }
            else
            {
                await _db.AddFavoriteAsync(_item);
                FavoriteButton.Text = "已收藏";
                await ShowTipAsync("已加入收藏");
            }
        }
        catch
        {
            await ShowTipAsync("收藏操作失败");
        }
    }

    /// <summary>进入页面时回显收藏状态</summary>
    private async Task LoadFavoriteStateAsync()
    {
        if (string.IsNullOrEmpty(_item.SourceKey) || string.IsNullOrEmpty(_item.Id)) return;
        try
        {
            var existing = await _db.FindFavoriteAsync(_item.SourceKey, _item.Id);
            FavoriteButton.Text = existing != null ? "已收藏" : "收藏";
        }
        catch { }
    }

    /// <summary>分享当前播放链接</summary>
    private async void OnShareClicked(object? sender, EventArgs e)
    {
        var url = _currentEpisode?.Url ?? "";
        if (url.Length == 0) return;
        try
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Share.RequestAsync(
                new Microsoft.Maui.ApplicationModel.DataTransfer.ShareTextRequest
                {
                    Title = _item.Title,
                    Text = $"{_item.Title} · {_currentEpisode?.Name}\n{url}",
                });
        }
        catch { }
    }

    private async Task ShowTipAsync(string message)
    {
        try
        {
            await DisplayAlertAsync("提示", message, "确定");
        }
        catch { }
    }

    /// <summary>全屏切换：同一播放器实例原地放大铺满（不新开页面、不重新拉流、进度天然连续）</summary>
    private void OnToggleFullscreenClicked(object? sender, EventArgs e) => SetFullscreen(!_isFullscreen);

    /// <summary>选集面板高度对齐播放框：MaximumHeightRequest 取播放框（Border）的
    /// **实际渲染高度**——名义 340 会因圆角/描边/测量差异留下 ~20dp 落差（2026-09-11 真机实测）。
    /// <para>窗口尺寸变化（最大化/拉伸）后播放器高度会变，必须重新对齐，否则选集栏会停在旧高度
    /// （2026-09-19 用户实测：播放器铺满后选集框还是矮矮一条）。</para></summary>
    private void SyncSidebarHeight()
    {
        try
        {
            // ⚠ 判据用「面板当前的真实宿主」而不是 _sidebarHost 字段：AttachSidebar 内部会先搬移、
            //   再（末尾）更新字段，用字段判断时搬回主区的这一次调用会因字段仍是 Overlay 而被跳过，
            //   导致 MaximumHeightRequest 停在浮层用的「无限高」，选集栏被集列表撑到很高。
            if (SidebarPanel.Parent is null || ReferenceEquals(SidebarPanel.Parent, EpisodesOverlayHost))
                return;   // 在浮层里（或不属于任何宿主）：高度不限，不受播放框约束

            if (PlayerHost.Parent is VisualElement box && box.Height > 0)
                SidebarPanel.MaximumHeightRequest = box.Height;
        }
        catch { }
    }

    /// <summary>主区上边距的原值（首次进全屏时记下，退出时还原）。</summary>
    private Thickness? _mainAreaMargin;

    /// <summary>选集栏的宿主容器（在「主区右列」与「全屏浮层」之间切换）。</summary>
    private enum SidebarHost { Inline, Overlay }

    private SidebarHost _sidebarHost = SidebarHost.Inline;

    /// <summary>
    /// 把选集栏挂到指定宿主。同一个 <see cref="SidebarPanel"/> 实例在两处之间搬移，
    /// 因此集列表、翻页位置、当前集高亮全部原样保留，不重建、不丢状态。
    /// <para>只负责**搬移**，不改变浮层显隐 —— 浮层开关由调用方决定（进入全屏应是干净画面，
    /// 若在这里顺手打开，用户每次进全屏都会被选集栏挡住）。</para>
    /// </summary>
    private void AttachSidebar(SidebarHost host)
    {
        if (_sidebarHost == host) return;
        try
        {
            if (SidebarPanel.Parent is Layout from)
                from.Remove(SidebarPanel);

            if (host == SidebarHost.Overlay)
            {
                // ⚠ 无限制必须写 PositiveInfinity（MAUI 的默认值），**不能写 -1**：
                //   -1 会被当作「最大高度 ≤ -1」把面板压成 0 高度，浮层打开却什么都看不见。
                SidebarPanel.MaximumHeightRequest = double.PositiveInfinity;
                // ⚠ 必须显式设 0 列：XAML 里它是 Grid.Column="1"，搬进浮层宿主（单列 Grid）
                //   后列索引越界 → 元素不参与布局而"消失"。
                Grid.SetColumn(SidebarPanel, 0);
                Grid.SetRow(SidebarPanel, 0);
                EpisodesOverlayHost.Add(SidebarPanel, 0, 0);
            }
            else
            {
                MainArea.Add(SidebarPanel, 1, 0);   // Add 会同时设 Row/Column 附加属性
                SyncSidebarHeight();
            }
            _sidebarHost = host;
        }
        catch (Exception ex)
        {
            DiagLog.Write($"[选集] 全屏浮层挂载失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>退出全屏时把选集栏搬回主区右列并收起浮层。</summary>
    private void RestoreSidebarInline()
    {
        EpisodesOverlay.IsVisible = false;
        AttachSidebar(SidebarHost.Inline);
    }

    /// <summary>点击浮层空白处：关闭选集浮层（保持全屏，不退出）。</summary>
    private void OnEpisodesOverlayBackdropTapped(object? sender, TappedEventArgs e)
    {
        if (_sidebarHost != SidebarHost.Overlay) return;
        EpisodesOverlay.IsVisible = false;
        ShowControls();
    }

    /// <summary>原地全屏：隐藏顶栏/选集/信息区，播放器铺满整页；窗口切 FullScreen（Win）/ 横屏（Android）</summary>
    private void SetFullscreen(bool on)
    {
        _isFullscreen = on;
        TopBarGrid.IsVisible = !on;
        InfoArea.IsVisible = !on;
        RecommendHint.IsVisible = !on;
        ContentStack.Padding = on ? new Thickness(0) : NormalContentPadding;
        ControlBar.IsFullscreen = on;

        // 全屏时把「切换线路」整行**直接隐藏**（2026-10-15 用户要求），并清掉主区上边距：
        //   ① 它占的那一行会在画面上方留出一条背景色空带，视频顶不到屏幕上沿；
        //   ② ⚠ 只切"可见性/边距"，**绝不碰播放器宿主树** —— 上一版把这一行搬进 PlayerHost，
        //      平台视频视图（交换链）在切全屏后沿用旧宽高，画面缩成左上角一小块（已回退）。
        //   非全屏时它照旧显示（切线路就在那儿）。
        RouteBar.IsVisible = !on;
        if (_mainAreaMargin is null) _mainAreaMargin = MainArea.Margin;
        MainArea.Margin = on ? new Thickness(0) : _mainAreaMargin.Value;

        // 全屏时禁用滚动：播放器被撑到整屏高（ApplyPlayerHeight），而它外面套着 ScrollView，
        // 内容高度略超视口时滚轮/手指就能把它滚出去，露出视频以外的空白
        //（2026-09-19 用户实测「全屏还能滚」）。全屏下没有任何需要滚动的内容。
        if (on)
        {
            ContentScroll.Orientation = ScrollOrientation.Neither;
            _ = ContentScroll.ScrollToAsync(0, 0, false);
        }
        else
        {
            ContentScroll.Orientation = ScrollOrientation.Vertical;
        }

        if (on)
        {
            // 进入全屏：**先把选集栏从 MainArea 摘出去**，再收窄列定义 —— 顺序不能反。
            //   MainArea 收窄成单列后，仍留在其中的 SidebarPanel（Grid.Column=1）列索引越界，
            //   MAUI 会把它落到第 0 列 → 选集栏铺满整个播放区（2026-09-19 用户实测「进全屏
            //   直接糊满选集」）。摘到浮层宿主里待命，此时浮层隐藏，画面干净。
            EpisodesOverlay.IsVisible = false;
            AttachSidebar(SidebarHost.Overlay);
            MainArea.ColumnDefinitions =
                new ColumnDefinitionCollection { new ColumnDefinition(GridLength.Star) };
        }
        else
        {
            // 退出全屏：先恢复双列，再把选集栏搬回右列（等布局尺寸稳定后再量高度）
            MainArea.ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(300),
            };
            Dispatcher.StartTimer(TimeSpan.FromMilliseconds(120), () =>
            {
                RestoreSidebarInline();
                return false;
            });
        }
#if WINDOWS
        App.SetWindowFullscreen(on);
#elif ANDROID
        // Android 基准方向已是横屏（MainActivity ScreenOrientation=SensorLandscape），
        // 全屏进出都保持横屏 → 此处不再改方向。
        // （原先退全屏调 ReleaseLandscape() 会切 SensorPortrait，基准改横屏后会把整个 App 掰成竖屏；
        //   切竖屏是播放页旋转按钮的职责。）
        // 全屏时隐藏系统栏（状态栏 + 导航栏），退出全屏恢复
        CatClawVideo.Maui.MainActivity.SetImmersive(on);
#endif

        // 显式重算播放器高度：进/退全屏不改变页面尺寸，OnSizeAllocated 不会触发，
        // 否则全屏后播放器仍停留在 16:9 高度、底部留出大片背景色。
        ApplyPlayerHeight();

        // 切换全屏后唤出控制层；鼠标移出播放框即按 3s 倒计时隐藏
        ShowControls();
    }

#if WINDOWS
    /// <summary>Esc 处理委托与加速键：挂上/卸下必须是同一个实例，故存字段。</summary>
    private Microsoft.UI.Xaml.Input.KeyEventHandler? _escKeyHandler;
    private Microsoft.UI.Xaml.Input.KeyboardAccelerator? _escAccelerator;
    private Microsoft.UI.Xaml.Input.KeyboardAccelerator? _f11Accelerator;   // F11 = 全屏/退出全屏

    /// <summary>
    /// Esc 退出全屏。挂在原生窗口 Content 根元素上，并且**双通道**：
    ///
    /// <list type="bullet">
    /// <item><description><c>KeyDown</c> / <c>PreviewKeyDown</c>：原先的 <c>+=</c> 只在「有焦点元素」
    /// 时事件才会沿焦点链冒泡到根元素 —— 播放页点过画面后焦点可能落在播放器上、甚至根本没有焦点，
    /// Esc 就收不到（2026-10-03 用户实测「全屏按 Esc 退不出去」）。改用
    /// <c>AddHandler(…, handledEventsToo: true)</c>，并把 <c>PreviewKeyDown</c>（自根元素隧道而下）
    /// 一起挂上，焦点在前或者在别处都能命中；</description></item>
    /// <item><description><c>KeyboardAccelerator</c>：框架级加速键，不依赖焦点链，作为兜底。</description></item>
    /// </list>
    ///
    /// <para>两条通道同时命中是安全的：第一次已把 <c>_isFullscreen</c> 置 false，第二次自然空操作。</para>
    /// </summary>
    private void HookEscKey(bool attach)
    {
        try
        {
            var native = (Window?.Handler?.PlatformView as Microsoft.UI.Xaml.Window)
                ?? (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window);
            if (native?.Content is Microsoft.UI.Xaml.UIElement root)
            {
                _escKeyHandler ??= OnPlatformKeyDown;
                root.RemoveHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent, _escKeyHandler);
                root.RemoveHandler(Microsoft.UI.Xaml.UIElement.PreviewKeyDownEvent, _escKeyHandler);
                if (_escAccelerator is not null)
                {
                    root.KeyboardAccelerators.Remove(_escAccelerator);
                    _escAccelerator = null;
                }

                if (_f11Accelerator is not null)
                {
                    root.KeyboardAccelerators.Remove(_f11Accelerator);
                    _f11Accelerator = null;
                }

                if (!attach) return;

                root.AddHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent, _escKeyHandler, true);
                root.AddHandler(Microsoft.UI.Xaml.UIElement.PreviewKeyDownEvent, _escKeyHandler, true);

                _escAccelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = Windows.System.VirtualKey.Escape,
                };
                _escAccelerator.Invoked += OnEscAcceleratorInvoked;
                root.KeyboardAccelerators.Add(_escAccelerator);

                // F11 = 全屏/退出全屏（2026-10-25 加：播放器通用习惯，也方便自动化验证全屏行为）
                _f11Accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = Windows.System.VirtualKey.F11,
                };
                _f11Accelerator.Invoked += (_, args2) =>
                {
                    args2.Handled = true;
                    MainThread.BeginInvokeOnMainThread(() => SetFullscreen(!_isFullscreen));
                };
                root.KeyboardAccelerators.Add(_f11Accelerator);
            }
        }
        catch { }
    }

    private void OnEscAcceleratorInvoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!_isFullscreen) return;
        args.Handled = true;
        MainThread.BeginInvokeOnMainThread(() => SetFullscreen(false));
    }

    private void OnPlatformKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && _isFullscreen)
        {
            e.Handled = true;
            MainThread.BeginInvokeOnMainThread(() => SetFullscreen(false));
        }
    }
#endif

    private void UpdatePlayIcon()
    {
        var icon = _playing ? "ic_pause.png" : "ic_play.png";
        CenterPlayButton.Source = icon;
        ControlBar.IsPlaying = _playing;
        // 中央大键与控件条播放键互斥：播放中隐藏中央键
        CenterPlayButton.IsVisible = !_playing;
    }

    private void UpdateProgress()
    {
        if (_seeking) return;
        ControlBar.SetProgress(Player.Position.TotalSeconds, Player.Duration.TotalSeconds,
            Player.BufferedPosition.TotalSeconds);
    }

    /// <summary>控件条请求跳转（拖拽实时 + 点击）。</summary>
    private void OnSeekRequested(double seconds)
    {
        var total = Player.Duration.TotalSeconds;
        if (total > 0) seconds = Math.Clamp(seconds, 0, total - 1);
        if (seconds < 0) return;

        // 跳向未缓冲区域 → 显示缓冲进度（拖拽中会持续重设锚点，松手后开始推进）
        var from = Player.Position.TotalSeconds;
        if (seconds > Player.BufferedFrontier.TotalSeconds + 0.5)
            BeginBuffering(from, seconds);

        Player.Seek(TimeSpan.FromSeconds(seconds));
        ControlBar.SetProgress(seconds, total);
    }

    /// <summary>
    /// 选集按钮。
    /// <para>全屏态：切换**选集浮层**显隐（此前只是退出全屏，等于全屏下无法选集 —— 2026-09-19 用户反馈）。
    /// 非全屏态：选集栏本就常驻，这里只把控制层唤出，不做多余动作。</para>
    /// </summary>
    private void ToggleFullscreenForEpisodes()
    {
        if (_isFullscreen)
        {
            if (EpisodesOverlay.IsVisible)
            {
                EpisodesOverlay.IsVisible = false;   // 已开 → 收起
            }
            else
            {
                // 顺序要紧：**先**让浮层可见，**再**把面板搬进来。
                // 反过来（先搬进隐藏容器）宿主尺寸为 0，面板会以 0 高度完成测量而不可见。
                EpisodesOverlay.IsVisible = true;
                AttachSidebar(SidebarHost.Overlay);
            }
        }
        ShowControls();
    }

    /// <summary>
    /// 控件条副标题：集名 · 线路名（无集名时只显示线路）。
    /// <paramref name="resolvedTitle"/> 为解析出的**真实文件名**（磁力时是种子内文件名，
    /// 与站点给的打包名不同）；传入时以它为准，让用户看到正在播的具体文件。
    /// </summary>
    private void UpdateControlBarSubtitle(VodEpisode? episode, string? resolvedTitle = null)
    {
        var route = _currentSourceIndex >= 0 && _currentSourceIndex < _sources.Count
            ? DisplayNameFor(_sources[_currentSourceIndex].Name)
            : string.Empty;

        var ep = !string.IsNullOrWhiteSpace(resolvedTitle) ? resolvedTitle!.Trim() : episode?.Name?.Trim();

        ControlBar.Subtitle = string.IsNullOrEmpty(ep)
            ? route
            : string.IsNullOrEmpty(route) ? ep : $"{ep} · {route}";
    }

    private void OnSeekStarted(object? sender, EventArgs e)
    {
        // 拖动进度中：控制层常驻，倒计时作废
        _seeking = true;
        _controlsHideTimer?.Stop();
    }

    private void OnSeekCompleted(object? sender, EventArgs e)
    {
        // 拖动结束**立即落库**（不等 5s 定时）；seek 已在 SeekRequested 中实时完成
        _playback.SaveProgress(Player.Position.TotalSeconds, Player.Duration.TotalSeconds);
        _seeking = false;

        // 松手后重新开始 3s 倒计时
        RestartControlsHideTimer();
    }

    // ════════════════ 控制层自动隐藏 ════════════════

    /// <summary>显示控制层并取消倒计时（页面自身动作调用：起播/换集/拖动/进出全屏等）</summary>
    private void ShowControls()
    {
        _controlsHideTimer?.Stop();
        SetControlsVisible(true);
    }

    /// <summary>
    /// 单击画面时的显隐切换：可见 → 立刻收起；隐藏 → 唤出。
    ///
    /// <para>唤出后**仍然照旧自动隐藏**（播放中 3s，见 <see cref="CanAutoHideControls"/>）——
    /// 2026-10-03 改的只是唤出方式（鼠标移入/移动不再弹出），不是把自动隐藏去掉。</para>
    /// </summary>
    private void ToggleControls()
    {
        if (_locked) return;
        if (ControlBar.IsVisible)
        {
            _controlsHideTimer?.Stop();   // 手动收起：作废倒计时
            SetControlsVisible(false);
        }
        else
        {
            ShowControls();
            RestartControlsHideTimer();
        }
    }

    /// <summary>从当前时刻起重新计时 3s（鼠标移出播放框 / 手指离开 / 拖动结束时调用）</summary>
    private void RestartControlsHideTimer()
    {
        _controlsHideTimer?.Stop();
        if (CanAutoHideControls()) _controlsHideTimer?.Start();
    }

    /// <summary>仅"播放中且非拖动"才自动隐藏——暂停/拖动时常驻，否则进度条与时长都看不见。
    /// <para>2026-10-03 调整的只是**唤出方式**（鼠标移入不再弹出，改为单击切换），自动隐藏保持原样：
    /// 单击唤出后仍按「播放中 3s」收起，再次单击也能立刻收起。</para></summary>
    /// <summary>QA/自动化用：CATCLAW_CONTROLS_PIN=1 时控件常驻不自动隐藏。
    /// <para>为什么需要它：控件条播放中 3 秒自动隐藏，而自动化点击是"盲点"——点一次可能是"唤出"也可能是"收起"，
    /// 导致「音画」按钮在自动化里永远点不到（2026-10-19 实测反复点空，还误触了长按倍速）。</para></summary>
    private static readonly bool ControlsPinned =
        Environment.GetEnvironmentVariable("CATCLAW_CONTROLS_PIN") == "1";

    private bool CanAutoHideControls() => !ControlsPinned && _playing && !_seeking;

    private void HideControlsIfIdle()
    {
        if (CanAutoHideControls()) SetControlsVisible(false);
    }

    /// <summary>
    /// 控制层显隐：只切换子元素，ControlsOverlay 本身常驻不隐藏。
    /// 该层承载指针手势与画面点击，若整体隐藏则手势随之失效，控件层将无法被再次唤出。
    /// </summary>
    private void SetControlsVisible(bool on)
    {
        // 锁定中：控件层一律不出现，只留那枚「解锁」角标（对位 TVBox play_lock）
        if (_unlockChip is not null) _unlockChip.IsVisible = _locked;
        if (_locked) on = false;
        ControlBar.IsVisible = on;
        // ★ 左上角状态浮层与控件条同生共死（2026-10-18 用户要求：跟随底部播放控件的状态出现和消失）
        // 状态浮层只在 Windows 有实现（WatchPage.Stats.cs 整个文件在 #if WINDOWS 内）→ 调用也要同条件，
        // 否则 Android 目标编译报 CS0103（2026-10-22 清理时发现：Android 端长期是坏的）。
#if WINDOWS
        SyncStatsOverlay(on);
#endif
        // 中央大键与控件条播放键互斥：播放中不显示中央键（否则出现两个「暂停」）
        CenterPlayButton.IsVisible = on && !_playing;
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    /// <summary>右侧选集栏行模型（IsCurrent 驱动高亮）</summary>
    public sealed class EpisodeRow(int index, string name) : INotifyPropertyChanged
    {
        public int Index { get; } = index;
        public string Name { get; } = name;

        private bool _isCurrent;
        public bool IsCurrent
        {
            get => _isCurrent;
            set
            {
                if (_isCurrent == value) return;
                _isCurrent = value;
                CurrentChanged?.Invoke();
            }
        }

        /// <summary>高亮样式刷新回调（MAUI 无双向样式绑定，代码后置挂接）</summary>
        public event Action? CurrentChanged;

        // 刷新实际走 CurrentChanged 直接回调；这里显式实现接口只是为了满足 INotifyPropertyChanged，
        // 显式实现不会产生「事件从未使用」警告，也不占用公开 API。
        event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
        {
            add { }
            remove { }
        }
    }
}
