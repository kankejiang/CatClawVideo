using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 一个可装载的 TVBox 站点（来自 y456y 的 TVBox JSON）。
/// </summary>
public sealed class TvBoxSiteConfig
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Api { get; init; } = "";
    public int Type { get; init; }
    public string ExtJson { get; init; } = "";
    public string? Jar { get; init; }

    public string ClassName
    {
        get
        {
            var api = Api.Trim();
            return api.StartsWith("csp_", StringComparison.OrdinalIgnoreCase) ? api[4..] : api;
        }
    }

    public string CleanName => Name.Replace("┆", " · ").Trim();
}

public sealed class TvBoxConfigDoc
{
    public string Spider { get; init; } = "";
    public List<TvBoxSiteConfig> Sites { get; init; } = new();
    public List<string> VipFlags { get; init; } = new();
    public string RawPath { get; init; } = "";
}

/// <summary>
/// y456y 的订阅配置读取。根地址用 okhttp UA 才返回 TVBox JSON；
/// 普通浏览器 UA 返回导航页，所以这里显式带 UA，并在失败时回退本地配置。
/// </summary>
public static class TvBoxConfigService
{
    public const string DefaultUrl = "http://www.y456y.com/";
    private const string UserAgent = "okhttp/3.15";
    private static readonly object Gate = new();
    private static TvBoxConfigDoc? _config;
    private static string? _selectedKey;

    public static string SelectedKey
    {
        get
        {
            lock (Gate)
            {
                _selectedKey ??= ReadSelectedKey();
                return _selectedKey;
            }
        }
        set
        {
            lock (Gate)
            {
                _selectedKey = value;
                try
                {
                    var path = SelectedKeyPath();
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, value, new UTF8Encoding(false));
                }
                catch
                {
                    // 设置只影响下次启动，写不进去不影响本次切换
                }
            }
        }
    }

    private static string SelectedKeyPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "CatClawVideo", "selected-site.txt");
    }

    private static string ReadSelectedKey()
    {
        try
        {
            var path = SelectedKeyPath();
            if (File.Exists(path))
            {
                var saved = File.ReadAllText(path, Encoding.UTF8).Trim().TrimStart('\uFEFF');
                if (saved.Length > 0)
                {
                    return saved;
                }
            }
        }
        catch
        {
        }
        return "FishMuou";
    }

    public static async Task<TvBoxConfigDoc> LoadAsync(bool refresh = false)
    {
        lock (Gate)
        {
            if (!refresh && _config is not null)
            {
                return _config;
            }
        }

        string? fetched = null;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            using var request = new HttpRequestMessage(HttpMethod.Get, DefaultUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = await client.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync();
                if (text.TrimStart().StartsWith("{", StringComparison.Ordinal))
                {
                    fetched = text;
                }
            }
        }
        catch
        {
            // 离线 / 源站不可达时读本地快照
        }

        var candidates = new[]
        {
            CachePath(),
            Path.Combine(AppContext.BaseDirectory, "Assets", "tvbox-y456y.json"),
            @"D:\Code\CatClawVideo\sources\y456y-tvbox.json",
        };

        string? textToParse = fetched;
        string usedPath = fetched is null ? "" : "remote:" + DefaultUrl;
        if (string.IsNullOrWhiteSpace(textToParse))
        {
            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    textToParse = await File.ReadAllTextAsync(path, Encoding.UTF8);
                    usedPath = path;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(textToParse))
        {
            throw new InvalidOperationException("y456y：拿不到 TVBox 配置，也没有本地快照");
        }

        var doc = Parse(textToParse, usedPath);
        try
        {
            if (fetched is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath())!);
                await File.WriteAllTextAsync(CachePath(), fetched, Encoding.UTF8);
            }
        }
        catch
        {
            // 缓存失败不影响本次解析
        }

        lock (Gate)
        {
            _config = doc;
        }
        return doc;
    }

    public static TvBoxSiteConfig? FindSite(TvBoxConfigDoc config, string? key = null)
    {
        var wanted = key ?? SelectedKey;
        return config.Sites.FirstOrDefault(x => string.Equals(x.Key, wanted, StringComparison.OrdinalIgnoreCase))
               ?? config.Sites.FirstOrDefault(x => string.Equals(x.ClassName, "FishCloud", StringComparison.OrdinalIgnoreCase))
               ?? config.Sites.FirstOrDefault(x => string.Equals(x.ClassName, "Libvio", StringComparison.OrdinalIgnoreCase))
               ?? config.Sites.FirstOrDefault();
    }

    private static TvBoxConfigDoc Parse(string text, string path)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var globalSpider = GetString(root, "spider");
        var sites = new List<TvBoxSiteConfig>();
        if (root.TryGetProperty("sites", out var sitesNode) && sitesNode.ValueKind == JsonValueKind.Array)
        {
            foreach (var site in sitesNode.EnumerateArray())
            {
                var key = GetString(site, "key");
                var name = GetString(site, "name");
                var api = GetString(site, "api");
                var type = site.TryGetProperty("type", out var t) && t.TryGetInt32(out var n) ? n : 0;
                var ext = "";
                if (site.TryGetProperty("ext", out var extNode) && extNode.ValueKind != JsonValueKind.Null)
                {
                    ext = extNode.ValueKind == JsonValueKind.String
                        ? extNode.GetString() ?? ""
                        : JsonSerializer.Serialize(extNode);
                }
                var jar = GetString(site, "jar");
                // TVBox 的解析顺序：site.jar 优先，没有就用顶层 spider。
                // 104 个站多数只给了 spider，不能退回到本地写死的 jar。
                var effectiveJar = string.IsNullOrWhiteSpace(jar) ? globalSpider : jar;
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(api))
                {
                    continue;
                }
                sites.Add(new TvBoxSiteConfig
                {
                    Key = key,
                    Name = name,
                    Api = api,
                    Type = type,
                    ExtJson = ext,
                    Jar = effectiveJar,
                });
            }
        }

        var flags = new List<string>();
        if (root.TryGetProperty("flags", out var flagsNode) && flagsNode.ValueKind == JsonValueKind.Array)
        {
            foreach (var flag in flagsNode.EnumerateArray())
            {
                if (flag.ValueKind == JsonValueKind.String)
                {
                    var flagText = flag.GetString()?.Trim() ?? "";
                    if (flagText.Length > 0)
                    {
                        flags.Add(flagText);
                    }
                }
            }
        }

        return new TvBoxConfigDoc
        {
            Spider = GetString(root, "spider"),
            Sites = sites,
            VipFlags = flags,
            RawPath = path,
        };
    }

    private static string GetString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static string CachePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "CatClawVideo", "sources", "y456y-tvbox.json");
    }
}

/// <summary>
/// 常驻 JavaBridge 客户端。TVBox type=3 的 FishGuard jar 不能直接在 .NET 里跑，
/// 必须交给 JRE + qemu-aarch64 + FishGuard so；这里复用仓库里已经跑通的桥。
/// </summary>
public sealed class TvBoxRuntime : IDisposable
{
    private const string Gates =
        "com.github.catvod.spider.merge.A.N1#C," +
        "com.github.catvod.spider.FishCrypto#businessReady," +
        "com.github.catvod.spider.FishCrypto#k," +
        "com.github.catvod.spider.FishCrypto#l," +
        "com.github.catvod.spider.FishCrypto#n," +
        "com.github.catvod.spider.merge.A.z1#c";

    private static readonly object InstanceGate = new();
    private static TvBoxRuntime? _instance;

    public static TvBoxRuntime Instance
    {
        get
        {
            lock (InstanceGate)
            {
                return _instance ??= new TvBoxRuntime();
            }
        }
    }

    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly HashSet<string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private Process? _process;
    private StreamWriter? _stdin;
    private Task? _reader;
    private int _nextId = 1;
    private volatile bool _ready;

    private TvBoxRuntime()
    {
    }

    public bool IsReady => _ready && _process is { HasExited: false };

    public async Task EnsureStartedAsync()
    {
        if (IsReady)
        {
            return;
        }
        await _startGate.WaitAsync();
        try
        {
            if (IsReady)
            {
                return;
            }
            StartProcess();
            _ready = true;
            await Task.Delay(4800);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async Task LoadSiteAsync(TvBoxSiteConfig site, string? jarPath = null)
    {
        await EnsureStartedAsync();
        var key = site.Key;
        if (_loaded.Contains(key))
        {
            return;
        }

        var jarSpec = jarPath ?? site.Jar;
        string jar = "";
        try
        {
            if (string.IsNullOrWhiteSpace(jarSpec))
            {
                jar = ResolveJarPath();
            }
            else
            {
                // 与 TVBox 一致：站点 jar / 顶层 spider 是源，不再写死某个本地 jar。
                // bridge 只吃 class jar，因此这里先下载 / 校验 / dex2jar / 补 Guard assets。
                jar = await TvBoxJarCache.PrepareAsync(jarSpec);
            }
            var response = await RequestAsync(new JsonObject
            {
                ["op"] = "load",
                ["site"] = key.ToLowerInvariant(),
                ["className"] = site.ClassName,
                ["ext"] = site.ExtJson,
                ["jars"] = new JsonArray(JsonValue.Create(jar)),
            }, TimeSpan.FromSeconds(35));

            if (!response.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
                throw new InvalidOperationException($"装载 {site.CleanName} 失败：{error}");
            }
            _loaded.Add(key);
            LoadLog($"OK site={key} class={site.ClassName} jar={jar}");
        }
        catch (Exception ex)
        {
            LoadLog($"FAIL site={key} class={site.ClassName} spec={jarSpec} jar={jar}{Environment.NewLine}{ex}");
            throw;
        }
    }

    private static void LoadLog(string text)
    {
        try
        {
            var path = Path.Combine(DataDir(), "load-errors.log");
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
            // 诊断日志不能影响主流程
        }
    }

    public async Task<string> CallAsync(string siteKey, string method, params object?[] args)
    {
        await EnsureStartedAsync();
        var node = JsonSerializer.SerializeToNode(args);
        var response = await RequestAsync(new JsonObject
        {
            ["op"] = "call",
            ["site"] = siteKey.ToLowerInvariant(),
            ["method"] = method,
            ["args"] = node,
        }, TimeSpan.FromSeconds(28));

        if (!response.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
            throw new InvalidOperationException($"{method} 失败：{error}");
        }
        return response.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String
            ? result.GetString() ?? ""
            : result.ToString();
    }

    private async Task<JsonElement> RequestAsync(JsonObject payload, TimeSpan timeout)
    {
        if (_process is null || _stdin is null || _process.HasExited)
        {
            _ready = false;
            await EnsureStartedAsync();
        }

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        payload["id"] = id;

        var line = payload.ToJsonString();
        await _writeGate.WaitAsync();
        try
        {
            await _stdin!.WriteLineAsync(line);
            await _stdin.FlushAsync();
        }
        catch
        {
            _pending.TryRemove(id, out _);
            _ready = false;
            throw;
        }
        finally
        {
            _writeGate.Release();
        }

        var delay = Task.Delay(timeout);
        var completed = await Task.WhenAny(tcs.Task, delay);
        if (completed != tcs.Task)
        {
            _pending.TryRemove(id, out _);
            throw new TimeoutException($"TVBox 桥响应超时（{timeout.TotalSeconds:0}s）");
        }
        return await tcs.Task;
    }

    private void StartProcess()
    {
        var bridgeRoot = ResolveBridgeRoot();
        var java = Path.Combine(bridgeRoot, "jre", "bin", "java.exe");
        var bridgeJar = Path.Combine(bridgeRoot, "bridge.jar");
        if (!File.Exists(java))
        {
            throw new FileNotFoundException($"找不到 JavaBridge JRE：{java}");
        }
        if (!File.Exists(bridgeJar))
        {
            throw new FileNotFoundException($"找不到 JavaBridge：{bridgeJar}");
        }

        var deps = new[]
        {
            "org-json.jar", "gson.jar", "okhttp3.jar", "okio.jar", "kotlin-stdlib.jar", "asm-9.5.jar",
        };
        var cp = string.Join(";", deps.Select(x => Path.Combine(bridgeRoot, "vendor", "deps", x)).Append(bridgeJar));

        var psi = new ProcessStartInfo
        {
            FileName = java,
            WorkingDirectory = ResolveWorkDir(bridgeRoot),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1");
        psi.ArgumentList.Add($"-Dcatclaw.gates={Gates}");
        // 必须带宿主 PID：bridge.Server 的 parent watchdog 靠它，否则强制结束
        // CatClawVideo 后 java.exe 会一直留在后台，抢 guardctrl 端口并锁住 bridge.jar。
        psi.ArgumentList.Add($"-Dcatclaw.ppid={Environment.ProcessId}");
        psi.ArgumentList.Add("-Darmlayer.qemu=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/qemu-aarch64-static");
        psi.ArgumentList.Add("-Darmlayer.sysroot=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/sysroot");
        psi.ArgumentList.Add("-Darmlayer.host=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/jnihost_arm64");
        psi.ArgumentList.Add($"-Ddata.dir={DataDir()}");
        psi.ArgumentList.Add("-cp");
        psi.ArgumentList.Add(cp);
        psi.ArgumentList.Add("bridge.Server");
        psi.Environment["bridge.keepStdio"] = "1";

        _process = Process.Start(psi) ?? throw new InvalidOperationException("JavaBridge 进程启动失败");
        _stdin = _process.StandardInput;
        _reader = Task.Run(() => ReadLoopAsync(_process));
        _ = Task.Run(() => DrainErrorAsync(_process));
    }

    private async Task ReadLoopAsync(Process process)
    {
        try
        {
            while (!process.HasExited)
            {
                var line = await process.StandardOutput.ReadLineAsync();
                if (line is null)
                {
                    break;
                }
                if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{"))
                {
                    continue;
                }
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("id", out var idNode) || !idNode.TryGetInt32(out var id))
                    {
                        continue; // ui-dialog / ui-toast 等主动事件，当前页面不需要
                    }
                    if (_pending.TryRemove(id, out var tcs))
                    {
                        tcs.TrySetResult(root.Clone());
                    }
                }
                catch
                {
                    // 单行坏 JSON 不拖垮整个桥
                }
            }
        }
        catch
        {
        }
        finally
        {
            _ready = false;
            foreach (var entry in _pending)
            {
                entry.Value.TrySetException(new IOException("TVBox 桥已断开"));
            }
            _pending.Clear();
        }
    }

    private async Task DrainErrorAsync(Process process)
    {
        try
        {
            var log = Path.Combine(DataDir(), "bridge.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            await using var writer = new StreamWriter(log, append: true, Encoding.UTF8);
            while (!process.HasExited)
            {
                var line = await process.StandardError.ReadLineAsync();
                if (line is null)
                {
                    break;
                }
                await writer.WriteLineAsync(line);
            }
        }
        catch
        {
        }
    }

    private static string ResolveWorkDir(string bridgeRoot)
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_TVBOX_WORK");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
        {
            return env;
        }
        var candidate = Path.GetFullPath(Path.Combine(bridgeRoot, "..", "..", ".jretest"));
        if (Directory.Exists(candidate))
        {
            return candidate;
        }
        return @"D:\Code\.jretest";
    }

    private static string ResolveBridgeRoot()
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_JAVABRIDGE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "bridge.jar")))
        {
            return env;
        }
        var bundled = Path.Combine(AppContext.BaseDirectory, "JavaBridge");
        if (File.Exists(Path.Combine(bundled, "bridge.jar")))
        {
            return bundled;
        }
        return @"D:\Code\CatClawVideo\JavaBridge";
    }

    public static string ResolveJarPath()
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_TVBOX_JAR");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
        {
            return env;
        }
        var bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "tvbox-spider.jar");
        if (File.Exists(bundled))
        {
            return bundled;
        }
        throw new FileNotFoundException(
            "订阅没有配置 spider / 站点 jar，程序目录也没有 Assets\\tvbox-spider.jar；" +
            "请在订阅 JSON 里提供全局 spider 或站点级 jar。");
    }

    private static string DataDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "tvbox");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public void Dispose()
    {
        try
        {
            _process?.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        _ready = false;
        _process = null;
        _stdin = null;
    }
}
