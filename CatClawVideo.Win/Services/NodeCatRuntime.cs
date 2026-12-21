using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 猫源（Node.js bundle，入口 index.js.md5）适配：独立 node.exe 进程执行入口 JS，
/// 通过 global.catServerFactory 暴露的本地 HTTP JSON 路由接入现有目录/搜索/播放链。
/// </summary>
public static class NodeCatRuntime
{
    private sealed record ActiveBundle(string Md5, string IndexPath, string? ConfigPath, string SourceUrl);
    private sealed record NodeSession(string Md5, int Port, Process Process);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ActiveBundle? _active;
    private static NodeSession? _session;
    private static readonly object LogGate = new();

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

    private static async Task<string> DownloadTextAsync(string url, string ua, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", ua);
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    private static async Task<byte[]> DownloadBytesAsync(string url, string ua, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", ua);
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private static string Md5Hex(byte[] bytes) => Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();

    private static async Task<ActiveBundle> PrepareBundleAsync(string sourceUrl, CancellationToken ct)
    {
        var root = RuntimeRoot();
        var md5 = (await DownloadTextAsync(sourceUrl, "okhttp/4.x", ct)).Trim().ToLowerInvariant();
        if (md5.Length != 32 || !md5.All(Uri.IsHexDigit))
        {
            throw new InvalidOperationException($"猫源入口不是合法 MD5 清单：{md5[..Math.Min(80, md5.Length)]}");
        }
        var indexUrl = WithoutMd5Suffix(sourceUrl);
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
                if (bytes.Length > 0) await File.WriteAllBytesAsync(configPath, bytes, ct);
            }
            catch
            {
                // 独立配置可选：没有时入口 start({}) 使用自带站点表。
            }
        }
        var bundle = new ActiveBundle(md5, indexPath, File.Exists(configPath) ? configPath : null, sourceUrl);
        var manifest = new JsonObject
        {
            ["md5"] = md5,
            ["index"] = Path.GetRelativePath(root, indexPath),
            ["config"] = bundle.ConfigPath is null ? "" : Path.GetRelativePath(root, configPath),
            ["url"] = sourceUrl,
        };
        await File.WriteAllTextAsync(Path.Combine(root, "active.json"), manifest.ToJsonString(), Encoding.UTF8, ct);
        _active = bundle;
        return bundle;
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
            return new ActiveBundle(md5, indexPath, configPath is not null && File.Exists(configPath) ? configPath : null,
                obj["url"]?.GetValue<string>() ?? "");
        }
        catch
        {
            return null;
        }
    }

    private static void AppendNodeLog(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            lock (LogGate)
            {
                var path = Path.Combine(RuntimeRoot(), "node.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 2 * 1024 * 1024) File.WriteAllText(path, "");
                File.AppendAllText(path, text + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
        }
    }

    private static async Task<NodeSession> EnsureSessionAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var active = _active ??= LoadActiveFromDisk();
            if (active is null) throw new InvalidOperationException("尚未导入猫源 bundle（index.js.md5）");
            if (_session is { } alive && alive.Md5 == active.Md5 && !alive.Process.HasExited) return alive;
            if (_session is { } old)
            {
                try
                {
                    if (!old.Process.HasExited) old.Process.Kill(entireProcessTree: true);
                }
                catch
                {
                }
                _session = null;
            }
            var root = RuntimeRoot();
            var work = Path.Combine(root, "work");
            Directory.CreateDirectory(work);
            var statusPath = Path.Combine(root, "runtime-status.json");
            var errorPath = statusPath + ".err";
            if (File.Exists(statusPath))
            {
                try
                {
                    var oldPid = JsonNode.Parse(File.ReadAllText(statusPath))?["pid"]?.GetValue<int>() ?? 0;
                    if (oldPid > 0)
                    {
                        using var stale = Process.GetProcessById(oldPid);
                        var exe = FindNodeExe();
                        if (string.Equals(stale.ProcessName, "node", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(stale.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        {
                            stale.Kill(entireProcessTree: true);
                        }
                    }
                }
                catch
                {
                }
            }
            if (File.Exists(statusPath)) File.Delete(statusPath);
            if (File.Exists(errorPath)) File.Delete(errorPath);
            var psi = new ProcessStartInfo
            {
                FileName = FindNodeExe(),
                WorkingDirectory = work,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add(FindBootstrap());
            psi.ArgumentList.Add(active.IndexPath);
            psi.ArgumentList.Add(active.ConfigPath ?? "-");
            psi.ArgumentList.Add(work);
            psi.ArgumentList.Add(statusPath);
            var process = Process.Start(psi) ?? throw new InvalidOperationException("Node.js 进程启动失败");
            process.OutputDataReceived += (_, e) => AppendNodeLog(e.Data ?? "");
            process.ErrorDataReceived += (_, e) => AppendNodeLog(e.Data ?? "");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var deadline = DateTime.UtcNow.AddSeconds(45);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(errorPath))
                {
                    throw new InvalidOperationException("猫源启动失败：" + (await File.ReadAllTextAsync(errorPath, ct))[..600]);
                }
                if (File.Exists(statusPath))
                {
                    try
                    {
                        var status = JsonNode.Parse(await File.ReadAllTextAsync(statusPath, ct))?.AsObject();
                        var port = status?["port"]?.GetValue<int>() ?? 0;
                        if (port > 0)
                        {
                            var created = new NodeSession(active.Md5, port, process);
                            _session = created;
                            return created;
                        }
                    }
                    catch (IOException)
                    {
                    }
                    catch (JsonException)
                    {
                    }
                }
                if (process.HasExited)
                {
                    var detail = File.Exists(errorPath) ? await File.ReadAllTextAsync(errorPath, ct) : $"exit={process.ExitCode}";
                    throw new InvalidOperationException("猫源 Node 启动失败：" + detail[..Math.Min(600, detail.Length)]);
                }
                await Task.Delay(100, ct);
            }
            throw new InvalidOperationException("猫源 Node 启动失败：等待端口超时");
        }
        finally
        {
            Gate.Release();
        }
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
            throw new InvalidOperationException($"猫源 {path} HTTP {(int)response.StatusCode}：{text[..Math.Min(300, text.Length)]}");
        }
        return text;
    }

    /// <summary>拉取/校验 bundle、启动 Node，并把 /config 的 video 对象转换成标准订阅 JSON。</summary>
    public static async Task<string> LoadConfigJsonAsync(string sourceUrl, CancellationToken ct = default)
    {
        var bundle = await PrepareBundleAsync(sourceUrl, ct);
        var session = await EnsureSessionAsync(ct);
        var text = await DownloadTextAsync($"http://127.0.0.1:{session.Port}/config", "okhttp/4.x", ct);
        var root = JsonNode.Parse(text)?.AsObject() ?? throw new InvalidOperationException("猫源 /config 不是 JSON 对象");
        var video = root["video"] as JsonObject ?? root;
        if (video["sites"] is not JsonArray sites)
        {
            throw new InvalidOperationException("猫源 /config 未返回 sites 列表");
        }
        return video.ToJsonString();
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
        var session = await EnsureSessionAsync(ct);
        var api = site.Api.Trim();
        var route = api.StartsWith("node:", StringComparison.OrdinalIgnoreCase) ? api[5..] : api;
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
