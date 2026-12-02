using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 网页嗅探器：TVBox 的 <c>parse type=0</c>（WebView 嗅探）在桌面端的等价实现。
/// <para><b>为什么需要它</b>：网页型线路（<c>parse=1</c> / <c>video://</c> / 订阅 parses 里
/// 只有嗅探规则时）播放地址是一个 H5 播放页。真实媒体流是页面里的 JS 在点击/自动播放后
/// 才去请求的，静态抓 HTML 拿不到。这里用一个**离屏 WebView2** 打开页面，监听它的网络请求，
/// 抓到第一个媒体请求（m3u8/mp4/flv/ts…）就把地址与请求头交回给播放器。</para>
/// <para><b>窗口归属</b>：WebView2 需要一个 XamlRoot 才能创建。这里挂一个 1×1、完全透明、
/// <c>IsHitTestVisible=false</c> 的宿主到主窗口内容上，用完立刻拆掉 —— 不占版面、不吃点击。
/// 不能复用播放器那个置顶 mpv HWND，两者没有关系。</para>
/// <para><b>线程</b>：WebView2 只能在 UI 线程上创建与操作。调用方常常是从
/// <c>ConfigureAwait(false)</c> 之后的线程池线程进来的，所以这里显式用 DispatcherQueue
/// 把初始化/导航/清理都 marshal 回 UI 线程；等待结果仍然是非阻塞的。</para>
/// <para><b>超时</b>：H5 播放页常有 3~5 秒的广告/倒计时，给 20 秒。
/// 拿不到就返回可读原因，让 UI 提示换线路，绝不默默把网页地址喂 mpv。</para>
/// </summary>
public static class WebSniffer
{
    /// <summary>WebView2 运行时是否可用（缺失时直接给出安装提示，不抛异常）。</summary>
    public static bool RuntimeAvailable()
    {
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return !string.IsNullOrWhiteSpace(version);
        }
        catch
        {
            return false;
        }
    }

    public static string RuntimeVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>宿主窗口是否已就绪（自检模式下没有窗口，嗅探不可用）。</summary>
    public static bool WindowReady =>
        App.MainWindow?.Content is FrameworkElement element && element.XamlRoot is not null;

    /// <summary>这些 URL 是可播放的媒体（嗅探到就停）。</summary>
    private static readonly Regex MediaUrl = new(
        @"\.(m3u8|mp4|m4v|flv|mkv|ts|mpd|mov|webm|avi)(\?|#|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>明显是广告/统计的窗口，命中就忽略（避免抓到 advert.mp4 之类）。</summary>
    private static readonly string[] NoiseHosts =
    {
        "doubleclick", "googlesyndication", "google-analytics", "googletagmanager",
        "cnzz.com", "umeng.com", "hm.baidu.com", "51.la",
    };

    /// <summary>
    /// 打开页面并嗅探媒体地址。
    /// </summary>
    /// <param name="pageUrl">播放页地址（http/https）</param>
    /// <param name="timeout">最长等待时间</param>
    public static async Task<ParseOutcome> SniffAsync(
        string pageUrl,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pageUrl))
        {
            return ParseOutcome.Fail("嗅探地址为空");
        }
        if (!pageUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !pageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseOutcome.Fail("这个地址不是网页，不能嗅探");
        }
        if (!RuntimeAvailable())
        {
            return ParseOutcome.Fail(
                "缺少 WebView2 运行时，网页嗅探不可用\n" +
                "安装 Microsoft Edge WebView2 Runtime 后重试，或换一条直链线路");
        }
        if (App.MainWindow is not { } window)
        {
            return ParseOutcome.Fail("窗口还没准备好，无法嗅探（请稍后重试）");
        }

        var limit = timeout ?? TimeSpan.FromSeconds(20);
        var hit = new TaskCompletionSource<ParseOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var found = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        WebView2? view = null;
        Grid? overlay = null;
        Panel? rootPanel = null;
        var cleanupDone = false;

        Task CleanupAsync() => RunOnUiThreadAsync(() =>
        {
            if (cleanupDone)
            {
                return Task.CompletedTask;
            }
            cleanupDone = true;
            try
            {
                if (rootPanel is not null && overlay is not null)
                {
                    rootPanel.Children.Remove(overlay);
                }
            }
            catch
            {
            }
            try
            {
                if (view is not null)
                {
                    view.Close();
                }
            }
            catch
            {
            }
            return Task.CompletedTask;
        });

        // 用户切走/取消搜索时，别把浏览器留在后台跑
        await using var registration = cancellationToken.Register(() =>
        {
            hit.TrySetResult(ParseOutcome.Fail("嗅探被取消"));
            _ = CleanupAsync();
        });

        try
        {
            // 初始化 + 导航必须整体在 UI 线程上完成
            var prepared = await RunOnUiThreadAsync(async () =>
            {
                if (window.Content is not FrameworkElement content || content.XamlRoot is null)
                {
                    return "窗口还没准备好，无法嗅探（请稍后重试）";
                }
                overlay = new Grid
                {
                    Width = 1,
                    Height = 1,
                    Opacity = 0,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                view = new WebView2
                {
                    Width = 1,
                    Height = 1,
                    Opacity = 0,
                    IsHitTestVisible = false,
                };
                overlay.Children.Add(view);
                rootPanel = content as Panel;
                if (rootPanel is null)
                {
                    return "主窗口内容不是可以挂载的面板，无法嗅探";
                }
                rootPanel.Children.Add(overlay);

                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
                };
                var environment = await CoreWebView2Environment.CreateWithOptionsAsync(
                    null, DataFolder(), options);
                await view.EnsureCoreWebView2Async(environment);
                var core = view.CoreWebView2
                           ?? throw new InvalidOperationException("WebView2 初始化失败（CoreWebView2 为空）");

                // WebView2 的硬性前提：不先注册过滤器，WebResourceRequested 根本不会触发
                // （实测漏了这一步时，页面明明发了 /media/index.m3u8 请求，事件一次都没来）。
                // 先注册事件，再注册过滤器，顺序不能反。
                core.WebResourceRequested += (_, e) =>
                {
                    var uri = e.Request?.Uri ?? "";
                    if (string.IsNullOrWhiteSpace(uri) || !MediaUrl.IsMatch(uri))
                    {
                        return;
                    }
                    if (NoiseHosts.Any(noise => uri.Contains(noise, StringComparison.OrdinalIgnoreCase)))
                    {
                        return;
                    }
                    if (!found.TryAdd(uri, 0))
                    {
                        return;
                    }
                    hit.TrySetResult(ParseOutcome.Success(
                        uri, CollectHeaders(e.Request, pageUrl, view), "网页嗅探", "WebView2 嗅探"));
                };
                // "*" 覆盖所有请求；过滤器支持通配符，这里不做额外收窄，
                // 因为有些播放页把 m3u8 藏在 blob/worker 里，URI 形态不一定规整。
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);

                core.NavigationCompleted += (_, e) =>
                {
                    if (!e.IsSuccess)
                    {
                        hit.TrySetResult(ParseOutcome.Fail(
                            $"播放页打不开：{e.WebErrorStatus}\n可以换一条线路"));
                    }
                };

                core.Navigate(pageUrl);
                return "";
            });

            if (prepared.Length > 0)
            {
                return ParseOutcome.Fail(prepared);
            }

            var delay = Task.Delay(limit, cancellationToken);
            var completed = await Task.WhenAny(hit.Task, delay);
            if (completed != hit.Task)
            {
                return ParseOutcome.Fail(
                    $"播放页在 {limit.TotalSeconds:0} 秒内没有发出媒体请求\n" +
                    "可能是页面需要手动点击播放，或这条线路已经失效");
            }
            return await hit.Task;
        }
        catch (OperationCanceledException)
        {
            return ParseOutcome.Fail("嗅探被取消");
        }
        catch (Exception ex)
        {
            return ParseOutcome.Fail("网页嗅探失败：" + ex.Message);
        }
        finally
        {
            await CleanupAsync();
            hit.TrySetResult(ParseOutcome.Fail("嗅探已结束"));
        }
    }

    /// <summary>
    /// 把页面请求头收敛成播放器需要的几个。浏览器默认头（sec-*、Accept-Encoding 等）
    /// 原样带给 mpv 会干扰它的连接复用，只保留业务相关的。
    /// </summary>
    private static Dictionary<string, string> CollectHeaders(
        CoreWebView2WebResourceRequest? request, string pageUrl, WebView2? view)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (request?.Headers is { } headers)
            {
                foreach (var pair in headers)
                {
                    var key = pair.Key;
                    if (key.Equals("Accept", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Accept-Language", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Range", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Referer", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith("sec-", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    result[key] = pair.Value;
                }
            }
        }
        catch
        {
        }
        // Referer / UA 用页面自己的最可靠：很多 CDN 校验 Referer 必须等于播放页
        if (!string.IsNullOrWhiteSpace(pageUrl))
        {
            result["Referer"] = pageUrl;
        }
        try
        {
            var userAgent = view?.CoreWebView2?.Settings?.UserAgent ?? "";
            if (!string.IsNullOrWhiteSpace(userAgent))
            {
                result["User-Agent"] = userAgent;
            }
        }
        catch
        {
        }
        return result;
    }

    /// <summary>在 UI 线程上执行；本来就在 UI 线程时直接调用，避免多包一层队列。</summary>
    private static Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
    {
        var queue = App.MainWindow?.DispatcherQueue;
        if (queue is null)
        {
            return Task.FromException<T>(new InvalidOperationException("窗口未就绪"));
        }
        if (queue.HasThreadAccess)
        {
            return action();
        }
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(async () =>
            {
                try
                {
                    tcs.TrySetResult(await action());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }))
        {
            tcs.TrySetException(new InvalidOperationException("UI 线程队列已关闭"));
        }
        return tcs.Task;
    }

    private static Task RunOnUiThreadAsync(Func<Task> action)
        => RunOnUiThreadAsync(async () =>
        {
            await action();
            return true;
        });

    /// <summary>
    /// WebView2 必须有一个可写的数据目录；放独立子目录，避免和用户正式浏览器的
    /// profile 抢锁（共用会报 0x8007139F）。
    /// </summary>
    private static string DataFolder()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CatClawVideo", "webview2");
        Directory.CreateDirectory(root);
        return root;
    }
}
