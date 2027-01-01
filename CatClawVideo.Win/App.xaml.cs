using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;

namespace CatClawVideo.Win;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    /// <summary>
    /// --probe 无窗口模式。SpiderUiHost 靠 MainWindow.Content.XamlRoot 判断能否渲染，
    /// probe 下没有窗口 ⇒ 所有 ui-dialog 事件被丢弃 ⇒ 网盘登录框永远等不到点击 ⇒
    /// playerContent 卡到超时。置 true 后 SpiderUiHost 走无头自动点击分支。
    /// </summary>
    public static bool IsProbeMode { get; private set; }

    public App()
    {
        InitializeComponent();
        // 排障用：WinUI 3 在无调试器时未处理异常会静默退出，至少留一行线索
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogLifecycle("UnhandledException: " + e.ExceptionObject);
        UnhandledException += (_, e) => LogLifecycle("App.UnhandledException: " + e.Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => LogLifecycle("UnobservedTaskException: " + e.Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => LogLifecycle("ProcessExit");
        LogLifecycle("App ctor");
    }

    private static void LogLifecycle(string message)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            Directory.CreateDirectory(dir);
            RollingLog.Append(Path.Combine(dir, "lifecycle.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // CatClawVideo.exe --selftest：只跑纯逻辑自检，不开窗口，用退出码表示成败。
        // 给「改了解析器/ASS/备份之后要一条命令回归」用，不进发布流程。
        var commandLine = Environment.GetCommandLineArgs();
        // CatClawVideo.exe --magnet <magnetUrl> [preferName]
        // 无窗口验证磁力链路（迅雷桥优先 → MonoTorrent 兜底），结果写入 magnet-test.txt。
        var magnetIndex = Array.FindIndex(commandLine,
            a => string.Equals(a, "--magnet", StringComparison.OrdinalIgnoreCase));
        if (magnetIndex >= 0 && commandLine.Length > magnetIndex + 1)
        {
            IsProbeMode = true;
            SpiderUiHost.EnableHeadless();
            SpiderUiHost.Initialize();
            var magnetUrl = commandLine[magnetIndex + 1];
            var preferName = commandLine.Length > magnetIndex + 2 ? commandLine[magnetIndex + 2] : null;
            var report = new System.Text.StringBuilder();
            var exitCode = Task.Run(async () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var result = await MagnetEngine.OpenAsync(magnetUrl, preferName).ConfigureAwait(false);
                    report.AppendLine($"OK engine={result.Engine} file={result.FileName} note={result.Note}");
                    report.AppendLine($"url={result.Url}");
                    report.AppendLine($"elapsedMs={sw.ElapsedMilliseconds}");
                    if (Environment.GetEnvironmentVariable("CATCLAW_MAGNET_PROBE_FETCH") == "1")
                    {
                        try
                        {
                            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, result.Url);
                            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 1023);
                            using var resp = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                            var buf = new byte[1024];
                            using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                            var read = await stream.ReadAsync(buf.AsMemory(0, buf.Length)).ConfigureAwait(false);
                            report.AppendLine($"fetch status={(int)resp.StatusCode} contentType={resp.Content.Headers.ContentType} read={read}");
                        }
                        catch (Exception fex)
                        {
                            report.AppendLine($"fetch ERR {fex.GetType().Name}: {fex.Message}");
                        }
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    report.AppendLine($"ERR {ex.GetType().Name}: {ex.Message}");
                    report.AppendLine($"elapsedMs={sw.ElapsedMilliseconds}");
                    return 1;
                }
                finally
                {
                    try
                    {
                        var path = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "CatClawVideo", "magnet-test.txt");
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllText(path, report.ToString());
                    }
                    catch
                    {
                    }
                }
            }).GetAwaiter().GetResult();
            try
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CatClawVideo", "magnet-test.txt");
                Console.Out.Write(File.ReadAllText(path));
            }
            catch
            {
            }
            Environment.Exit(exitCode);
            return;
        }
        // CatClawVideo.exe --probe <siteKey> <vodId>
        // 直接对指定站点请求一次 detailContent 并把原始响应写进 probe.txt。
        // 用于「同源同片对比」：真机 TVBox 能拿到播放地址的片，我们在同一站点上
        // 请求同一个 vodId，看返回的 vod_play_from / vod_play_url 差在哪。
        var probeIndex = Array.FindIndex(commandLine,
            a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase));
        if (probeIndex >= 0 && commandLine.Length > probeIndex + 2)
        {
            var probeSite = commandLine[probeIndex + 1];
            var probeVod = commandLine[probeIndex + 2];
            IsProbeMode = true;
            // probe 无窗口：让 SpiderUiHost 走无头自动点击（否则网盘登录框的
            // ui-dialog 会被 XamlRoot 判空直接丢掉，playerContent 永远卡住）。
            SpiderUiHost.EnableHeadless();
            // 正常路径下 Initialize() 在主窗口 OnLaunched 后半段调用；probe 不开窗，
            // 这里必须自己补，否则 UiEventReceived 没订阅、ui-dialog 根本到不了 SpiderUiHost。
            SpiderUiHost.Initialize();
            var exitCode = Task.Run(async () =>
            {
                var report = new System.Text.StringBuilder();
                try
                {
                    var runtime = TvBoxRuntime.Instance;
                    var config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
                    var site = TvBoxConfigService.FindSite(config, probeSite);
                    if (site is null)
                    {
                        report.AppendLine($"FAIL 找不到站点 {probeSite}");
                        return 2;
                    }
                    report.AppendLine($"site={site.Key} class={site.Api} jar={site.Jar}");
                    await runtime.LoadSiteAsync(site).ConfigureAwait(false);
                    // 预热：壳的 OkHttpClient（merge.a.I.v）要等第一次真正发请求才建出来，
                    // 而 bridge 侧的 HTTP 拦截器只能在它存在之后挂上去。先走一次
                    // homeContent 让它建好，后面的 detailContent 才能被完整记录。
                    try
                    {
                        await runtime.CallAsync(site.Key, "homeContent", true).ConfigureAwait(false);
                        report.AppendLine("预热 homeContent 完成");
                    }
                    catch (Exception ex)
                    {
                        report.AppendLine($"预热失败（不影响后续）: {ex.Message}");
                    }
                    report.AppendLine("请求 detailContent…");
                    var response = await runtime
                        .CallAsync(site.Key, "detailContent", new List<string> { probeVod })
                        .ConfigureAwait(false);
                    report.AppendLine("---- 原始响应 ----");
                    report.AppendLine(response);
                    // 播放器实际走的是 playerContent（见 RealCatalogService），detailContent 有
                    // 播放地址只是第一步，这里再验证一步解析结果。
                    //
                    // ★ 2026-12-14：原来只测第一条线路（夸克原画#0102），卡在「夸克授权失败，
                    //   请扫码登录」就结束，把「所有线路都要夸克登录」当成了结论。但 vod_play_from
                    //   其实有 12 条：夸克 x9 + **优视 x3**（优视原画/优视智/优视无限#0101）。
                    //   优视是另一家网盘，登录态要求不同 —— 必须逐条试，不能只看第一条。
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(response);
                        var v = doc.RootElement.GetProperty("list")[0];
                        var from = v.GetProperty("vod_play_from").GetString() ?? "";
                        var url = v.GetProperty("vod_play_url").GetString() ?? "";
                        var froms = from.Split("$$$");
                        var urls = url.Split("$$$");
                        report.AppendLine($"---- 共 {froms.Length} 条线路，逐条测试 playerContent ----");
                        var defaultTimeout = Environment.GetEnvironmentVariable("CATCLAW_PROBE_TIMEOUT");
                        // ★ 顺序很关键：callInner 用 siteLock.tryLock(10s)，而壳的网盘调用没有读超时。
                        //   一条没登录网盘的线路会 hang 几十秒并一直持锁 ⇒ 后面每条都撞
                        //   「上一次调用仍未结束」。所以不能按 vod_play_from 原顺序（夸克 x9 在前）
                        //   傻测：要么先测最可能成功的，要么每次都等上一条真正结束。
                        //   这里按「非夸克优先」排序（优视/其他盘在前），并且让每条之间留足间隔。
                        var lineOrder = Enumerable.Range(0, Math.Min(froms.Length, urls.Length))
                            .OrderBy(i => froms[i].Contains("夸克", StringComparison.Ordinal) ? 1 : 0)
                            .ToArray();
                        // ★ 扫码场景下必须只测一条线路：spider 每进入一条新线路都会重新弹
                        //   登录框（夸克/UC 各一个），逐线路测试会让它们来回切换、把上一个
                        //   二维码 dismiss 掉 —— 用户扫的码可能已经失效（2026-12-14 02:45
                        //   实测：seq=3 弹出 → seq=2 二维码被 dismiss → seq=4 换成 UC 的码）。
                        //   CATCLAW_PROBE_LINE=<线路名子串> 指定只测匹配的第一条。
                        var onlyLine = Environment.GetEnvironmentVariable("CATCLAW_PROBE_LINE");
                        if (!string.IsNullOrWhiteSpace(onlyLine))
                        {
                            var pick = lineOrder.FirstOrDefault(
                                i => froms[i].Contains(onlyLine, StringComparison.Ordinal), -1);
                            if (pick >= 0)
                            {
                                lineOrder = new[] { pick };
                                report.AppendLine($"---- 只测线路 [{froms[pick]}]（CATCLAW_PROBE_LINE={onlyLine}）----");
                            }
                        }
                        int okLine = -1;
                        foreach (var li in lineOrder)
                        {
                            var lineFrom = froms[li];
                            // 每条线路取第一集的播放地址：url 段内用 # 分集，用 $ 分「名字$地址」
                            var firstEp = urls[li].Split('#')[0];
                            var sep = firstEp.LastIndexOf('$');
                            var epName = sep > 0 ? firstEp[..sep] : firstEp;
                            var epUrl = sep > 0 ? firstEp[(sep + 1)..] : "";
                            if (epUrl.Length == 0) { continue; }
                            report.AppendLine($"[线路{li}] from=[{lineFrom}] ep=[{epName}]");
                            try
                            {
                                // 单条线路默认压到 45s（12 条全测时不至于等太久），
                                // 但外部显式设了 CATCLAW_PROBE_TIMEOUT 时必须尊重它 ——
                                // 扫码场景就是要靠长超时等用户点手机，硬盖掉会导致
                                // 45s 就抛 TimeoutException 把进程带退出（2026-12-14 实测）。
                                if (string.IsNullOrEmpty(defaultTimeout))
                                {
                                    Environment.SetEnvironmentVariable("CATCLAW_PROBE_TIMEOUT", "45");
                                }
                                var pv = await runtime.CallAsync(site.Key, "playerContent",
                                    lineFrom, epUrl, "").ConfigureAwait(false);
                                Environment.SetEnvironmentVariable("CATCLAW_PROBE_TIMEOUT", defaultTimeout);
                                report.AppendLine($"   → {pv}");
                                if (!string.IsNullOrEmpty(pv) && pv.Contains("\"url\""))
                                {
                                    report.AppendLine($"   ★ 线路 {li} ({lineFrom}) 拿到播放地址");
                                    okLine = li;
                                    break;
                                }
                            }
                            catch (Exception ex)
                            {
                                Environment.SetEnvironmentVariable("CATCLAW_PROBE_TIMEOUT", defaultTimeout);
                                report.AppendLine($"   → 失败 {ex.GetType().Name}: {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        report.AppendLine($"playerContent 失败: {ex.GetType().Name}: {ex.Message}");
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    report.AppendLine($"EXCEPTION {ex.GetType().Name}: {ex.Message}");
                    return 1;
                }
                finally
                {
                    var path = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "CatClawVideo", "probe.txt");
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.WriteAllText(path, report.ToString());
                    }
                    catch
                    {
                    }
                }
            }).GetAwaiter().GetResult();
            try
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CatClawVideo", "probe.txt");
                Console.Out.Write(File.ReadAllText(path));
            }
            catch
            {
            }
            Environment.Exit(exitCode);
            return;
        }
        if (commandLine.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            // 必须丢到线程池跑：自检里调用的异步服务会捕获 UI 同步上下文，
            // 在 UI 线程上 .GetResult() 会自己锁死自己（实测直接挂住不返回）。
            var failed = Task.Run(() => SelfTest.Run()).GetAwaiter().GetResult();
            try
            {
                Console.Out.Write(File.ReadAllText(SelfTest.ReportPath));
            }
            catch
            {
            }
            Environment.Exit(failed == 0 ? 0 : 1);
            return;
        }

        MainWindow = new MainWindow();
        _ = Task.Run(CacheManager.PruneOnStartup);
        MainWindow.Closed += (_, _) =>
        {
            try { RemotePushServer.Stop(); } catch { }
            try { CatClawVideo.Win.Services.TvBoxRuntime.Instance.Dispose(); } catch { }
        };
        // 原生设置项（FishConfig / FishDrive / Bili / 系统设置）的对话框事件从这里接管。
        CatClawVideo.Win.Services.SpiderUiHost.Initialize();
        MainWindow.Activate();
        try
        {
            var remote = RemotePushServer.Start(new WindowsRemotePushEvents());
            LogLifecycle("RemotePushServer: " + (string.IsNullOrEmpty(remote) ? "failed" : remote));
        }
        catch (Exception ex)
        {
            LogLifecycle("RemotePushServer start failed: " + ex.Message);
        }
    }
}
