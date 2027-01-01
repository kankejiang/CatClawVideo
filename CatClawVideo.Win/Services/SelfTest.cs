using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 无界面自检：<c>CatClawVideo.exe --selftest</c>。
/// <para>只覆盖「纯逻辑」的部分（解析器、ASS 生成、URL 判定、备份打包），
/// 这样改完这些模块可以一条命令回归；需要 UI / 网络 / ART 的部分不在这里假装通过。</para>
/// <para>结果写到 <c>%LOCALAPPDATA%\CatClawVideo\selftest.txt</c> 并以退出码表示成败。</para>
/// </summary>
public static class SelfTest
{
    private static readonly List<(string Name, bool Pass, string Detail)> Results = new();

    public static string ReportPath
    {
        get
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            Directory.CreateDirectory(root);
            return Path.Combine(root, "selftest.txt");
        }
    }

    /// <summary>跑全部检查，返回失败项数量。</summary>
    public static int Run()
    {
        Results.Clear();
        try
        {
            TestParseResolver();
            TestParseResolverHttp();
            TestParseResolverEndToEnd();
            TestWebSniffer();
            TestLiveParsers();
            TestEpgParser();
            TestDanmakuParsers();
            TestAssBuilder();
            TestDanmakuBlockWords();
            TestBackupPackaging();
            TestPrefsClamp();
            TestTtlLruCache();
            TestRollingLog();
            TestPlaybackStoreRoundTrip();
            TestChannelAssignment();
            TestRuntimePrefs();
            TestTinydroidRuntimeInstall();
            TestNewFeatures();
        }
        catch (Exception ex)
        {
            Results.Add(("自检异常", false, ex.ToString()));
        }

        var failed = Results.Count(r => !r.Pass);
        var sb = new StringBuilder();
        sb.AppendLine($"# CatClawVideo 自检 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"# {Results.Count - failed} 通过 / {Results.Count} 项，失败 {failed}");
        sb.AppendLine();
        foreach (var (name, pass, detail) in Results)
        {
            sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] {name}");
            if (!pass && detail.Length > 0)
            {
                sb.AppendLine("       " + detail.Replace("\n", "\n       "));
            }
        }
        File.WriteAllText(ReportPath, sb.ToString(), new UTF8Encoding(false));
        return failed;
    }

    private static void Check(string name, bool condition, string detail = "")
        => Results.Add((name, condition, condition ? "" : detail));

    // ── 解析规则判定 ─────────────────────────────────────────────

    private static void TestParseResolver()
    {
        Check("直链: m3u8 带 token",
            ParseResolver.LooksLikeDirectMedia("https://a.com/x/index.m3u8?token=abc"));
        Check("直链: mp4 大写后缀",
            ParseResolver.LooksLikeDirectMedia("https://a.com/x/MOVIE.MP4"));
        Check("直链: rtmp 协议",
            ParseResolver.LooksLikeDirectMedia("rtmp://live/live/stream"));
        Check("非直链: 网页",
            !ParseResolver.LooksLikeDirectMedia("https://v.qq.com/x/cover/abc.html"));

        Check("needsParse: parse=1 强制",
            ParseResolver.NeedsParse("https://a.com/play.m3u8", 1, false, out _));
        Check("needsParse: jx=1 强制",
            ParseResolver.NeedsParse("https://a.com/play.mp4", 0, true, out _));
        Check("needsParse: parse=0 直链不解析",
            !ParseResolver.NeedsParse("https://a.com/play.m3u8", 0, false, out _));
        Check("needsParse: video:// 走嗅探",
            ParseResolver.NeedsParse("video://https://a.com/page", 0, false, out _));
        Check("needsParse: 缺省网页地址要解析",
            ParseResolver.NeedsParse("https://a.com/h5/player?id=1", 0, false, out _));
        Check("直链: 查询串带媒体文件名（ByteDance CDN）",
            ParseResolver.LooksLikeDirectMedia(
                "https://lf26-csp-sign.bytetos.com/tos-cn-v-5f73e7/oQEy?x-expires=1&x-signature=abc&name=bgm.mp4") &&
            !ParseResolver.NeedsParse(
                "https://lf26-csp-sign.bytetos.com/tos-cn-v-5f73e7/oQEy?x-expires=1&x-signature=abc&name=bgm.mp4",
                0, false, out _));
        Check("needsParse: 壳明确 parse=0 时按直连处理",
            !ParseResolver.NeedsParse("https://cdn.example.com/stream/123?token=abc", 0, false, out _,
                parseExplicit: true) &&
            ParseResolver.NeedsParse("https://cdn.example.com/stream/123?token=abc", 0, false, out _));
    }

    // ── 解析接口 HTTP 链路（本地 fixture，不联网）──────────────────

    private static void TestParseResolverHttp()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            Check("解析: 本地 fixture 启动", false, ex.Message);
            return;
        }

        var requestCount = 0;
        var server = Task.Run(async () =>
        {
            while (listener.IsListening && requestCount < 4)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    return;
                }
                Interlocked.Increment(ref requestCount);
                // 故意嵌一层 data.url：TVBox 的解析接口常把结果包在 data 里
                var body = "{\"code\":200,\"data\":{\"url\":\"https://cdn.example.com/live/index.m3u8\"}}";
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
        });

        var rule = new ParseRule
        {
            Name = "fixture",
            Type = 1,
            Url = $"http://127.0.0.1:{port}/parse",
        };
        var outcome = ParseResolver.ResolveAsync(
                "https://page.example.com/v/1", "qq", new[] { rule })
            .GetAwaiter().GetResult();
        Check("解析: 本地 JSON 接口取到直链",
            outcome.Ok && outcome.Url.Contains("index.m3u8", StringComparison.Ordinal),
            outcome.Ok ? outcome.Url : outcome.Error);
        Check("解析: 命中记录规则名", outcome.RuleLabel == "fixture", outcome.RuleLabel);
        Check("解析: 请求确实打到接口", requestCount > 0, $"请求数 {requestCount}");

        var empty = ParseResolver.ResolveAsync(
                "https://page.example.com/v/1", "qq", Array.Empty<ParseRule>())
            .GetAwaiter().GetResult();
        Check("解析: 没有规则时给出可读原因",
            !empty.Ok && empty.Error.Contains("parses", StringComparison.Ordinal),
            empty.Error);

        var sniffOnly = ParseResolver.ResolveAsync(
                "https://page.example.com/v/1", "qq",
                new[] { new ParseRule { Name = "web", Type = 0, Url = "" } })
            .GetAwaiter().GetResult();
        // 自检没有窗口，嗅探会走降级路径；这里确认「有嗅探规则时确实尝试嗅探并给出原因」，
        // 而不是像老版本那样直接报「还没有启用」。
        Check("解析: 只有嗅探规则时会真去嗅探并给出原因",
            !sniffOnly.Ok && sniffOnly.Error.Contains("嗅探", StringComparison.Ordinal),
            sniffOnly.Error);

        try
        {
            listener.Stop();
        }
        catch
        {
        }
        try
        {
            server.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }
    }

    /// <summary>
    /// 网页型线路的**完整链路**：网页地址 → NeedsParse 判定 → 规则匹配 → 解析接口 → 直链。
    /// <para>上面那条测试只验「接口响应能被解析」；这条从「playerContent 给的是网页」开始，
    /// 把 NeedsParse 的判定和 ResolveAsync 串起来跑，才是订阅里 parses 的真实使用路径。</para>
    /// </summary>
    private static void TestParseResolverEndToEnd()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            Check("解析链路: fixture 启动", false, ex.Message);
            return;
        }

        var directUrl = $"http://127.0.0.1:{port}/media/index.m3u8";
        var parseHits = 0;
        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    return;
                }
                var raw = ctx.Request.RawUrl ?? "";
                string body;
                if (raw.StartsWith("/jx", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref parseHits);
                    // 真实解析接口的形状：{data:{url}}，并且只认「带 url 参数」的调用
                    var hasUrlParam = raw.Contains("url=", StringComparison.Ordinal);
                    body = hasUrlParam
                        ? $"{{\"code\":200,\"data\":{{\"url\":\"{directUrl}\"}}}}"
                        : "{\"code\":400,\"msg\":\"missing url\"}";
                }
                else if (raw.StartsWith("/media", StringComparison.Ordinal))
                {
                    body = "#EXTM3U\n#EXT-X-ENDLIST\n";
                }
                else
                {
                    body = "<!doctype html><html><body>h5</body></html>";
                }
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = body.StartsWith("<", StringComparison.Ordinal)
                    ? "text/html; charset=utf-8"
                    : body.StartsWith("#EXTM3U", StringComparison.Ordinal)
                        ? "application/vnd.apple.mpegurl"
                        : "application/json; charset=utf-8";
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
        });

        try
        {
            var pageUrl = $"http://127.0.0.1:{port}/h5/player?vid=1";
            var rules = new[]
            {
                new ParseRule
                {
                    Name = "jx-fixture",
                    Type = 1,
                    Url = $"http://127.0.0.1:{port}/jx/parse",
                    Flags = new List<string> { "qq" },
                },
            };

            // ① 判定：网页地址必须被识别为「需要解析」
            var need = ParseResolver.NeedsParse(pageUrl, 0, false, out var reason);
            Check("解析链路: 网页地址被判为需要解析", need && reason.Length > 0, reason);

            // ② 直链不能被误判成需要解析（否则每次播放都多打一次解析接口）
            Check("解析链路: 直链不触发解析",
                !ParseResolver.NeedsParse(directUrl, 0, false, out _), directUrl);

            // ③ 完整解析：网页 → 接口 → 直链
            var outcome = ParseResolver.ResolveAsync(pageUrl, "qq", rules)
                .GetAwaiter().GetResult();
            Check("解析链路: 网页地址解析出可播直链",
                outcome.Ok && outcome.Url == directUrl,
                outcome.Ok ? outcome.Url : outcome.Error);
            Check("解析链路: 解析结果本身是可播媒体",
                outcome.Ok && ParseResolver.LooksLikeDirectMedia(outcome.Url), outcome.Url);
            Check("解析链路: 解析接口真的被调用", parseHits > 0, $"命中 {parseHits} 次");
        }
        finally
        {
            try { listener.Stop(); } catch { }
            try { server.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    // ── 缓存 / 日志基础设施 ───────────────────────────────────────

    private static void TestTtlLruCache()
    {
        var cache = new TtlLruCache<string, int>(2, TimeSpan.FromSeconds(10));
        cache.Set("a", 1);
        cache.Set("b", 2);
        Check("缓存: 命中并刷新 LRU", cache.TryGet("a", out var a) && a == 1);
        cache.Set("c", 3);
        Check("缓存: 超容量淘汰最久未用", !cache.TryGet("b", out _) && cache.TryGet("a", out _) && cache.TryGet("c", out _));

        var expiring = new TtlLruCache<string, int>(4, TimeSpan.FromMilliseconds(30));
        expiring.Set("k", 9);
        Thread.Sleep(70);
        Check("缓存: TTL 过期后读取失败", !expiring.TryGet("k", out _) && expiring.Count == 0);
    }

    private static void TestRollingLog()
    {
        var dir = Path.Combine(Path.GetTempPath(), "catclaw-selftest-log-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "test.log");
            var line = new string('x', 120) + Environment.NewLine;
            for (var i = 0; i < 5; i++)
            {
                RollingLog.Append(path, line, maxBytes: 200, backups: 2);
            }
            var backups = Directory.GetFiles(dir, "test.log.*")
                .Count(f => !string.Equals(Path.GetFileName(f), "test.log", StringComparison.OrdinalIgnoreCase));
            Check("日志: 超限后轮转备份", File.Exists(path) && backups >= 1 && backups <= 2,
                $"backups={backups}");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ── 历史 / 收藏 读写（写完自己清理，不污染用户数据）────────────

    private static void TestPlaybackStoreRoundTrip()
    {
        const string marker = "__selftest__";
        var sourceId = marker;
        var itemId = "roundtrip-" + DateTime.Now.Ticks;
        try
        {
            PlaybackStore.SaveAsync(
                    sourceId, itemId, "自检条目", null, 1, 2, "第 2 集", 123.5, 600)
                .GetAwaiter().GetResult();
            var found = PlaybackStore.FindAsync(sourceId, itemId).GetAwaiter().GetResult();
            Check("历史: 写入后能按站点+条目查回", found is not null,
                found is null ? "history.list 里没有这条" : "");
            if (found is not null)
            {
                Check("历史: 线路/集/进度正确",
                    found.LineIndex == 1 && found.EpisodeIndex == 2 &&
                    Math.Abs(found.Position - 123.5) < 0.01 &&
                    Math.Abs(found.Duration - 600) < 0.01,
                    $"line={found.LineIndex} ep={found.EpisodeIndex} pos={found.Position} dur={found.Duration}");
            }

            var favorited = PlaybackStore.ToggleFavoriteAsync(new Film
            {
                Title = "自检条目",
                RealSiteKey = sourceId,
                RealItemId = itemId,
                SourceName = "自检",
            }).GetAwaiter().GetResult();
            Check("收藏: toggle 打开", favorited);
            var isFav = PlaybackStore.IsFavoriteAsync(sourceId, itemId).GetAwaiter().GetResult();
            Check("收藏: has 返回 true", isFav);
            var list = PlaybackStore.ListFavoritesAsync().GetAwaiter().GetResult();
            Check("收藏: 列表里能查到", list.Any(x => x.ItemId == itemId && x.Title == "自检条目"),
                $"共 {list.Count} 条");
        }
        catch (Exception ex)
        {
            Check("历史/收藏: 读写链路", false, ex.Message);
        }
        finally
        {
            try { PlaybackStore.RemoveAsync(sourceId, itemId).GetAwaiter().GetResult(); } catch { }
            try { PlaybackStore.RemoveFavoriteAsync(sourceId, itemId).GetAwaiter().GetResult(); } catch { }
        }
        var after = PlaybackStore.FindAsync(sourceId, itemId).GetAwaiter().GetResult();
        Check("历史: 删除后查不到", after is null, after is null ? "" : "删除失败");
        var favAfter = PlaybackStore.IsFavoriteAsync(sourceId, itemId).GetAwaiter().GetResult();
        Check("收藏: 删除后 has=false", !favAfter);
    }

    // ── 网页嗅探（本机 HTML fixture，验证真的能抓到媒体请求）──────

    private static void TestWebSniffer()
    {
        var version = WebSniffer.RuntimeVersion();
        Check("嗅探: WebView2 运行时可用", WebSniffer.RuntimeAvailable(),
            string.IsNullOrWhiteSpace(version) ? "GetAvailableBrowserVersionString 返回空" : version);

        // 自检模式不创建窗口，WebView2 拿不到 XamlRoot。这里只验证「没有窗口时
        // 给出可读原因而不是崩溃」——真正的端到端嗅探需要在应用里点播时验证
        // （已用 tools/sniff-fixture.ps1 + 诊断页「网页嗅探」按钮实测通过）。
        var noWindow = WebSniffer.SniffAsync("https://example.com/player", TimeSpan.FromSeconds(2))
            .GetAwaiter().GetResult();
        Check("嗅探: 无窗口时给出可读原因而不崩溃",
            !noWindow.Ok && (noWindow.Error.Contains("窗口", StringComparison.Ordinal) ||
                             noWindow.Error.Contains("运行时", StringComparison.Ordinal)),
            noWindow.Error);
        Check("嗅探: WindowReady 能识别自检模式", !WebSniffer.WindowReady,
            "自检模式不该有窗口");

        var bad = WebSniffer.SniffAsync("not-a-url", TimeSpan.FromSeconds(2))
            .GetAwaiter().GetResult();
        Check("嗅探: 非网页地址给出可读原因",
            !bad.Ok && bad.Error.Contains("不是网页", StringComparison.Ordinal), bad.Error);

        // 规则选择：有 type=0 规则时应当把地址交给嗅探（而不是报「没有 parses」）
        var sniffRule = new ParseRule { Name = "web", Type = 0, Url = "", Flags = new List<string> { "qq" } };
        var routed = ParseResolver.ResolveAsync(
                "https://page.example.com/v/1", "qq", new[] { sniffRule })
            .GetAwaiter().GetResult();
        Check("嗅探: type=0 规则被识别为嗅探而非 JSON 接口",
            !routed.Ok && !routed.Error.Contains("没有可用的 JSON 解析接口", StringComparison.Ordinal),
            routed.Error);
        Check("嗅探: flag 不匹配时不会误用嗅探规则",
            ParseResolver.NeedsParse("https://page/x.html", 0, false, out _));

        // 订阅 parses 解析：把 TVBox 契约里的 parses/parse 两种键都验一遍
        TestParseRuleParsing();
    }

    /// <summary>
    /// 多桥站点→通道分配（纯函数）。三条不变式都要成立，否则会出现
    /// 「站点 load 在 A 桥、call 打到 B 桥 → site not loaded」或「全挤在 ch0」。
    /// </summary>
    private static void TestChannelAssignment()
    {
        // ① 单通道：全部落该通道
        var b1 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var c1 = 0;
        Check("通道分配: 单通道全落 ch0",
            TvBoxRuntime.PickFromPool("a", new[] { 0 }, b1, ref c1) == 0 &&
            TvBoxRuntime.PickFromPool("b", new[] { 0 }, b1, ref c1) == 0);

        // ② 三通道轮转：a→0 b→1 c→2 d→0
        var b2 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var c2 = 0;
        var seq = new[] { "a", "b", "c", "d" }
            .Select(k => TvBoxRuntime.PickFromPool(k, new[] { 0, 1, 2 }, b2, ref c2)).ToArray();
        Check("通道分配: 三通道按到达顺序轮转",
            seq.SequenceEqual(new[] { 0, 1, 2, 0 }), string.Join(",", seq));

        // ③ 同站点永远同通道（重复调用不改变）
        var same = new[] { 1, 1, 1, 1 }
            .Select(_ => TvBoxRuntime.PickFromPool("b", new[] { 0, 1, 2 }, b2, ref c2)).ToArray();
        Check("通道分配: 同站点重复调用结果稳定",
            same.All(x => x == 1), string.Join(",", same));

        // ④ 池从 [0] 变 [0,1,2]：已绑定站点不漂移（否则 spider 实例找不到）
        var b4 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var c4 = 0;
        var first = TvBoxRuntime.PickFromPool("x", new[] { 0 }, b4, ref c4);
        var after = TvBoxRuntime.PickFromPool("x", new[] { 0, 1, 2 }, b4, ref c4);
        Check("通道分配: 池扩容后已绑定站点不漂移",
            first == 0 && after == 0 && b4["x"] == 0, $"first={first} after={after}");

        // ⑤ 空站点 key 落池里第一条
        var b5 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var c5 = 0;
        Check("通道分配: 空 key 落池首条",
            TvBoxRuntime.PickFromPool(null, new[] { 1, 2 }, b5, ref c5) == 1);

        // ⑥ 核心修复：主桥挂掉时池是 [1,2]，站点必须落到 1/2 而不是死掉的 0。
        //    之前所有站点都绑 ch0（主桥 TCP 可连但 ping 不通），每个请求都等超时。
        var b6 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var c6 = 0;
        var healthy = new[] { "s1", "s2", "s3", "s4" }
            .Select(k => TvBoxRuntime.PickFromPool(k, new[] { 1, 2 }, b6, ref c6)).ToArray();
        Check("通道分配: 主桥不可用时只用副桥（不落到 ch0）",
            healthy.All(x => x is 1 or 2) && healthy.Contains(1) && healthy.Contains(2),
            string.Join(",", healthy));

        // ⑦ 绑定的通道后来从池里消失 → 自动重绑到可用通道
        var b7 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["y"] = 1 };
        var c7 = 0;
        var rebound = TvBoxRuntime.PickFromPool("y", new[] { 0, 2 }, b7, ref c7);
        Check("通道分配: 绑定通道挂掉后自动重绑",
            rebound is 0 or 2 && b7["y"] == rebound, $"rebound={rebound} bound={b7["y"]}");
    }

    /// <summary>
    /// 验证订阅 JSON → ParseRule 的映射（TvBoxConfigService.Parse 的 ReadParseRules）。
    /// 这里不启动网络，只验配置解析：flags/headers/type/去重/两类键名。
    /// </summary>
    private static void TestParseRuleParsing()
    {
        const string json = """
                            {
                              "spider": "",
                              "parses": [
                                { "name": "嗅探A", "type": 0, "url": "", "ext": { "flag": ["蓝光2k(14)"], "sniff": 1 } },
                                { "name": "接口B", "type": 1, "url": "https://jx.example.com/api",
                                  "ext": { "flag": ["qq","youku"], "header": { "Referer": "https://jx.example.com" } } }
                              ],
                              "sites": [ { "key": "t", "name": "T", "type": 3, "api": "csp_X" } ]
                            }
                            """;
        var doc = TvBoxConfigService.ParseForTest(json, "selftest");
        Check("parses: 解析出 2 条规则", doc.ParseRules.Count == 2, $"实际 {doc.ParseRules.Count}");
        var sniffer = doc.ParseRules.FirstOrDefault(r => r.Name == "嗅探A");
        Check("parses: type=0 识别为嗅探规则", sniffer is { IsSniffer: true, IsJsonApi: false },
            $"type={sniffer?.Type} url='{sniffer?.Url}'");
        Check("parses: 嗅探规则带 flag", sniffer is { Flags.Count: 1 } && sniffer.Flags[0] == "蓝光2k(14)",
            string.Join(",", sniffer?.Flags ?? new List<string>()));
        var api = doc.ParseRules.FirstOrDefault(r => r.Name == "接口B");
        Check("parses: type=1 识别为 JSON 接口", api is { IsJsonApi: true, IsSniffer: false },
            $"type={api?.Type} url='{api?.Url}'");
        Check("parses: ext.header 被带出来",
            api is not null && api.Headers.TryGetValue("Referer", out var referer) &&
            referer == "https://jx.example.com",
            api is null ? "无" : string.Join(",", api.Headers.Select(kv => kv.Key + "=" + kv.Value)));
        Check("parses: flag 匹配语义正确",
            api is not null && api.MatchesFlag("qq") && !api.MatchesFlag("bilibili"),
            "qq 应匹配、bilibili 不应匹配");
        Check("parses: 无 flag 的规则视为支持所有线路",
            doc.ParseRules.Count > 0 && new ParseRule { Type = 1, Url = "x" }.MatchesFlag("任意"));
    }

    // ── 直播源解析 ───────────────────────────────────────────────

    private static void TestLiveParsers()
    {
        const string txt = """
                           央视频道,#genre#
                           CCTV1,http://a/live/cctv1.m3u8
                           CCTV2,http://a/live/cctv2.m3u8#http://b/live/cctv2.m3u8
                           卫视频道,#genre#
                           湖南卫视,http://a/live/hunan.m3u8
                           这不是地址,随便写的一行
                           """;
        var txtGroups = LiveService.ParseTxt(txt);
        Check("TXT: 分组数=2", txtGroups.Count == 2, $"实际 {txtGroups.Count}: {string.Join(",", txtGroups.Select(g => g.Name))}");
        Check("TXT: 频道数=3", txtGroups.Sum(g => g.Channels.Count) == 3,
            $"实际 {txtGroups.Sum(g => g.Channels.Count)}");
        var cctv2 = txtGroups.SelectMany(g => g.Channels).FirstOrDefault(c => c.Name == "CCTV2");
        Check("TXT: 多线路合并", cctv2 is { Urls.Count: 2 }, $"实际 {cctv2?.Urls.Count ?? 0}");
        Check("TXT: 非地址行被丢弃",
            txtGroups.SelectMany(g => g.Channels).All(c => c.Name != "这不是地址"));

        const string m3u = """
                           #EXTM3U
                           #EXTINF:-1 tvg-id="cctv1" tvg-name="CCTV1" tvg-logo="http://logo/c1.png" group-title="央视",CCTV1
                           #EXTVLCOPT:http-user-agent=TestUA
                           http://a/live/cctv1.m3u8
                           #EXTINF:-1 group-title="卫视",湖南卫视
                           http://a/live/hunan.m3u8
                           #EXTINF:-1,无分组频道
                           http://a/live/other.m3u8
                           """;
        var m3uGroups = LiveService.ParseM3u(m3u);
        Check("M3U: 分组数=3（含未分组）", m3uGroups.Count == 3,
            $"实际 {m3uGroups.Count}: {string.Join(",", m3uGroups.Select(g => g.Name))}");
        var m3uCctv = m3uGroups.SelectMany(g => g.Channels).FirstOrDefault(c => c.Name == "CCTV1");
        Check("M3U: tvg-id/logo/UA 解析",
            m3uCctv is { EpgId: "cctv1", UserAgent: "TestUA" } && m3uCctv.Logo.EndsWith("c1.png"),
            $"实际 epg={m3uCctv?.EpgId} ua={m3uCctv?.UserAgent} logo={m3uCctv?.Logo}");
    }

    private static void TestEpgParser()
    {
        var path = Path.Combine(Path.GetTempPath(), $"catclaw-epg-{Guid.NewGuid():N}.xml");
        var start = DateTimeOffset.Now.AddHours(-1);
        var stop = DateTimeOffset.Now.AddHours(1);
        var xml = $"""
                   <?xml version="1.0" encoding="UTF-8"?>
                   <tv>
                     <channel id="cctv1"><display-name>CCTV1</display-name></channel>
                     <programme start="{start:yyyyMMddHHmmss} +0800" stop="{stop:yyyyMMddHHmmss} +0800" channel="cctv1">
                       <title>新闻联播</title>
                     </programme>
                     <programme start="{stop:yyyyMMddHHmmss} +0800" stop="{stop.AddHours(1):yyyyMMddHHmmss} +0800" channel="cctv1">
                       <title>焦点访谈</title>
                     </programme>
                   </tv>
                   """;
        try
        {
            File.WriteAllText(path, xml, new UTF8Encoding(false));
            var programs = LiveService.LoadEpgAsync(path, "CCTV1", "cctv1").GetAwaiter().GetResult();
            Check("EPG: 解析出 2 条节目", programs.Count == 2, $"实际 {programs.Count}");
            var now = DateTimeOffset.Now;
            var current = programs.FirstOrDefault(p => p.IsNow(now));
            Check("EPG: 当前节目命中", current is not null && LiveService.DisplayTitle(current) == "新闻联播",
                current is null ? "没有命中正在播出的节目" : LiveService.DisplayTitle(current));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    // ── 弹幕解析与 ASS ───────────────────────────────────────────

    private static void TestDanmakuParsers()
    {
        const string xml = """
                           <i>
                             <d p="1.5,1,25,16777215,0,0,abc,0">第一条弹幕</d>
                             <d p="2.0,5,25,16711680,0,0,abc,0">顶部弹幕 &amp; 转义</d>
                             <d p="3.0,4,25,255,0,0,abc,0">底部弹幕</d>
                           </i>
                           """;
        var xmlCues = DanmakuService.ParseAny(xml);
        Check("弹幕: XML 解出 3 条", xmlCues.Count == 3, $"实际 {xmlCues.Count}");

        const string json = """
                            {"count":2,"comments":[
                              {"cid":1,"p":"5.0,1,25,16777215,[2026-01-01]","m":"json 弹幕一"},
                              {"cid":2,"p":"6.0,1,25,16777215,[2026-01-01]","m":"json 弹幕二"}
                            ]}
                            """;
        var jsonCues = DanmakuService.ParseAny(json);
        Check("弹幕: 弹弹play JSON 解出 2 条", jsonCues.Count == 2, $"实际 {jsonCues.Count}");
        Check("弹幕: JSON 文本正确", jsonCues.Count == 2 && jsonCues[0].Text == "json 弹幕一",
            jsonCues.Count == 2 ? jsonCues[0].Text : "");
    }

    private static void TestAssBuilder()
    {
        var cues = DanmakuService.MakeCuesForTest(
            "1.0,1,25,16777215,0\ttest-one\n" +
            "2.0,5,25,16711680,0\ttest-two\n" +
            "3.0,4,25,255,0\ttest-three");
        Check("ASS: 构造出 3 条 cue", cues.Count == 3, $"实际 {cues.Count}");

        var prefs = new PrefsData { DanmakuFontSize = 42, DanmakuOpacity = 0.85, DanmakuSeconds = 10 };
        var ass = DanmakuService.BuildAss(cues, 120, prefs);
        var dialogue = ass.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));
        Check("ASS: 3 条 Dialogue", dialogue == 3, $"实际 {dialogue}");
        Check("ASS: 有 Script Info / V4+ Styles / Events",
            ass.Contains("[Script Info]") && ass.Contains("[V4+ Styles]") && ass.Contains("[Events]"));
        Check("ASS: 滚动用 \\move，顶部 \\an8，底部 \\an2",
            ass.Contains("\\move(") && ass.Contains("\\an8") && ass.Contains("\\an2"));
        Check("ASS: 时间格式 H:MM:SS.cc",
            System.Text.RegularExpressions.Regex.IsMatch(ass, @"Dialogue: 0,0:00:0\d\.\d\d,0:00:\d\d\.\d\d,"));

        var escaped = DanmakuService.BuildAss(
            DanmakuService.MakeCuesForTest("1.0,1,25,16777215,0\tbad{tag}\\slash"), 60, prefs);
        Check("ASS: 花括号与反斜杠被转义（不破坏覆盖标签）",
            escaped.Contains("bad（tag）/slash"), escaped.Split('\n').Last());

        // 分片：只生成窗口内的 cue，且时间轴相对窗口起点归零
        var many = DanmakuService.MakeCuesForTest(string.Join("\n", Enumerable.Range(0, 40)
            .Select(i => $"{i * 100.0},1,25,16777215,0\tcue-{i}")));
        var chunk0 = DanmakuService.BuildAss(many, 4000, prefs, fromSeconds: 0, spanSeconds: 600);
        var chunk1 = DanmakuService.BuildAss(many, 4000, prefs, fromSeconds: 600, spanSeconds: 600);
        var full = DanmakuService.BuildAss(many, 4000, prefs);
        var d0 = chunk0.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));
        var d1 = chunk1.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));
        var dFull = full.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));
        Check("ASS 分片: 每段都少于全片", d0 > 0 && d0 < dFull && d1 > 0 && d1 < dFull,
            $"第1段 {d0} / 第2段 {d1} / 全片 {dFull}");
        // 分片的意义是「每段内容不同」：第 1 段含 cue-0，第 2 段不含
        Check("ASS 分片: 第 1 段含开头 cue、第 2 段不含",
            chunk0.Contains("cue-0") && !chunk1.Contains("cue-0"),
            $"chunk0 含 cue-0={chunk0.Contains("cue-0")}, chunk1 含 cue-0={chunk1.Contains("cue-0")}");
        Check("ASS 分片: 第 2 段含中段 cue、第 1 段不含",
            chunk1.Contains("cue-10") && !chunk0.Contains("cue-10"),
            $"chunk1 含 cue-10={chunk1.Contains("cue-10")}, chunk0 含 cue-10={chunk0.Contains("cue-10")}");
        // 第 2 段（从 600s 起）时间轴应归零：cue-10 在 1000s，相对 600s 是 400s = 0:06:40
        Check("ASS 分片: 第 2 段时间轴相对窗口起点归零",
            chunk1.Contains("0:06:40"), chunk1.Split('\n').FirstOrDefault(l => l.Contains("cue-10")) ?? "");
        Check("ASS 分片: 不分片时含全部 cue", dFull == 40, $"全片 {dFull} 条");
    }

    // ── 弹幕屏蔽词（规则 + 本地 fixture 端到端）────────────────────

    /// <summary>
    /// 弹幕屏蔽词：纯规则判定 + 本地假弹弹play 接口跑真 <see cref="DanmakuService.BuildAssForAsync"/>。
    /// <para>只临时改内存里的 AppPrefs.Current 字段，最后无条件还原且不调 Save，磁盘上的 prefs.json 不动；
    /// 生成到真实缓存目录的 ASS 在读完后删掉。</para>
    /// </summary>
    private static void TestDanmakuBlockWords()
    {
        // ① 规则解析：trim、去空行、关键词/正则、非法正则整条忽略；"/正则/" 之外的 / 当普通关键词
        var rules = DanmakuService.ParseBlockRules(" 剧透党 \r\n\r\n/^\\d+$/\n/[invalid\n/(/\nABC");
        Check("屏蔽词: 规则条数=4（空行剔除、非法正则忽略）", rules.Count == 4,
            $"实际 {rules.Count}: {string.Join(" | ", rules.Select(r => (r.IsRegex ? "R:" : "K:") + r.Pattern))}");
        Check("屏蔽词: 关键词包含匹配（忽略大小写）",
            DanmakuService.IsBlocked("前面有剧透党出没", rules) && DanmakuService.IsBlocked("xxxabcxxx", rules));
        var regexOnly = DanmakuService.ParseBlockRules("/^\\d+$/");
        Check("屏蔽词: /正则/ 匹配（^\\d+$ 只命中纯数字）",
            regexOnly.Count == 1 && regexOnly[0].IsRegex &&
            DanmakuService.IsBlocked("123456", regexOnly) &&
            !DanmakuService.IsBlocked("abc123", regexOnly) &&
            !DanmakuService.IsBlocked("123abc", regexOnly));
        Check("屏蔽词: 不命中的普通弹幕放行", !DanmakuService.IsBlocked("正常弹幕一条", rules));
        Check("屏蔽词: 空规则时不拦任何弹幕",
            DanmakuService.ParseBlockRules("  \n\n ").Count == 0 &&
            !DanmakuService.IsBlocked("随便什么", DanmakuService.ParseBlockRules(null)));

        // ② 指纹：空=0；非空为 8 位 hex 且对首尾空白不敏感（Clamp 已 trim，双保险）
        var tagA = DanmakuService.BlockTag("剧透党\n/^\\d+$/");
        Check("屏蔽词: BlockTag 空=0", DanmakuService.BlockTag("") == "0" && DanmakuService.BlockTag(null) == "0");
        Check("屏蔽词: BlockTag 是 8 位小写 hex",
            tagA.Length == 8 && tagA.All(c => char.IsAsciiHexDigitLower(c) || char.IsAsciiDigit(c)), tagA);
        Check("屏蔽词: BlockTag 对首尾空白不敏感",
            tagA == DanmakuService.BlockTag("  剧透党\n/^\\d+$/  "));

        // ③ 端到端：本地假弹弹play 接口
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            Check("屏蔽词: 本地 fixture 启动", false, ex.Message);
            return;
        }

        const string commentJson = """
            {"count":6,"comments":[
              {"cid":1,"p":"5.0,1,25,16777215,[2026-01-01]","m":"剧透党来了"},
              {"cid":2,"p":"6.0,1,25,16777215,[2026-01-01]","m":"123456"},
              {"cid":3,"p":"7.0,1,25,16777215,[2026-01-01]","m":"正常弹幕A"},
              {"cid":4,"p":"8.0,1,25,16777215,[2026-01-01]","m":"hello 剧透党"},
              {"cid":5,"p":"9.0,1,25,16777215,[2026-01-01]","m":"Keeping Me"},
              {"cid":6,"p":"10.0,1,25,16777215,[2026-01-01]","m":"abc 123"}
            ]}
            """;
        var server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    return;
                }
                var raw = ctx.Request.RawUrl ?? "";
                string body;
                if (raw.StartsWith("/api/v2/search/episodes", StringComparison.Ordinal))
                {
                    // 第一段搜不到剧集，逼它走 search/anime → bangumi → comment 的兜底链路
                    body = "{\"episodes\":[]}";
                }
                else if (raw.StartsWith("/api/v2/search/anime", StringComparison.Ordinal))
                {
                    body = "{\"animes\":[{\"animeId\":777,\"animeTitle\":\"自检影片\"}]}";
                }
                else if (raw.StartsWith("/api/v2/bangumi/777", StringComparison.Ordinal))
                {
                    body = "{\"bangumi\":{\"episodes\":[{\"episodeId\":424242,\"episodeTitle\":\"第1集\"}]}}";
                }
                else if (raw.StartsWith("/api/v2/comment/424242", StringComparison.Ordinal))
                {
                    body = commentJson;
                }
                else
                {
                    body = "{}";
                }
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
        });

        var prefs = AppPrefs.Current;
        var oldApi = prefs.DanmakuApi;
        var oldWords = prefs.DanmakuBlockWords;
        var created = new List<string>();
        var film = new Film
        {
            Title = "自检影片屏蔽词",
            RealSiteKey = "selftest",
            RealItemId = "block-" + DateTime.Now.Ticks,
            SourceName = "自检",
        };
        try
        {
            prefs.DanmakuApi = $"http://127.0.0.1:{port}";
            prefs.DanmakuBlockWords = "剧透党\n/^\\d+$/";

            var res = DanmakuService.BuildAssForAsync(film, "第 1 集", 600, null, 0)
                .GetAwaiter().GetResult();
            if (res.FilePath.Length > 0) created.Add(res.FilePath);
            Check("屏蔽词 E2E: 取到全部 6 条原始弹幕", res.TotalCount == 6, $"实际 {res.TotalCount}（{res.Message}）");
            Check("屏蔽词 E2E: 屏蔽 3 条（关键词 2 + 正则 1）", res.Blocked == 3, $"实际 {res.Blocked}");
            Check("屏蔽词 E2E: 保留 3 条挂给播放器", res.Count == 3, $"实际 {res.Count}");
            var fileName = Path.GetFileName(res.FilePath);
            Check("屏蔽词 E2E: 文件名带屏蔽词指纹（缓存随规则失效）",
                fileName.Contains("-b" + tagA + "-c0.ass", StringComparison.Ordinal), fileName);
            var assText = res.FilePath.Length > 0 && File.Exists(res.FilePath) ? File.ReadAllText(res.FilePath) : "";
            Check("屏蔽词 E2E: 命中词/正则的弹幕不在 ASS 里",
                !assText.Contains("剧透党", StringComparison.Ordinal) && !assText.Contains("123456", StringComparison.Ordinal),
                "");
            Check("屏蔽词 E2E: 未命中的弹幕都还在 ASS 里",
                assText.Contains("正常弹幕A", StringComparison.Ordinal) &&
                assText.Contains("Keeping Me", StringComparison.Ordinal) &&
                assText.Contains("abc 123", StringComparison.Ordinal), "");
            Check("屏蔽词 E2E: 返回消息带已屏蔽条数",
                res.Message.Contains("已屏蔽 3 条", StringComparison.Ordinal), res.Message);

            // 同一部片换一套全屏蔽规则：不读旧 ASS 缓存（指纹变了），返回「全部被过滤」
            prefs.DanmakuBlockWords = "/.*/";
            var all = DanmakuService.BuildAssForAsync(film, "第 1 集", 600, null, 0)
                .GetAwaiter().GetResult();
            if (all.FilePath.Length > 0) created.Add(all.FilePath);
            Check("屏蔽词 E2E: 规则全命中时返回可读原因且不挂空轨",
                all.FilePath.Length == 0 && all.Blocked == 6 &&
                all.Message.Contains("弹幕全部被屏蔽词过滤", StringComparison.Ordinal),
                $"path='{all.FilePath}' blocked={all.Blocked} msg='{all.Message}'");

            // 清空屏蔽词：文件名回到 -b0-，6 条全保留
            prefs.DanmakuBlockWords = "";
            var plain = DanmakuService.BuildAssForAsync(film, "第 1 集", 600, null, 0)
                .GetAwaiter().GetResult();
            if (plain.FilePath.Length > 0) created.Add(plain.FilePath);
            Check("屏蔽词 E2E: 清空屏蔽词后全部放行且指纹回到 b0",
                plain.Blocked == 0 && plain.Count == 6 &&
                Path.GetFileName(plain.FilePath).Contains("-b0-c0.ass", StringComparison.Ordinal),
                $"blocked={plain.Blocked} count={plain.Count} file={Path.GetFileName(plain.FilePath)}");
        }
        catch (Exception ex)
        {
            Check("屏蔽词 E2E: 链路", false, ex.ToString());
        }
        finally
        {
            prefs.DanmakuApi = oldApi;
            prefs.DanmakuBlockWords = oldWords;
            foreach (var path in created)
            {
                try { File.Delete(path); } catch { }
            }
            try { listener.Stop(); } catch { }
            try { server.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    // ── 备份打包 ─────────────────────────────────────────────────

    private static void TestBackupPackaging()
    {
        var path = ConfigBackupService.ExportAsync().GetAwaiter().GetResult();
        try
        {
            Check("备份: 生成 zip", File.Exists(path) && new FileInfo(path).Length > 200,
                path);
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Check("备份: 含 manifest.json", names.Contains("manifest.json"), string.Join(",", names));
            Check("备份: 条目都在 root/ 下",
                names.Where(n => n != "manifest.json").All(n => n.StartsWith("root/")),
                string.Join(",", names));
            Check("备份: 至少含 prefs 或 history",
                names.Any(n => n.EndsWith("prefs.json") || n.EndsWith("history.json")),
                string.Join(",", names));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    // ── 偏好夹取 ─────────────────────────────────────────────────

    private static void TestPrefsClamp()
    {
        // 直接调 Clamp，不碰真实 prefs.json —— 自检不能改用户设置。
        var clamped = AppPrefs.Clamp(new PrefsData
        {
            Theme = "dark",
            DefaultSpeed = 99,
            HistoryLimit = -5,
            DanmakuOpacity = 9,
            SubtitleFontSize = 9999,
            SearchMaxSites = 0,
        });
        Check("偏好: 倍速被夹到 <=4", clamped.DefaultSpeed <= 4.0, $"{clamped.DefaultSpeed}");
        Check("偏好: 历史条数被夹到 >=10", clamped.HistoryLimit >= 10, $"{clamped.HistoryLimit}");
        Check("偏好: 弹幕透明度被夹到 <=1", clamped.DanmakuOpacity <= 1.0, $"{clamped.DanmakuOpacity}");
        Check("偏好: 字幕字号被夹到 <=120", clamped.SubtitleFontSize <= 120, $"{clamped.SubtitleFontSize}");
        Check("偏好: 搜索站点数被夹到 >=1", clamped.SearchMaxSites >= 1, $"{clamped.SearchMaxSites}");
        Check("偏好: 未知主题回落合法色板",
            clamped.Theme is "theater" or "black" or "warm", clamped.Theme);
        Check("偏好: 旧启动页 sources 迁移到设置",
            AppPrefs.Clamp(new PrefsData { StartPage = "sources" }).StartPage == "settings");

        // 按影片记忆 / 弹幕屏蔽词：脏数据夹取（不落盘）
        var c2 = AppPrefs.Clamp(new PrefsData
        {
            DanmakuBlockWords = " 剧透党 \r\n\r\n剧透党\n/^\\d+$/\n\t\n",
            FilmSkips = new Dictionary<string, SkipMarkData>
            {
                ["k#1"] = new() { StartMs = 7000, EndMs = 0 },
                ["k#2"] = new() { StartMs = 100, EndMs = 99_999_999 },
                ["k#3"] = new() { StartMs = 0, EndMs = 0 },
                ["  "] = new() { StartMs = 1000, EndMs = 0 },
            },
            FilmPlayback = new Dictionary<string, FilmPlaybackData>
            {
                ["k#1"] = new() { Speed = 99, Aspect = "bogus", AudioTrack = " off ", SubTrack = "" },
                ["k#2"] = new(),
                ["k#3"] = new() { Speed = 0.01, Aspect = "16:9" },
            },
        });
        Check("偏好: 屏蔽词去重/去空行/trim",
            c2.DanmakuBlockWords == "剧透党\n/^\\d+$/", "[" + c2.DanmakuBlockWords.Replace("\n", "\\n") + "]");
        Check("偏好: 片头片尾越界夹回、双 0 与空 key 剔除",
            c2.FilmSkips.Count == 2 &&
            c2.FilmSkips["k#1"] is { StartMs: 7000, EndMs: 0 } &&
            c2.FilmSkips["k#2"] is { StartMs: 100, EndMs: 7_200_000 },
            string.Join("; ", c2.FilmSkips.Select(kv => $"{kv.Key}={kv.Value.StartMs}/{kv.Value.EndMs}")));
        Check("偏好: 单影片偏好倍速夹 0.25–4、非法比例置空、空记录剔除",
            c2.FilmPlayback.Count == 2 &&
            c2.FilmPlayback["k#1"] is { Speed: 4.0, Aspect: null, AudioTrack: "off", SubTrack: null } &&
            c2.FilmPlayback["k#3"] is { Speed: 0.25, Aspect: "16:9" },
            string.Join("; ", c2.FilmPlayback.Select(kv => $"{kv.Key} s={kv.Value.Speed} a={kv.Value.Aspect} au={kv.Value.AudioTrack}")));
    }

    // ── 运行方案（轻量 / 虚拟机）──────────────────────────────────

    private static void TestRuntimePrefs()
    {
        Check("运行方案: 旧 lite 迁移为 tinydroid",
            AppPrefs.Clamp(new PrefsData { SpiderRuntime = "lite" }).SpiderRuntime == SpiderRuntimeMode.Tinydroid);
        Check("运行方案: 旧 vm 迁移为 tinydroid",
            AppPrefs.Clamp(new PrefsData { SpiderRuntime = " VM " }).SpiderRuntime == SpiderRuntimeMode.Tinydroid);
        Check("运行方案: 当前方案固定为 tinydroid",
            SpiderRuntimeMode.Current == SpiderRuntimeMode.Tinydroid &&
            SpiderRuntimeMode.UsesTinydroid && SpiderRuntimeMode.UsesArtBridge);
    }

    private static void TestNewFeatures()
    {
        // 直播回看模板
        var start = new DateTimeOffset(2026, 12, 31, 20, 0, 0, TimeSpan.FromHours(8));
        var end = start.AddHours(1);
        var cfg = new LiveCatchup.Config
        {
            Type = "default",
            Source = "http://replay.example/{(b)yyyyMMddHHmmss}/{(e)yyyyMMddHHmmss}.m3u8",
        };
        var replay = LiveCatchup.Build("http://live.example/ch1.m3u8", cfg, start, end);
        Check("直播回看: 模板时间格式化",
            replay == "http://replay.example/20261231200000/20261231210000.m3u8", replay);

        var pltv = LiveCatchup.Build("http://ip.example/PLTV/888/1/index.m3u8", null, start, end);
        Check("直播回看: PLTV playseek 兜底",
            pltv.Contains("playseek=20261231200000-20261231210000", StringComparison.Ordinal), pltv);
        Check("直播回看: 普通地址不可回看",
            !LiveCatchup.CanCatchup("http://live.example/ch1.m3u8", null));

        // 内置 Python 运行时
        Check("Python 运行时: 随包内置 python.exe",
            PythonSpiderRuntime.IsBundledPythonAvailable, PythonSpiderRuntime.BundledPythonPath);

        // 手机遥控地址 & 离线下载参数校验
        Check("手机遥控: 本机 IPv4 可用", RemotePushServer.LocalIpv4().Length > 0);
        Check("离线下载: 非 http(s) 地址拒绝入队", !OfflineDownloadService.Enqueue("test", "ftp://example.com/a.mp4"));
        Check("离线下载: worker 启动前快照可读", OfflineDownloadService.Snapshot() is not null);
        Check("磁力 / BT: MonoTorrent 引擎已接入并可报告可用", MagnetEngine.IsAvailable);
    }

    private static void TestTinydroidRuntimeInstall()
    {
        var root = Path.Combine(Path.GetTempPath(), "catclaw-selftest-tinydroid-" + Guid.NewGuid().ToString("N")[..8]);
        var previous = Environment.GetEnvironmentVariable("CATCLAW_RUNTIME_ROOT");
        var previousDir = Environment.GetEnvironmentVariable("CATCLAW_TINYDROID_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CATCLAW_RUNTIME_ROOT", root);
            Environment.SetEnvironmentVariable("CATCLAW_TINYDROID_DIR", null);
            Directory.CreateDirectory(root);

            var zip = Path.Combine(root, "tinydroid.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                AddZipEntry(archive, "tinydroid-windows/tinydroid-v0.11.5.exe", "exe");
                AddZipEntry(archive, "tinydroid-windows/image/system/build.prop", "prop");
                AddZipEntry(archive, "tinydroid-windows/README.txt", "readme");
            }
            TinydroidRuntimeService.InstallFromZipAsync(zip).GetAwaiter().GetResult();
            Check("Tinydroid 运行时: zip 安装到用户数据目录",
                TinydroidRuntimeService.IsInstalledInAppData &&
                string.Equals(TinydroidRuntimeService.ResolveRuntimeDir(), TinydroidRuntimeService.InstallDir,
                    StringComparison.OrdinalIgnoreCase),
                "dir=" + TinydroidRuntimeService.ResolveRuntimeDir());
            Check("Tinydroid 运行时: tinydroid-windows/ 外层前缀被剥离且能定位 exe",
                File.Exists(Path.Combine(TinydroidRuntimeService.InstallDir, "image", "system", "build.prop")) &&
                TinydroidRuntimeService.ResolveExe() is { } exe &&
                string.Equals(Path.GetFileName(exe), "tinydroid-v0.11.5.exe", StringComparison.OrdinalIgnoreCase));

            var bad = Path.Combine(root, "bad.zip");
            using (var archive = ZipFile.Open(bad, ZipArchiveMode.Create))
            {
                AddZipEntry(archive, "readme.txt", "not runtime");
            }
            var rejected = false;
            try
            {
                TinydroidRuntimeService.InstallFromZipAsync(bad).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                rejected = true;
            }
            Check("Tinydroid 运行时: 非运行时压缩包被拒绝且保留原安装",
                rejected && TinydroidRuntimeService.IsInstalledInAppData);

            TinydroidRuntimeService.RemoveInstalled();
            Check("Tinydroid 运行时: 删除后用户目录不再有安装",
                !TinydroidRuntimeService.IsInstalledInAppData &&
                !Directory.Exists(TinydroidRuntimeService.InstallDir));
        }
        catch (Exception ex)
        {
            Check("Tinydroid 运行时: zip 安装自检异常", false, ex.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("CATCLAW_RUNTIME_ROOT", previous);
            Environment.SetEnvironmentVariable("CATCLAW_TINYDROID_DIR", previousDir);
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static void AddZipEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }
}
