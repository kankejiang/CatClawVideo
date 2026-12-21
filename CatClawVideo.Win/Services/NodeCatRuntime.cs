using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 猫源（Node.js bundle，入口 index.js.md5）适配：独立 node.exe 监督进程执行入口 JS，
/// 通过 global.catServerFactory 暴露的本地 HTTP JSON 路由接入现有目录/搜索/播放链。
///
/// 多个猫源可以在同一个应用里共存：加载 /config 时把每个站点的 api 改写成
/// <c>node:&lt;bundle md5&gt;:/spider/...</c> 并随订阅快照落盘；调用站点时按标记找到对应
/// bundle（本地 bundles/&lt;md5&gt;/bundle.json），需要时自动切换 node 进程。切换只杀旧进程再起
/// 新进程，不依赖重启应用；导入预览失败也不会影响之前正在用的源。
/// </summary>
public static class NodeCatRuntime
{
    private sealed record ActiveBundle(string Md5, string IndexPath, string? ConfigPath, string SourceUrl);
    private sealed record NodeSession(string Md5, int Port, int ControlPort, Process Process, ActiveBundle Bundle);

    // 猫源入口动辄 5–9MB：服务器对 gzip 传输快很多，必须让 HttpClient 自动协商并解压，
    // 否则 Windows 端下载大 bundle 会慢到超时（Android 的 OkHttp 默认已自动处理 gzip）。
    // 另外部分猫源域名同时有 A/AAAA 记录，但 IPv6 线路只有十几 KB/s：.NET 默认 Happy Eyeballs
    // 只要 IPv6 建连成功就不会切回 IPv4，大文件会一直卡到 5 分钟超时。这里强制优先 IPv4。
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
                var ordered = addresses.Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    .Concat(addresses.Where(a => a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
                    .ToList();
                if (ordered.Count == 0) ordered.AddRange(addresses);
                Exception? last = null;
                foreach (var address in ordered)
                {
                    var socket = new System.Net.Sockets.Socket(address.AddressFamily, System.Net.Sockets.SocketType.Stream,
                        System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token);
                        return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        socket.Dispose();
                        last = ex;
                    }
                }
                throw last ?? new IOException("无法解析主机地址");
            },
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
    }
    private static readonly HttpClient ControlHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object LogGate = new();
    private static ActiveBundle? _active;
    private static NodeSession? _session;

    static NodeCatRuntime()
    {
        // 猫源 Node 进程是应用子进程：退出应用时一并结束，避免留下监听端口的孤儿进程。
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (_session is { } current && !current.Process.HasExited) current.Process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        };
    }

    public static bool IsConfigUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var path = url.Trim().Split('#', '?')[0].ToLowerInvariant();
        return path == "index.js.md5" || path.EndsWith("/index.js.md5", StringComparison.Ordinal);
    }

    public static bool IsNodeSite(TvBoxSiteConfig site) => IsNodeApi(site.Api);

    public static bool IsNodeApi(string? api)
    {
        var clean = (api ?? "").Trim();
        return clean.StartsWith("/spider/", StringComparison.OrdinalIgnoreCase)
               || clean.StartsWith("node:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>当前（最后一个）成功启动的猫源 bundle；用于「导入预览完把之前的源恢复回来」。</summary>
    public static string? CurrentBundleId => _active?.Md5 ?? _session?.Md5 ?? LoadActiveFromDisk()?.Md5;

    /// <summary>从站点 api 的 <c>node:&lt;md5&gt;:...</c> 标记里取 bundle id；旧快照没有标记时返回 null。</summary>
    public static string? BundleIdFromSites(IEnumerable<TvBoxSiteConfig>? sites)
    {
        if (sites is null) return null;
        foreach (var site in sites)
        {
            var (bundleId, _) = ParseNodeApi(site.Api);
            if (bundleId is not null) return bundleId;
        }
        return null;
    }

    /// <summary>按订阅地址在本地找已缓存的 bundle（旧快照没有 api 标记时用来找回所属 bundle）。</summary>
    public static string? FindBundleIdByUrl(string? url)
    {
        var wanted = (url ?? "").Trim();
        if (wanted.Length == 0) return null;
        try
        {
            var active = LoadActiveFromDisk();
            if (active is not null && string.Equals(active.SourceUrl.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
            {
                return active.Md5;
            }
        }
        catch
        {
        }
        try
        {
            var root = RuntimeRoot();
            var bundlesDir = Path.Combine(root, "bundles");
            if (Directory.Exists(bundlesDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(bundlesDir))
                {
                    var meta = TryReadBundleMeta(Path.Combine(dir, "bundle.json"), root);
                    if (meta is not null && string.Equals(meta.SourceUrl.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return meta.Md5;
                    }
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static string RuntimeRoot()
    {
        var root = Path.Combine(TvBoxConfigService.DataRoot(), "node-runtime");
        Directory.CreateDirectory(root);
        return root;
    }

    private static string FindNodeExe()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "node", "node.exe"),
            Path.Combine(baseDir, "Tools", "node", "node.exe"),
            Path.Combine(Directory.GetCurrentDirectory(), "Tools", "node", "node.exe"),
            Path.Combine(Directory.GetCurrentDirectory(), "CatClawVideo.Win", "Tools", "node", "node.exe"),
        };
        return candidates.FirstOrDefault(File.Exists)
               ?? throw new InvalidOperationException("缺少内置 Node.js 运行时（node/node.exe）");
    }

    private static string FindBootstrap()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "node", "catclaw-bootstrap.js"),
            Path.Combine(baseDir, "Tools", "node", "catclaw-bootstrap.js"),
            Path.Combine(Directory.GetCurrentDirectory(), "Tools", "node", "catclaw-bootstrap.js"),
            Path.Combine(Directory.GetCurrentDirectory(), "CatClawVideo.Win", "Tools", "node", "catclaw-bootstrap.js"),
        };
        return candidates.FirstOrDefault(File.Exists)
               ?? throw new InvalidOperationException("缺少猫源启动脚本 node/catclaw-bootstrap.js");
    }

    private static string WithoutMd5Suffix(string rawUrl)
    {
        var index = rawUrl.IndexOf(".md5", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? rawUrl : rawUrl[..index] + rawUrl[(index + 4)..];
    }

    private static string SiblingConfigUrl(string indexUrl)
    {
        var queryAt = indexUrl.IndexOfAny(new[] { '?', '#' });
        var clean = queryAt < 0 ? indexUrl : indexUrl[..queryAt];
        var suffix = queryAt < 0 ? "" : indexUrl[queryAt..];
        var slash = clean.LastIndexOf('/');
        if (slash < 0 || !clean.EndsWith("/index.js", StringComparison.OrdinalIgnoreCase)) return "";
        return clean[..(slash + 1)] + "index.config.js" + suffix;
    }

    /// <summary>发 GET 请求；URL 里带 user:pass@ 时转成 Basic Authorization（.NET 不会自动带）。</summary>
    private static HttpRequestMessage CreateGetRequest(string url, string ua)
    {
        var uri = new Uri(url);
        var requestUri = uri;
        var userInfo = uri.UserInfo;
        if (!string.IsNullOrEmpty(userInfo))
        {
            requestUri = new UriBuilder(uri) { UserName = "", Password = "" }.Uri;
        }
        var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.TryAddWithoutValidation("User-Agent", ua);
        if (!string.IsNullOrEmpty(userInfo))
        {
            var parts = userInfo.Split(':', 2);
            var user = Uri.UnescapeDataString(parts[0]);
            var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"));
            request.Headers.TryAddWithoutValidation("Authorization", "Basic " + token);
        }
        return request;
    }

    private static async Task<string> DownloadTextAsync(string url, string ua, CancellationToken ct)
    {
        using var request = CreateGetRequest(url, ua);
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    private static async Task<byte[]> DownloadBytesAsync(string url, string ua, CancellationToken ct)
    {
        using var request = CreateGetRequest(url, ua);
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private static string Md5Hex(byte[] bytes) => Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();

    private static bool LooksLikeJavaScript(byte[] bytes)
    {
        if (bytes.Length == 0) return false;
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512))
            .TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.Length > 0 && !head.StartsWith("<", StringComparison.Ordinal);
    }

    private static void WriteBundleMeta(string root, ActiveBundle bundle)
    {
        try
        {
            var manifest = new JsonObject
            {
                ["md5"] = bundle.Md5,
                ["index"] = Path.GetRelativePath(root, bundle.IndexPath),
                ["config"] = bundle.ConfigPath is null ? "" : Path.GetRelativePath(root, bundle.ConfigPath),
                ["url"] = bundle.SourceUrl,
            };
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(bundle.IndexPath)!, "bundle.json"),
                manifest.ToJsonString(), new UTF8Encoding(false));
        }
        catch
        {
            // 元数据写不进只影响重启后按快照找回 bundle，不影响本次加载
        }
    }

    private static ActiveBundle? TryReadBundleMeta(string metaPath, string root)
    {
        try
        {
            if (!File.Exists(metaPath)) return null;
            var obj = JsonNode.Parse(File.ReadAllText(metaPath))?.AsObject();
            if (obj is null) return null;
            var md5 = obj["md5"]?.GetValue<string>() ?? "";
            var indexRel = obj["index"]?.GetValue<string>() ?? "";
            if (md5.Length == 0 || indexRel.Length == 0) return null;
            var indexPath = Path.GetFullPath(Path.Combine(root, indexRel));
            if (!File.Exists(indexPath)) return null;
            var configRel = obj["config"]?.GetValue<string>() ?? "";
            var configPath = configRel.Length == 0 ? null : Path.GetFullPath(Path.Combine(root, configRel));
            if (configPath is not null && !File.Exists(configPath)) configPath = null;
            return new ActiveBundle(md5, indexPath, configPath, obj["url"]?.GetValue<string>() ?? "");
        }
        catch
        {
            return null;
        }
    }

    private static ActiveBundle? LoadBundleMeta(string md5)
    {
        var clean = md5.Trim().ToLowerInvariant();
        if (clean.Length != 32 || !clean.All(Uri.IsHexDigit)) return null;
        try
        {
            var root = RuntimeRoot();
            var bundle = TryReadBundleMeta(Path.Combine(root, "bundles", clean, "bundle.json"), root);
            if (bundle is not null) return bundle;
            var active = LoadActiveFromDisk();
            if (active is not null && string.Equals(active.Md5, clean, StringComparison.OrdinalIgnoreCase)) return active;
        }
        catch
        {
        }
        return null;
    }

    private static void WriteActiveManifest(ActiveBundle bundle)
    {
        try
        {
            var root = RuntimeRoot();
            var manifest = new JsonObject
            {
                ["md5"] = bundle.Md5,
                ["index"] = Path.GetRelativePath(root, bundle.IndexPath),
                ["config"] = bundle.ConfigPath is null ? "" : Path.GetRelativePath(root, bundle.ConfigPath),
                ["url"] = bundle.SourceUrl,
            };
            var tmp = Path.Combine(root, "active.json.tmp");
            File.WriteAllText(tmp, manifest.ToJsonString(), new UTF8Encoding(false));
            File.Move(tmp, Path.Combine(root, "active.json"), overwrite: true);
        }
        catch
        {
        }
    }

    private static ActiveBundle? LoadActiveFromDisk()
    {
        try
        {
            var root = RuntimeRoot();
            var path = Path.Combine(root, "active.json");
            if (!File.Exists(path)) return null;
            var obj = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            if (obj is null) return null;
            var md5 = obj["md5"]?.GetValue<string>() ?? "";
            var indexPath = Path.GetFullPath(Path.Combine(root, obj["index"]?.GetValue<string>() ?? ""));
            var configRel = obj["config"]?.GetValue<string>() ?? "";
            if (!File.Exists(indexPath)) return null;
            var configPath = configRel.Length == 0 ? null : Path.GetFullPath(Path.Combine(root, configRel));
            var bundle = new ActiveBundle(md5, indexPath, configPath is not null && File.Exists(configPath) ? configPath : null,
                obj["url"]?.GetValue<string>() ?? "");
            // 0.5.0 只写了 active.json，没有 bundles/<md5>/bundle.json；补一份元数据，
            // 之后按 bundle 标记或导入地址才能把旧缓存找回来。
            if (!File.Exists(Path.Combine(Path.GetDirectoryName(indexPath)!, "bundle.json")))
            {
                WriteBundleMeta(root, bundle);
            }
            return bundle;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>拉取/校验 bundle 缓存到 bundles/&lt;md5&gt;/ 并写 bundle.json；不启动 Node，不碰当前活动源。</summary>
    private static async Task<ActiveBundle> PrepareBundleAsync(string sourceUrl, CancellationToken ct)
    {
        var root = RuntimeRoot();
        var cleanUrl = sourceUrl.Trim();
        var md5 = (await DownloadTextAsync(cleanUrl, "okhttp/4.x", ct)).Trim().ToLowerInvariant();
        if (md5.Length != 32 || !md5.All(Uri.IsHexDigit))
        {
            throw new InvalidOperationException($"猫源入口不是合法 MD5 清单：{md5[..Math.Min(80, md5.Length)]}");
        }
        var indexUrl = WithoutMd5Suffix(cleanUrl);
        var dir = Path.Combine(root, "bundles", md5);
        Directory.CreateDirectory(dir);
        var indexPath = Path.Combine(dir, "index.js");
        if (!File.Exists(indexPath) || Md5Hex(await File.ReadAllBytesAsync(indexPath, ct)) != md5)
        {
            var bytes = await DownloadBytesAsync(indexUrl, "okhttp/4.9", ct);
            if (bytes.Length < 32) throw new InvalidOperationException("猫源 index.js 内容为空");
            var actual = Md5Hex(bytes);
            if (actual != md5)
            {
                throw new InvalidOperationException($"猫源 index.js 校验失败：期望 {md5}，实际 {actual}");
            }
            await File.WriteAllBytesAsync(indexPath, bytes, ct);
        }
        var configPath = Path.Combine(dir, "index.config.js");
        var configUrl = SiblingConfigUrl(indexUrl);
        if (!File.Exists(configPath) && configUrl.Length > 0)
        {
            try
            {
                var bytes = await DownloadBytesAsync(configUrl, "okhttp/4.9", ct);
                // 有的源对任意路径都返回 200 + HTML 兜底页；这种垃圾内容不能写成 .js
                if (LooksLikeJavaScript(bytes)) await File.WriteAllBytesAsync(configPath, bytes, ct);
            }
            catch
            {
                // 独立配置可选：没有时入口 start({}) 使用自带站点表。
            }
        }
        var bundle = new ActiveBundle(md5, indexPath, File.Exists(configPath) ? configPath : null, cleanUrl);
        WriteBundleMeta(root, bundle);
        return bundle;
    }

    private static void AppendNodeLog(string path, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            lock (LogGate)
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 2 * 1024 * 1024) File.WriteAllText(path, "");
                File.AppendAllText(path, text + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
        }
    }

    private static void KillSession(NodeSession session)
    {
        try
        {
            if (!session.Process.HasExited)
            {
                session.Process.Kill(entireProcessTree: true);
                session.Process.WaitForExit(3000);
            }
        }
        catch
        {
        }
        try
        {
            session.Process.Dispose();
        }
        catch
        {
        }
    }

    private static ActiveBundle ResolveBundle(string? bundleId)
    {
        if (bundleId is not null)
        {
            var tagged = LoadBundleMeta(bundleId)
                         ?? (_active?.Md5 == bundleId ? _active : null);
            if (tagged is null)
            {
                throw new InvalidOperationException($"猫源 bundle {bundleId[..Math.Min(8, bundleId.Length)]} 的本地缓存缺失，请重新导入该订阅");
            }
            return tagged;
        }
        var active = _active ?? LoadActiveFromDisk()
            ?? throw new InvalidOperationException("尚未导入猫源 bundle（index.js.md5）");
        _active = active;
        return active;
    }

    /// <summary>调用方需持有 <see cref="Gate"/>。保证当前 node 进程跑的就是指定 bundle。</summary>
    private static async Task<NodeSession> EnsureSessionLockedAsync(string? bundleId, CancellationToken ct, ActiveBundle? known = null)
    {
        var bundle = known ?? ResolveBundle(bundleId);
        if (_session is { } alive && alive.Md5 == bundle.Md5 && !alive.Process.HasExited) return alive;
        if (_session is { } old)
        {
            KillSession(old);
            _session = null;
        }
        var started = await StartSessionLockedAsync(bundle, ct);
        _session = started;
        _active = bundle;
        WriteActiveManifest(bundle);
        return started;
    }

    private static async Task<NodeSession> StartSessionLockedAsync(ActiveBundle bundle, CancellationToken ct)
    {
        var root = RuntimeRoot();
        var sessionDir = Path.Combine(root, "sessions", bundle.Md5);
        var work = Path.Combine(sessionDir, "work");
        Directory.CreateDirectory(work);
        var statusPath = Path.Combine(sessionDir, "runtime-status.json");
        var errorPath = statusPath + ".err";
        var logPath = Path.Combine(sessionDir, "node.log");
        foreach (var stale in new[] { statusPath, statusPath + ".tmp", errorPath })
        {
            try
            {
                if (File.Exists(stale)) File.Delete(stale);
            }
            catch
            {
            }
        }
        var psi = new ProcessStartInfo
        {
            FileName = FindNodeExe(),
            WorkingDirectory = work,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // 外部环境里的 NODE_OPTIONS / ELECTRON_RUN_AS_NODE 可能让内置 node 行为异常，
        // 猫源进程只用干净的运行环境。
        psi.Environment.Remove("NODE_OPTIONS");
        psi.Environment.Remove("ELECTRON_RUN_AS_NODE");
        psi.Environment["CATPAW_CACHE_DIR"] = work;
        psi.ArgumentList.Add(FindBootstrap());
        psi.ArgumentList.Add(work);
        psi.ArgumentList.Add(statusPath);
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Node.js 进程启动失败");
        process.OutputDataReceived += (_, e) => AppendNodeLog(logPath, e.Data ?? "");
        process.ErrorDataReceived += (_, e) => AppendNodeLog(logPath, e.Data ?? "");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            var controlPort = await WaitForControlPortAsync(process, statusPath, logPath, ct);
            var port = await ReloadBundleAsync(controlPort, bundle, ct);
            return new NodeSession(bundle.Md5, port, controlPort, process, bundle);
        }
        catch
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            try
            {
                process.Dispose();
            }
            catch
            {
            }
            throw;
        }
    }

    private static async Task<int> WaitForControlPortAsync(Process process, string statusPath, string logPath, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                var tail = "";
                try
                {
                    if (File.Exists(logPath))
                    {
                        var text = await File.ReadAllTextAsync(logPath, ct);
                        tail = text.Length > 600 ? text[^600..] : text;
                    }
                }
                catch
                {
                }
                throw new InvalidOperationException($"猫源 Node 启动失败：exit={process.ExitCode} {tail}".Trim());
            }
            if (File.Exists(statusPath))
            {
                try
                {
                    var status = JsonNode.Parse(await File.ReadAllTextAsync(statusPath, ct))?.AsObject();
                    var controlPort = status?["controlPort"]?.GetValue<int>() ?? 0;
                    if (controlPort > 0) return controlPort;
                }
                catch (IOException)
                {
                }
                catch (JsonException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            await Task.Delay(100, ct);
        }
        throw new InvalidOperationException("猫源 Node 启动失败：等待控制端口超时");
    }

    private static async Task<int> ReloadBundleAsync(int controlPort, ActiveBundle bundle, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["index"] = bundle.IndexPath,
            ["config"] = bundle.ConfigPath ?? "",
            ["md5"] = bundle.Md5,
            ["roots"] = new JsonArray(RuntimeRoot()),
        };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(5));
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await ControlHttp.PostAsync($"http://127.0.0.1:{controlPort}/reload", content, cts.Token);
        var text = await response.Content.ReadAsStringAsync(cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"猫源运行时 HTTP {(int)response.StatusCode}：{Shorten(text, 300)}");
        }
        JsonObject? result;
        try
        {
            result = JsonNode.Parse(text)?.AsObject();
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"猫源运行时返回异常：{Shorten(text, 300)}");
        }
        if (result?["ok"]?.GetValue<bool>() != true)
        {
            var error = result?["error"]?.GetValue<string>() ?? "猫源启动失败";
            throw new InvalidOperationException(Shorten(error, 600));
        }
        var port = result?["port"]?.GetValue<int>() ?? 0;
        if (port <= 0) throw new InvalidOperationException("猫源运行时没有返回有效端口");
        return port;
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>把 /config 里每个猫源站点的 api 打上 bundle 标记，供后续按站点找 bundle。</summary>
    private static void TagSites(JsonArray sites, string md5)
    {
        foreach (var node in sites)
        {
            if (node is not JsonObject site) continue;
            string api;
            try
            {
                api = site["api"]?.GetValue<string>()?.Trim() ?? "";
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            if (api.Length == 0) continue;
            var isNode = api.StartsWith("/spider/", StringComparison.OrdinalIgnoreCase)
                         || api.StartsWith("node:", StringComparison.OrdinalIgnoreCase);
            if (!isNode) continue;
            var (existing, route) = ParseNodeApi(api);
            if (existing is not null) continue;
            if (!route.StartsWith("/", StringComparison.Ordinal)) route = "/" + route;
            site["api"] = $"node:{md5}:{route}";
        }
    }

    /// <summary>解析站点 api：<c>node:&lt;32位md5&gt;:/spider/...</c> → (md5, 路由)；未标记的旧数据 → (null, 路由)。</summary>
    private static (string? BundleId, string Route) ParseNodeApi(string? api)
    {
        var clean = (api ?? "").Trim();
        if (clean.StartsWith("node:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = clean[5..];
            if (rest.Length > 33 && rest[32] == ':' && rest[..32].All(Uri.IsHexDigit))
            {
                return (rest[..32].ToLowerInvariant(), rest[33..]);
            }
            return (null, rest);
        }
        return (null, clean);
    }

    private static async Task<string> PostRouteAsync(NodeSession session, string route, string endpoint,
        JsonObject body, CancellationToken ct)
    {
        var path = route.TrimEnd('/') + "/" + endpoint.TrimStart('/');
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync($"http://127.0.0.1:{session.Port}{path}", content, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"猫源 {path} HTTP {(int)response.StatusCode}：{Shorten(text, 300)}");
        }
        return text;
    }

    /// <summary>
    /// 强制让指定 bundle 跑起来（不重新下载配置）。激活缓存里的猫源订阅、或导入预览后
    /// 把之前的活动源恢复回来时调用。
    /// </summary>
    public static async Task ActivateBundleAsync(string bundleId, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            await EnsureSessionLockedAsync(bundleId, ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>拉取/校验 bundle、启动/切换 Node，并把 /config 的 video 对象转换成带 bundle 标记的标准订阅 JSON。</summary>
    public static async Task<string> LoadConfigJsonAsync(string sourceUrl, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var bundle = await PrepareBundleAsync(sourceUrl, ct);
            var session = await EnsureSessionLockedAsync(bundle.Md5, ct, bundle);
            var text = await DownloadTextAsync($"http://127.0.0.1:{session.Port}/config", "okhttp/4.x", ct);
            JsonObject root;
            try
            {
                root = JsonNode.Parse(text)?.AsObject() ?? throw new InvalidOperationException("猫源 /config 不是 JSON 对象");
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("猫源 /config 不是合法 JSON");
            }
            var video = root["video"] as JsonObject ?? root;
            if (video["sites"] is not JsonArray sites)
            {
                throw new InvalidOperationException("猫源 /config 未返回 sites 列表");
            }
            TagSites(sites, bundle.Md5);
            return video.ToJsonString();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string ArgText(object? value) => value switch
    {
        null => "",
        string s => s,
        JsonElement e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString(),
        _ => Convert.ToString(value) ?? "",
    };

    private static bool ArgBool(object? value) => value switch
    {
        bool b => b,
        JsonElement e => e.ValueKind == JsonValueKind.True ||
                         (e.ValueKind == JsonValueKind.Number && e.GetInt32() != 0),
        string s => !(s is "" or "0" or "false" or "False"),
        int n => n != 0,
        _ => false,
    };

    private static List<string> ArgStrings(object? value)
    {
        if (value is IEnumerable<string> strings) return strings.ToList();
        if (value is JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Array) return e.EnumerateArray().Select(x => x.ToString()).ToList();
            if (e.ValueKind == JsonValueKind.String) return new List<string> { e.GetString() ?? "" };
        }
        var text = ArgText(value);
        return text.Length == 0 ? new List<string>() : new List<string> { text };
    }

    private static JsonNode? ToNode(object? value)
    {
        if (value is null) return null;
        if (value is JsonElement e) return JsonNode.Parse(e.GetRawText());
        return JsonSerializer.SerializeToNode(value);
    }

    public static async Task<string> InvokeAsync(TvBoxSiteConfig site, string method, object?[] args,
        CancellationToken ct = default)
    {
        var (bundleId, route) = ParseNodeApi(site.Api);
        NodeSession session;
        await Gate.WaitAsync(ct);
        try
        {
            session = await EnsureSessionLockedAsync(bundleId, ct);
        }
        finally
        {
            Gate.Release();
        }
        switch (method)
        {
            case "homeContent":
                return await PostRouteAsync(session, route, "home",
                    new JsonObject { ["filter"] = args.Length == 0 || ArgBool(args[0]) }, ct);
            case "homeVideoContent":
                return await PostRouteAsync(session, route, "homeVod", new JsonObject(), ct);
            case "categoryContent":
                return await PostRouteAsync(session, route, "category", new JsonObject
                {
                    ["id"] = ArgText(args.ElementAtOrDefault(0)),
                    ["page"] = ArgText(args.ElementAtOrDefault(1)),
                    ["filter"] = args.Length > 2 && ArgBool(args[2]),
                    ["filters"] = args.Length > 3 ? ToNode(args[3]) ?? new JsonObject() : new JsonObject(),
                }, ct);
            case "searchContent":
                return await PostRouteAsync(session, route, "search", new JsonObject
                {
                    ["wd"] = ArgText(args.ElementAtOrDefault(0)),
                    ["quick"] = args.Length > 1 && ArgBool(args[1]),
                    ["page"] = args.Length > 2 ? ArgText(args[2]) : "1",
                }, ct);
            case "detailContent":
            {
                var ids = ArgStrings(args.ElementAtOrDefault(0));
                if (ids.Count == 0) return "";
                if (ids.Count == 1)
                {
                    return await PostRouteAsync(session, route, "detail", new JsonObject { ["id"] = ids[0] }, ct);
                }
                var merged = new JsonArray();
                foreach (var id in ids)
                {
                    var one = await PostRouteAsync(session, route, "detail", new JsonObject { ["id"] = id }, ct);
                    if (JsonNode.Parse(one)?["list"] is JsonArray list)
                    {
                        foreach (var item in list) merged.Add(item?.DeepClone());
                    }
                }
                return new JsonObject { ["list"] = merged }.ToJsonString();
            }
            case "playerContent":
                return await PostRouteAsync(session, route, "play", new JsonObject
                {
                    ["flag"] = ArgText(args.ElementAtOrDefault(0)),
                    ["id"] = ArgText(args.ElementAtOrDefault(1)),
                    ["flags"] = args.Length > 2 ? ToNode(args[2]) ?? new JsonArray() : new JsonArray(),
                }, ct);
            case "action":
                return await PostRouteAsync(session, route, "action",
                    new JsonObject { ["action"] = ArgText(args.ElementAtOrDefault(0)) }, ct);
            default:
                throw new NotSupportedException($"猫源路由暂不支持方法 {method}");
        }
    }
}
