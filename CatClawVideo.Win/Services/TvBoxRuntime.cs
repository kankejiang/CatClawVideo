using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 一个可装载的 TVBox 站点（来自订阅 JSON）。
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

/// <summary>
/// 站点 jar 是 ftyguard 加固壳（饭太硬 / 海阔那一族）：真实爬虫类在 assets/*.guard 里加密，
/// 必须由 ARM64 的 ftyguard so 在 Android ART 里解壳。桌面 JVM 只能实例化壳类，
/// 壳内部的真实 spider 永远是 null，所以这里提前给出可读的结论，而不是让它 NPE。
/// </summary>
public sealed class NativeGuardRequiredException : Exception
{
    public NativeGuardRequiredException(string siteName)
        : base($"「{siteName}」是 ftyguard 加固包（assets/*.guard + ARM64 so），需要 Android ART 运行时解壳，桌面端装不起来")
    {
    }
}

public sealed class TvBoxConfigDoc
{    public string Spider { get; init; } = "";
    public List<TvBoxSiteConfig> Sites { get; init; } = new();
    public List<string> VipFlags { get; init; } = new();
    public string RawPath { get; init; } = "";
}

/// <summary>
/// 订阅配置读取。只认用户导入的订阅（LoadFromUrlAsync / LoadFromCacheAsync），
/// 不再有任何内置默认源 —— 与 TVBox 一致：源由用户自己加。
/// </summary>
public static class TvBoxConfigService
{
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

    /// <summary>
    /// 当前启用的导入订阅快照路径。之前只在内存里（_configCachePath），重启就丢，
    /// 表现是「明明启用了某个订阅，下次打开又回到旧源」。
    /// </summary>
    private static string ActiveSourcePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "CatClawVideo", "active-source.txt");
    }

    private static string ReadActiveSourcePath()
    {
        try
        {
            var path = ActiveSourcePath();
            if (File.Exists(path))
            {
                return File.ReadAllText(path, Encoding.UTF8).Trim().TrimStart('\uFEFF');
            }
        }
        catch
        {
        }
        return "";
    }

    private static void WriteActiveSourcePath(string cachePath)
    {
        try
        {
            var path = ActiveSourcePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, cachePath ?? "", new UTF8Encoding(false));
        }
        catch
        {
            // 只是记住上次用的源，写失败不影响本次
        }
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
        // 用户还没选过站点：留空，由 FindSite 取订阅里的第一个。
        // （以前这里默认 "FishMuou"，等于给某个具体站点开小灶。）
        return "";
    }

    /// <summary>
    /// 加载用户粘贴的 TVBox / 影视仓订阅：先走 TvBoxSubscriptionDecoder
    /// （okhttp UA、图片尾部 base64、jiemi.php），再按同一套 TvBoxConfigDoc 解析。
    /// 解析成功后把明文快照落盘，并把这条订阅记进 imports.json —— 重启后源列表还在，
    /// 不需要用户再粘贴一次地址。
    /// </summary>
    public static async Task<TvBoxConfigDoc> LoadFromUrlAsync(string url, string? displayName = null,
        bool activate = false)
    {
        var payload = await TvBoxSubscriptionDecoder.FetchAsync(url);
        var doc = Parse(payload.Text, "remote:" + payload.FinalUrl);
        if (doc.Sites.Count == 0)
        {
            throw new InvalidOperationException("订阅里没有站点（sites 为空）");
        }

        var cache = CacheSnapshot(url, doc, payload.Text);
        SaveImported(new ImportedSource(
            string.IsNullOrWhiteSpace(displayName) ? SuggestName(url) : displayName.Trim(),
            url.Trim(), cache, doc.Sites.Count, DateTimeOffset.Now));

        // 导入 ≠ 启用：只有用户真的「切换并载入」才把这份配置设成当前片源，
        // 否则一导入就把首页从能用的源换到一个装不起来的源。
        if (activate)
        {
            lock (Gate)
            {
                _config = doc;
                _configCachePath = cache;
            }
            WriteActiveSourcePath(cache);
        }
        return doc;
    }

    /// <summary>导入过的订阅里缓存的明文配置路径（当前活动的那份）。</summary>
    private static string _configCachePath = "";

    /// <summary>当前活动配置是否来自用户导入。</summary>
    public static string CurrentImportPath
    {
        get { lock (Gate) { return _configCachePath; } }
    }

    /// <summary>界面上显示的活动片源名字（就是用户自己起的订阅名，没有就标「本地配置」）。</summary>
    public static string ActiveSourceLabel
    {
        get
        {
            var path = CurrentImportPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return "本地配置";
            }
            var hit = LoadImports().FirstOrDefault(x =>
                string.Equals(x.CachePath, path, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(hit?.Name) ? "已导入片源" : hit!.Name;
        }
    }

    /// <summary>从本地快照装载一条已导入的订阅（重启后切站点用，不再打网络）。</summary>
    public static async Task<TvBoxConfigDoc> LoadFromCacheAsync(string cachePath, bool activate = false)
    {
        if (!File.Exists(cachePath))
        {
            throw new FileNotFoundException("订阅快照已丢失，请重新导入这个地址", cachePath);
        }
        var text = await File.ReadAllTextAsync(cachePath, Encoding.UTF8);
        var doc = Parse(text, cachePath);
        if (activate)
        {
            lock (Gate)
            {
                _config = doc;
                _configCachePath = cachePath;
            }
            WriteActiveSourcePath(cachePath);
        }
        return doc;
    }

    private static string SourceDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "sources");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CacheSnapshot(string url, TvBoxConfigDoc doc, string text)
    {
        try
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(url.Trim())))[..12].ToLowerInvariant();
            var path = Path.Combine(SourceDir(), $"import-{hash}.json");
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }
        catch
        {
            return doc.RawPath.StartsWith("remote:", StringComparison.Ordinal) ? "" : doc.RawPath;
        }
    }

    /// <summary>按地址猜一个能显示的名字：饭太硬.cc → 饭太硬。</summary>
    public static string SuggestName(string url)
    {
        try
        {
            var host = new Uri(url).Host;
            var idn = new IdnMapping();
            var unicode = idn.GetUnicode(host);
            var parts = unicode.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].StartsWith("www", StringComparison.OrdinalIgnoreCase))
            {
                return parts[1] + " TV";
            }
            return parts.Length > 0 ? parts[0] + " TV" : "TVBox 订阅";
        }
        catch
        {
            return "TVBox 订阅";
        }
    }

    public sealed record ImportedSource(
        string Name, string Url, string CachePath, int SiteCount, DateTimeOffset ImportedAt);

    public static IReadOnlyList<ImportedSource> LoadImports()
    {
        try
        {
            var path = Path.Combine(SourceDir(), "imports.json");
            if (!File.Exists(path))
            {
                return Array.Empty<ImportedSource>();
            }
            return JsonSerializer.Deserialize<List<ImportedSource>>(File.ReadAllText(path, Encoding.UTF8))
                   ?? new List<ImportedSource>();
        }
        catch
        {
            return Array.Empty<ImportedSource>();
        }
    }

    public static void SaveImported(ImportedSource item)
    {
        try
        {
            var list = LoadImports().ToList();
            var index = list.FindIndex(x => string.Equals(x.Url, item.Url, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                list[index] = item;
            }
            else
            {
                list.Add(item);
            }
            File.WriteAllText(Path.Combine(SourceDir(), "imports.json"),
                JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch
        {
            // 记不住只影响下次启动的回填，不影响本次导入
        }
    }

    public static void RemoveImported(string url)
    {
        try
        {
            var list = LoadImports()
                .Where(x => !string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase))
                .ToList();
            File.WriteAllText(Path.Combine(SourceDir(), "imports.json"),
                JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    /// <summary>这条订阅里有没有桌面 JVM 装不起来的加固站（ftyguard 一类）。</summary>
    public static string? GuardBlockedReason(TvBoxConfigDoc doc)    {
        if (doc.Sites.Count == 0)
        {
            return null;
        }
        var guarded = doc.Sites.Count(site => TvBoxJarCache.LooksLikeNativeGuard(site.Jar));
        return guarded == doc.Sites.Count
            ? $"这 {guarded} 个站点都是 ftyguard 加固包（assets/*.guard + ARM64 so），需要 Android ART 运行时解壳"
            : null;
    }

    /// <summary>重启回填源列表时判断这条快照要不要标「需 ART」。</summary>
    public static bool SnapshotNeedsArt(string cachePath)
    {
        try
        {
            if (!File.Exists(cachePath))
            {
                return false;
            }
            var doc = Parse(File.ReadAllText(cachePath, Encoding.UTF8), cachePath);
            return GuardBlockedReason(doc) is not null;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<TvBoxConfigDoc> LoadAsync(bool refresh = false)
    {
        // 启动时优先恢复「上次启用的导入订阅」：否则重启后源列表是空的，
        // 用户会以为自己启用的源没生效。
        if (!refresh)
        {
            string saved;
            lock (Gate)
            {
                if (_config is not null)
                {
                    return _config;
                }
                saved = _configCachePath.Length > 0 ? _configCachePath : ReadActiveSourcePath();
            }
            if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved))
            {
                try
                {
                    return await LoadFromCacheAsync(saved, activate: true);
                }
                catch
                {
                    // 快照坏了就落回默认源
                }
            }
        }

        lock (Gate)
        {
            if (!refresh && _config is not null)
            {
                return _config;
            }
        }

        // 没有用户导入的订阅就没有片源：不回落到任何内置源。
        throw new InvalidOperationException("还没有片源，先在「片源」里接入一个订阅");
    }

    /// <summary>
    /// 在配置里挑一个站点：优先用户选过的 key，没有就取第一个。
    /// 不按具体爬虫类名做兜底（以前这里写死 FishCloud / Libvio，属于对某个源的偏见）。
    /// </summary>
    public static TvBoxSiteConfig? FindSite(TvBoxConfigDoc config, string? key = null)
    {
        var wanted = key ?? SelectedKey;
        return config.Sites.FirstOrDefault(x => string.Equals(x.Key, wanted, StringComparison.OrdinalIgnoreCase))
               ?? config.Sites.FirstOrDefault();
    }

    private static TvBoxConfigDoc Parse(string text, string path)
    {
        // 饭太硬 / 影视仓的部分订阅里带 // 注释和尾逗号，
        // System.Text.Json 默认严格模式会报 '/' is an invalid start of a value。
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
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
        "com.github.catvod.spider.FishCrypto#i," +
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
    private readonly ConcurrentDictionary<string, string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private Process? _process;
    private StreamWriter? _stdin;
    private Task? _reader;
    private int _nextId = 1;
    private volatile bool _ready;

    // ── ART 通道（2026-11-29）───────────────────────────────────────────────
    // ftyguard 壳的类体在 assets/*.guard 里加密，只有真 ART + ARM64 so 能装起来。
    // 这条通道起 QEMU x86_64 ART guest（工具 tools/ArtBridgeHost），guest 内的
    // bridge.Server 与宿主 java 版是同一套源码 ⇒ 同一套 JSON 协议，宿主只换传输。
    // 站点按需分流：壳站点走 ART，普通站点仍走宿主 JRE（不必为轻量源付 VM 开销）。
    private readonly HashSet<string> _artSites = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _artGate = new(1, 1);
    private Process? _artHost;
    private StreamWriter? _artOut;
    private volatile bool _artReady;
    private TcpClient? _artClient;

    // guest 里爬虫的 /proxy 与 GoProxy 都绑在 guest 回环，宿主经 hostfwd 隧道才可达。
    // 端口由 ArtBridgeHost 的 TUNNELS= 行给出（每次起 VM 动态分配）。
    private volatile int _artProxyPort;
    private volatile int _artGoProxyPort;

    /// <summary>
    /// JavaBridge 上行事件（ui-dialog / ui-qr / ui-rows / ui-dismiss / ui-toast）。
    /// 这些事件没有 id，不能当请求响应处理；由 SpiderUiHost 渲染成 WinUI 原生对话框。
    /// </summary>
    public event EventHandler<UiEventPayload>? UiEventReceived;

    /// <summary>上行 UI 事件 + 它来自哪条桥（false=.NET/JRE 桥 stdin，true=ART guest 桥）。</summary>
    public sealed class UiEventPayload : EventArgs
    {
        public JsonElement Event { get; }
        public bool FromArt { get; }

        public UiEventPayload(JsonElement ev, bool fromArt)
        {
            Event = ev;
            FromArt = fromArt;
        }
    }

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
        if (_loaded.TryGetValue(key, out var loadedExt) &&
            string.Equals(loadedExt, site.ExtJson, StringComparison.Ordinal))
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
            // ftyguard 壳：真实类在 assets/*.guard（加密）里，只有 ARM64 so + ART 能解。
            // 2026-11-29：不再直接拒绝 —— 交给 ART guest（真 ART 13 + arm64 binfmt 转译）。
            if (TvBoxJarCache.LooksLikeNativeGuard(jar))
            {
                // ART 只吃 dex jar：jars-runtime 那份是 dex2jar 的 .class 包，必须换回 jars-http 原件。
                var rawJar = TvBoxJarCache.RawPathOf(jarSpec) ?? jar;
                await LoadGuardSiteOnArtAsync(site, rawJar);
                _loaded[key] = site.ExtJson;
                LoadLog($"OK(ART) site={key} class={site.ClassName} jar={rawJar}");
                return;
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
            _loaded[key] = site.ExtJson;
            LoadLog($"OK site={key} class={site.ClassName} jar={jar}");
        }
        catch (Exception ex)
        {
            LoadLog($"FAIL site={key} class={site.ClassName} spec={jarSpec} jar={jar}{Environment.NewLine}{ex}");
            throw;
        }
    }

    /// <summary>
    /// 壳站点装载到 ART guest：写文件（writefile 白名单 /data/cache/sharedb/）→ load。
    /// guest 里是真 ART，壳的 DexNative 会从 assets 抽 ARM64 so，经 binfmt 就地执行解壳。
    /// </summary>
    private async Task LoadGuardSiteOnArtAsync(TvBoxSiteConfig site, string jar)
    {
        await EnsureArtAsync().ConfigureAwait(false);

        var bytes = await File.ReadAllBytesAsync(jar).ConfigureAwait(false);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))[..12].ToLowerInvariant();
        var guestPath = $"/data/cache/sharedb/{hash}.jar";

        var write = await RequestAsync(new JsonObject
        {
            ["op"] = "writefile",
            ["path"] = guestPath,
            ["data"] = Convert.ToBase64String(bytes),
        }, TimeSpan.FromSeconds(120), useArt: true).ConfigureAwait(false);
        if (!write.TryGetProperty("ok", out var wok) || !wok.GetBoolean())
        {
            throw new InvalidOperationException($"{site.CleanName} 送进 ART 失败：{write}");
        }

        var response = await RequestAsync(new JsonObject
        {
            ["op"] = "load",
            ["site"] = site.Key.ToLowerInvariant(),
            ["className"] = site.ClassName,
            ["ext"] = site.ExtJson,
            ["jars"] = new JsonArray(JsonValue.Create(guestPath)),
            ["rawJar"] = guestPath,
        }, TimeSpan.FromSeconds(120), useArt: true).ConfigureAwait(false);

        if (!response.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
            throw new InvalidOperationException($"装载 {site.CleanName} 失败（ART）：{error}");
        }
        _artSites.Add(site.Key);
    }

    private async Task EnsureArtAsync()
    {
        if (_artReady && _artOut is not null && _artHost is { HasExited: false })
        {
            return;
        }
        await _artGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_artReady && _artOut is not null && _artHost is { HasExited: false })
            {
                return;
            }
            // 上一轮起了 VM 却没连上（端口没给出来/连接失败）：先收掉，避免两个 8GB guest 叠着跑。
            if (_artHost is { HasExited: false })
            {
                try
                {
                    _artHost.Kill(entireProcessTree: true);
                    _artHost.WaitForExit(8000);
                }
                catch
                {
                }
            }
            _artHost = null;
            _artOut = null;
            _artClient?.Dispose();
            _artClient = null;

            var exe = ResolveArtHostExe();
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            var runtimeDir = Environment.GetEnvironmentVariable("CATCLAW_ART_RUNTIME");
            if (!string.IsNullOrWhiteSpace(runtimeDir))
            {
                psi.Environment["ART_RUNTIME_DIR"] = runtimeDir;
            }
            psi.Environment["ART_MEM_MB"] = Environment.GetEnvironmentVariable("CATCLAW_ART_MEM_MB") ?? "8192";

            // 发布版：QemuGuest 与 exe 同目录。Rust 宿主的 cwd 不一定是安装目录，
            // 所以显式给 ART_RUNTIME_DIR（显式 CATCLAW_ART_RUNTIME 优先）。
            if (string.IsNullOrWhiteSpace(runtimeDir))
            {
                var bundledGuest = Path.Combine(AppContext.BaseDirectory, "QemuGuest");
                if (Directory.Exists(bundledGuest))
                {
                    psi.Environment["ART_RUNTIME_DIR"] = bundledGuest;
                }
            }
            psi.WorkingDirectory = AppContext.BaseDirectory;

            _artHost = Process.Start(psi) ?? throw new InvalidOperationException("ART 桥进程启动失败");
            _ = Task.Run(() => DrainArtErrorAsync(_artHost));

            // 首行 PORT=<n>；冷启（解 408MB initrd + ART 起 VM）实测 15~25s，给足 4 分钟。
            var portLine = await _artHost.StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromMinutes(4)).ConfigureAwait(false);
            if (portLine is null || !portLine.StartsWith("PORT=", StringComparison.Ordinal) ||
                !int.TryParse(portLine[5..].Trim(), out var port))
            {
                throw new InvalidOperationException($"ART 桥没有给出端口（首行：{portLine ?? "(null)"}）");
            }

            // 可选第二行 TUNNELS=proxy=<宿主端口>;goproxy=<宿主端口>；旧版 exe 没有这行。
            _artProxyPort = 0;
            _artGoProxyPort = 0;
            try
            {
                var tunnelLine = await _artHost.StandardOutput.ReadLineAsync()
                    .WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                if (tunnelLine is not null && tunnelLine.StartsWith("TUNNELS=", StringComparison.Ordinal))
                {
                    foreach (var part in tunnelLine[8..].Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = part.Split('=', 2);
                        if (kv.Length != 2 || !int.TryParse(kv[1], out var pp) || pp <= 0)
                        {
                            continue;
                        }
                        if (kv[0] == "proxy") _artProxyPort = pp;
                        else if (kv[0] == "goproxy") _artGoProxyPort = pp;
                    }
                }
            }
            catch (TimeoutException)
            {
            }

            var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
            _artClient = client;
            var stream = client.GetStream();
            _artOut = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            var reader = new StreamReader(stream, Encoding.UTF8);
            _ = Task.Run(() => ReadLoopAsync(reader));
            _artReady = true;
            LoadLog($"ART 桥就绪 port={port} proxy={_artProxyPort} goproxy={_artGoProxyPort}");
        }
        finally
        {
            _artGate.Release();
        }
    }

    private static async Task DrainArtErrorAsync(Process process)
    {
        try
        {
            var log = Path.Combine(DataDir(), "art-bridge.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            await using var writer = new StreamWriter(log, append: true, Encoding.UTF8);
            while (!process.HasExited)
            {
                var line = await process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }
                await writer.WriteLineAsync(line).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    private static string ResolveArtHostExe()
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_ART_HOST");
        var rustCandidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "catclaw-art-host.exe"),
            @"D:\Code\CatClawVideo\backend\target\release\catclaw-art-host.exe",
        };

        // 1) 直接给路径
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
        {
            return env;
        }
        var forceDotnet = string.Equals(env, "dotnet", StringComparison.OrdinalIgnoreCase);
        var forceRust = string.Equals(env, "rust", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(env) && !forceDotnet && !forceRust)
        {
            throw new FileNotFoundException($"CATCLAW_ART_HOST 指向的文件不存在：{env}");
        }

        // 2) 默认优先 Rust 宿主；CATCLAW_ART_HOST=dotnet 强制回退 .NET。
        if (!forceDotnet)
        {
            foreach (var candidate in rustCandidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            if (forceRust)
            {
                throw new FileNotFoundException(
                    "CATCLAW_ART_HOST=rust，但找不到 catclaw-art-host.exe（先跑 tools\\build-art-host.bat）");
            }
        }

        // 3) .NET 回退
        var roots = new[] { AppContext.BaseDirectory, @"D:\Code\CatClawVideo\tools\ArtBridgeHost\bin\Release\net11.0" };
        foreach (var root in roots)
        {
            var p = Path.Combine(root, "ArtBridgeHost.exe");
            if (File.Exists(p))
            {
                return p;
            }
        }
        throw new FileNotFoundException("找不到 ART 宿主（catclaw-art-host.exe / ArtBridgeHost.exe）");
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
        var useArt = _artSites.Contains(siteKey);
        LoadLog($"CALL {(useArt ? "ART" : "JVM")} site={siteKey} method={method} args={node?.ToJsonString()}");
        var response = await RequestAsync(new JsonObject
        {
            ["op"] = "call",
            ["site"] = siteKey.ToLowerInvariant(),
            ["method"] = method,
            ["args"] = node,
        }, TimeSpan.FromSeconds(28), useArt);
        var preview = response.ToString();
        LoadLog($"CALL-RESP {method} {preview.Length}B {(preview.Length > 400 ? preview[..400] : preview)}");

        if (!response.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
            throw new InvalidOperationException($"{method} 失败：{error}");
        }
        return response.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String
            ? result.GetString() ?? ""
            : result.ToString();
    }

    /// <summary>
    /// 调用爬虫的原生 action（TVBox 设置项的统一入口）。所有设置卡片都走这里，
    /// 宿主不按网盘类型写死分发；jar 自己会把界面通过 ui-dialog 上行。
    /// </summary>
    public async Task<string> CallActionAsync(string? siteKey, string action)
    {
        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, siteKey)
                   ?? throw new InvalidOperationException("没有可用的 TVBox 站点");
        await LoadSiteAsync(site);
        return await CallAsync(site.Key, "action", action);
    }

    /// <summary>
    /// 回传原生对话框的用户操作（which：列表下标≥0，按钮 -1/-2/-3）。
    /// <para>必须写回**产生该 ui 事件的那条桥**：ART guest 的对话框事件来自
    /// <c>_artOut</c>，JRE 桥的来自 <c>_stdin</c>。以前只写 <c>_stdin</c>，
    /// ART 站点上就表现为「弹窗点按钮没反应」（结果被静默丢弃）。</para>
    /// </summary>
    public async Task SendUiResultAsync(int seq, int which, bool useArt = false)
    {
        StreamWriter? writer;
        if (useArt)
        {
            if (!_artReady || _artOut is null || _artHost is not { HasExited: false })
            {
                LogUiResult($"ART 通道未就绪，丢弃 ui-result seq={seq} which={which}");
                return;
            }
            writer = _artOut;
        }
        else if (_stdin is not null && _process is { HasExited: false })
        {
            writer = _stdin;
        }
        else if (_artReady && _artOut is not null && _artHost is { HasExited: false })
        {
            // 兜底：事件源未标注时，ART 在跑就用 ART（当前产品默认就是 ART 通道）。
            writer = _artOut;
        }
        else
        {
            LogUiResult($"没有可用通道，丢弃 ui-result seq={seq} which={which}");
            return;
        }

        var line = new JsonObject
        {
            ["id"] = -1,
            ["op"] = "ui-result",
            ["seq"] = seq,
            ["which"] = which,
        }.ToJsonString();
        await _writeGate.WaitAsync();
        try
        {
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
            LogUiResult($"sent ui-result seq={seq} which={which} art={ReferenceEquals(writer, _artOut)}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// guest 周期上行 prefs-sync / file-sync（网盘 Cookie、SharedPreferences 快照）。
    /// guest 的 /data 是 tmpfs，冷启即清；这里落到宿主 shared_prefs，下次启动由
    /// Rust ART 宿主在 spider 代码之前 prefsput 回灌，登录态才不会每次重启丢。
    /// </summary>
    private static void PersistBridgeSyncEvent(string evName, JsonElement root)
    {
        var dir = Path.Combine(DataDir(), "shared_prefs");
        Directory.CreateDirectory(dir);
        if (evName == "prefs-sync")
        {
            var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            var xml = root.TryGetProperty("xml", out var x) ? x.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || xml is null)
            {
                return;
            }
            var file = Path.GetFileName(name);
            if (string.IsNullOrWhiteSpace(file))
            {
                return;
            }
            if (file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                file = file[..^4];
            }
            if (!string.IsNullOrWhiteSpace(file))
            {
                File.WriteAllText(Path.Combine(dir, file + ".xml"), xml);
            }
            return;
        }
        if (evName != "file-sync" ||
            !root.TryGetProperty("files", out var files) ||
            files.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        foreach (var item in files.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
            var b64 = item.TryGetProperty("b64", out var b) ? b.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(b64))
            {
                continue;
            }
            var file = Path.GetFileName(name);
            if (string.IsNullOrWhiteSpace(file))
            {
                continue;
            }
            try
            {
                File.WriteAllBytes(Path.Combine(dir, file), Convert.FromBase64String(b64));
            }
            catch
            {
                // 单个文件坏掉不影响其它 Cookie
            }
        }
    }

    private static void LogUiResult(string text)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(DataDir(), "ui-host.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    private async Task<JsonElement> RequestAsync(JsonObject payload, TimeSpan timeout, bool useArt = false)
    {
        if (useArt)
        {
            if (!_artReady || _artOut is null || _artHost is not { HasExited: false })
            {
                _artReady = false;
                await EnsureArtAsync().ConfigureAwait(false);
            }
        }
        else if (_process is null || _stdin is null || _process.HasExited)
        {
            _ready = false;
            await EnsureStartedAsync();
        }

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        payload["id"] = id;

        var line = payload.ToJsonString();
        var writer = useArt ? _artOut : _stdin;
        await _writeGate.WaitAsync();
        try
        {
            await writer!.WriteLineAsync(line);
            await writer.FlushAsync();
        }
        catch
        {
            _pending.TryRemove(id, out _);
            if (useArt) _artReady = false; else _ready = false;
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
            // FishConfig 的原生设置项会走 WebDAV / 二维码生成；缺这三个依赖时 action
            // 会在 P1.c0 / zxing 处抛 ClassNotFoundException，原生对话框根本不会弹。
            "sardine-android.jar", "simple-xml.jar", "zxing-core.jar",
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
        // 2026-11-29：真正跑 TVBox 源的是 TvBoxRuntime 这条 JRE，不是 LocalArmBridge。
        // 让它在三件套 + QemuGuest 齐备时直接走 QEMU system guest，不再依赖 WSL。
        var armRuntimeDir = Path.Combine(bridgeRoot, "armlayer", "runtime");
        var armQemuSystem = ResolveArmRuntimeFile(armRuntimeDir, "qemu-system-aarch64.exe", "CATCLAW_ARM_QEMU_SYSTEM");
        var armKernel = ResolveArmRuntimeFile(armRuntimeDir, "vmlinuz-virt", "CATCLAW_ARM_KERNEL");
        var armInitrd = ResolveArmRuntimeFile(armRuntimeDir, "arm_rpc.cpio.gz", "CATCLAW_ARM_INITRD");
        var armDllDir = FindQemuGuestDir(bridgeRoot);
        if (armQemuSystem is not null && armKernel is not null && armInitrd is not null && armDllDir is not null)
        {
            psi.ArgumentList.Add("-Darmlayer.transport=system");
            psi.ArgumentList.Add("-Darmlayer.qemuSystem=" + armQemuSystem);
            psi.ArgumentList.Add("-Darmlayer.kernel=" + armKernel);
            psi.ArgumentList.Add("-Darmlayer.initrd=" + armInitrd);
            psi.ArgumentList.Add("-Darmlayer.console=" + Path.Combine(Path.GetTempPath(), "arm_console.log"));
            psi.ArgumentList.Add("-Darmlayer.qemuDllDir=" + armDllDir);
        }
        else
        {
            psi.ArgumentList.Add("-Darmlayer.qemu=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/qemu-aarch64-static");
            psi.ArgumentList.Add("-Darmlayer.sysroot=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/sysroot");
            psi.ArgumentList.Add("-Darmlayer.host=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/jnihost_arm64");
        }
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
                DispatchLine(line);
            }
        }
        catch
        {
        }
        finally
        {
            _ready = false;
        }
    }

    /// <summary>
    /// guest 里的爬虫把播放地址写成它自己的回环端口（/proxy=9978、GoProxy=5266），
    /// 宿主侧换成 QEMU hostfwd 隧道端口。只改这两个端点，其余原样。
    /// </summary>
    private string RewriteArtEndpoints(string line)
    {
        if (_artProxyPort > 0)
        {
            line = line.Replace("127.0.0.1:9978", "127.0.0.1:" + _artProxyPort, StringComparison.Ordinal)
                       .Replace("localhost:9978", "127.0.0.1:" + _artProxyPort, StringComparison.Ordinal);
            // 壳的本地流中转（Art.java GUEST_STREAM_PORT：guest 内 6678..6686，play URL 形如
            // http://127.0.0.1:6678/proxy/play/<盘>/<文件>）宿主直接连不到；必须也走 proxy 隧道，
            // Art 的 9978 /proxy 服务会把 /proxy/play/ 原样透传给壳流服务（含 gp= 与 66xx 扫描）。
            line = System.Text.RegularExpressions.Regex.Replace(
                line,
                @"(?:127\.0\.0\.1|localhost):66(?:7[89]|8[0-6])",
                "127.0.0.1:" + _artProxyPort);
        }
        if (_artGoProxyPort > 0)
        {
            line = line.Replace("127.0.0.1:5266", "127.0.0.1:" + _artGoProxyPort, StringComparison.Ordinal)
                       .Replace("localhost:5266", "127.0.0.1:" + _artGoProxyPort, StringComparison.Ordinal);
        }
        return line;
    }

    /// <summary>ART 通道（TCP）读取循环，与进程版共用同一套消息分发。</summary>
    private async Task ReadLoopAsync(StreamReader reader)
    {
        try
        {
            while (true)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }
                DispatchLine(RewriteArtEndpoints(line), fromArt: true);
            }
        }
        catch
        {
        }
        finally
        {
            _artReady = false;
        }
    }

    private void DispatchLine(string line, bool fromArt = false)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{"))
        {
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idNode) || !idNode.TryGetInt32(out var id))
            {
                // 原生设置项的对话框事件：交给 SpiderUiHost 渲染，不能再静默丢弃。
                if (root.TryGetProperty("ev", out var evNode) && evNode.ValueKind == JsonValueKind.String)
                {
                    var evName = evNode.GetString();
                    if (evName is "prefs-sync" or "file-sync")
                    {
                        try
                        {
                            PersistBridgeSyncEvent(evName, root);
                        }
                        catch
                        {
                            // 持久化失败不能拖垮桥读取循环
                        }
                    }
                    try
                    {
                        UiEventReceived?.Invoke(this, new UiEventPayload(root.Clone(), fromArt));
                    }
                    catch
                    {
                        // 宿主渲染异常不能拖垮桥的读取循环
                    }
                }
                return;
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
        // 发布版：bridgeRoot 是安装目录\JavaBridge，上两级可能不可写/不存在；
        // 工作目录必须存在，统一落到用户可写的 LocalAppData。
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CatClawVideo", "jretest");
        Directory.CreateDirectory(local);
        return local;
    }

    private static string? ResolveArmRuntimeFile(string runtimeDir, string name, string envName)
    {
        var env = Environment.GetEnvironmentVariable(envName);
        if (!string.IsNullOrWhiteSpace(env) && (File.Exists(env) || Directory.Exists(env)))
        {
            return env;
        }
        var p = Path.Combine(runtimeDir, name);
        return File.Exists(p) || Directory.Exists(p) ? p : null;
    }

    private static string? FindQemuGuestDir(string bridgeRoot)
    {
        // 开发机：D:\Code\CatClawVideo\QemuGuest；打包后：应用目录\QemuGuest。
        // 也兼容把 QemuGuest 放在 CatClawVideo.Maui 子目录的旧布局。
        var roots = new[]
        {
            AppContext.BaseDirectory,
            Path.GetFullPath(Path.Combine(bridgeRoot, "..")),
            bridgeRoot,
        };
        foreach (var root in roots)
        {
            var qg = Path.Combine(root, "QemuGuest");
            if (Directory.Exists(qg)) return qg;
            var qg2 = Path.Combine(root, "CatClawVideo.Maui", "QemuGuest");
            if (Directory.Exists(qg2)) return qg2;
        }
        return null;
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
        try
        {
            _artOut?.Dispose();
            _artClient?.Dispose();
            _artHost?.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        _artReady = false;
        _artOut = null;
        _artClient = null;
        _artHost = null;
    }
}
