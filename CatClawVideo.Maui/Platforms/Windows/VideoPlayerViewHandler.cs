using CatClawVideo.Maui.Controls;
using TrackLang = CatClawVideo.Maui.Services.TrackLang;
using Microsoft.Maui.Handlers;
using MediaPlayer = global::Windows.Media.Playback.MediaPlayer;
using MediaPlaybackSession = global::Windows.Media.Playback.MediaPlaybackSession;
using MediaPlaybackState = global::Windows.Media.Playback.MediaPlaybackState;
using MediaPlayerError = global::Windows.Media.Playback.MediaPlayerError;

#if WINDOWS
namespace CatClawVideo.Maui.Platforms.Windows;

/// <summary>
/// Windows 播放器 Handler：WinUI MediaPlayerElement + MediaPlayer（支持 HLS/mp4）。
/// 请求头暂忽略（直链场景无防盗链需求；TVBox 源阶段如需再换 HttpClient 流方案）。
/// <para>2026-10-03：PlatformView 换成 Grid 容器（MPE + 可选的 libmpv 渲染面板共存）。
/// 杜比视界片源（mp4 dvcc/dvv 配置盒）走 libmpv 后端（<see cref="Mpv.MpvVideoBackend"/>，
/// RPU tone-map 正确出 SDR）；其余路径原样 FFmpegInteropX/MF，行为不变。</para>
/// </summary>
public class VideoPlayerViewHandler : ViewHandler<VideoPlayerView, Microsoft.UI.Xaml.Controls.Grid>,
    IVideoPlayerImplementation
{
    private MediaPlayer? _mediaPlayer;
    private Microsoft.UI.Xaml.Controls.MediaPlayerElement? _mpe;

    /// <summary>
    /// 上一轮播放器（**故意不随页面销毁**）。
    ///
    /// <para>2026-10-03 取证：退出播放页后进程会以 stowed exception(0xc000027b) 死掉，原生栈为
    /// <c>CoreMessagingXP!DispatcherQueue::DeferInvokeCallback → combase!RoFailFastWithErrorContextInternal2</c>
    /// —— "未观察到的异步失败"。失败码是 E_ABORT(80004004)/E_FAIL(80004005)，正是"操作被中止"语义：
    /// 我们在页面销毁时 <c>MediaPlayer.Dispose()</c>，把它**自己正在飞的异步操作**掐断了，
    /// 失败随后落在 WinUI 的延迟回调里 → fail-fast（托管层完全看不到）。
    /// 故：页面退出**只停流+净源+解绑事件**，播放器留到下一次建播放器时再释放（那时旧元素早已不在树上）。</para>
    /// </summary>
    private static MediaPlayer? _retiredPlayer;   // 类型别名见文件头 using MediaPlayer = Windows.Media.Playback.MediaPlayer
    private Mpv.MpvRenderControl? _mpvRender;
    private Mpv.MpvVideoBackend? _mpvBackend;
    /// <summary>非 null 时接口方法全部转发给它（当前 = mpv 后端）。</summary>
    private IVideoPlayerImplementation? _delegate;
    /// <summary>当前播放用的是不是 mpv 内核（状态浮层用它判断数值可信度）。</summary>
    public static bool ActiveKernelIsMpv { get; private set; }

    /// <summary>MF/FFmpegInteropX 内核下的真实视频信息（浮层用）。
    /// <para>2026-11-04：mpv 已不随包（安装包瘦身），浮层原来只从 mpv 读 → MF 内核永远只有占位符。
    /// 这里在 FFmpeg 源就绪后从 <c>VideoStreams</c> 取真实分辨率/编码（FFmpegInteropX 暴露）。</para></summary>
    public static string MfVideoBrief { get; private set; } = "";

    /// <summary>源帧率（FFmpegInteropX VideoStreamInfo.FramesPerSecond；0 = 未知）。</summary>
    public static double MfVideoFps { get; private set; }

    /// <summary>源码率 bit/s（VideoStreamInfo.Bitrate；0 = 未知）。用于把"缓存秒数增速"换算成 MB/s。</summary>
    public static double MfVideoBitrateBps { get; private set; }

    private bool _mpvInitialized;   // mpv 实例只初始化一次（Initialize 失败会回落 MPE）
    private string? _mpvFailedUrl;  // 本次会话里 mpv 打不开（起播无视频帧）的 URL → 直接走 MF
    /// <summary>本次会话里 mpv 一帧视频都解不出来的**域名**集合。
    /// <para>2026-10-27 用户报「画面停在第 0 秒片头 + 一直加载中 + 自动换线」时复现定位：
    /// 夸克直链这类线路 mpv 会「成功 loadfile + 渲染调用 rc=0」但 <c>video-params</c> 始终无效
    /// （没解出任何视频帧），以前要等满 25 秒才回落 MF；而换线后是同域名的新 URL，
    /// 又会重新白等一轮 —— 用户体感就是「卡 25 秒 → 莫名换线 → 再卡 25 秒」。
    /// 记住域名后，同一会话里同域名的后续 URL 直接走 MF，不再重复踩坑。</para></summary>
    private readonly HashSet<string> _mpvFailedHosts = new(StringComparer.OrdinalIgnoreCase);
    private int _mpvWatchdogGen;    // 看门狗代数：换源/重开时作废旧看门狗

    /// <summary>libmpv 后端是否可用：输出目录里有 mpv-2.dll 才启用（不再随包，见 Initialize 注释）。</summary>
    private static bool MpvBackendAvailable() =>
        System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "mpv-2.dll"));

    /// <summary>取 URL 的域名（解析失败返回 null）。用于「mpv 吃不下这个域名」的会话级记忆。</summary>
    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;
    private int _detectionGen;   // DV 探测代数：丢弃过期探测结果
    private global::Windows.System.Display.DisplayRequest? _displayRequest;
    private FFmpegInteropX.FFmpegMediaSource? _interop;
    private int _sourceGen;   // 源切换代数：丢弃慢创建的过期 FFmpeg 源
    private static bool _ffmpegLogInit;

    /// <summary>FFmpeg 内部日志桥到 bt.log（只警告以上；排音画/ demux 问题时改 Info）。</summary>
    private static void EnsureFfmpegLogging()
    {
        if (_ffmpegLogInit) return;
        _ffmpegLogInit = true;
        try
        {
            // ⚠ Debug 级会逐 NAL 刷日志（DV 流几分钟 170MB，13:09 实测 bt.log 失控）——常态 Warning
            FFmpegInteropX.FFmpegInteropLogging.SetLogLevel(FFmpegInteropX.LogLevel.Warning);
            FFmpegInteropX.FFmpegInteropLogging.SetLogProvider(new FfmpegLogBridge());
        }
        catch { }
    }

    private sealed class FfmpegLogBridge : FFmpegInteropX.ILogProvider
    {
        public void Log(FFmpegInteropX.LogLevel level, string message) =>
            Maui.Services.BtFileLog.Write($"[ffmpeg:{level}] {message}");
    }

    public VideoPlayerViewHandler() : base(ViewHandler.ViewMapper)
    {
    }

    protected override Microsoft.UI.Xaml.Controls.Grid CreatePlatformView()
    {
        var grid = new Microsoft.UI.Xaml.Controls.Grid
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black),
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch,
        };
        _mpe = new Microsoft.UI.Xaml.Controls.MediaPlayerElement
        {
            AutoPlay = false,
            AreTransportControlsEnabled = false,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch,
        };
        grid.Children.Add(_mpe);
        return grid;
    }

    protected override void ConnectHandler(Microsoft.UI.Xaml.Controls.Grid platformView)
    {
        base.ConnectHandler(platformView);

        // 释放上一轮留下的播放器：此刻它对应的 MediaPlayerElement 早已不在可视树上，
        // 不会再有延迟回调访问它 → 在"元素已消失"的安全时机释放（见 _retiredPlayer 注释）。
        if (_retiredPlayer is { } old)
        {
            _retiredPlayer = null;
            try { old.Dispose(); DiagLog.Write("[player→] 已释放上一轮播放器"); }
            catch (Exception ex) { DiagLog.Write($"[player→] 释放上一轮播放器失败：{ex.GetType().Name}"); }
        }

        _mediaPlayer = new MediaPlayer();
        _mediaPlayer.MediaOpened += OnMediaOpened;
        _mediaPlayer.MediaFailed += OnMediaFailed;
        _mediaPlayer.MediaEnded += OnMediaEnded;
        _mediaPlayer.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;

        _mpe!.SetMediaPlayer(_mediaPlayer);

        VirtualView.Implementation = this;

        // 应用 View 层已设置的属性（Source 可能已在 Handler 连接前赋值）
        var impl = (IVideoPlayerImplementation)this;
        impl.SetVolume(VirtualView.Volume);
        impl.SetAspect(VirtualView.Aspect);
        _decoderMode = VirtualView.DecoderMode;   // 要在首次 SetSource 前就位（解码器创建期决定）
        impl.KeepScreenOn(VirtualView.ShouldKeepScreenOn);
        if (!string.IsNullOrEmpty(VirtualView.Source))
            impl.SetSource(VirtualView.Source, VirtualView.Headers);
    }

    protected override void DisconnectHandler(Microsoft.UI.Xaml.Controls.Grid platformView)
    {
        DiagLog.Write("[player→] DisconnectHandler 开始");
        VirtualView.Implementation = null;
        _delegate = null;
        ActiveKernelIsMpv = false;   // 切回 MF：浮层不能再读 mpv 的数值
        try { _mpvBackend?.Dispose(); } catch { }
        _mpvBackend = null;
        try
        {
            if (_mpvRender != null)
            {
                // ⚠ 顺序铁律：mpv_render_context_free 需要 GL 上下文存活（backend.Dispose 在上面
                //   已先做），这里才销毁 GL 资源——反过来就是退出播放闪退（13:02 实测）。
                _mpvRender.DisposeAll();
                platformView.Children.Remove(_mpvRender);
            }
        }
        catch { }
        _mpvRender = null;
        CloseInterop();

        // ★ 顺序铁律（2026-10-03 WinDbg 实测根因，勿调换）：
        //   必须**先让 MediaPlayerElement 离开可视树**，再 Dispose MediaPlayer。
        //   原实现是先 Dispose 播放器、再由 base.DisconnectHandler 摘元素 —— 元素在被摘掉
        //   之前仍会向 UI 线程投递原生延迟回调，回调访问已销毁的播放器 → HRESULT 失败
        //   （E_FAIL 80004005 / E_ABORT 80004004，两次抓到不同码）→ WinUI fail-fast
        //   （CoreMessagingXP!Microsoft::UI::Dispatching::DispatcherQueue::DeferInvokeCallback
        //   → combase!RoFailFastWithErrorContextInternal2，异常码 0xc000027b）。
        //   表现：退出播放页后 1~2 秒进程直接消失，托管层（try/catch、全局钩子、日志）
        //   完全看不到 —— 因为它发生在我们代码之外的 WinUI 分发器里。
        try { if (_mpe is not null) _mpe.Source = null; } catch { }
        try { if (_mpe is not null) platformView.Children.Remove(_mpe); } catch { }
        DiagLog.Write("[player→] 元素已离开可视树");

        if (_mediaPlayer != null)
        {
            _mediaPlayer.MediaOpened -= OnMediaOpened;
            _mediaPlayer.MediaFailed -= OnMediaFailed;
            _mediaPlayer.MediaEnded -= OnMediaEnded;
            if (_mediaPlayer.PlaybackSession != null)
                _mediaPlayer.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
            // ★ 不再在这里 Dispose（见 _retiredPlayer 注释）：Dispose 会中止播放器正在飞的
            //   异步操作，失败落进 WinUI 延迟回调 → fail-fast 打死进程。
            //   只做「停 + 净源 + 解绑事件」，对象留给下一次 ConnectHandler 释放。
            try { _mediaPlayer.Pause(); } catch { }
            try { _mediaPlayer.Source = null; } catch { }
            DiagLog.Write("[player→] 已停流并净源（不 Dispose，留给下次建播放器时释放）");
            _retiredPlayer = _mediaPlayer;
            _mediaPlayer = null;
        }
        ReleaseDisplayRequest();

        base.DisconnectHandler(platformView);
    }

    // ═══════════════════ IVideoPlayerImplementation ═══════════════════

    void IVideoPlayerImplementation.SetSource(string? url, IReadOnlyDictionary<string, string>? headers)
    {
        var view = VirtualView;
        if (view == null || _mediaPlayer == null) return;
        _mediaUrl = url;
        _mediaHeaders = headers;
        MfVideoBrief = "";   // 新源：旧的分辨率/编码不能留
        MfVideoFps = 0;
        MfVideoBitrateBps = 0;
        _subtitlePathAdded = null;   // 新源上没有我们那条轨
        // 排障：只记头数量与键名（Cookie/token 的值不能落盘）
        Maui.Services.BtFileLog.Write(headers is { Count: > 0 } hh
            ? $"[player] SetSource 头={hh.Count}个[{string.Join(",", hh.Keys)}]"
            : "[player] SetSource 头=无");

        // 委托模式（mpv 后端接管中）：直接转发，不拆链
        if (_delegate is { } d)
        {
            d.SetSource(url, headers);
            return;
        }

        try
        {
            if (string.IsNullOrEmpty(url))
            {
                _mpe!.Source = null;
                return;
            }
            // 杜比视界探测：命中走 libmpv（RPU tone-map）。探测与起播串行（本地流 <300ms），
            // 换取「DV 源不闪一次错误颜色」；探测失败/超时按非 DV 走原路径，绝不挡播放。
            var gen = ++_detectionGen;
            _ = SetSourceWithDetectionAsync(view, url, headers, gen);
        }
        catch (Exception ex)
        {
            view.RaiseMediaFailed($"加载失败: {ex.Message}");
        }
    }

    /// <summary>DV 探测 → 分流到 libmpv 或传统 MPE 路径。</summary>
    private async System.Threading.Tasks.Task SetSourceWithDetectionAsync(
        VideoPlayerView view, string url, IReadOnlyDictionary<string, string>? headers, int gen)
    {
        try
        {
            // 2026-10-03：libmpv **不再随包**（用户判定「装了也不能播」，115.4MB 死重）。
            //   仅当输出目录里真有 mpv-2.dll 时才启用该后端；缺件一律走 FFmpegInteropX/MF。
            // 2026-10-18（用户要求）：**默认内核换成 libmpv** —— mpv 独有的能力（插帧、
            //   以后的 Anime4K/NIS 超分、gpu-next 缩放）只有走 mpv 才生效，而以前只有 DV 源走它，
            //   普通片源全在 FFmpegInteropX/MF ⇒ 插帧设了也没人执行（实测 12:16 播放日志里一条 [mpv] 都没有）。
            //   DV 探测现在只决定 hwdec（DV 必须软解保 RPU），不再决定「用不用 mpv」；
            //   mpv-2.dll 缺失、或 Initialize/渲染确定性失败时，仍自动回落 MPE（原有兜底不变）。
            //   出问题的逃生门：设置 → 播放 → 播放内核 → 「MF 兼容」。
            var dv = false;
            // ⚠ 必须全限定：本文件里 Services 是基类上的 IServiceProvider 属性，不是命名空间
            // _mpvFailedUrl：这条 URL 上次把 mpv 撞黑了（6 秒无视频帧）→ 直接走 MF，别每次都黑一次
            if (MpvBackendAvailable() && CatClawVideo.Maui.Services.PlayerBackendPrefs.PreferMpv()
                && url != _mpvFailedUrl
                && !_mpvFailedHosts.Contains(HostOf(url) ?? ""))
            {
                dv = Mpv.DolbyVisionDetector.QuickMatch(url)
                     || await Mpv.DolbyVisionDetector.ProbeAsync(url).ConfigureAwait(true);
                if (gen != _detectionGen) return;   // 期间已换源
                ActivateMpv(url, headers, isDolbyVision: dv);
                return;
            }
            if (gen != _detectionGen) return;
            // ⚠ 非 DV 源必须先解除 mpv 接管：_delegate 不清的话接口调用仍转发给 mpv，
            //   而 SetSourceMpe 又开了 FFmpeg/MF —— 双播放器同页面同时解码（13:01 实测）。
            if (_delegate is not null)
                DeactivateMpv();
            SetSourceMpe(view, url, headers);
        }
        catch (Exception ex)
        {
            if (gen == _detectionGen)
                view.RaiseMediaFailed($"加载失败: {ex.Message}");
        }
    }

    /// <summary>激活 libmpv 后端：建渲染面板 + mpv 实例，接口调用此后全部转发。
    /// isDolbyVision：DV 源强制软解（hwdec=no）——硬解 GPU surface 不携带 RPU，mpv 拿不到
    /// DV 元数据就会把 P5 的 IPT 色彩当 YCbCr 解读（发绿发紫，12:56 实测）。</summary>
    private void ActivateMpv(string url, IReadOnlyDictionary<string, string>? headers, bool isDolbyVision)
    {
        var view = VirtualView;
        if (view is null || PlatformView is null) return;

        CloseInterop();   // 关 FFmpeg 源（若探测前已建）
        _mpe!.Source = null;
        _mpe.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;

        if (_mpvRender is null)
        {
            _mpvRender = new Mpv.MpvRenderControl();
            _mpvRender.RenderFailed += OnMpvRenderFailed;   // GL/interop 确定性失败 → 回落 MPE
            PlatformView.Children.Add(_mpvRender);
        }
        _mpvRender.Visibility = Microsoft.UI.Xaml.Visibility.Visible;

        _mpvBackend ??= new Mpv.MpvVideoBackend(view, _mpvRender);
        _mpvBackend.SetDolbyVision(isDolbyVision);   // Initialize 前定案（hwdec 在创建期生效）
        if (!_mpvInitialized)
        {
            try
            {
                _mpvBackend.Initialize();
                _mpvInitialized = true;   // 首次成功才算激活
                Maui.Services.BtFileLog.Write($"[player] libmpv 内核激活（默认内核；DV={isDolbyVision}）");
            }
            catch (Exception ex)
            {
                Maui.Services.BtFileLog.Write($"[player] libmpv 初始化失败，回落 MPE: {ex.Message}");
                _mpvRender.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                _mpe.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                SetSourceMpe(view, url, headers);
                return;
            }
        }
        _delegate = _mpvBackend;
        ActiveKernelIsMpv = true;    // 状态浮层据此判断数值是否可信（见 MpvVideoBackend.Current 的说明）
        ((IVideoPlayerImplementation)_mpvBackend).SetSource(url, headers);

        // ★ 起播看门狗（2026-10-18）：mpv 能在「只有音频、视频轨立刻 EOF」的流上"成功打开"
        //   （日志 audio=playing / video=eof / 首帧渲染 rc=0），但画面**全黑** —— 同一条流旧内核 MF
        //   能正常出画（夸克代理流实测）。6 秒内没有真视频帧就判定 mpv 吃不下：记住 URL（本次会话
        //   不再对它用 mpv）并回落 MF 重放，用户至少能看到画面。
        StartMpvWatchdog(url);
    }

    /// <summary>mpv 起播看门狗：6 秒内 <see cref="Mpv.MpvVideoBackend.HasVideoFrame"/> 仍为 false
    /// ⇒ 判定这条流 mpv 吃不下 → 走 <see cref="OnMpvRenderFailed"/> 的既有回落链（MF 重放当前源）。</summary>
    private void StartMpvWatchdog(string url)
    {
        var gen = ++_mpvWatchdogGen;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            // 2026-10-19 实测：夸克原画这类线路要十几二十秒才出头一帧，6 秒就判死会把它误判成
            // "视频轨 EOF" ⇒ 无谓地切到 MF（MF 一样喂不动，用户体感就是"20 秒后必卡"）。
            // 放宽到 25 秒：慢源有机会自己跑起来，真死的流仍会回退。
            for (var i = 0; i < 30; i++)   // 30 × 500ms = 15s（2026-10-27：25s 太长，用户体感就是"卡住不动"）
            {
                await System.Threading.Tasks.Task.Delay(500).ConfigureAwait(false);
                if (gen != _mpvWatchdogGen) return;                                     // 已换源/重开
                var backend = _mpvBackend;
                if (backend is null || !ReferenceEquals(_delegate, backend)) return;    // mpv 已不是当前内核
                if (backend.HasVideoFrame) return;                                      // 出画了 → 正常
            }
            if (gen != _mpvWatchdogGen) return;
            _mpvFailedUrl = url;
            // 记住域名（用参数 url，别依赖 _mediaUrl —— 回落链里它可能已被改写）
            var host = HostOf(url);
            if (!string.IsNullOrEmpty(host) && _mpvFailedHosts.Add(host ?? ""))
                Maui.Services.BtFileLog.Write($"[player] 记住 mpv 吃不下的域名：{host}（本次会话后续同域名直接走 MF）");
            void Fallback() => OnMpvRenderFailed("mpv 打开流后 15 秒内没有视频帧（线路太慢，或视频轨提前 EOF / 只有音频）");
            if (_mpvRender?.DispatcherQueue is { } dq && !dq.HasThreadAccess) dq.TryEnqueue(Fallback);
            else Fallback();
        });
    }

    /// <summary>回到 MPE 路径（mpv 不可用回落；当前源非 DV）。</summary>
    private void DeactivateMpv()
    {
        _delegate = null;
        // ★ 2026-11-04：必须同时复位「当前内核=mpv」标志 —— 漏了它，切回 MPE 后
        //   OnMediaFailed 仍按「mpv 期间的残余失败」全部吞掉，导致 MF 真失败也传不上去：
        //   实测「无间兄弟情」卡在 00:00 黑屏、既不换线也不提示（auto-switch 永不触发）。
        ActiveKernelIsMpv = false;
        try { if (_mpvBackend != null) ((IVideoPlayerImplementation)_mpvBackend).Stop(); } catch { }
        if (_mpvRender != null) _mpvRender.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        if (_mpe != null) _mpe.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
    }

    /// <summary>mpv 渲染链路确定性失败（驱动不支持 interop 等）→ 回落 MPE 原路径重开当前源。</summary>
    private void OnMpvRenderFailed(string reason)
    {
        var failedHost = HostOf(_mediaUrl);
        if (!string.IsNullOrEmpty(failedHost) && _mpvFailedHosts.Add(failedHost))
            Maui.Services.BtFileLog.Write($"[player] 记住 mpv 吃不下的域名：{failedHost}（本次会话后续同域名直接走 MF）");
        Maui.Services.BtFileLog.Write($"[player] {reason}，回落 MPE 原路径");
        var url = _mediaUrl;
        var headers = _mediaHeaders;
        _delegate = null;
        _mpvRender = null;   // 丢弃坏面板（DisconnectHandler 的 Release 由集合移除兜底）
        try { _mpvBackend?.Dispose(); } catch { }
        _mpvBackend = null;
        _mpvInitialized = false;
        if (PlatformView != null)
        {
            // WinUI 的 UIElementCollection 没有 RemoveAll（C# 层也没有该扩展）——手动遍历移除
            var stale = PlatformView.Children.OfType<Mpv.MpvRenderControl>().ToList();
            foreach (var c in stale)
                PlatformView.Children.Remove(c);
        }
        _mpe!.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        ActiveKernelIsMpv = false;
        // ★ 2026-11-04：这里原来先 RaiseMediaFailed 再回落 MF —— 上层 WatchPage 一收到失败
        //   就「自动换线」，于是 **还没等 MF 把同一条流放起来，线路已经被切走**（实测多例）。
        //   回落是内部兜底：成功就无声继续，真失败由 MF 的 OnMediaFailed（此时 mpv 已不是当前内核）上报。
        if (!string.IsNullOrEmpty(url) && VirtualView is { } vv)
        {
            Maui.Services.BtFileLog.Write($"[player] {reason} → 原地回落 MF 重放（不换线）");
            SetSourceMpe(vv, url, headers);   // VirtualView 为空 = 页面已销毁，别再喂地址
        }
        else
        {
            VirtualView?.RaiseMediaFailed($"播放失败: {reason}");
        }
    }

    /// <summary>把直连地址包成本地代理地址（127.0.0.1:9978/proxy?url=…&ua=…&referer=…&cookie=…）。
    /// <para>目的：① 代理能统计字节 → 浮层显示真实网络速度；② 请求头统一由代理注入。
    /// 回环地址（jar 代理 / 已经是本代理）原样返回。</para></summary>
    private static string? WrapViaLocalProxy(string? url, IReadOnlyDictionary<string, string>? headers)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        if (u.IsLoopback) return url;
        if (u.Scheme is not ("http" or "https")) return url;
        var sb = new System.Text.StringBuilder();
        sb.Append("http://127.0.0.1:9978/proxy?url=").Append(Uri.EscapeDataString(url));
        if (headers is { Count: > 0 })
        {
            foreach (var kv in headers)
            {
                if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    sb.Append("&ua=").Append(Uri.EscapeDataString(kv.Value));
                else if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                    sb.Append("&referer=").Append(Uri.EscapeDataString(kv.Value));
                else if (kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                    sb.Append("&cookie=").Append(Uri.EscapeDataString(kv.Value));
            }
        }
        return sb.ToString();
    }

    /// <summary>传统路径（原 SetSource 本体）：MF 硬解 / FFmpegInteropX。</summary>
    private void SetSourceMpe(VideoPlayerView view, string? url, IReadOnlyDictionary<string, string>? headers)
    {
        if (view == null || _mediaPlayer == null || _mpe == null) return;

        try
        {
            CloseInterop();
            if (string.IsNullOrEmpty(url))
            {
                _mpe.Source = null;
                return;
            }
            // ★ 2026-11-04：直连源绕一次本地代理 ——
            //   ① 所有字节过我们的代理，浮层才能显示真实「网络速度」（KB/s、MB/s）；
            //   ② UA/Referer/Cookie 由代理统一注入（夸克直链 412 的兜底）。
            //   已是回环地址（jar 自己的代理）不再二次包裹。
            url = WrapViaLocalProxy(url, headers);

            // 强制硬解 = 绕开 FFmpeg，整条流交给 Media Foundation（系统解码器）。
            // 表现差异是真实的：H265/AC3 这类系统没解码器的轨道会失败，而某些 FFmpeg 会花屏的
            // 硬解友好流在这条路上反而顺。
            if (_decoderMode == VideoDecoderMode.Hardware)
            {
                _mpe!.Source = global::Windows.Media.Core.MediaSource.CreateFromUri(new Uri(url));
                ReapplySpeed();
                Maui.Services.BtFileLog.Write("[player] 解码模式=强制硬解 → 走系统 MF（不建 FFmpeg 源）");
                return;
            }

            // 首选 FFmpeg 解码：磁力源的 MKV 音轨多为 E-AC3/DTS，Media Foundation 无对应解码器
            // （表现为视频正常出画、全程无声，实测 dyg7 源 A_EAC3）。音频强制走 FFmpeg 软解，
            // 视频保持默认（D3D11 硬解优先）。FFmpeg 打不开/超时 → 回落原生 MF 路径。
            // 创建是异步的（元数据级解析），用代数守卫丢弃过期的结果，不阻塞 UI 线程。
            var gen = ++_sourceGen;
            var uri = url;
            _ = SetSourceInteropAsync(view, uri, gen);
        }
        catch (Exception ex)
        {
            view.RaiseMediaFailed($"加载失败: {ex.Message}");
        }
    }

    /// <summary>异步创建 FFmpeg 媒体源并挂到播放器；任何失败回落 MediaSource.CreateFromUri（原生 MF）。</summary>
    private async System.Threading.Tasks.Task SetSourceInteropAsync(VideoPlayerView view, string url, int gen)
    {
        EnsureFfmpegLogging();
        Maui.Services.BtFileLog.Write($"[player] FFmpeg 打开源：{url}");
        try
        {
            // 音频默认策略即满足需求：AAC/MP3 走系统解码器，E-AC3/DTS 等系统没有的编解码自动落到
            // FFmpeg（这正是无声问题的解）；视频保持默认（D3D11 硬解优先）。
            // 内置读前缓冲兜底网络抖动，减少播放器饥饿。
            var config = new FFmpegInteropX.MediaSourceConfig();
            // ★ 绝不能开 ReadAheadBuffer：它会包一层 FFmpegInteropX 自带的 AVIOContext，
            //   其 seek 回调不完整 → avio 判「不可 seek」→ 一切 seek（恢复进度/拖进度条）都退化成
            //   「Soft-seeking by draining」顺序丢读整个未下载区间 → 卡死黑屏 + 反复重开（实测 15:36 会话）。
            //   读前缓冲由宿主 QemuStreamProxy（64MB 窗口）承担，这层是冗余且有害的。
            config.General.ReadAheadBufferEnabled = false;
            // ★ 初始 demux 提速：引擎媒体口按下载节奏节流（~1MB/s），FFmpeg 默认 probesize 会顺序
            //   拉几十 MB，CreateFromUri 要等 1-2 分钟。MKV（H264/AAC）从 Tracks 头即可识别，
            //   砍小 probesize/analyzeduration 让打开秒级完成；eac3 解码不受影响（音轨信息在头部）。
            config.FFmpegOptions["probesize"] = "3145728";
            config.FFmpegOptions["analyzeduration"] = "2000000";
            // ★ 强制 http 可 seek（默认 -1 探测会误判为不可 seek → 对 Cues 的 seek 退化成
            //   「Soft-seeking by draining 1.9GB」顺序丢读，永远开不了播，实测）。
            config.FFmpegOptions["seekable"] = "1";
            // ★ 短距离 seek 阈值必须设小值：FFmpeg 8.1 http.c 的
            //   「remaining(uint64) <= ffurl_get_short_seek(h)」在底层无 get_short_seek 回调时
            //   返回负数 ENOSYS，被宽化成 uint64 巨数 → 条件恒真 → 任意距离的 seek 都走
            //   「Soft-seeking drain」（把中间所有字节顺序读掉）而不是发新 Range 请求 —— 拖动
            //   seek 也会变成 331MB 级别的假死读。设为 4KB 后大距离 seek 强制重连发 Range。
            config.FFmpegOptions["short_seek_size"] = "4096";
            // ★ 2026-11-04：把播放地址要求的请求头交给 FFmpeg（http 协议的 headers 选项）。
            //   实测夸克直链不带 UA/Referer 时返回 **HTTP 412 Precondition Failed**（玩偶|4K 这类站点的
            //   playerContent 会回直链 + header），以前 headers 只在走宿主代理时才生效 ⇒ 直链必 412。
            if (_mediaHeaders is { Count: > 0 })
            {
                var headerText = new System.Text.StringBuilder();
                foreach (var kv in _mediaHeaders)
                    headerText.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
                config.FFmpegOptions["headers"] = headerText.ToString();
                Maui.Services.BtFileLog.Write("[player] FFmpeg 带上请求头：" + string.Join(",", _mediaHeaders.Keys));
            }
            // ★ 必须开 FastSeek：磁力流 MKV 没有 Cues 索引（文件尾未下载），普通 seek 走
            //   av_seek_frame → matroska_read_seek 无索引直接失败（无 avio 请求、位置弹回）——
            //   实测 16:45 会话：Seek 请求 1415.9s 后零 Range 请求。FastSeek 走
            //   avformat_seek_file 的通用二分搜索（用 Cluster 时间戳 + avio seek 探测），
            //   无索引也能 seek —— ffmpeg CLI 实测同一条流 seek 成功（Range 57MB 处）。
            config.General.FastSeek = true;
            // 强制软解：视频也交给 FFmpeg（默认只把音频交给 FFmpeg、视频走系统 D3D11 硬解）。
            // 用于「硬解花屏/绿屏但软解正常」那类源。
            if (_decoderMode == VideoDecoderMode.Software)
                config.Video.VideoDecoderMode = FFmpegInteropX.VideoDecoderMode.ForceFFmpegSoftwareDecoder;
            // ★ 绝不能对 CreateFromUri 设超时：数据供给被引擎节流，初始化就是要几十秒；
            //   超时放弃的实例仍在后台解码，但 Source 已换成别的——表现为黑屏。等它完成即可。
            var interop = await FFmpegInteropX.FFmpegMediaSource.CreateFromUriAsync(url, config)
                .AsTask().ConfigureAwait(true);
            if (gen != _sourceGen)
            {
                // 期间用户已切源：丢弃过期结果
                try { interop.Dispose(); } catch { }
                Maui.Services.BtFileLog.Write("[player] FFmpeg 源已过期，丢弃");
                return;
            }
            _interop = interop;
            // ★ 2026-11-04：记录真实视频信息（浮层在 MF 内核下也有数可显示）。
            try
            {
                var streams = interop.VideoStreams;
                if (streams is { Count: > 0 })
                {
                    var vs = streams[0];
                    if (vs.PixelWidth > 0 && vs.PixelHeight > 0)
                    {
                        var fps = 0.0;
                        try { fps = vs.FramesPerSecond; } catch { }
                        var bps = 0.0;
                        try { bps = vs.Bitrate; } catch { }
                        MfVideoFps = fps > 0 && !double.IsNaN(fps) && fps < 1000 ? fps : 0;
                        MfVideoBitrateBps = bps > 0 && !double.IsNaN(bps) ? bps : 0;
                        MfVideoBrief = "源 " + vs.PixelWidth + "×" + vs.PixelHeight
                            + (string.IsNullOrEmpty(vs.CodecName) ? "" : " · " + vs.CodecName)
                            + (MfVideoFps > 0 ? " · " + MfVideoFps.ToString("0.##") + "fps" : "");
                        Maui.Services.BtFileLog.Write("[player] " + MfVideoBrief
                            + (MfVideoBitrateBps > 0 ? $" · {MfVideoBitrateBps / 1000.0:0} kbps" : ""));
                    }
                }
            }
            catch { }
            // 用官方推荐的 MediaPlaybackItem 路径（GetMediaStreamSource + CreateFromMediaStreamSource
            // 在部分版本组合下会 E_INVALIDARG）。MediaPlaybackItem 本身就是合法的播放器源。
            _mpe!.Source = interop.CreateMediaPlaybackItem();
            ReapplySpeed();      // 挂上新源会重置速率 → 立即补回
            Maui.Services.BtFileLog.Write("[player] FFmpeg MSS 就绪，已挂到播放器");
        }
        catch (Exception ex)
        {
            if (gen != _sourceGen) return;
            Maui.Services.BtFileLog.Write($"[player] FFmpeg 源创建失败，回落原生 MF：{ex.GetType().Name}: {ex.Message}");
            try
            {
                _mpe!.Source = global::Windows.Media.Core.MediaSource.CreateFromUri(new Uri(url));
                ReapplySpeed();
            }
            catch (Exception ex2) { view.RaiseMediaFailed($"加载失败: {ex2.Message}"); return; }
            Maui.Services.BtFileLog.Write("[player] 已回落原生 MF 源");
        }
    }

    /// <summary>把 View 层当前的倍速补回播放器（换源后 MF 会重置为 1.0）。</summary>
    private void ReapplySpeed()
    {
        var target = VirtualView?.Speed ?? 1.0;
        if (Math.Abs(target - 1.0) < 0.001) return;
        ((IVideoPlayerImplementation)this).SetSpeed(target);
    }

    /// <summary>关闭并释放当前 FFmpeg 媒体源（切源/断开 Handler 时调用）。
    /// ★ 必须先解绑 PlatformView.Source：旧 MediaPlaybackItem 还挂在播放器上时直接 Dispose
    /// interop 会与之冲突，换集时 CreateMediaPlaybackItem 抛 COMException（0x80070057，实测）。</summary>
    private void CloseInterop()
    {
        _sourceGen++;
        _subtitlePathAdded = null;   // 新源上没有我们那条轨了
        var old = _interop;
        _interop = null;
        try { _mpe!.Source = null; } catch { }
        try { old?.Dispose(); } catch { }
    }

    /// <summary>我们加进去的那条外挂字幕轨的名字。</summary>
    private const string SubtitleLabel = "CatClawExt";

    /// <summary>当前已挂到 interop 上的外挂字幕路径（null = 没挂）。</summary>
    private string? _subtitlePathAdded;

    private string? _mediaUrl;
    private IReadOnlyDictionary<string, string>? _mediaHeaders;

    /// <summary>
    /// 外挂字幕（Windows 路）。三处与 Android 不同，都是被实测逼出来的：
    /// <list type="bullet">
    ///   <item><description>偏移走原生 <c>SetSubtitleDelay</c>，<b>不重建源</b>、不打断播放；</description></item>
    ///   <item><description>新加的轨必须重挂 <c>MediaPlaybackItem</c> 才会出现在播放器里；</description></item>
    ///   <item><description><b>关闭只能重开一次不带字幕的源</b> —— FFmpegInteropX 2.1 的 .NET 投影里
    ///   <c>SubtitleTracks</c> / <c>IsDisabled</c> 都不存在（实测 dll 元数据），拿不到「按轨隐藏」，
    ///   而 WinRT 的 <c>MediaPlaybackItem.TimedTextTracks</c> 在本工程引用的投影版本上也没有。
    ///   代价是重开一次源：直链秒级，磁力流较慢，所以只在真的从「有」变「无」时才付。</description></item>
    /// </list>
    /// </summary>
    void IVideoPlayerImplementation.SetExternalSubtitle(string? path, string? mime, double offsetSeconds)
    {
        if (_delegate is { } d) { d.SetExternalSubtitle(path, mime, offsetSeconds); return; }
        var want = string.IsNullOrEmpty(path) ? null : path;

        if (want is null)
        {
            if (_subtitlePathAdded is null) return;   // 本来就没有 → 不折腾源
            _subtitlePathAdded = null;
            ReopenCurrentSource();
            return;
        }

        if (_subtitlePathAdded != want)
        {
            _subtitlePathAdded = want;
            _ = AddSubtitleAndReattachAsync(want, offsetSeconds);
            return;
        }
        // 同一条字幕，只是偏移变了
        TrySetDelay(offsetSeconds);
    }

    async System.Threading.Tasks.Task AddSubtitleAndReattachAsync(string path, double offsetSeconds)
    {
        if (VirtualView == null) return;
        try
        {
            if (_interop is null)
            {
                Maui.Services.BtFileLog.Write("[player] 字幕：FFmpeg 源尚未就绪，本次忽略（换源后 View 层会补挂）");
                return;
            }
            var session = _mediaPlayer?.PlaybackSession;
            var resume = session?.Position ?? TimeSpan.Zero;

            var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenAsync(global::Windows.Storage.FileAccessMode.Read);
            await _interop.AddExternalSubtitleAsync(stream, SubtitleLabel);
            TrySetDelay(offsetSeconds);

            _mpe!.Source = _interop.CreateMediaPlaybackItem();
            if (session is not null) session.Position = resume;
            ReapplySpeed();
            Maui.Services.BtFileLog.Write($"[player] 外挂字幕已挂载（偏移 {offsetSeconds:0.##}s）");
        }
        catch (Exception ex)
        {
            _subtitlePathAdded = null;
            Maui.Services.BtFileLog.Write($"[player] 字幕失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    void TrySetDelay(double seconds)
    {
        try { _interop?.SetSubtitleDelay(TimeSpan.FromSeconds(seconds)); }
        catch (Exception ex) { Maui.Services.BtFileLog.Write($"[player] 字幕延迟设置失败：{ex.Message}"); }
    }

    /// <summary>当前解码模式（创建期生效，改动会重开一次源）。</summary>
    private VideoDecoderMode _decoderMode = VideoDecoderMode.Auto;

    void IVideoPlayerImplementation.SetDecoderMode(VideoDecoderMode mode)
    {
        if (_delegate is { } d) { d.SetDecoderMode(mode); return; }
        if (_decoderMode == mode) return;
        _decoderMode = mode;
        ReopenCurrentSource();
    }

    /// <summary>用同一地址与请求头重开一次源（换字幕形态时用）。</summary>
    void ReopenCurrentSource()
    {
        if (string.IsNullOrEmpty(_mediaUrl)) return;
        ((IVideoPlayerImplementation)this).SetSource(_mediaUrl, _mediaHeaders);
    }

    // ═══════════════════ 轨道枚举与切换 ═══════════════════
    // WinRT 侧三类轨道是三个互不相干的集合，选择机制也不同：
    //   音/视频轨 → MediaPlayback(Audio|Video)TrackList.SelectedIndex（-1 表示交给系统自动选）
    //   字幕轨    → 藏在 TimedMetadataTracks 里，按 Kind 过滤，用 SetPresentationMode(序号, 模式)
    // 注意 AudioTrack/VideoTrack 上**没有** IsSelected（那是 StreamDescriptor 上的），只能问集合的 SelectedIndex。

    IReadOnlyList<VideoTrackInfo> IVideoPlayerImplementation.GetTracks(VideoTrackKind kind)
    {
        if (_delegate is { } d) return d.GetTracks(kind);
        return GetTracksMpe(kind);
    }

    private IReadOnlyList<VideoTrackInfo> GetTracksMpe(VideoTrackKind kind)
    {
        var list = new List<VideoTrackInfo>();
        try
        {
            if (_mpe!.Source is not global::Windows.Media.Playback.MediaPlaybackItem item) return list;
            // 三类集合的索引器都是 IReadOnlyList<T> 的显式实现，转成接口才有 [i]；
            // 但 SelectedIndex / GetPresentationMode 在集合本身上，所以每个分支都要 owner+views 两个变量。

            if (kind == VideoTrackKind.Audio)
            {
                var owner = item.AudioTracks;
                var views = (global::System.Collections.Generic.IReadOnlyList<global::Windows.Media.Core.AudioTrack>)owner;
                for (var i = 0; i < views.Count; i++)
                {
                    var t = views[i];
                    var ep = t.GetEncodingProperties();
                    list.Add(new VideoTrackInfo(i.ToString(),
                        Describe(i, t.Label, t.Language,
                            ep.ChannelCount > 0 ? TrackLang.Channels((int)ep.ChannelCount) : null,
                            Kbps(ep.Bitrate)),
                        owner.SelectedIndex == i));
                }
            }
            else if (kind == VideoTrackKind.Video)
            {
                var owner = item.VideoTracks;
                var views = (global::System.Collections.Generic.IReadOnlyList<global::Windows.Media.Core.VideoTrack>)owner;
                for (var i = 0; i < views.Count; i++)
                {
                    var t = views[i];
                    var ep = t.GetEncodingProperties();
                    list.Add(new VideoTrackInfo(i.ToString(),
                        Describe(i, t.Label, t.Language,
                            ep.Width > 0 ? ep.Width + "×" + ep.Height : null, Kbps(ep.Bitrate)),
                        owner.SelectedIndex == i));
                }
            }
            else
            {
                var owner = item.TimedMetadataTracks;
                var views = (global::System.Collections.Generic.IReadOnlyList<global::Windows.Media.Core.TimedMetadataTrack>)owner;
                for (var i = 0; i < views.Count; i++)
                {
                    var t = views[i];
                    if (!IsSubtitleKind(t.TimedMetadataKind)) continue;
                    var mode = owner.GetPresentationMode((uint)i);
                    list.Add(new VideoTrackInfo(i.ToString(),
                        Describe(i, t.Label, t.Language, null,
                            t.TimedMetadataKind == global::Windows.Media.Core.TimedMetadataKind.Caption
                                ? "听障字幕" : null),
                        mode == global::Windows.Media.Playback.TimedMetadataTrackPresentationMode.PlatformPresented ||
                        mode == global::Windows.Media.Playback.TimedMetadataTrackPresentationMode.ApplicationPresented));
                }
            }
        }
        catch (Exception ex)
        {
            Maui.Services.BtFileLog.Write($"[player] 取轨道列表失败：{ex.GetType().Name}: {ex.Message}");
        }
        return list;
    }

    /// <summary>字幕三形态（内嵌字幕 / 听障字幕 / 图片字幕）都算「可切换的字幕轨」。</summary>
    static bool IsSubtitleKind(global::Windows.Media.Core.TimedMetadataKind k) =>
        k == global::Windows.Media.Core.TimedMetadataKind.Subtitle ||
        k == global::Windows.Media.Core.TimedMetadataKind.Caption ||
        k == global::Windows.Media.Core.TimedMetadataKind.ImageSubtitle;

    static string? Kbps(uint bitrate) => bitrate > 0 ? bitrate / 1000 + " kbps" : null;

    static string Describe(int index, string? label, string? language, string? extra, string? extra2)
    {
        var bits = new List<string>();
        var name = !string.IsNullOrWhiteSpace(label) ? label : language;
        if (!string.IsNullOrWhiteSpace(name)) bits.Add(TrackLang.NameOrSelf(name!.Trim()));
        if (!string.IsNullOrWhiteSpace(extra)) bits.Add(extra!);
        if (!string.IsNullOrWhiteSpace(extra2)) bits.Add(extra2!);
        return bits.Count > 0 ? string.Join(" · ", bits) : "轨道 " + (index + 1);
    }

    void IVideoPlayerImplementation.SelectTrack(VideoTrackKind kind, string? id)
    {
        if (_delegate is { } d) { d.SelectTrack(kind, id); return; }
        try
        {
            if (_mpe!.Source is not global::Windows.Media.Playback.MediaPlaybackItem item) return;

            if (kind == VideoTrackKind.Subtitle)
            {
                var tracks = item.TimedMetadataTracks;
                var views = (global::System.Collections.Generic.IReadOnlyList<global::Windows.Media.Core.TimedMetadataTrack>)tracks;
                int? pick = int.TryParse(id, out var p) ? p : null;
                for (var i = 0; i < views.Count; i++)
                {
                    if (!IsSubtitleKind(views[i].TimedMetadataKind)) continue;
                    // 一次只放行一条：字幕叠字幕比看不到更糟
                    tracks.SetPresentationMode((uint)i, pick.HasValue && pick.Value == i
                        ? global::Windows.Media.Playback.TimedMetadataTrackPresentationMode.PlatformPresented
                        : global::Windows.Media.Playback.TimedMetadataTrackPresentationMode.Disabled);
                }
                return;
            }

            // 音/视频轨：空 id = 交回系统自动选（SelectedIndex 允许 -1）
            if (kind == VideoTrackKind.Audio)
                item.AudioTracks.SelectedIndex = int.TryParse(id, out var a) ? a : -1;
            else
                item.VideoTracks.SelectedIndex = int.TryParse(id, out var v) ? v : -1;
        }
        catch (Exception ex)
        {
            Maui.Services.BtFileLog.Write($"[player] 切换轨道失败：{ex.GetType().Name}: {ex.Message}");
        }
    }

    void IVideoPlayerImplementation.Play() { if (_delegate is { } d) { d.Play(); return; } _mediaPlayer?.Play(); }

    void IVideoPlayerImplementation.Pause() { if (_delegate is { } d) { d.Pause(); return; } _mediaPlayer?.Pause(); }

    void IVideoPlayerImplementation.Stop()
    {
        if (_delegate is { } d) { d.Stop(); return; }
        if (_mediaPlayer?.PlaybackSession == null) return;
        _mediaPlayer.Pause();
        _mediaPlayer.PlaybackSession.Position = TimeSpan.Zero;
    }

    void IVideoPlayerImplementation.Seek(TimeSpan position)
    {
        if (_delegate is { } d) { d.Seek(position); return; }
        Maui.Services.BtFileLog.Write($"[player] Seek 请求：{position.TotalSeconds:F1}s（session={_mediaPlayer?.PlaybackSession != null}）");
        if (_mediaPlayer?.PlaybackSession != null)
            _mediaPlayer.PlaybackSession.Position = position;
    }

    /// <summary>播放速率：MF 的 <c>PlaybackSession.PlaybackRate</c>（0.25~4.0 有效）。
    /// 换源后 MF 会重置回 1.0，故 View 层在 SetSource 后会再调一次本方法。
    /// <para>⚠ 这里**回读校验**并落日志：部分媒体源（如 FFmpegInteropX 的 MediaStreamSource）
    /// MF 可能不接受倍速并静默保持 1.0，不校验的话用户只会看到「点了没反应」而查不到原因。</para></summary>
    void IVideoPlayerImplementation.SetSpeed(double speed)
    {
        if (_delegate is { } d) { d.SetSpeed(speed); return; }
        var session = _mediaPlayer?.PlaybackSession;
        if (session == null) return;
        try
        {
            var want = Math.Clamp(speed, 0.25, 4.0);
            session.PlaybackRate = want;

            var actual = session.PlaybackRate;
            if (Math.Abs(actual - want) > 0.01)
                Maui.Services.BtFileLog.Write(
                    $"[player] 倍速未生效：请求 {want:0.##}×，实际 {actual:0.##}×（该媒体源可能不支持变速）");
            else
                Maui.Services.BtFileLog.Write($"[player] 倍速已设为 {actual:0.##}×");
        }
        catch (Exception ex)
        {
            Maui.Services.BtFileLog.Write($"[player] 设置倍速失败（{speed}）：{ex.Message}");
        }
    }

    void IVideoPlayerImplementation.SetVolume(double volume)
    {
        if (_delegate is { } d) { d.SetVolume(volume); return; }
        if (_mediaPlayer != null) _mediaPlayer.Volume = volume;
    }

    void IVideoPlayerImplementation.SetAspect(VideoAspect aspect)
    {
        if (_delegate is { } d) { d.SetAspect(aspect); return; }
        if (_mpe == null) return;
        _mpe.Stretch = aspect switch
        {
            VideoAspect.Fill => Microsoft.UI.Xaml.Media.Stretch.Fill,
            VideoAspect.AspectFill => Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
            _ => Microsoft.UI.Xaml.Media.Stretch.Uniform,
        };
    }

    void IVideoPlayerImplementation.KeepScreenOn(bool keep)
    {
        try
        {
            if (keep)
            {
                _displayRequest ??= new global::Windows.System.Display.DisplayRequest();
                _displayRequest.RequestActive();
            }
            else
            {
                ReleaseDisplayRequest();
            }
        }
        catch { }
    }

    TimeSpan IVideoPlayerImplementation.GetPosition() =>
        _delegate is { } d ? d.GetPosition() : _mediaPlayer?.PlaybackSession?.Position ?? TimeSpan.Zero;

    TimeSpan IVideoPlayerImplementation.GetDuration() =>
        _delegate is { } d ? d.GetDuration() : _mediaPlayer?.PlaybackSession?.NaturalDuration ?? TimeSpan.Zero;

    /// <summary>
    /// 已缓冲位置：取 <c>GetBufferedRanges()</c> 中**包含当前播放位置**的那一段的右端。
    /// 直接取所有区间的 Max 会得到「已下载到片尾」这类超前值（磁力边下边播常见），
    /// 让缓冲条虚高；取包含当前播放点的那段才符合用户直觉。
    /// </summary>
    TimeSpan IVideoPlayerImplementation.GetBufferedPosition()
    {
        if (_delegate is { } d) return d.GetBufferedPosition();
        var session = _mediaPlayer?.PlaybackSession;
        if (session == null) return TimeSpan.Zero;

        var pos = session.Position;
        try
        {
            var ranges = session.GetBufferedRanges();
            var best = pos;
            foreach (var range in ranges)
            {
                // 该区间覆盖当前播放点 → 取它的右端（WinRT 投射属性为 Start / End）
                if (range.Start <= pos && pos <= range.End && range.End > best)
                    best = range.End;
            }
            if (best > pos) return best;
        }
        catch { }

        // MF 未报告缓冲区间（磁力流经 FFmpegInteropX 包装，非自适应流不给 BufferedRanges）
        // → 用宿主读前缓存代理的**连续可播量**（不是整片下载比例！见 ReaderAheadBytes）
        //   换算成时间。这个值是诚实的：引擎供不上数据时它停住不动。
        try
        {
            var proxy = CatClaw.Qemu.QemuStreamProxy.Current;
            if (proxy is not null && proxy.TotalBytes > 0)
            {
                var dur = session.NaturalDuration;
                if (dur > TimeSpan.Zero)
                {
                    var ahead = dur * (proxy.ReaderAheadBytes / (double)proxy.TotalBytes);
                    var byBudget = pos + ahead;
                    if (byBudget > pos) return byBudget;
                }
            }
        }
        catch { }

        return pos;
    }

    /// <summary>缓冲位置可信度：仅当 MF 真的报告了包含当前点的缓冲区间时为 true。
    /// 走「已下载字节比例」回退（磁力边下边播）时不可信 —— 该值会严重虚高。</summary>
    bool IVideoPlayerImplementation.IsBufferedPositionReliable
    {
        get
        {
            if (_delegate is { } d) return d.IsBufferedPositionReliable;
            var session = _mediaPlayer?.PlaybackSession;
            if (session == null) return false;
            try
            {
                var pos = session.Position;
                foreach (var range in session.GetBufferedRanges())
                {
                    if (range.Start <= pos && pos <= range.End && range.End > pos)
                        return true;
                }
            }
            catch { }
            return false;
        }
    }

    /// <summary>
    /// 播放器是否在等数据：**磁力路走代理的真实饥饿信号**（读者顶到缓存前沿 = 确凿地在等），
    /// 直链路没有代理（<c>Current</c> 为 null）→ 返回 false，由宿主用位置推进判断。
    ///
    /// <para>这比看 MF 的 <c>PlaybackState</c> 或推算缓冲位置都可靠：代理知道每一个读者
    /// 读到了哪个偏移、缓存前沿在哪，判定是精确的。</para>
    /// </summary>
    bool IVideoPlayerImplementation.IsWaitingForData
    {
        get
        {
            if (_delegate is { } d) return d.IsWaitingForData;
            try
            {
                var proxy = CatClaw.Qemu.QemuStreamProxy.Current;
                return proxy?.ReaderStarving ?? false;
            }
            catch { return false; }
        }
    }

    // ═══════════════════ 播放事件桥 ═══════════════════

    private void OnMediaOpened(global::Windows.Media.Playback.MediaPlayer sender, object args)
    {
        var view = VirtualView;
        if (view == null) return;
        Maui.Services.BtFileLog.Write("[player] MediaOpened");
        // MF 原生兜底（没走 FFmpegInteropX）时，浮层至少能显示分辨率
        if (string.IsNullOrEmpty(MfVideoBrief))
        {
            try
            {
                var sess = sender.PlaybackSession;
                if (sess is not null && sess.NaturalVideoWidth > 0)
                    MfVideoBrief = $"源 {sess.NaturalVideoWidth}×{sess.NaturalVideoHeight}";
            }
            catch { }
        }
        view.RaiseMediaOpened();
        if (!view.ShouldAutoPlay)
            view.RaiseStateChanged(VideoPlayerState.Paused);
    }

    private void OnMediaFailed(global::Windows.Media.Playback.MediaPlayer sender, global::Windows.Media.Playback.MediaPlayerFailedEventArgs args)
    {
        var view = VirtualView;
        if (view == null) return;

        // ★ 2026-11-04（用户反馈「明明在播的视频也会自动换线路」的真凶）：
        //   mpv 内核激活后，MPE 的 MediaPlayer 仍会把**旧源被 Source=null 拆掉时的残余失败**
        //   抛上来（实测 21:17:54：mpv loadfile rc=0 + 首帧渲染 rc=0 之后 3ms，
        //   这里报 SourceNotSupported）→ WatchPage 收到 MediaFailed 立刻自动换线，
        //   用户看着画面被切走。mpv 期间 MPE 的失败与真实播放无关，一律忽略；
        //   真失败由 mpv 自己的渲染失败/起播看门狗走回落链（见 OnMpvRenderFailed）。
        if (ActiveKernelIsMpv || ReferenceEquals(_delegate, _mpvBackend))
        {
            Maui.Services.BtFileLog.Write(
                $"[player] 忽略 MediaPlayer 的失败（当前内核=mpv，属旧源残余）：{args.Error} {args.ErrorMessage}");
            return;
        }

        var msg = args.Error switch
        {
            MediaPlayerError.Unknown => $"播放失败（未知错误）: {args.ErrorMessage}",
            MediaPlayerError.Aborted => "播放被中止",
            MediaPlayerError.NetworkError => "网络错误，无法加载该地址",
            MediaPlayerError.DecodingError => "解码失败，该格式可能不受支持",
            MediaPlayerError.SourceNotSupported => "源不受支持（视频编码或容器格式不兼容）",
            _ => args.ErrorMessage,
        };
        Maui.Services.BtFileLog.Write($"[player] MediaFailed: {args.Error} {msg} extended={args.ExtendedErrorCode?.HResult}");
        view.RaiseMediaFailed(msg);
    }

    private void OnMediaEnded(global::Windows.Media.Playback.MediaPlayer sender, object args) =>
        VirtualView?.RaiseMediaEnded();

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        var view = VirtualView;
        if (view == null) return;
        view.RaiseStateChanged(sender.PlaybackState switch
        {
            MediaPlaybackState.Playing => VideoPlayerState.Playing,
            MediaPlaybackState.Paused => VideoPlayerState.Paused,
            MediaPlaybackState.Buffering or MediaPlaybackState.Opening
                => VideoPlayerState.Buffering,
            _ => VideoPlayerState.Stopped,
        });
    }

    private void ReleaseDisplayRequest()
    {
        try
        {
            _displayRequest?.RequestRelease();
            _displayRequest = null;
        }
        catch { }
    }
}
#endif

