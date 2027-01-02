using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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
    /// <summary>TVBox `searchable` 标记：默认参与搜索，searchable=0 时不参与（对齐安卓 declaredSearch）。</summary>
    public bool Searchable { get; init; } = true;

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
        : base($"「{siteName}」是 ftyguard 加固包（assets/*.guard + ARM64 so），需要「Tinydroid」运行时才能解壳运行")
    {
    }
}

/// <summary>
/// 请求还挂在桥上时，桥被重启了（旧 guest 已销毁），这条请求永远等不到响应。
/// <para>单独一种异常类型，是为了让上层能「等桥回来再重试一次」，
/// 而不是把 28 秒的超时当成站点故障报给用户。</para>
/// </summary>
public sealed class BridgeRestartingException : Exception
{
    public BridgeRestartingException(string message) : base(message)
    {
    }
}

public sealed class TvBoxConfigDoc
{    public string Spider { get; init; } = "";
    public List<TvBoxSiteConfig> Sites { get; init; } = new();
    public List<string> VipFlags { get; init; } = new();

    /// <summary>
    /// 订阅顶层的解析规则（TVBox <c>parses</c>/<c>parse</c> 数组）。
    /// 网页型线路（playerContent 返回的不是直链）要靠它换成能喂 mpv 的地址。
    /// </summary>
    public List<ParseRule> ParseRules { get; init; } = new();

    /// <summary>订阅顶层的弹幕接口模板（含 {name}/{episode} 占位符；空 = 用内置接口）。</summary>
    public string DanmakuTemplate { get; init; } = "";

    public string RawPath { get; init; } = "";
}

/// <summary>
/// 一条解析规则（对齐 TVBox <c>bean/ParseBean</c>）。
/// <para>type=1：JSON 解析接口，请求 <c>url</c> 参数后返回 <c>{"url": "直链"}</c>；
/// type=0 / url 为空：WebView 嗅探（本期只给出明确提示，见 ParseResolver）。</para>
/// </summary>
public sealed class ParseRule
{
    public string Name { get; init; } = "";

    /// <summary>0=Web 嗅探，1=JSON 解析接口</summary>
    public int Type { get; init; }

    public string Url { get; init; } = "";

    /// <summary>ext.flag：命中这些线路名（playerContent 第 1 参）时才用这条规则</summary>
    public List<string> Flags { get; init; } = new();

    /// <summary>ext.header：解析请求要带的请求头</summary>
    public Dictionary<string, string> Headers { get; init; } = new();

    /// <summary>ext.sniff / ext.jx 等标记，原样保留</summary>
    public int Sniff { get; init; }

    public bool IsJsonApi => Type == 1 && !string.IsNullOrWhiteSpace(Url);

    public bool IsSniffer => !IsJsonApi && (Type == 0 || string.IsNullOrWhiteSpace(Url) || Sniff == 1);

    public string Label => string.IsNullOrWhiteSpace(Name) ? Url : Name;

    /// <summary>这条规则是否声明支持某个线路 flag（没有声明 flag 视为「全部支持」）。</summary>
    public bool MatchesFlag(string? flag)
        => Flags.Count == 0
           || (flag is { Length: > 0 } &&
               Flags.Any(f => string.Equals(f, flag, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// 订阅配置读取。只认用户导入的订阅（LoadFromUrlAsync / LoadFromCacheAsync），
/// 不再有任何内置默认源 —— 与 TVBox 一致：源由用户自己加。
/// </summary>
public static class TvBoxConfigService
{
    private static readonly object Gate = new();
    private static readonly object ImportsGate = new();
    private static TvBoxConfigDoc? _config;

    /// <summary>当前订阅的顶层 spider（站点未自带 jar 时用它）。</summary>
    public static string CurrentSpider
    {
        get
        {
            lock (Gate)
            {
                return _config?.Spider ?? "";
            }
        }
    }

    /// <summary>当前订阅的顶层弹幕接口模板（空 = 用内置接口）。</summary>
    public static string CurrentDanmakuTemplate
    {
        get
        {
            lock (Gate)
            {
                return _config?.DanmakuTemplate ?? "";
            }
        }
    }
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
                // 落盘是相对 DataRoot 的路径；兼容旧版的绝对路径写法
                return FromStoredPath(File.ReadAllText(path, Encoding.UTF8).Trim().TrimStart('\uFEFF'));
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
            File.WriteAllText(path, ToStoredPath(cachePath), new UTF8Encoding(false));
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
        // 本地文件（含 .py / .json / .txt）和网络订阅走同一个入口：
        // Windows 的添加片源框一直提示“支持本地 JSON 路径”，但旧实现只放行 http(s)。
        if (TryNormalizeLocalSourcePath(url) is { Length: > 0 } localPath)
        {
            return await LoadFromLocalSourceAsync(localPath, displayName, activate).ConfigureAwait(false);
        }
        string decodedText;
        string finalUrl;
        string? previousBundle = null;
        if (NodeCatRuntime.IsConfigUrl(url))
        {
            previousBundle = NodeCatRuntime.CurrentBundleId;
            try
            {
                // 返回的站点 api 已带 node:<md5>: 标记，随快照落盘，之后按站点就能找回对应 bundle
                decodedText = await NodeCatRuntime.LoadConfigJsonAsync(url);
            }
            catch
            {
                // 新猫源没起来时把之前正在用的 bundle 装回去，别让现有订阅的站点跟着失效
                if (previousBundle is not null)
                {
                    try
                    {
                        await NodeCatRuntime.ActivateBundleAsync(previousBundle);
                    }
                    catch
                    {
                    }
                }
                throw;
            }
            finalUrl = url.Trim();
        }
        else
        {
            var payload = await TvBoxSubscriptionDecoder.FetchAsync(url);
            decodedText = payload.Text;
            finalUrl = payload.FinalUrl;
        }
        // 很多 TVBox 订阅把 spider / site.jar 写成 "./jar/spider.jar" 这类相对路径。
        // 桌面轻量方案不会像 Android 的 DexClassLoader 那样自动按订阅地址补全，
        // 必须先转成绝对 URL 再落缓存，否则会出现「订阅里的 jar 不存在」。
        decodedText = ResolveRelativeJarSpecs(decodedText, finalUrl);
        var doc = Parse(decodedText, "remote:" + finalUrl);
        if (doc.Sites.Count == 0)
        {
            throw new InvalidOperationException("订阅里没有站点（sites 为空）");
        }

        var cache = CacheSnapshot(url, doc, decodedText);
        var saved = SaveImported(new ImportedSource(
            string.IsNullOrWhiteSpace(displayName) ? SuggestName(url) : displayName.Trim(),
            url.Trim(), cache, doc.Sites.Count, DateTimeOffset.Now));
        if (!saved)
        {
            throw new InvalidOperationException(
                "订阅已解析，但导入列表保存失败；请检查数据目录权限后重试，否则重启后这条订阅会消失。");
        }

        // 导入 ≠ 启用：只有用户真的「切换并载入」才把这份配置设成当前片源，
        // 否则一导入就把首页从能用的源换到一个装不起来的源。
        if (activate)
        {
            _activeSourceCleared = false;
            lock (Gate)
            {
                _config = doc;
                _configCachePath = cache;
            }
            WriteActiveSourcePath(cache);
        }
        else if (previousBundle is not null && NodeCatRuntime.CurrentBundleId != previousBundle)
        {
            // 导入 ≠ 启用：只是预览/导入新猫源时，原来源还在用，把它的 Node 进程恢复回来
            try
            {
                await NodeCatRuntime.ActivateBundleAsync(previousBundle);
            }
            catch
            {
            }
        }
        return doc;
    }

    /// <summary>记录订阅导入失败的完整异常（排查「导入失败」时看 tvbox\load-errors.log）。</summary>
    public static void LogImportFailure(string url, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo", "tvbox");
            Directory.CreateDirectory(dir);
            var inner = ex.InnerException is null
                ? ""
                : $" | inner={ex.InnerException.GetType().Name}: {ex.InnerException.Message}";
            RollingLog.Append(
                Path.Combine(dir, "load-errors.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} IMPORT-FAIL url={url} {ex.GetType().Name}: {ex.Message}{inner}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    /// <summary>
    /// 把用户输入的本地文件地址规范成绝对路径；不是本地文件返回 null。
    /// 支持 `C:\...`、相对路径和 `file://`。
    /// </summary>
    public static string? TryNormalizeLocalSourcePath(string raw)
    {
        var text = (raw ?? "").Trim().Trim('"');
        if (text.Length == 0) return null;
        try
        {
            if (text.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                text = new Uri(text).LocalPath;
            }
            if (!File.Exists(text)) return null;
            return Path.GetFullPath(text);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 本地订阅/脚本导入。扩展名只是线索，最终按文件内容识别：
    /// JSON/TXT 配置、ZIP 包内配置、独立 .py Python 源（自动包成单站 TVBox 配置）。
    /// </summary>
    private static async Task<TvBoxConfigDoc> LoadFromLocalSourceAsync(
        string localPath, string? displayName, bool activate)
    {
        var info = new FileInfo(localPath);
        if (info.Length == 0)
        {
            throw new InvalidOperationException("本地文件是空的");
        }
        if (info.Length > 64L * 1024 * 1024)
        {
            throw new InvalidOperationException("本地文件超过 64 MB，不像是订阅配置或爬虫脚本");
        }
        var bytes = await File.ReadAllBytesAsync(localPath).ConfigureAwait(false);
        var sourcePath = localPath;
        var text = "";
        var isPythonScript = localPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase);
        var isZip = bytes.Length >= 2 && bytes[0] == 'P' && bytes[1] == 'K';

        if (isZip)
        {
            (sourcePath, text, isPythonScript) = ExtractLocalZip(bytes, localPath);
        }
        else if (!isPythonScript)
        {
            text = Encoding.UTF8.GetString(bytes);
            isPythonScript = LooksLikePythonSource(text);
        }

        string configText;
        if (isPythonScript)
        {
            // 独立 .py 直接引用原文件，不再复制到 LocalAppData：部分 Windows
            // 安全策略会阻止应用在应用数据下新建 .py，但读取用户导入的脚本正常。
            var script = isZip ? SaveLocalPythonScript(bytes, localPath) : localPath;
            var name = string.IsNullOrWhiteSpace(displayName)
                ? GuessPythonSourceName(text, localPath)
                : displayName.Trim();
            configText = BuildPythonSourceConfig(script, name);
        }
        else
        {
            configText = text.TrimStart('\uFEFF', '\0', ' ', '\t', '\r', '\n');
            if (configText.StartsWith("@header", StringComparison.OrdinalIgnoreCase) ||
                LooksLikePythonSource(configText))
            {
                var script = SaveLocalPythonScript(Encoding.UTF8.GetBytes(configText), localPath);
                var name = string.IsNullOrWhiteSpace(displayName)
                    ? GuessPythonSourceName(configText, localPath)
                    : displayName.Trim();
                configText = BuildPythonSourceConfig(script, name);
            }
        }

        TvBoxConfigDoc doc;
        try
        {
            doc = Parse(configText, "local:" + sourcePath);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                "本地文件不是可识别的订阅配置（支持 JSON/TXT、ZIP、独立 .py Python 源）：" + ex.Message, ex);
        }
        if (doc.Sites.Count == 0)
        {
            throw new InvalidOperationException("本地文件解析后没有站点（sites 为空）");
        }

        var cache = CacheSnapshot(localPath, doc, configText);
        var saved = SaveImported(new ImportedSource(
            string.IsNullOrWhiteSpace(displayName) ? SuggestName(localPath) : displayName.Trim(),
            localPath, cache, doc.Sites.Count, DateTimeOffset.Now));
        if (!saved)
        {
            throw new InvalidOperationException(
                "本地订阅已解析，但导入列表保存失败；请检查数据目录权限后重试。");
        }
        if (activate)
        {
            _activeSourceCleared = false;
            lock (Gate)
            {
                _config = doc;
                _configCachePath = cache;
            }
            WriteActiveSourcePath(cache);
        }
        return doc;
    }

    private static (string SourcePath, string Text, bool IsPython) ExtractLocalZip(
        byte[] bytes, string zipPath)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        ZipArchiveEntry? selected = null;
        foreach (var entry in archive.Entries)
        {
            if (entry.Length == 0 || entry.Length > 32L * 1024 * 1024) continue;
            var name = entry.FullName.ToLowerInvariant();
            if (name.EndsWith(".py") || name.EndsWith(".json") || name.EndsWith(".txt") ||
                name.EndsWith(".conf") || name.EndsWith(".cfg"))
            {
                selected = entry;
                if (name.EndsWith(".py")) break;
            }
        }
        if (selected is null)
        {
            throw new InvalidOperationException("ZIP 里没有找到 .json / .txt / .py 订阅配置");
        }
        using var stream = selected.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var data = memory.ToArray();
        var isPython = selected.FullName.EndsWith(".py", StringComparison.OrdinalIgnoreCase);
        var text = isPython ? "" : Encoding.UTF8.GetString(data);
        if (!isPython && LooksLikePythonSource(text))
        {
            isPython = true;
        }
        if (isPython)
        {
            var script = SaveLocalPythonScript(data, Path.ChangeExtension(zipPath, ".py"));
            var name = Path.GetFileNameWithoutExtension(selected.Name);
            return (zipPath, BuildPythonSourceConfig(script, name), false);
        }
        return (zipPath, text, false);
    }

    private static string SaveLocalPythonScript(byte[] bytes, string sourcePath)
    {
        var dir = Path.Combine(DataRoot(), "python-sources");
        Directory.CreateDirectory(dir);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant()[..16];
        var path = Path.Combine(dir, hash + ".py");
        if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length)
        {
            File.WriteAllBytes(path, bytes);
        }
        return path;
    }

    private static bool LooksLikePythonSource(string text)
    {
        var head = text.Length > 64 * 1024 ? text[..(64 * 1024)] : text;
        return head.Contains("@header(", StringComparison.Ordinal) ||
               (head.Contains("class Spider", StringComparison.Ordinal) &&
                (head.Contains("def homeContent", StringComparison.Ordinal) ||
                 head.Contains("def playerContent", StringComparison.Ordinal)));
    }

    private static string GuessPythonSourceName(string text, string path)
    {
        try
        {
            var match = Regex.Match(text ?? "",
                @"title\s*[:=]\s*['""]([^'""]+)['""]", RegexOptions.IgnoreCase);
            if (match.Success && match.Groups[1].Value.Trim().Length > 0)
            {
                var value = match.Groups[1].Value.Trim();
                return value.Length <= 60 ? value : value[..60];
            }
        }
        catch
        {
        }
        var stem = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(stem)
            ? "本地 Python 源"
            : stem.Length <= 60 ? stem : stem[..60];
    }

    private static string BuildPythonSourceConfig(string scriptPath, string name, string? id = null)
    {
        var keyId = string.IsNullOrWhiteSpace(id)
            ? Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    Encoding.UTF8.GetBytes(scriptPath)))[..10].ToLowerInvariant()
            : id.Trim();
        var root = new JsonObject
        {
            ["sites"] = new JsonArray
            {
                new JsonObject
                {
                    ["key"] = "local_py_" + keyId,
                    ["name"] = name,
                    ["type"] = 3,
                    ["api"] = scriptPath,
                    ["searchable"] = 1,
                    ["quickSearch"] = 1,
                },
            },
        };
        return root.ToJsonString();
    }

    /// <summary>导入过的订阅里缓存的明文配置路径（当前活动的那份）。</summary>
    private static string _configCachePath = "";

    /// <summary>当前活动配置是否来自用户导入。</summary>
    public static string CurrentImportPath
    {
        get { lock (Gate) { return _configCachePath; } }
    }

    /// <summary>
    /// 上次落盘的活动源路径（Home 还没完成启动恢复时，源列表也能正确显示“使用中”）。
    /// 用户刚刚手工停用后不能再读旧文件，否则 active-source.txt 删除失败时开关会自己亮回来。
    /// </summary>
    public static string SavedImportPath => _activeSourceCleared ? "" : ReadActiveSourcePath();

    private static bool _activeSourceCleared;

    /// <summary>
    /// 关闭当前片源：清掉内存里的活动配置和 active-source.txt。
    /// 首页会在下一次刷新时回到「还没有片源」，而不是继续挂着一个已经关掉的源。
    /// </summary>
    public static void DeactivateCurrentSource()
    {
        _activeSourceCleared = true;
        lock (Gate)
        {
            _config = null;
            _configCachePath = "";
        }
        try
        {
            var path = ActiveSourcePath();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 删除失败（文件被占用等）时至少清空内容；否则下次启动会把已经关闭的源又恢复回来。
            try
            {
                File.WriteAllText(ActiveSourcePath(), "", new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }

    /// <summary>界面上显示的活动片源名字（就是用户自己起的订阅名，没有活动源就标「还没有片源」）。</summary>
    public static string ActiveSourceLabel
    {
        get
        {
            var path = CurrentImportPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                var enabledPython = LoadPythonSources()
                    .FirstOrDefault(x => x.Enabled && File.Exists(x.ScriptPath));
                return string.IsNullOrWhiteSpace(enabledPython?.Name) ? "还没有片源" : enabledPython!.Name;
            }
            var hit = LoadImports().FirstOrDefault(x =>
                string.Equals(x.CachePath, path, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(hit?.Name) ? "已导入片源" : hit!.Name;
        }
    }

    /// <summary>从本地快照装载一条已导入的订阅（重启后切站点用，不再打网络）。</summary>
    public static async Task<TvBoxConfigDoc> LoadFromCacheAsync(string cachePath, bool activate = false)
    {
        EnsurePythonImportsMigrated();
        if (!File.Exists(cachePath))
        {
            throw new FileNotFoundException("订阅快照已丢失，请重新导入这个地址", cachePath);
        }
        var text = await File.ReadAllTextAsync(cachePath, Encoding.UTF8);
        var doc = Parse(text, cachePath);
        if (activate)
        {
            _activeSourceCleared = false;
            if (doc.Sites.Any(NodeCatRuntime.IsNodeSite))
            {
                var bundleId = NodeCatRuntime.BundleIdFromSites(doc.Sites);
                if (bundleId is null)
                {
                    // 0.5.0 的旧快照没有 bundle 标记：按导入地址找回对应 bundle，本地找不到就重新拉一次配置
                    var imported = LoadImports().FirstOrDefault(x =>
                        string.Equals(x.CachePath, cachePath, StringComparison.OrdinalIgnoreCase));
                    if (imported is not null && NodeCatRuntime.IsConfigUrl(imported.Url))
                    {
                        bundleId = NodeCatRuntime.FindBundleIdByUrl(imported.Url);
                        if (bundleId is null)
                        {
                            try
                            {
                                return await LoadFromUrlAsync(imported.Url, imported.Name, activate: true);
                            }
                            catch
                            {
                                // 离线或源已失效时退回原来的活动 bundle，不阻断启动
                            }
                        }
                    }
                }
                if (bundleId is not null)
                {
                    try
                    {
                        await NodeCatRuntime.ActivateBundleAsync(bundleId);
                    }
                    catch
                    {
                        // 由真正调用站点时再报错，保持与旧行为一致（不阻断启动/切换）
                    }
                }
            }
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

    /// <summary>用户数据根（<c>%LOCALAPPDATA%\CatClawVideo</c>）。</summary>
    internal static string DataRoot()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "CatClawVideo");
    }

    /// <summary>
    /// 绝对路径 → 落盘用的相对路径（相对 <see cref="DataRoot"/>）。
    /// <para><b>为什么存相对</b>：imports.json / active-source.txt 以前存绝对路径，
    /// 换机器、换 Windows 用户名、或把数据目录整个挪到别处时这些路径全部失效 ——
    /// 实测把数据目录复制到一个「干净用户」位置后，应用认为「还没有片源」，
    /// 订阅明明在磁盘上却不认。</para>
    /// <para>外部路径（不在数据根下）保持绝对，理论上不会出现。</para>
    /// </summary>
    private static string ToStoredPath(string? absPath)
    {
        if (string.IsNullOrWhiteSpace(absPath))
        {
            return "";
        }
        try
        {
            var rootFull = Path.GetFullPath(DataRoot());
            var full = Path.GetFullPath(absPath);
            var prefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                // 统一用正斜杠，跨平台/跨工具都不会因为分隔符差异匹配不上
                return full[prefix.Length..].Replace('\\', '/');
            }
        }
        catch
        {
        }
        return absPath;
    }

    /// <summary>
    /// 落盘的相对路径 → 本机绝对路径。
    /// <para>兼容旧数据：如果本来就是绝对路径（老版本写的），原样返回。</para>
    /// </summary>
    private static string FromStoredPath(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return "";
        }
        try
        {
            if (Path.IsPathRooted(stored))
            {
                return stored;
            }
            return Path.GetFullPath(
                Path.Combine(DataRoot(), stored.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch
        {
            return stored;
        }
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
        catch (Exception ex)
        {
            // 以前写失败会返回空/旧路径，界面仍然显示“导入成功”，重启后却没有这条源。
            // 对远程订阅直接报错，让用户看到真实原因；本地预览路径仍可退回原文件。
            if (!doc.RawPath.StartsWith("remote:", StringComparison.Ordinal))
            {
                return doc.RawPath;
            }
            throw new InvalidOperationException("订阅快照写入失败：" + ex.Message, ex);
        }
    }

    /// <summary>按地址猜一个能显示的名字：饭太硬.cc → 饭太硬。</summary>
    public static string SuggestName(string url)
    {
        var local = TryNormalizeLocalSourcePath(url);
        if (local is not null)
        {
            var stem = Path.GetFileNameWithoutExtension(local);
            return string.IsNullOrWhiteSpace(stem)
                ? "本地订阅"
                : stem.Length <= 60 ? stem : stem[..60];
        }
        try
        {
            var uri = new Uri(url);
            var host = uri.Host;
            var idn = new IdnMapping();
            var unicode = idn.GetUnicode(host);
            if (unicode.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                unicode = unicode[4..];
            }
            if (string.IsNullOrWhiteSpace(unicode))
            {
                return "TVBox 订阅";
            }
            // 与安卓自动命名一致用完整主机名（不把 www. 以外的子域截成 "new TV"/"10 TV"）。
            return unicode.Length <= 60 ? unicode : unicode[..60];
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
        lock (ImportsGate)
        {
            try
            {
                var path = Path.Combine(SourceDir(), "imports.json");
                if (!File.Exists(path))
                {
                    return Array.Empty<ImportedSource>();
                }
                var stored = JsonSerializer.Deserialize<List<ImportedSource>>(
                    File.ReadAllText(path, Encoding.UTF8));
                if (stored is null)
                {
                    return Array.Empty<ImportedSource>();
                }
                // 落盘存的是相对 DataRoot 的路径；对上层永远给出可直接 File.* 的本机绝对路径。
                return stored.Select(x => x with { CachePath = FromStoredPath(x.CachePath) }).ToList();
            }
            catch
            {
                return Array.Empty<ImportedSource>();
            }
        }
    }

    /// <summary>把订阅记录写回 imports.json（CachePath 转成相对 DataRoot 再落盘）。</summary>
    private static void WriteImports(IEnumerable<ImportedSource> items)
    {
        lock (ImportsGate)
        {
            var stored = items
                .Select(x => x with { CachePath = ToStoredPath(x.CachePath) })
                .ToList();
            var path = Path.Combine(SourceDir(), "imports.json");
            var tmp = path + ".tmp";
            var json = JsonSerializer.Serialize(stored,
                new JsonSerializerOptions { WriteIndented = true });
            Exception? last = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    // 先写临时文件再原子替换，避免导入列表被并发/异常写截断。
                    File.Move(tmp, path, overwrite: true);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(80);
                }
            }
            throw last ?? new IOException("写入 imports.json 失败");
        }
    }

    public static bool SaveImported(ImportedSource item)
    {
        lock (ImportsGate)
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
                WriteImports(list);
                return true;
            }
            catch
            {
                // 记不住只影响下次启动的回填，不影响本次导入
                return false;
            }
        }
    }

    /// <summary>只修改已导入订阅的显示名；地址、快照、站点数与顺序保持不变。</summary>
    public static bool RenameImported(string url, string name)
    {
        var clean = name.Trim();
        if (clean.Length == 0)
        {
            return false;
        }
        if (clean.Length > 60)
        {
            clean = clean[..60];
        }
        try
        {
            var list = LoadImports().ToList();
            var index = list.FindIndex(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return false;
            }
            list[index] = list[index] with { Name = clean };
            WriteImports(list);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void RemoveImported(string url)
    {
        try
        {
            WriteImports(LoadImports()
                .Where(x => !string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase)));
        }
        catch
        {
        }
    }

    // ── 独立 Python 脚本源列表 ─────────────────────────────────────
    // 和订阅分开保存：多个 .py 可同时启用，启用后的站点会合并进全局站点列表，
    // 首页「切换站点」/源配置「切换站点」都能与订阅站点自由切换。

    public sealed record PythonSourceRecord(
        string Id, string Name, string ScriptPath, bool Enabled, DateTimeOffset AddedAt);

    private static string PythonSourcesPath() => Path.Combine(DataRoot(), "python-sources.json");

    private static bool IsOwnedPythonScriptPath(string path)
    {
        try
        {
            var root = Path.GetFullPath(Path.Combine(DataRoot(), "python-sources"));
            var full = Path.GetFullPath(path);
            return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string PythonSourceIdForPath(string scriptPath)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(scriptPath)))[..10].ToLowerInvariant();

    public static IReadOnlyList<PythonSourceRecord> LoadPythonSources()
    {
        lock (ImportsGate)
        {
            try
            {
                var path = PythonSourcesPath();
                if (!File.Exists(path))
                {
                    return Array.Empty<PythonSourceRecord>();
                }
                var stored = JsonSerializer.Deserialize<List<PythonSourceRecord>>(
                    File.ReadAllText(path, Encoding.UTF8));
                if (stored is null)
                {
                    return Array.Empty<PythonSourceRecord>();
                }
                return stored
                    .Where(x => !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.ScriptPath))
                    .Select(x => x with { ScriptPath = FromStoredPath(x.ScriptPath) })
                    .ToList();
            }
            catch
            {
                return Array.Empty<PythonSourceRecord>();
            }
        }
    }

    private static void WritePythonSources(IEnumerable<PythonSourceRecord> items)
    {
        lock (ImportsGate)
        {
            var stored = items
                .Select(x => x with { ScriptPath = ToStoredPath(x.ScriptPath) })
                .ToList();
            var path = PythonSourcesPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            var json = JsonSerializer.Serialize(stored,
                new JsonSerializerOptions { WriteIndented = true });
            Exception? last = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    File.Move(tmp, path, overwrite: true);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(80);
                }
            }
            throw last ?? new IOException("写入 python-sources.json 失败");
        }
    }

    /// <summary>新增/更新一条本地 Python 脚本源；同路径或同 id 只保留一条，新导入默认启用。</summary>
    public static PythonSourceRecord? SavePythonSource(
        string scriptPath, string? name = null, string? preferredId = null, bool enable = true)
    {
        try
        {
            var full = Path.GetFullPath(scriptPath);
            if (!File.Exists(full))
            {
                return null;
            }
            var cleanName = string.IsNullOrWhiteSpace(name)
                ? Path.GetFileNameWithoutExtension(full)
                : name.Trim();
            if (cleanName.Length > 60) cleanName = cleanName[..60];
            lock (ImportsGate)
            {
                var list = LoadPythonSources().ToList();
                var index = list.FindIndex(x =>
                    (!string.IsNullOrWhiteSpace(preferredId) &&
                     string.Equals(x.Id, preferredId, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(Path.GetFullPath(x.ScriptPath), full, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    var old = list[index];
                    var updated = old with
                    {
                        Name = cleanName.Length > 0 ? cleanName : old.Name,
                        ScriptPath = full,
                        Enabled = enable || old.Enabled,
                        AddedAt = old.AddedAt == default ? DateTimeOffset.Now : old.AddedAt,
                    };
                    list[index] = updated;
                    WritePythonSources(list);
                    return updated;
                }
                var record = new PythonSourceRecord(
                    string.IsNullOrWhiteSpace(preferredId) ? PythonSourceIdForPath(full) : preferredId,
                    cleanName.Length > 0 ? cleanName : Path.GetFileNameWithoutExtension(full),
                    full,
                    enable,
                    DateTimeOffset.Now);
                list.Add(record);
                WritePythonSources(list);
                return record;
            }
        }
        catch
        {
            return null;
        }
    }

    public static bool SetPythonSourceEnabled(string id, bool enabled)
    {
        try
        {
            lock (ImportsGate)
            {
                var list = LoadPythonSources().ToList();
                var index = list.FindIndex(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    return false;
                }
                list[index] = list[index] with { Enabled = enabled };
                WritePythonSources(list);
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    public static void RemovePythonSource(string id)
    {
        try
        {
            PythonSourceRecord? removed = null;
            lock (ImportsGate)
            {
                var list = LoadPythonSources().ToList();
                removed = list.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (removed is null)
                {
                    return;
                }
                list.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                WritePythonSources(list);
                if (list.Any(x => string.Equals(Path.GetFullPath(x.ScriptPath),
                        Path.GetFullPath(removed.ScriptPath), StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
            }
            // 只清理应用自己复制进来的脚本副本，用户原路径里的 .py 不动
            if (IsOwnedPythonScriptPath(removed.ScriptPath))
            {
                try
                {
                    File.Delete(removed.ScriptPath);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>已启用的 Python 脚本对应的站点（脚本文件不存在时跳过）。</summary>
    public static IReadOnlyList<TvBoxSiteConfig> EnabledPythonSiteConfigs()
    {
        var result = new List<TvBoxSiteConfig>();
        foreach (var record in LoadPythonSources())
        {
            if (!record.Enabled || string.IsNullOrWhiteSpace(record.ScriptPath) ||
                !File.Exists(record.ScriptPath))
            {
                continue;
            }
            try
            {
                var configText = BuildPythonSourceConfig(record.ScriptPath, record.Name, record.Id);
                var doc = Parse(configText, "python:" + record.Id);
                result.AddRange(doc.Sites);
            }
            catch
            {
                // 单个脚本配置损坏不影响其它脚本和订阅站点
            }
        }
        return result;
    }

    /// <summary>把已启用的 Python 脚本站点并入基础订阅配置；无基础订阅时也能仅凭脚本源工作。</summary>
    private static TvBoxConfigDoc WithEnabledPythonSites(TvBoxConfigDoc? doc)
    {
        var pythonSites = EnabledPythonSiteConfigs();
        if (pythonSites.Count == 0)
        {
            return doc ?? new TvBoxConfigDoc();
        }
        if (doc is null)
        {
            return new TvBoxConfigDoc { Sites = pythonSites.ToList() };
        }
        var used = new HashSet<string>(doc.Sites.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
        var sites = doc.Sites.ToList();
        foreach (var site in pythonSites)
        {
            if (used.Add(site.Key))
            {
                sites.Add(site);
            }
        }
        return new TvBoxConfigDoc
        {
            Spider = doc.Spider,
            Sites = sites,
            VipFlags = doc.VipFlags,
            ParseRules = doc.ParseRules,
            DanmakuTemplate = doc.DanmakuTemplate,
            RawPath = doc.RawPath,
        };
    }

    /// <summary>当前是否有可加载的源：基础订阅快照，或至少一个已启用且脚本仍在的 Python 源。</summary>
    public static bool HasUsableSource()
        => !string.IsNullOrWhiteSpace(CurrentImportPath)
           || LoadImports().Any(x => File.Exists(x.CachePath))
           || LoadPythonSources().Any(x => x.Enabled && File.Exists(x.ScriptPath));

    private static string? LocalPythonScriptPathOf(TvBoxSiteConfig site)
    {
        var raw = site.Api.Trim();
        if (!raw.EndsWith(".py", StringComparison.OrdinalIgnoreCase) &&
            !raw.Contains(".py?", StringComparison.OrdinalIgnoreCase))
        {
            var jar = site.Jar?.Trim() ?? "";
            if (jar.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
                jar.Contains(".py?", StringComparison.OrdinalIgnoreCase))
            {
                raw = jar;
            }
        }
        raw = raw.Split(';')[0].Trim();
        if (raw.Length == 0) return null;
        try
        {
            if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                raw = new Uri(raw).LocalPath;
            }
            return File.Exists(raw) ? Path.GetFullPath(raw) : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool _pythonImportsMigrated;

    public static bool TryMigrateImportedPythonSource(string url)
    {
        var item = LoadImports().FirstOrDefault(x =>
            string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
        return item is not null && TryMigrateImportedPythonSource(item);
    }

    private static bool TryMigrateImportedPythonSource(ImportedSource item)
    {
        if (string.IsNullOrWhiteSpace(item.CachePath) || !File.Exists(item.CachePath))
        {
            return false;
        }
        TvBoxConfigDoc doc;
        try
        {
            doc = Parse(File.ReadAllText(item.CachePath, Encoding.UTF8), item.CachePath);
        }
        catch
        {
            return false;
        }
        if (doc.Sites.Count != 1)
        {
            return false;
        }
        var site = doc.Sites[0];
        if (!PythonSpiderRuntime.IsPythonSite(site))
        {
            return false;
        }
        var scriptPath = LocalPythonScriptPathOf(site);
        if (scriptPath is null && item.Url.EndsWith(".py", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(item.Url))
        {
            scriptPath = Path.GetFullPath(item.Url);
        }
        if (scriptPath is null)
        {
            return false;
        }
        var preferredId = site.Key.StartsWith("local_py_", StringComparison.OrdinalIgnoreCase)
            ? site.Key["local_py_".Length..]
            : null;
        var name = string.IsNullOrWhiteSpace(item.Name) ? site.Name : item.Name;
        if (SavePythonSource(scriptPath, name, preferredId, enable: true) is null)
        {
            return false;
        }
        RemoveImported(item.Url);
        try
        {
            var sourceDir = Path.GetFullPath(SourceDir());
            var cacheFull = Path.GetFullPath(item.CachePath);
            if (cacheFull.StartsWith(sourceDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(cacheFull);
            }
        }
        catch
        {
        }
        if (string.Equals(ReadActiveSourcePath(), item.CachePath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var active = ActiveSourcePath();
                if (File.Exists(active)) File.Delete(active);
            }
            catch
            {
            }
        }
        return true;
    }

    /// <summary>
    /// 老版本把独立 .py 包成单站订阅塞进订阅列表；启动时把这些本地 Python 订阅迁到独立列表。
    /// 只迁移本地单站 type=3/.py 配置，普通订阅里在线的 Python 站点不受影响。
    /// </summary>
    public static void EnsurePythonImportsMigrated(bool rescan = false)
    {
        if (!rescan)
        {
            if (_pythonImportsMigrated) return;
            _pythonImportsMigrated = true;
        }
        try
        {
            foreach (var item in LoadImports())
            {
                TryMigrateImportedPythonSource(item);
            }
        }
        catch
        {
            // 迁移失败不阻断启动，旧订阅行仍保留，可手动重新导入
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
            ? $"这 {guarded} 个站点都是 ftyguard 加固包（assets/*.guard + ARM64 so），需要「Tinydroid」运行时才能解壳运行"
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
        EnsurePythonImportsMigrated();
        // 启动时优先恢复「上次启用的导入订阅」：否则重启后源列表是空的，
        // 用户会以为自己启用的源没生效。
        if (!refresh)
        {
            string saved;
            lock (Gate)
            {
                if (_config is not null)
                {
                    return WithEnabledPythonSites(_config);
                }
                saved = _configCachePath.Length > 0 ? _configCachePath : ReadActiveSourcePath();
            }
            if (!string.IsNullOrWhiteSpace(saved) && File.Exists(saved))
            {
                try
                {
                    var restored = await LoadFromCacheAsync(saved, activate: true);
                    return WithEnabledPythonSites(restored);
                }
                catch
                {
                    // 快照坏了就落回没有基础订阅；仍有启用的 Python 脚本源时继续可用
                }
            }
        }

        lock (Gate)
        {
            if (_config is not null)
            {
                return WithEnabledPythonSites(_config);
            }
        }

        // 没有普通订阅快照时，只要启用了 Python 脚本源就返回只含这些脚本站点的配置，
        // 让纯 Python 源用户也能直接进首页并自由切站。
        var pythonOnly = WithEnabledPythonSites(null);
        if (pythonOnly.Sites.Count > 0)
        {
            return pythonOnly;
        }

        // 没有用户导入的订阅就没有片源：不回落到任何内置源。
        throw new InvalidOperationException("还没有片源，先在「设置 → 片源管理」里接入一个订阅或 Python 脚本源");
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

    /// <summary>
    /// 自检用：把一段订阅 JSON 解析成 <see cref="TvBoxConfigDoc"/>，不落盘、不激活。
    /// 用来验证 parses/filters/lives 这类配置解析，不需要网络与桥。
    /// </summary>
    internal static TvBoxConfigDoc ParseForTest(string text, string path) => Parse(text, path);

    /// <summary>
    /// 把订阅里的相对 jar / spider 写成绝对 URL；否则桌面 JVM 会拿
    /// "./jar/spider.jar" 去本地文件系统找，必然报“jar 不存在”。
    /// 只在确实改了字段时重新序列化，避免无谓改动缓存文本。
    /// </summary>
    internal static string ResolveRelativeJarSpecs(string text, string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
        {
            return text;
        }
        try
        {
            if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                }) is not JsonObject root)
            {
                return text;
            }

            var changed = false;
            if (root.TryGetPropertyValue("spider", out var spiderNode) &&
                spiderNode is JsonValue spiderValue &&
                spiderValue.TryGetValue<string>(out var spider))
            {
                var resolved = ResolveJarSpec(spider, baseUri);
                if (!string.Equals(resolved, spider, StringComparison.Ordinal))
                {
                    root["spider"] = resolved;
                    changed = true;
                }
            }

            if (root.TryGetPropertyValue("sites", out var sitesNode) && sitesNode is JsonArray sites)
            {
                foreach (var item in sites)
                {
                    if (item is not JsonObject site) continue;
                    if (!site.TryGetPropertyValue("jar", out var jarNode) ||
                        jarNode is not JsonValue jarValue ||
                        !jarValue.TryGetValue<string>(out var jar))
                    {
                        // 继续检查 api（Python/JS 源把脚本地址放在 api）
                    }
                    else
                    {
                        var resolvedJar = ResolveJarSpec(jar, baseUri);
                        if (!string.Equals(resolvedJar, jar, StringComparison.Ordinal))
                        {
                            site["jar"] = resolvedJar;
                            changed = true;
                        }
                    }
                    if (site.TryGetPropertyValue("api", out var apiNode) &&
                        apiNode is JsonValue apiValue &&
                        apiValue.TryGetValue<string>(out var api))
                    {
                        var resolvedApi = ResolveJarSpec(api, baseUri);
                        if (!string.Equals(resolvedApi, api, StringComparison.Ordinal))
                        {
                            site["api"] = resolvedApi;
                            changed = true;
                        }
                    }
                }
            }

            return changed ? root.ToJsonString() : text;
        }
        catch
        {
            return text;
        }
    }

    private static string ResolveJarSpec(string? spec, Uri baseUri)
    {
        var clean = (spec ?? "").Trim();
        if (clean.Length == 0) return spec ?? "";
        var marker = clean.IndexOf(";md5;", StringComparison.OrdinalIgnoreCase);
        var pathPart = marker >= 0 ? clean[..marker] : clean;
        var suffix = marker >= 0 ? clean[marker..] : "";
        if (pathPart.Length == 0 ||
            pathPart.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            pathPart.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            pathPart.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            pathPart.StartsWith("node:", StringComparison.OrdinalIgnoreCase) ||
            Path.IsPathRooted(pathPart))
        {
            return spec ?? "";
        }
        // 只处理看起来像路径/文件名的相对 jar；csp_ 类名之类的普通字符串不动。
        if (!pathPart.StartsWith("./", StringComparison.Ordinal) &&
            !pathPart.StartsWith("../", StringComparison.Ordinal) &&
            !pathPart.StartsWith("/", StringComparison.Ordinal) &&
            !pathPart.Contains('/') &&
            !pathPart.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
            !pathPart.EndsWith(".py", StringComparison.OrdinalIgnoreCase) &&
            !pathPart.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
        {
            return spec ?? "";
        }
        return Uri.TryCreate(baseUri, pathPart, out var resolved)
            ? resolved.ToString() + suffix
            : spec ?? "";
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
                var type = site.TryGetProperty("type", out var t) && JsonNum.TryGetInt32(t, out var n) ? n : 0;
                var ext = "";
                if (site.TryGetProperty("ext", out var extNode) && extNode.ValueKind != JsonValueKind.Null)
                {
                    ext = extNode.ValueKind == JsonValueKind.String
                        ? extNode.GetString() ?? ""
                        : JsonSerializer.Serialize(extNode);
                }
                var jar = GetString(site, "jar");
                var searchable = true;
                if (site.TryGetProperty("searchable", out var searchableNode))
                {
                    searchable = searchableNode.ValueKind switch
                    {
                        JsonValueKind.False => false,
                        JsonValueKind.Number => !searchableNode.TryGetInt32(out var flag) || flag != 0,
                        JsonValueKind.String => !(searchableNode.GetString() is "0" or "false" or "False" or "FALSE"),
                        _ => true,
                    };
                }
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
                    Searchable = searchable,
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
            ParseRules = ReadParseRules(root),
            DanmakuTemplate = GetString(root, "danmaku"),
            RawPath = path,
        };
    }

    /// <summary>
    /// 读顶层解析规则。<c>parses</c> 是旧键、<c>parse</c> 是新键，两种都出现过，
    /// 两个都在时按「先 parses 后 parse」合并（同 URL 去重）。
    /// </summary>
    private static List<ParseRule> ReadParseRules(JsonElement root)
    {
        var rules = new List<ParseRule>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "parses", "parse" })
        {
            if (!root.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var node in arr.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var url = GetString(node, "url");
                var name = GetString(node, "name");
                var type = node.TryGetProperty("type", out var t) && JsonNum.TryGetInt32(t, out var n) ? n : 1;
                var dedupe = url.Length > 0 ? url : name;
                if (dedupe.Length > 0 && !seen.Add(dedupe))
                {
                    continue;
                }
                var flags = new List<string>();
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var sniff = 0;
                if (node.TryGetProperty("ext", out var ext) && ext.ValueKind == JsonValueKind.Object)
                {
                    if (ext.TryGetProperty("flag", out var flagNode) && flagNode.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var f in flagNode.EnumerateArray())
                        {
                            if (f.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(f.GetString()))
                            {
                                flags.Add(f.GetString()!.Trim());
                            }
                        }
                    }
                    if (ext.TryGetProperty("header", out var headerNode) && headerNode.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var h in headerNode.EnumerateObject())
                        {
                            if (h.Value.ValueKind == JsonValueKind.String)
                            {
                                headers[h.Name] = h.Value.GetString() ?? "";
                            }
                        }
                    }
                    if (ext.TryGetProperty("sniff", out var s) && JsonNum.TryGetInt32(s, out var sniffValue))
                    {
                        sniff = sniffValue;
                    }
                }
                if (url.Length == 0 && flags.Count == 0)
                {
                    // 既没有接口地址也没有 flag 的规则永远匹配不到任何线路，留着只会误导排查。
                    continue;
                }
                rules.Add(new ParseRule
                {
                    Name = name,
                    Type = type,
                    Url = url,
                    Flags = flags,
                    Headers = headers,
                    Sniff = sniff,
                });
            }
        }
        return rules;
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
        // 准入判定：hostAllowed() 的实现在壳里是
        //   moyu.fucking.<混淆>.n(...) && moyu.fucking.<混淆>.n(...)
        // 那两个 n 方法是上万条指令的控制流平坦化，静态分析成本极高，
        // 而它返回 false 会让解壳流程走不完（merge.InitOrigin 不生成、
        // FishCrypto 只初始化一半 b=[]），表现就是所有 FishGuard 站点
        // detailContent 的 vod_play_url 恒为空。这里直接钉成 true。
        "com.github.catvod.spider.FishCrypto#hostAllowed," +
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
    /// <summary>流式请求订阅：同一个 id 会回多条应答（如 searchall 的逐站进度）。</summary>
    private readonly ConcurrentDictionary<int, Action<JsonElement>> _streamSubs = new();
    /// <summary>
    /// 已装载站点缓存。key = "ch{通道}|{siteKey}" —— 多桥下同站点在不同通道是不同实例，
    /// 只用 siteKey 会让副桥的站点被误判为「已装」而跳过 load，随后 call 打到空实例上。
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private int _nextId = 1;

    // ── ART 通道（2026-11-29）───────────────────────────────────────────────
    // ftyguard 壳的类体在 assets/*.guard 里加密，只有真 ART + ARM64 so 能装起来。
    // 这条通道起 QEMU x86_64 ART guest（工具 tools/ArtBridgeHost），guest 内的
    // bridge.Server 与宿主 java 版是同一套源码 ⇒ 同一套 JSON 协议，宿主只换传输。
    // 站点按需分流：壳站点走 ART，普通站点仍走宿主 JRE（不必为轻量源付 VM 开销）。
    private readonly HashSet<string> _artSites = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _artGate = new(1, 1);
    /// <summary>切换运行方案期间置位：阻止 EnsureArtAsync 在失败回退时再拉起新的 ART 宿主。</summary>
    private volatile bool _artStopRequested;
    /// <summary>
    /// guest 里同一份 jar 的 load 会写 /data/cache/sharedb 并 dex2oat/解壳，
    /// 并发 load 不同站点会撞在一起（实测 NullPointerException）。
    /// 聚合搜索虽然站点并行，但 load 阶段必须串行，call 阶段才是真并行。
    /// </summary>
    /// <summary>
    /// 轻量运行时 JVM 桥池。JVM 侧 loadFull 是全局串行锁，单桥无法并行装载；
    /// 用 3 条独立 JavaBridge 进程按站点分组，切站/搜索互不排队。
    /// </summary>
    private readonly List<JvmChannel> _jvmChannels = new();
    private readonly Dictionary<string, int> _jvmBinding = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _jvmBindingLock = new();
    private int _jvmBindCursor;
    /// <summary>最近一次产生原生 UI 事件的 JVM 通道；多桥下 ui-result 必须回原桥。</summary>
    private volatile JvmChannel? _lastJvmUiChannel;
    /// <summary>正在播放的站点/桥：切页、搜索、刷新都不能取消或关闭这条桥。</summary>
    private readonly object _playbackPinLock = new();
    private int _pinnedPlaybackChannel = -1;
    private string _pinnedPlaybackSite = "";

    private Process? _artHost;
    /// <summary>true = _artHost 是外部已在运行的 Tinydroid（不是本进程拉起的），停桥时不能杀它。</summary>
    private bool _artHostExternal;
    /// <summary>true = Tinydroid 进程是本进程拉起的（停止运行时需要一并结束它）。</summary>
    private bool _tinydroidOwned;
    /// <summary>Tinydroid 方案：adb 连接与三个端口转发器（桥 19600 / 壳代理 9978 / GoProxy 5266）。</summary>
    private AdbClient? _tinydroidAdb;
    private AdbForwarder? _tinydroidBridgeForwarder;
    private AdbForwarder? _tinydroidProxyForwarder;
    private AdbForwarder? _tinydroidGoProxyForwarder;
    /// <summary>固定绑宿主 127.0.0.1:9978 → guest 9978 的转发器（壳 m3u8 正文里的分片地址写死 9978）。</summary>
    private AdbForwarder? _tinydroidProxyFixedForwarder;
    /// <summary>迅雷 SDK 本地流地址（设备侧 127.0.0.1:port）→ 宿主的动态 adb 端口转发。</summary>
    private readonly Dictionary<int, AdbForwarder> _thunderForwarders = new();
    private readonly object _thunderForwarderLock = new();
    private StreamWriter? _artOut;
    private volatile bool _artReady;
    private TcpClient? _artClient;
    /// <summary>启动动画实时显示：当前正在检测/连接什么（WHPX、TCG、ART 桥…）。</summary>
    private volatile string _artStartupStatus = "";

    // 2026-12-20：guest 卡死自愈。实测「原线播放中换片 → detailContent 28s 超时 → 之后所有调用都超时」，
    // 只能杀 app。这里：ART 调用连续超时 → 先 ping 确认是不是真卡死 → 是就自动重启 ART guest。
    private int _artTimeoutStreak;
    private DateTime _lastArtTimeoutAt = DateTime.MinValue;
    private int _artRecovering;

    /// <summary>一条 ART 桥通道（0=主桥，1..=副桥）。每条桥有自己的 stream/pending/写锁。</summary>
    private sealed class BridgeChannel
    {
        public int Index;
        /// <summary>宿主侧端口（重连时用）。</summary>
        public int HostPort;
        public TcpClient? Client;
        public StreamWriter? Out;
        public StreamReader? Reader;
        /// <summary>TCP 连接是否还活着（连接层）。</summary>
        public volatile bool Ready;
        /// <summary>
        /// 服务是否真的可用（启动时 ping 通过）。
        /// <para>⚠ 与 <see cref="Ready"/> 不同：qemu 的 hostfwd 会替 guest 接受 TCP 连接，
        /// 所以「连上了」不代表「桥进程在监听」。实测主桥 TCP 可连但 ping 无响应，
        /// 而 C# 把 23 个站点全绑到它上面 → 每个请求都等到超时，这就是卡顿的根因。</para>
        /// </summary>
        public volatile bool Usable;
        public readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> Pending = new();
        public readonly SemaphoreSlim WriteGate = new(1, 1);
    }

    /// <summary>一条独立 JVM 桥进程（轻量方案多桥池）。</summary>
    private sealed class JvmChannel
    {
        public int Index;
        /// <summary>每次重建自增；load 缓存必须带代次，避免旧进程的 siteLoaded 标记污染新进程。</summary>
        public int Generation;
        public Process? Process;
        public StreamWriter? In;
        public Task? Reader;
        public readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> Pending = new();
        public readonly SemaphoreSlim WriteGate = new(1, 1);
        public SemaphoreSlim LoadGate = new(1, 1);
        public volatile bool Ready;

        public bool Alive => Ready && Process is { HasExited: false };
    }

    /// <summary>
    /// 多桥通道表。宿主 serve 输出 `SIDEBRIDGES=` 后才有副桥；单桥时只有 [0]。
    /// 站点按 key 稳定哈希绑定到某条通道（同站点必须固定通道：每条桥是独立 ART 虚拟机，
    /// spider 实例与 jar 缓存都不共享）。
    /// </summary>
    private readonly List<BridgeChannel> _channels = new();

    /// <summary>站点 → 通道下标（首次分配后固定，通道数变化也不改）。</summary>
    private readonly Dictionary<string, int> _channelBinding = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _channelBindingLock = new();
    private int _channelBindCursor;
    /// <summary>后台通道健康检查的取消源（桥就绪后启动，关桥时取消）。</summary>
    private CancellationTokenSource? _channelProbeCts;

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

    public bool IsReady => _jvmChannels.Any(c => c.Alive);

    private static int JvmBridgeCount
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable("CATCLAW_JVM_BRIDGES");
            return int.TryParse(raw, out var n) ? Math.Clamp(n, 1, 4) : 3;
        }
    }

    private void EnsureJvmChannelsConfigured()
    {
        if (_jvmChannels.Count > 0) return;
        lock (_jvmBindingLock)
        {
            if (_jvmChannels.Count > 0) return;
            for (var i = 0; i < JvmBridgeCount; i++)
            {
                _jvmChannels.Add(new JvmChannel { Index = i });
            }
        }
    }

    private JvmChannel PickJvmChannel(string? siteKey)
    {
        EnsureJvmChannelsConfigured();
        List<JvmChannel> channels;
        lock (_jvmBindingLock) channels = _jvmChannels.ToList();
        if (channels.Count <= 1) return channels[0];
        if (string.IsNullOrWhiteSpace(siteKey)) return channels[0];
        int pinned;
        string pinnedSite;
        lock (_playbackPinLock)
        {
            pinned = _pinnedPlaybackChannel;
            pinnedSite = _pinnedPlaybackSite;
        }
        var pinnedSiteMatch = pinned >= 0 &&
                              string.Equals(siteKey, pinnedSite, StringComparison.OrdinalIgnoreCase);
        if (pinned >= 0 && !pinnedSiteMatch)
        {
            // 播放桥只服务正在播放的站点；其他站点/搜索一律避开，确保播放期间不会被取消或重启。
            var candidates = channels.Where(c => c.Index != pinned).ToList();
            if (candidates.Count > 0)
            {
                lock (_jvmBindingLock)
                {
                    if (_jvmBinding.TryGetValue(siteKey, out var bound) &&
                        bound != pinned && bound >= 0 && bound < channels.Count)
                    {
                        return channels[bound];
                    }
                    var idle = candidates.Where(c => c.Pending.IsEmpty && c.LoadGate.CurrentCount > 0).ToList();
                    var pick = idle.Count > 0
                        ? idle[_jvmBindCursor++ % idle.Count]
                        : candidates[_jvmBindCursor++ % candidates.Count];
                    _jvmBinding[siteKey] = pick.Index;
                    return pick;
                }
            }
        }
        lock (_jvmBindingLock)
        {
            if (_jvmBinding.TryGetValue(siteKey, out var bound) &&
                bound >= 0 && bound < channels.Count)
            {
                return channels[bound];
            }
            // 新站点优先落到空闲桥；都忙时再按轮转绑定，避免一条慢站把新站点塞进队列。
            var idle = channels
                .Where(c => c.Pending.IsEmpty && c.LoadGate.CurrentCount > 0)
                .ToList();
            if (idle.Count > 0)
            {
                var pickIdle = idle[_jvmBindCursor++ % idle.Count];
                _jvmBinding[siteKey] = pickIdle.Index;
                return pickIdle;
            }
            var index = AssignChannel(siteKey, channels.Count, _jvmBinding, ref _jvmBindCursor);
            return channels[Math.Clamp(index, 0, channels.Count - 1)];
        }
    }

    /// <summary>
    /// 启动时逐条 ping 所有桥通道，把「连得上但不响应」的通道标成不可用。
    /// <para>为什么必须做：qemu 的 hostfwd 会替 guest 接受 TCP 连接，所以主桥可能
    /// TCP 可连、但 guest 里的桥进程没在监听（实测 19600 端口 ping 一直超时，
    /// 而 19644/19648 能正常回 pong）。不做这一步，所有站点都会被绑到死通道上，
    /// 每个请求都等超时 —— 表现为「加载/搜索特别卡」。</para>
    /// <para>注意：guest 的 GuestMain 是**单连接串行服务**，C# 刚连上时它可能还在
    /// 初始化（加载 gb.dex / ART），accept 了连接但还没开始读 —— 这时 ping 会超时。
    /// 所以这里失败不代表永久不可用，后续由 <see cref="StartChannelHealthMonitor"/>
    /// 定期重探，恢复了就重新纳入调度。</para>
    /// </summary>
    private async Task ProbeChannelsAtStartupAsync()
    {
        List<BridgeChannel> copy;
        lock (_channelBindingLock)
        {
            copy = _channels.ToList();
        }
        // 并行探测：以前是 foreach 串行，每条超时 3s。副桥在 ART 初始化期间不响应时，
        // 3 条通道要白等 6s 才把 _artReady 置 true（实测 17:34:09 → 17:34:15）。
        // 并行后最坏只等一个超时窗口；慢的副桥交给后台健康检查恢复。
        var probes = copy.Select(async ch =>
        {
            var sw = Stopwatch.StartNew();
            var ok = false;
            string why = "";
            try
            {
                var payload = new JsonObject { ["op"] = "ping" };
                // 2s：只是快速筛掉明显没响应的，慢的交给后台重探，别拖慢启动
                var reply = await RequestOnChannelAsync(ch, payload, TimeSpan.FromSeconds(2))
                    .ConfigureAwait(false);
                ok = reply.TryGetProperty("ok", out var v) && v.ValueKind == JsonValueKind.True;
                if (!ok)
                {
                    why = " 返回不是 pong";
                }
            }
            catch (Exception ex)
            {
                why = " " + ex.GetType().Name;
            }
            ch.Usable = ok;
            LoadLog($"通道 ch{ch.Index} 启动探测：{(ok ? "可用" : "暂未响应，后台重试")}" +
                    $"（{sw.ElapsedMilliseconds}ms{why}）");
        }).ToArray();
        await Task.WhenAll(probes).ConfigureAwait(false);
    }

    /// <summary>
    /// 后台健康检查：定期重探「暂不可用」的通道，恢复后重新纳入调度。
    /// <para>没有这个的话，启动瞬间没响应的桥会被永久判死，多桥并行就永远起不来
    /// （实测副桥在 ART 初始化期间 ping 超时，几分钟后完全正常）。</para>
    /// </summary>
    private void StartChannelHealthMonitor()
    {
        _channelProbeCts?.Cancel();
        _channelProbeCts = new CancellationTokenSource();
        var token = _channelProbeCts.Token;
        _ = Task.Run(async () =>
        {
            var first = true;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 首次 2s 后就重探：副桥错峰启动时通常 +2~4s 才就绪，原来干等 15s
                    // 意味着启动后的前 20 秒都只有主桥可用（多桥并行名存实亡）。
                    await Task.Delay(TimeSpan.FromSeconds(first ? 2 : 5), token).ConfigureAwait(false);
                    first = false;
                    await ReProbeDeadChannelsAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // 健康检查本身不允许影响主流程
                }
            }
        }, token);
    }

    private void StopChannelHealthMonitor()
    {
        try
        {
            _channelProbeCts?.Cancel();
        }
        catch
        {
        }
        _channelProbeCts = null;
    }

    private async Task ReProbeDeadChannelsAsync(CancellationToken token)
    {
        List<BridgeChannel> dead;
        lock (_channelBindingLock)
        {
            dead = _channels.Where(c => !c.Usable).ToList();
        }
        foreach (var ch in dead)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            // ⚠ 必须重连再探，不能复用旧连接：
            // C# 启动时连副桥那一刻 guest 里的桥还没开始监听，qemu 的 hostfwd
            // 接受了 TCP 但转发失败，这条连接从此是死的（发什么都收不到回包）。
            // 只重发 ping 永远超时，只有换一条新连接才行。
            if (await TryReconnectAndPingAsync(ch, token).ConfigureAwait(false))
            {
                ch.Usable = true;
                LoadLog($"通道 ch{ch.Index} 恢复可用（重连后探测通过），现已纳入调度");
            }
        }
    }

    /// <summary>断开旧连接 → 重新建立 → ping 一次。成功返回 true。</summary>
    private async Task<bool> TryReconnectAndPingAsync(BridgeChannel ch, CancellationToken token)
    {
        if (ch.HostPort <= 0)
        {
            return false;
        }
        TcpClient? sc = null;
        try
        {
            try { ch.Client?.Close(); } catch { }
            try { ch.Out?.Dispose(); } catch { }
            try { ch.Reader?.Dispose(); } catch { }
            ch.Ready = false;

            sc = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            await sc.ConnectAsync("127.0.0.1", ch.HostPort, cts.Token).ConfigureAwait(false);
            var ss = sc.GetStream();
            ch.Client = sc;
            ch.Out = new StreamWriter(ss, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            ch.Reader = new StreamReader(ss, Encoding.UTF8);
            ch.Ready = true;
            _ = Task.Run(() => ReadLoopAsync(ch.Reader!, ch));

            var payload = new JsonObject { ["op"] = "ping" };
            // 2s：健康检查每 5s 一轮，探测本身不能比间隔还长（原来 4s 会把 15s 周期拖成 19s）
            var reply = await RequestOnChannelAsync(ch, payload, TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
            return reply.TryGetProperty("ok", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch
        {
            try { sc?.Dispose(); } catch { }
            return false;
        }
    }

    /// <summary>已连上且可用的 ART 桥通道数（1 = 单桥；诊断页显示）。</summary>
    public int BridgeChannelCount => _channels.Count(c => c.Usable);

    /// <summary>ART 启动/连接的实时阶段文案（首页「等待片库」动画读取）。</summary>
    public string ArtStartupStatus => _artStartupStatus;

    /// <summary>通道占用摘要（诊断用）：ch0=3 条站点，ch1=2 条…</summary>
    /// <summary>
    /// 逐条通道做一次真实 ping，返回「几条能用 / 共几条」。
    /// <para>为什么要真实探测：<c>Ready</c> 只反映 TCP 连接还开着，
    /// 但 guest 侧的桥进程可能因为 guardctrl 端口冲突而根本没起来 —— 连接在、
    /// 服务不在。诊断页需要区分「连上」和「能用」。</para>
    /// </summary>
    public async Task<(int Alive, int Total)> ProbeChannelsAsync()
    {
        List<BridgeChannel> copy;
        lock (_channelBindingLock)
        {
            copy = _channels.ToList();
        }
        if (copy.Count == 0)
        {
            return (0, 0);
        }
        var alive = 0;
        foreach (var ch in copy)
        {
            try
            {
                var payload = new JsonObject { ["op"] = "ping" };
                // 超时给短一点：诊断页要等这个结果，3 条通道各 2s 封顶也就 6s
                var reply = await RequestOnChannelAsync(ch, payload, TimeSpan.FromSeconds(2))
                    .ConfigureAwait(false);
                if (reply.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                {
                    alive++;
                }
            }
            catch
            {
                // 单条通道探测失败不影响其它通道
            }
        }
        return (alive, copy.Count);
    }

    public string BridgeChannelSummary()
    {
        if (_channels.Count == 0)
        {
            return "未启动";
        }
        lock (_channelBindingLock)
        {
            var perChannel = new int[_channels.Count];
            foreach (var bound in _channelBinding.Values)
            {
                if (bound >= 0 && bound < perChannel.Length)
                {
                    perChannel[bound]++;
                }
            }
            var parts = _channels.Select(c =>
                $"ch{c.Index}={(c.Ready ? "就绪" : "断开")}/{perChannel[c.Index]}站");
            return string.Join(" ", parts);
        }
    }

    /// <summary>
    /// 清掉上一次会话遗留的 arm64 qemu。
    /// <para>那些 qemu 是 JVM 桥（armlayer）拉起的子进程，JVM 被强杀时不会自动带走它们。
    /// 残留进程会一直占着 <c>%TEMP%\arm_console.log</c>，新 qemu 打不开这个 chardev
    /// 就直接 rc=1 退出 —— 表现是 FishGuard 一直报「qemu 已退出 rc=1」，重启应用也没用。</para>
    /// </summary>
    private static void KillOrphanArmQemu()
    {
        try
        {
            foreach (var proc in Process.GetProcessesByName("qemu-system-aarch64"))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(4000);
                    LoadLog($"清理遗留 arm64 qemu pid={proc.Id}（会占用 arm_console.log）");
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    public async Task EnsureStartedAsync()
    {
        EnsureJvmChannelsConfigured();
        if (_jvmChannels.All(c => c.Alive))
        {
            return;
        }
        await _startGate.WaitAsync();
        try
        {
            KillOrphanArmQemu();
            foreach (var channel in _jvmChannels)
            {
                if (!channel.Alive)
                {
                    StartJvmChannel(channel);
                }
            }
            // 三条 JVM 并行启动；给 JVM/类加载一点预热窗口，但不再串行等 4.8s。
            await Task.Delay(900);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async Task LoadSiteAsync(TvBoxSiteConfig site, string? jarPath = null)
    {
        // 猫源 /spider/... 站点由独立 Node 进程执行，不经过 JavaBridge/ART。
        if (NodeCatRuntime.IsNodeSite(site)) return;
        // Python 源由 Windows 本地 CPython 侧车执行；它不依赖 JVM/ART，
        // 所以轻量方案和虚拟机方案都走同一条路径。
        if (PythonSpiderRuntime.IsPythonSite(site))
        {
            await PythonSpiderRuntime.ForSite(site).EnsureInitializedAsync().ConfigureAwait(false);
            _loaded["py|" + site.Key] = site.ExtJson;
            LoadLog($"OK(PY) site={site.Key} source={site.Api}");
            return;
        }
        await EnsureStartedAsync();
        // ART 走 ART 通道；普通站点走 JVM 桥池。每条 JVM 桥有自己的 load 锁，
        // 不同桥可以并行装载，切站和聚合搜索不再互相排队。
        var artChannel = PickChannel(site.Key) ?? PickChannel(null);
        var jvmChannel = artChannel is null ? PickJvmChannel(site.Key) : null;
        var gate = artChannel is null
            ? jvmChannel!.LoadGate
            : (_channelLoadGate.GetOrAdd(artChannel.Index, _ => new SemaphoreSlim(1, 1)));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadSiteCoreAsync(site, jarPath, jvmChannel).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>每条桥通道各一把 load 锁（不同桥可以并行 load）。</summary>
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _channelLoadGate = new();

    private async Task LoadSiteCoreAsync(TvBoxSiteConfig site, string? jarPath, JvmChannel? jvmChannel)
    {
        var key = site.Key;
        var loadGeneration = jvmChannel?.Generation ?? -1;
        var channelKey = jvmChannel is not null
            ? JvmLoadedKey(key, jvmChannel, loadGeneration)
            : "ch" + (PickChannel(site.Key)?.Index ?? 0) + "|" + key;
        // JVM 站点不做「已装载」短路：桥可能在切换/搜索/超时期间被重建，
        // 旧缓存会让下一次 call 打到新进程空实例上（site not loaded）。
        // loadFull 本身对同站幂等，宁可多一次本地 load，也不让详情/播放随机失败。
        if (jvmChannel is null && _loaded.TryGetValue(channelKey, out var loadedExt) &&
            string.Equals(loadedExt, site.ExtJson, StringComparison.Ordinal))
        {
            return;
        }

        // site.jar 为空时用订阅顶层 spider（TVBox 契约）；两者都没有才用程序目录默认 jar。
        var jarSpec = jarPath ?? site.Jar;
        if (string.IsNullOrWhiteSpace(jarSpec))
        {
            jarSpec = TvBoxConfigService.CurrentSpider;
        }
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
                if (ArtUnavailableReason() is { } unavailable)
                {
                    throw new InvalidOperationException($"「{site.CleanName}」是加固（ftyguard）源，{unavailable}");
                }
                // ART 只吃 dex jar：jars-runtime 那份是 dex2jar 的 .class 包，必须换回 jars-http 原件。
                var rawJar = TvBoxJarCache.RawPathOf(jarSpec) ?? jar;
                // 换不回原件时（下载物被清理 / spec 变体算出不同 hash）绝不要把 class jar
                // 丢给 ART —— guest 只会抛「只能装载 dex 型 jar（纯 class 的 java 源请留在
                // 宿主 JVM）」，那个报错和真实原因（原件缺失）对不上，很难查。
                // 这里直接判定并落回宿主 JVM：壳站点在 JVM 下通常只能部分可用，
                // 但比整站装载失败好，而且日志能看出是哪一步拿不到 dex。
                if (TvBoxJarCache.HasDex(rawJar))
                {
                    await LoadGuardSiteOnArtAsync(site, rawJar);
                    // 壳站点实际装在 ART 通道里：缓存键必须记在 ART 通道上。
                    // （ART 桥还没就绪的竞态窗口里 LoadSiteAsync 可能先按 JVM 通道算了 channelKey，
                    //  记到 JVM 键上会让后续 detail/player 每次都重新 load 一遍壳 jar，多等 1~2 秒。）
                    var artKey = "ch" + (PickChannel(site.Key)?.Index ?? 0) + "|" + key;
                    _loaded[artKey] = site.ExtJson;
                    LoadLog($"OK(ART) site={key} class={site.ClassName} jar={rawJar}");
                    return;
                }
                LoadLog($"GUARD-NODEX site={key} class={site.ClassName} raw={rawJar} spec={jarSpec}：" +
                        "拿不到含 classes.dex 的原件，落回宿主 JVM");
            }
            // ⚠ 带 arm64/arm32 native 库的普通 jar 必须拦下：
            // guest 是 x86_64 ART，dlopen 不认 arm64 ELF（binfmt 只管 execve）。
            // 一旦让它进 load，DexNative 初始化失败会被 ART 永久缓存，同一座桥后续
            // 所有站点 Spider.init 全部 NPE（实测 12 站全灭）。宁可少一个站，不能废一条桥。
            if (TvBoxJarCache.HasForeignAbiNativeLib(jar))
            {
                throw new InvalidOperationException(
                    $"「{site.CleanName}」的 jar 带 ARM64 native 库，x86_64 ART 无法 dlopen" +
                    "（放行会让整条桥的 DexNative 初始化失败，拖垮所有站点）");
            }
            var response = await RequestAsync(new JsonObject
            {
                ["op"] = "load",
                ["site"] = key.ToLowerInvariant(),
                ["className"] = site.ClassName,
                ["ext"] = site.ExtJson,
                ["jars"] = new JsonArray(JsonValue.Create(jar)),
            }, TimeSpan.FromSeconds(35), siteKey: key, jvmChannel: jvmChannel);

            if (!response.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
                throw new InvalidOperationException($"装载 {site.CleanName} 失败：{error}");
            }
            // 桥可能在 load 期间被重置/重建。旧进程的成功应答不能写进新代次缓存，
            // 否则下一次 call 会误判已装载而报 site not loaded。
            if (jvmChannel is null || jvmChannel.Generation == loadGeneration)
            {
                _loaded[channelKey] = site.ExtJson;
            }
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
    private async Task LoadGuardSiteOnArtAsync(TvBoxSiteConfig site, string jar, bool force = false,
        TimeSpan? loadTimeout = null)
    {
        await EnsureArtAsync().ConfigureAwait(false);

        // ⚠ 壳站点的装载必须**全局串行**，不能并发。
        // guest 的 loadFull 里有一段全局状态：`AssetManager.setSourceJar(assetJar)`
        // 把「正在装载的这个 jar」设成 assets 源，壳的 FishSoLoader 靠它读
        // assets/FishGuard.md5 + FishGuard-v8.so 解壳。这段是**进程级静态**，
        // 而且解壳/init 链路里有异步步骤 —— 两个壳站同时进 loadFull 时，
        // 后一个会把 assetJar 换成自己的，前一个解壳就拿到错文件，
        // 结果是 Spider 实例半初始化，init() 抛
        // "NullPointerException: ... on a null object reference" /
        // "Context.getContentResolver() on null"。
        // 实测：12 站并发装载只有 7 个成功且每次成功的站还不一样（典型竞态）。
        await _guardLoadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadGuardSiteOnArtCoreAsync(site, jar, force, loadTimeout).ConfigureAwait(false);
        }
        finally
        {
            _guardLoadGate.Release();
        }
    }

    /// <summary>壳站点装载必须串行（见 <see cref="LoadGuardSiteOnArtAsync"/> 的说明）。</summary>
    private readonly SemaphoreSlim _guardLoadGate = new(1, 1);

    private async Task LoadGuardSiteOnArtCoreAsync(TvBoxSiteConfig site, string jar, bool force = false,
        TimeSpan? loadTimeout = null)
    {        // ⚠ writefile 与 load 必须落在**同一条**通道：每条桥是独立 guest，
        // /data/cache 不共享。之前 writefile 走默认通道（主桥）、load 走 PickChannel
        // 选中的副桥，副桥里根本没有那个 jar → 写入方与读取方不是同一个 guest，
        // 表现为 load 时 "Unable to write data to the transport connection (10053)"。
        var channel = PickChannel(site.Key);
        var bytes = await File.ReadAllBytesAsync(jar).ConfigureAwait(false);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))[..12].ToLowerInvariant();
        var guestPath = $"/data/cache/sharedb/{hash}.jar";
        var writeKey = $"ch{channel?.Index ?? 0}|{hash}";

        // ⚠ 同一个 jar 只往同一座桥写一次，且**串行写**。
        // 多仓订阅里几十个站共用同一个 jar（同一 URL/md5），聚合搜索会并发装载十几个站，
        // 于是十几个请求同时 writefile 同一个 guestPath —— guest 侧写文件不是原子的，
        // 并发写会把 jar 写坏，随后 load 抛
        // "NullPointerException: ... Spider.init(...) on a null object reference"。
        // 实测：12 站并发装载 5 个失败；按 hash 去重 + 串行后恢复正常。
        if (!_writtenJars.ContainsKey(writeKey))
        {
            var gate = _jarWriteGates.GetOrAdd(hash, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_writtenJars.ContainsKey(writeKey))
                {
                    LoadLog($"WRITEJAR site={site.Key} ch{channel?.Index ?? 0} {hash} {bytes.Length}B");
                    var write = await RequestOnPinnedChannelAsync(new JsonObject
                    {
                        ["op"] = "writefile",
                        ["path"] = guestPath,
                        ["data"] = Convert.ToBase64String(bytes),
                    }, TimeSpan.FromSeconds(120), channel, fallbackToPrimary: true, retries: 2)
                        .ConfigureAwait(false);
                    if (!write.TryGetProperty("ok", out var wok) || !wok.GetBoolean())
                    {
                        throw new InvalidOperationException($"{site.CleanName} 送进 ART 失败：{write}");
                    }
                    _writtenJars[writeKey] = true;
                }
                else
                {
                    LoadLog($"WRITEJAR-SKIP site={site.Key} {hash}：本进程已写过，复用");
                }
            }
            finally
            {
                gate.Release();
            }
        }
        else
        {
            LoadLog($"WRITEJAR-SKIP(outer) site={site.Key} {hash}");
        }

        var loadReq = new JsonObject
        {
            ["op"] = "load",
            ["site"] = site.Key.ToLowerInvariant(),
            ["className"] = site.ClassName,
            ["ext"] = site.ExtJson,
            ["jars"] = new JsonArray(JsonValue.Create(guestPath)),
            ["rawJar"] = guestPath,
        };
        // force=true：Server.loadFull 会 SPIDERS.remove + SITE_LOCKS.remove → 换新锁/新实例，
        // 用于从「卡死的调用永久占住站点锁」里自愈（2026-12-20）。
        if (force) loadReq["force"] = true;
        var response = await RequestOnPinnedChannelAsync(loadReq, loadTimeout ?? TimeSpan.FromSeconds(120), channel, fallbackToPrimary: true).ConfigureAwait(false);

        if (!response.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
        {
            var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
            throw new InvalidOperationException($"装载 {site.CleanName} 失败（ART）：{error}");
        }
        _artSites.Add(site.Key);
    }

    /// <summary>已写入 guest 的 jar：key = "ch{通道}|{sha1前12位}"，避免同一 jar 被并发重复写坏。</summary>
    private readonly ConcurrentDictionary<string, bool> _writtenJars = new(StringComparer.Ordinal);

    /// <summary>按 jar hash 串行化写入（同一 jar 的多个站点不能并发写同一个文件）。</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _jarWriteGates = new(StringComparer.Ordinal);

    /// <summary>
    /// 在指定通道上发请求；该通道不可用/写失败时先短暂重试（副桥 ART 初始化比主桥慢，
    /// guest 侧 Server 刚监听但还没进事件循环时会立刻断连），仍失败再回退主桥并重新绑定。
    /// </summary>
    private async Task<JsonElement> RequestOnPinnedChannelAsync(
        JsonObject payload, TimeSpan timeout, BridgeChannel? channel,
        bool fallbackToPrimary, int retries = 0)
    {
        if (channel is not null)
        {
            Exception? last = null;
            for (var attempt = 0; attempt <= retries; attempt++)
            {
                try
                {
                    return await RequestOnChannelAsync(channel, payload, timeout).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt < retries)
                    {
                        // 副桥刚起：给它一点时间进事件循环
                        await Task.Delay(600).ConfigureAwait(false);
                        LoadLog($"通道 ch{channel.Index} 第 {attempt + 1} 次失败，重试：{ex.Message}");
                    }
                }
            }
            if (fallbackToPrimary && channel.Index != 0 && last is not null)
            {
                LoadLog($"通道 ch{channel.Index} 不可用（{last.Message}），回退主桥并重新绑定");
                lock (_channelBindingLock)
                {
                    // 重新绑定到主桥：后续 call 也必须走主桥，否则 spider 实例找不到。
                    foreach (var key in _channelBinding.Where(kv => kv.Value == channel.Index)
                                 .Select(kv => kv.Key).ToList())
                    {
                        _channelBinding[key] = 0;
                    }
                }
                var primary = _channels.FirstOrDefault(c => c.Index == 0);
                if (primary is not null)
                {
                    return await RequestOnChannelAsync(primary, payload, timeout).ConfigureAwait(false);
                }
            }
            // 2026-12-21：指定通道已试过（含重试）还失败 → 直接把上次异常抛出去。
            // 原来会继续落到下面的 RequestAsync(useArt:true) 再发一遍（siteKey 为空 → 可能换通道），
            // 实测 force 重装载超时后又被 RequestAsync 重发一次 → 白白多等第二个 120s 才报失败。
            if (last is not null)
            {
                throw last;
            }
        }
        return await RequestAsync(payload, timeout, useArt: true).ConfigureAwait(false);
    }

    /// <summary>把当前挂着的所有请求立即失败掉（桥即将被销毁时调用），避免它们干等超时。</summary>
    private void FailAllPending(string reason)
    {
        var ex = new BridgeRestartingException(reason);
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var tcs))
            {
                tcs.TrySetException(ex);
            }
        }
        foreach (var jvm in _jvmChannels)
        {
            foreach (var key in jvm.Pending.Keys)
            {
                if (jvm.Pending.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(ex);
                }
            }
        }
        foreach (var ch in _channels)
        {
            foreach (var key in ch.Pending.Keys)
            {
                if (ch.Pending.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(ex);
                }
            }
        }
    }

    private static string SafeExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode.ToString() : "running";
        }
        catch
        {
            return "unknown";
        }
    }

    /// <summary>Tinydroid 运行时是否可用；不可用时返回给用户看的操作指引（null = 可用）。</summary>
    private static string? ArtUnavailableReason()
    {
        if (TinydroidRuntimeService.ResolveRuntimeDir() is null)
        {
            return TinydroidRuntimeService.HasBundledZip
                ? "Tinydroid 内置运行时正在解压，请稍候重试。"
                : "Tinydroid 运行时尚未下载（约 50 MB）。请到「设置 → 运行方案」下载后再试。";
        }
        if (TinydroidRuntimeService.ResolveBridgeApk() is null)
        {
            return "程序目录缺少 Tinydroid 桥 APK（tinydroid\\catclaw-bridge.apk），请重新安装或更新应用。";
        }
        return null;
    }

    /// <summary>Tinydroid 运行时是否已安装。</summary>
    private static bool IsArtRuntimeReady() => TinydroidRuntimeService.IsInstalled;

    /// <summary>
    /// Tinydroid 运行时预热：应用启动、向导、运行时下载完成后调用。
    /// <para>在后台提前把 Tinydroid 拉起来（即使当前还没添加订阅），这样后续导入订阅 / 打开片库 /
    /// 搜索时不用再等冷启动。不满足条件时直接返回；失败只写日志，不影响后续按需启动。</para>
    /// </summary>
    public Task PrewarmArtAsync()
    {
        if (!IsArtRuntimeReady())
        {
            return Task.CompletedTask;
        }
        if (_artReady && _artOut is not null && ArtHostAlive())
        {
            return Task.CompletedTask;
        }
        if (_artStopRequested)
        {
            return Task.CompletedTask;
        }
        return Task.Run(async () =>
        {
            try
            {
                LoadLog("PREWARM 开始：启动 Tinydroid 运行时");
                await EnsureArtAsync().ConfigureAwait(false);
                LoadLog("PREWARM 完成：Tinydroid 桥已就绪");
            }
            catch (Exception ex)
            {
                LoadLog("PREWARM 失败（不阻塞，后续仍按需启动）：" + ShortenForLog(ex.Message, 200));
            }
        });
    }

    /// <summary>
    /// 把宿主持久化的 shared_prefs（网盘 Cookie/登录态 XML，来自 VM/JVM 侧的上行）回灌到 ART 侧。
    /// VM 由 art-host 在 spider 代码之前做；Tinydroid 在桥连上后、任何 load 之前做。
    /// 用 merge 模式：宿主有值的键覆盖，设备上独有的键保留（Tinydroid 设备存储本身是持久的）。
    /// </summary>
    private async Task InjectHostPrefsToArtAsync(BridgeChannel channel)
    {
        try
        {
            var dir = Path.Combine(DataDir(), "shared_prefs");
            if (!Directory.Exists(dir))
            {
                return;
            }
            var done = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*.xml").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                try
                {
                    var xml = await File.ReadAllTextAsync(file).ConfigureAwait(false);
                    var reply = await RequestOnChannelAsync(channel, new JsonObject
                    {
                        ["op"] = "prefsput",
                        ["name"] = name,
                        ["xml"] = xml,
                        ["merge"] = true,
                    }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    if (reply.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                    {
                        done++;
                    }
                }
                catch (Exception ex)
                {
                    LoadLog($"PREFS 回灌 {name} 失败（忽略）: {ex.Message}");
                }
            }
            LoadLog($"PREFS 回灌 ART：{done} 个 xml");
        }
        catch (Exception ex)
        {
            LoadLog("PREFS 回灌失败（不影响主流程）: " + ex.Message);
        }
    }

    /// <summary>
    /// Tinydroid 方案：确保 Tinydroid 进程在跑 → adb 连接 → 安装/启动桥 APK →
    /// 建立 桥(19600)/壳代理(9978)/GoProxy(5266) 三个端口转发 → 连主桥并 ping。
    /// 调用方必须持有 <see cref="_artGate"/>。
    /// </summary>
    private async Task EnsureTinydroidLockedAsync()
    {
        var runtimeDir = TinydroidRuntimeService.ResolveRuntimeDir()
            ?? throw new InvalidOperationException(TinydroidRuntimeService.HasBundledZip
                ? "Tinydroid 内置运行时正在解压，请稍候重试。"
                : "Tinydroid 运行时尚未下载（约 50 MB）。请到「设置 → 运行方案」下载后再试。");
        var exe = TinydroidRuntimeService.ResolveExe()
            ?? throw new InvalidOperationException("Tinydroid 运行时目录里找不到 tinydroid*.exe：" + runtimeDir);
        var apkPath = TinydroidRuntimeService.ResolveBridgeApk()
            ?? throw new InvalidOperationException("找不到 Tinydroid 桥 APK（tinydroid\\catclaw-bridge.apk）");
        var apk = await File.ReadAllBytesAsync(apkPath).ConfigureAwait(false);
        var apkHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(apk));

        // 旧转发器/旧 adb 连接先收掉（桥 APK 会被重启，旧连接作废）
        DisposeTinydroidResourcesLocked();

        // 1) 启动或接管 Tinydroid 进程
        var proc = FindTinydroidProcess();
        // 2027-01-02：adb 端口固定 23333（默认 5555 常被别的模拟器占，实测 Androws.exe）。
        // 已有 Tinydroid 进程若没在 23333 上监听 adb（旧版应用起的还是 5555，或 adb 绑定失败），
        // 结束它重新用 --adb 23333 拉起 —— 否则会一直卡在「等待 Tinydroid 的 adb 就绪」。
        if (proc is not null && !proc.HasExited
            && !IsTcpPortOpen("127.0.0.1", TinydroidRuntimeService.AdbPort))
        {
            LoadLog($"TINYDROID 已有进程 pid={proc.Id} 未在 {TinydroidRuntimeService.AdbPort} 上监听 adb → 结束并重新启动");
            try { proc.Kill(entireProcessTree: true); proc.WaitForExit(5000); } catch { }
            proc = null;
        }
        if (proc is null || proc.HasExited)
        {
            SetArtStartupStatus("正在启动 Tinydroid 运行时…");
            LoadLog($"TINYDROID 启动 {exe}");
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = runtimeDir,
                UseShellExecute = false,
                // 后台运行：Tinydroid 只是个 Android 兼容层后端，不需要把黑屏窗口弹给用户
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
            };
            // 指定 adb 端口（默认 5555 会被别的模拟器占用）
            psi.ArgumentList.Add("--adb");
            psi.ArgumentList.Add(TinydroidRuntimeService.AdbPort.ToString());
            // Tinydroid 0.11.5 起默认开启匿名统计；后台无界面运行显式关闭。
            // 旧运行时不一定认识这个参数，只在确认已是当前版本时传。
            if (TinydroidRuntimeService.IsCurrentVersion)
            {
                psi.ArgumentList.Add("--no-stats");
            }
            proc = Process.Start(psi) ?? throw new InvalidOperationException("Tinydroid 进程启动失败");
            _artHostExternal = false;
            _tinydroidOwned = true;
        }
        else
        {
            if (!_tinydroidOwned)
            {
                _artHostExternal = true;
            }
            LoadLog($"TINYDROID 复用已运行进程 pid={proc.Id}");
        }
        _artHost = proc;
        if (_tinydroidOwned)
        {
            // 后台运行：常驻看守窗口（am start 会让 Tinydroid 自重启并重新显示窗口）
            TinydroidRuntimeService.StartWindowWatcher();
        }

        // 2) 等 adb 端口 127.0.0.1:23333 就绪
        SetArtStartupStatus("正在等待 Tinydroid 的 adb 就绪…");
        AdbClient adb;
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (_artStopRequested)
            {
                throw new InvalidOperationException("Tinydroid 启动已取消：正在切换运行方案");
            }
            try
            {
                adb = await AdbClient.ConnectAsync("127.0.0.1", TinydroidRuntimeService.AdbPort, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                break;
            }
            catch (Exception ex)
            {
                if (proc.HasExited)
                {
                    throw new InvalidOperationException($"Tinydroid 进程已退出（exit={SafeExitCode(proc)}）");
                }
                if (sw.Elapsed > TimeSpan.FromSeconds(90))
                {
                    throw new InvalidOperationException($"等待 Tinydroid adb 端口超时（127.0.0.1:{TinydroidRuntimeService.AdbPort}）：" + ex.Message);
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
        _tinydroidAdb = adb;
        LoadLog($"TINYDROID adb 已连接（{sw.ElapsedMilliseconds}ms）");

        // 3) 检查桥 APK 是否需要安装/更新
        var hashFile = Path.Combine(DataDir(), "tinydroid-bridge.sha256");
        var installedHash = "";
        try
        {
            if (File.Exists(hashFile))
            {
                installedHash = File.ReadAllText(hashFile).Trim();
            }
        }
        catch
        {
        }
        var pmPath = "";
        try
        {
            pmPath = await adb.ShellAsync("pm path id.catclaw.bridge", TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        }
        catch
        {
        }
        var installed = pmPath.Contains("package:", StringComparison.Ordinal);
        var needInstall = !installed || !string.Equals(installedHash, apkHash, StringComparison.OrdinalIgnoreCase);
        if (needInstall)
        {
            SetArtStartupStatus("正在安装 Tinydroid 桥 APK…");
            LoadLog($"TINYDROID 安装桥 APK（已装={installed} 需更新={!string.Equals(installedHash, apkHash, StringComparison.OrdinalIgnoreCase)}）");
            await adb.InstallApkAsync(apk, TimeSpan.FromSeconds(240)).ConfigureAwait(false);
            try { File.WriteAllText(hashFile, apkHash); } catch { }
        }

        // 4) 端口转发：桥 19600 / 壳代理 9978 / GoProxy 5266
        _tinydroidBridgeForwarder = new AdbForwarder(adb, 19600);
        _tinydroidProxyForwarder = new AdbForwarder(adb, 9978);
        _tinydroidGoProxyForwarder = new AdbForwarder(adb, 5266);
        // 2027-01-02：m3u8 正文里的分片地址写死 guest 回环 http://127.0.0.1:9978/proxy?do=seg…
        // （荐片等壳的 m3u8 代理返回的播放列表就是这样），宿主侧没有 9978 → mpv 拉不到分片 → 黑屏。
        // 额外绑一个固定 127.0.0.1:9978 → guest 9978 的转发器兜住它（端口被占就跳过，不致命）。
        try { _tinydroidProxyFixedForwarder = new AdbForwarder(adb, 9978, 9978); }
        catch { _tinydroidProxyFixedForwarder = null; }
        var port = _tinydroidBridgeForwarder.LocalPort;
        _artProxyPort = _tinydroidProxyForwarder.LocalPort;
        _artGoProxyPort = _tinydroidGoProxyForwarder.LocalPort;
        LoadLog($"TINYDROID 转发器就绪：桥 127.0.0.1:{port}→19600  proxy 127.0.0.1:{_artProxyPort}→9978  " +
                $"goproxy 127.0.0.1:{_artGoProxyPort}→5266");

        // 5) 桥已在应答就复用（避免反复 am start 触发 Tinydroid 自重启）；否则安装/启动桥 APK 并等 ping
        var bridgeReady = await ProbeTcpBridgeAsync(port, 1500).ConfigureAwait(false);
        if (needInstall || !bridgeReady)
        {
            SetArtStartupStatus("正在启动 Tinydroid 桥服务…");
            try
            {
                await adb.ShellAsync("am force-stop id.catclaw.bridge", TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            catch
            {
            }
            var startOut = await adb.ShellAsync("am start -n id.catclaw.bridge/bridge.MainActivity",
                TimeSpan.FromSeconds(25)).ConfigureAwait(false);
            LoadLog("TINYDROID am start: " + ShortenForLog(startOut.Trim().Replace("\r", " ").Replace("\n", " "), 200));
        }
        else
        {
            LoadLog("TINYDROID 桥已在应答，复用现有桥进程");
        }
        SetArtStartupStatus("正在等待 Tinydroid 桥应答…");
        var bridgeSw = Stopwatch.StartNew();
        var reconnected = false;
        while (!await ProbeTcpBridgeAsync(port, 2500).ConfigureAwait(false))
        {
            if (_artStopRequested)
            {
                throw new InvalidOperationException("Tinydroid 启动已取消：正在切换运行方案");
            }
            if (bridgeSw.Elapsed > TimeSpan.FromSeconds(90))
            {
                throw new InvalidOperationException(
                    $"Tinydroid 桥进程未在 19600 上应答（可查看设备 logcat：adb -s localhost:{TinydroidRuntimeService.AdbPort} logcat）");
            }
            if (!reconnected && bridgeSw.Elapsed > TimeSpan.FromSeconds(12))
            {
                // Tinydroid 启动应用时会自重启进程（继承 adb 监听 fd），极少数情况下旧 adb 连接会失效：
                // 重连 adb 并重建转发器再继续等
                reconnected = true;
                LoadLog("TINYDROID 桥未应答且已过 12s，重连 adb 并重建转发器");
                DisposeTinydroidResourcesLocked();
                try { adb.Dispose(); } catch { }
                try
                {
                    adb = await AdbClient.ConnectAsync("127.0.0.1", TinydroidRuntimeService.AdbPort, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    _tinydroidAdb = adb;
                    _tinydroidBridgeForwarder = new AdbForwarder(adb, 19600);
                    _tinydroidProxyForwarder = new AdbForwarder(adb, 9978);
                    _tinydroidGoProxyForwarder = new AdbForwarder(adb, 5266);
                    try { _tinydroidProxyFixedForwarder = new AdbForwarder(adb, 9978, 9978); }
                    catch { _tinydroidProxyFixedForwarder = null; }
                    port = _tinydroidBridgeForwarder.LocalPort;
                    _artProxyPort = _tinydroidProxyForwarder.LocalPort;
                    _artGoProxyPort = _tinydroidGoProxyForwarder.LocalPort;
                    continue;
                }
                catch (Exception ex)
                {
                    LoadLog("TINYDROID adb 重连失败（继续等待）：" + ex.Message);
                }
            }
            await Task.Delay(500).ConfigureAwait(false);
        }

        // 6) 建立主桥通道（与 QEMU 路径共用同一套 BridgeChannel）
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
        _artClient = client;
        var stream = client.GetStream();
        _artOut = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var reader = new StreamReader(stream, Encoding.UTF8);
        var primary = new BridgeChannel
        {
            Index = 0,
            HostPort = port,
            Client = client,
            Out = _artOut,
            Reader = reader,
            Ready = true,
        };
        _channels.Clear();
        _channels.Add(primary);
        _ = Task.Run(() => ReadLoopAsync(reader, primary));

        await InjectHostPrefsToArtAsync(primary).ConfigureAwait(false);
        await ProbeChannelsAtStartupAsync().ConfigureAwait(false);
        _artReady = true;
        StartChannelHealthMonitor();
        LoadLog($"TINYDROID 桥就绪 port={port} proxy={_artProxyPort} goproxy={_artGoProxyPort} " +
                $"通道数={_channels.Count}（可用 {_channels.Count(c => c.Usable)}）");
        SetArtStartupStatus($"Tinydroid 桥已就绪（端口 {port}）");
    }

    /// <summary>
    /// Tinydroid 宿主是否存活。Tinydroid 启动应用时会自重启进程（继承 adb 监听 fd），
    /// 旧的 Process 句柄会报 HasExited，所以看 adb 连接 + 桥就绪状态。
    /// </summary>
    private bool ArtHostAlive() => _tinydroidAdb is not null && _artReady;

    /// <summary>结束 ART 宿主进程：外部 Tinydroid 不杀；本进程拉起的 Tinydroid 杀当前 pid。</summary>
    private void KillArtHostProcess()
    {
        try
        {
            if (_tinydroidOwned)
            {
                var p = FindTinydroidProcess();
                if (p is { HasExited: false })
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(8000);
                }
                _tinydroidOwned = false;
                _artHost = null;
                _artHostExternal = false;
                return;
            }
            if (_artHost is { HasExited: false } && !_artHostExternal)
            {
                _artHost.Kill(entireProcessTree: true);
                _artHost.WaitForExit(8000);
            }
        }
        catch
        {
        }
    }

    /// <summary>探测本机端口能否连上（判断 Tinydroid adb 是否已经在目标端口上监听）。</summary>
    private static bool IsTcpPortOpen(string host, int port, int timeoutMs = 600)
    {
        try
        {
            using var c = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            c.ConnectAsync(host, port, cts.Token).AsTask().GetAwaiter().GetResult();
            return c.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static Process? FindTinydroidProcess()
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.ProcessName.StartsWith("tinydroid", StringComparison.OrdinalIgnoreCase))
                    {
                        return p;
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private void DisposeTinydroidResourcesLocked()
    {
        TinydroidRuntimeService.StopWindowWatcher();
        try { _tinydroidBridgeForwarder?.Dispose(); } catch { }
        try { _tinydroidProxyForwarder?.Dispose(); } catch { }
        try { _tinydroidGoProxyForwarder?.Dispose(); } catch { }
        try { _tinydroidProxyFixedForwarder?.Dispose(); } catch { }
        lock (_thunderForwarderLock)
        {
            foreach (var forwarder in _thunderForwarders.Values)
            {
                try { forwarder.Dispose(); } catch { }
            }
            _thunderForwarders.Clear();
        }
        _tinydroidBridgeForwarder = null;
        _tinydroidProxyForwarder = null;
        _tinydroidGoProxyForwarder = null;
        _tinydroidProxyFixedForwarder = null;
        try { _tinydroidAdb?.Dispose(); } catch { }
        _tinydroidAdb = null;
    }

    /// <summary>经宿主端口向 Tinydroid 桥发一次 ping（确认 19600 真的在应答）。</summary>
    private static async Task<bool> ProbeTcpBridgeAsync(int port, int timeoutMs)
    {
        try
        {
            using var client = new TcpClient { NoDelay = true };
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            var req = Encoding.UTF8.GetBytes("{\"id\":1,\"op\":\"ping\"}\n");
            await stream.WriteAsync(req, cts.Token).ConfigureAwait(false);
            var buf = new byte[4096];
            var n = await stream.ReadAsync(buf, cts.Token).ConfigureAwait(false);
            return n > 0 && Encoding.UTF8.GetString(buf, 0, n).Contains("\"ok\":true", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private async Task EnsureArtAsync()
    {
        if (ArtUnavailableReason() is { } unavailable)
        {
            throw new InvalidOperationException(unavailable);
        }
        if (_artReady && _artOut is not null && ArtHostAlive())
        {
            return;
        }
        await _artGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_artReady && _artOut is not null && ArtHostAlive())
            {
                return;
            }
            // 旧桥马上要被收掉：先把挂在上面的请求失败掉。
            // 否则它们要干等到各自的超时 —— 实测「请求发出去后桥被重启」时，
            // 那条 CALL 白等 28 秒才抛「TVBox 桥响应超时」，用户看到的就是这个。
            FailAllPending("ART 桥正在重启，请求作废");

            // ⚠ 新 guest 的 /data 和旧 guest 不是同一份（重启可能换盘/丢 cache），
            // 而 _writtenJars 只记「本进程写过」这个内存状态。不清掉的话，重启后
            // 装载站点会跳过 writefile，guest 侧拿不到 jar，于是抛
            // 「ART guest 只能装载 dex 型 jar（纯 class 的 java 源请留在宿主 JVM）」
            // —— 报错看着像路由错，实际是文件没送进去。
            if (_writtenJars.Count > 0)
            {
                LoadLog($"清空已写入 jar 缓存（{_writtenJars.Count} 条）：新 guest 需要重新写一遍");
                _writtenJars.Clear();
            }

            // 同理：_loaded 记录的是「站点在 guest 里已 Spider.init」，是 guest 状态。
            // 新 guest 里这些站点全都没装载过，不清掉的话后续调用会跳过装载直接
            // 调方法，guest 侧表现为 NPE /「站点未装载」。
            // 注意 _artSites 不能清 —— 那是路由决策（该走 ART 还是 JVM），与 guest 无关。
            if (_loaded.Count > 0)
            {
                LoadLog($"清空已装载站点缓存（{_loaded.Count} 条）：新 guest 需要重新装载");
                _loaded.Clear();
            }

            LoadLog("Tinydroid 桥连接异常，准备重建连接");
            // Tinydroid：进程可能还在（本进程拉起或用户手动打开），只重置桥连接/转发，不杀进程；
            // 桥 APK 会被 force-stop 后重新启动，旧连接全部作废。
            _artHost = null;
            _artOut = null;
            foreach (var ch in _channels)
            {
                try { ch.Out?.Dispose(); } catch { }
                try { ch.Client?.Dispose(); } catch { }
            }
            _channels.Clear();
            _artClient?.Dispose();
            _artClient = null;
            await EnsureTinydroidLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _artGate.Release();
        }
    }

    /// <summary>停止 Tinydroid 运行时并清空站点装载/路由缓存（设置页删除运行时时调用）。</summary>
    public async Task StopTinydroidAsync()
    {
        _artStopRequested = true;
        try
        {
            if (!await _artGate.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false))
            {
                KillArtHostProcess();
                await _artGate.WaitAsync().ConfigureAwait(false);
            }
            try
            {
                _loaded.Clear();
                _artSites.Clear();
                _searchSlowUntil.Clear();
                _artTimeoutStreak = 0;
                ShutdownArtLocked("正在停止 Tinydroid 运行时");
            }
            finally
            {
                _artGate.Release();
            }
        }
        finally
        {
            _artStopRequested = false;
        }
    }

    /// <summary>停掉 ART 宿主与全部通道并清空 guest 相关缓存（调用方必须已持有 <see cref="_artGate"/>）。</summary>
    private void ShutdownArtLocked(string reason)
    {
        FailAllPending(reason);
        StopChannelHealthMonitor();
        DisposeTinydroidResourcesLocked();
        KillArtHostProcess();
        foreach (var ch in _channels)
        {
            try { ch.Out?.Dispose(); } catch { }
            try { ch.Reader?.Dispose(); } catch { }
            try { ch.Client?.Dispose(); } catch { }
        }
        _channels.Clear();
        lock (_channelBindingLock)
        {
            _channelBinding.Clear();
            _channelBindCursor = 0;
        }
        try { _artClient?.Dispose(); } catch { }
        try { _artOut?.Dispose(); } catch { }
        _artHost = null;
        _artHostExternal = false;
        _artClient = null;
        _artOut = null;
        _artReady = false;
        _artProxyPort = 0;
        _artGoProxyPort = 0;
        _writtenJars.Clear();
        SetArtStartupStatus("");
    }

    private void SetArtStartupStatus(string text)
    {
        _artStartupStatus = text;
    }

    /// <summary>
    /// 一次 ART 桥调用超时（2026-12-20 加）。
    /// 实测挂死：原线播放中点相关推荐 → detailContent 28s 无响应 → 之后所有 玩偶 调用都回
    /// 「站点 玩偶 上一次调用仍未结束」（那条卡死的调用**永久占着站点锁**）。
    /// 自愈：超时后 ping 一下 —— 活着 → force 重装载该站点（换新锁/新实例）；ping 不通 → 重启 guest。
    /// </summary>
    private void NoteArtCallTimeout(JsonObject? payload, TimeSpan timeout)
    {
        try
        {
            // 短超时（搜索 12s 之类）是「站点慢」的常态，不触发自愈
            if (timeout < TimeSpan.FromSeconds(20)) return;
            string site = "";
            try
            {
                if (payload is not null && payload.TryGetPropertyValue("site", out var sv)) site = sv?.GetValue<string>() ?? "";
            }
            catch
            {
            }
            var now = DateTime.UtcNow;
            if (now - _lastArtTimeoutAt > TimeSpan.FromSeconds(90)) _artTimeoutStreak = 0;
            _lastArtTimeoutAt = now;
            _artTimeoutStreak++;
            LoadLog($"ART 桥调用超时（90s 内第 {_artTimeoutStreak} 次，site={site}，{timeout.TotalSeconds:0}s）→ 触发自愈");
            if (Interlocked.CompareExchange(ref _artRecovering, 1, 0) == 0)
            {
                _ = Task.Run(() => RecoverAfterTimeoutAsync(site));
            }
        }
        catch
        {
        }
    }

    /// <summary>ping 任意一条通道：还能回 pong → guest 活着（只是某个站点慢），不能重启。</summary>
    private async Task<bool> ProbeArtAliveAsync()
    {
        List<BridgeChannel> chs;
        lock (_channelBindingLock)
        {
            chs = _channels.ToList();
        }
        foreach (var ch in chs)
        {
            if (!ch.Ready) continue;
            try
            {
                var payload = new JsonObject { ["op"] = "ping" };
                var r = await RequestOnChannelAsync(ch, payload, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                if (r.TryGetProperty("ok", out var v) && v.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
            }
            catch
            {
            }
        }
        return false;
    }

    /// <summary>
    /// 比 ping 更真实的探活：让 guest 现场收集一份全线程栈并回包（不写 stderr）。
    /// 需要 Java 侧线程调度 / 堆分配 / 应答写出都正常才会回包；卡死时 ping 可能还活着但它不回。
    /// </summary>
    private async Task<bool> ProbeGuestResponsiveAsync()
    {
        List<BridgeChannel> chs;
        lock (_channelBindingLock)
        {
            chs = _channels.Where(c => c.Ready).ToList();
        }
        foreach (var ch in chs)
        {
            try
            {
                var payload = new JsonObject { ["op"] = "stackdump" };
                var r = await RequestOnChannelAsync(ch, payload, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                if (r.TryGetProperty("ok", out var v) && v.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
            }
            catch
            {
            }
        }
        return false;
    }

    /// <summary>超时后的自愈分诊：guest 活着 → force 重装载该站点（换锁）；ping 不通 → 重启 guest。</summary>
    private async Task RecoverAfterTimeoutAsync(string site)
    {
        try
        {
            var alive = await ProbeArtAliveAsync().ConfigureAwait(false);
            // 2026-12-21：ping 只走主循环，不打日志、不抢 System.err 锁 —— 串口反压把 guest 卡死时
            // ping 仍可能回 pong。补一条 stackdump 探活（只收集栈、不写 stderr）：它回包才说明
            // guest 的线程调度/应答链路真活着；回不来就直接判卡死，别再白等 45s force 重装载。
            var responsive = alive && await ProbeGuestResponsiveAsync().ConfigureAwait(false);
            if (responsive)
            {
                if (!string.IsNullOrEmpty(site))
                {
                    LoadLog($"ART 桥 ping/stackdump 都通（guest 活着）→ 判定 site={site} 的卡死调用占住了站点锁 → force 重装载该站点");
                    var reloaded = await ForceReloadSiteAsync(site).ConfigureAwait(false);
                    if (reloaded)
                    {
                        _artTimeoutStreak = 0;
                        return;
                    }
                    // 2026-12-21 22:57 实测：guest 卡死（qemu 空转 1 核、verbose 日志停更）时
                    // force 重装载的 load 也不回 → 光换锁没用，必须升级成重启 guest。
                    LoadLog("force 重装载没成功 → 升级为重启 guest 自愈…");
                }
                else
                {
                    LoadLog("ART 桥仍能应答 ping/stackdump → 不是 guest 卡死（只是某个调用慢），不重启");
                    _artTimeoutStreak = 0;
                    return;
                }
            }
            else
            {
                LoadLog(alive
                    ? "ART 桥 ping 通但 stackdump 不回 → 判定 guest 已卡死（应答链路/线程调度停摆），自动重启 guest 自愈…"
                    : "ART 桥 ping 不通 → 判定 guest 卡死，自动重启 guest 自愈…");
            }
            _artReady = false;
            KillArtHostProcess();
            await EnsureArtAsync().ConfigureAwait(false);
            _artTimeoutStreak = 0;
            LoadLog("ART guest 自愈完成（已重启；站点下次调用会重新装载）");
        }
        catch (Exception ex)
        {
            LoadLog("ART 自愈失败: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _artRecovering, 0);
        }
    }

    /// <summary>
    /// 2026-12-20：某站点的一条调用卡死（超时）会永久占住该站点的 ReentrantLock → 之后所有调用
    /// 都回「站点 玩偶 上一次调用仍未结束」。用 guest 的 load(force=true) 换掉 SPIDERS + SITE_LOCKS
    /// （Server.loadFull 里的 force 分支：SITE_LOCKS.remove → 新锁），新调用用新锁 → 站点当场复活
    /// （那条卡死的旧线程只握旧对象，不再挡路）。
    /// </summary>
    private async Task<bool> ForceReloadSiteAsync(string siteKey)
    {
        try
        {
            var config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
            var site = config.Sites.FirstOrDefault(s =>
                string.Equals(s.Key, siteKey, StringComparison.OrdinalIgnoreCase));
            if (site == null)
            {
                LoadLog($"force 重装载：配置里找不到站点 {siteKey}");
                return false;
            }
            var jarSpec = site.Jar;
            if (string.IsNullOrWhiteSpace(jarSpec)) jarSpec = TvBoxConfigService.CurrentSpider;
            if (string.IsNullOrWhiteSpace(jarSpec))
            {
                LoadLog($"force 重装载：{siteKey} 没有 jar 规格，跳过");
                return false;
            }
            var jar = await TvBoxJarCache.PrepareAsync(jarSpec).ConfigureAwait(false);
            if (TvBoxJarCache.LooksLikeNativeGuard(jar))
            {
                var rawJar = TvBoxJarCache.RawPathOf(jarSpec) ?? jar;
                if (TvBoxJarCache.HasDex(rawJar))
                {
                    // 45s：正常 force 重装载约 2~15s。2026-12-21 22:57 实测 guest 卡死时
                    // load 一直不回（原 120s 超时 + RequestOnPinnedChannelAsync 的兜底重发 =
                    // 要 240s 才报失败）→ 这里压到 45s，尽快失败并升级成重启 guest。
                    await LoadGuardSiteOnArtAsync(site, rawJar, force: true,
                        loadTimeout: TimeSpan.FromSeconds(45)).ConfigureAwait(false);
                    LoadLog($"force 重装载完成 site={siteKey}（已换新锁/新实例）");
                    return true;
                }
            }
            LoadLog($"force 重装载：{siteKey} 不是可 force 的 ART 壳站点，跳过");
            return false;
        }
        catch (Exception ex)
        {
            LoadLog("force 重装载失败: " + ex.Message);
            return false;
        }
    }

    private static void LoadLog(string text)
    {
        try
        {
            var path = Path.Combine(DataDir(), "load-errors.log");
            RollingLog.Append(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
            // 诊断日志不能影响主流程
        }
    }

    public Task<string> CallAsync(string siteKey, string method, params object?[] args)
        => CallWithTimeoutAsync(siteKey, method, null, args);

    /// <summary>
    /// 调用 Tinydroid 桥里的迅雷磁力引擎（复刻 TVBox 的 ThunderBridge）：
    /// init / list / play / stop / progress。返回桥的原始结果字符串（如 "OK:..."）。
    /// </summary>
    public async Task<string> ThunderCallAsync(string method, Action<JsonObject>? fill, TimeSpan timeout)
    {
        var payload = new JsonObject
        {
            ["op"] = "thunder",
            ["method"] = method,
        };
        fill?.Invoke(payload);
        LoadLog($"THUNDER {method} timeout={timeout.TotalSeconds:0}s");
        var response = await RequestAsync(payload, timeout, useArt: true).ConfigureAwait(false);
        if (response.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            if (!response.TryGetProperty("result", out var result))
            {
                return "";
            }
            return result.ValueKind == JsonValueKind.String ? (result.GetString() ?? "") : result.ToString();
        }
        var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
        throw new InvalidOperationException($"迅雷桥 {method} 失败：{error}");
    }

    /// <summary>
    /// 迅雷 SDK 的本地流地址（http://127.0.0.1:&lt;devicePort&gt;/...）在 Tinydroid 里监听的是
    /// 设备侧回环端口，不能直接被 Windows 上的 mpv 访问；按设备端口建立/复用 adb 转发并改写为宿主地址。
    /// </summary>
    public async Task<string> ForwardThunderUrlAsync(string deviceUrl)
    {
        if (!Uri.TryCreate(deviceUrl, UriKind.Absolute, out var uri) ||
            !(uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return deviceUrl;
        }
        if (_tinydroidAdb is null || !_artReady)
        {
            _artReady = false;
            await EnsureArtAsync().ConfigureAwait(false);
        }
        AdbForwarder forwarder;
        lock (_thunderForwarderLock)
        {
            var adb = _tinydroidAdb
                ?? throw new InvalidOperationException("迅雷流端口转发失败：Tinydroid adb 连接不可用");
            if (!_thunderForwarders.TryGetValue(uri.Port, out forwarder!))
            {
                forwarder = new AdbForwarder(adb, uri.Port);
                _thunderForwarders[uri.Port] = forwarder;
                LoadLog($"THUNDER 转发 127.0.0.1:{forwarder.LocalPort} → 设备 {uri.Port}");
            }
        }
        var path = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;
        return $"http://127.0.0.1:{forwarder.LocalPort}{path}";
    }

    /// <summary>
    /// 带自定义超时的 call（聚合搜索用更短的超时：一个卡死的源不能把整轮搜索拖到 28s+）。
    /// timeout 传 null 时行为与原来完全一致（默认 28s / CATCLAW_PROBE_TIMEOUT）。
    /// </summary>
    public async Task<string> CallWithTimeoutAsync(string siteKey, string method, TimeSpan? timeout, params object?[] args)
    {
        var nodeConfig = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
        var nodeSite = TvBoxConfigService.FindSite(nodeConfig, siteKey);
        if (nodeSite is not null && PythonSpiderRuntime.IsPythonSite(nodeSite))
        {
            return await PythonSpiderRuntime.ForSite(nodeSite)
                .CallAsync(method, args, timeout)
                .ConfigureAwait(false);
        }
        if (nodeSite is not null && NodeCatRuntime.IsNodeSite(nodeSite))
        {
            var nodeTimeout = timeout ?? TimeSpan.FromSeconds(28);
            using var nodeCts = new CancellationTokenSource(nodeTimeout);
            return await NodeCatRuntime.InvokeAsync(nodeSite, method, args, nodeCts.Token).ConfigureAwait(false);
        }
        try
        {
            return await CallCoreAsync(siteKey, method, args, timeout);
        }
        catch (BridgeRestartingException)
        {
            // 请求发出后桥被重启（旧 guest 已销毁）。等新桥就绪再重试一次，
            // 让「桥重启」对用户透明 —— 而不是变成一次看得见的超时。
            LoadLog($"RETRY site={siteKey} method={method}：桥在请求期间重启，等新桥就绪后重试");
            if (PickChannel(siteKey) is not null || _artSites.Contains(siteKey))
            {
                _artReady = false;
                await EnsureArtAsync();
            }
            else
            {
                await EnsureStartedAsync();
            }
            return await CallCoreAsync(siteKey, method, args, timeout);
        }
        catch (TimeoutException) when (PickChannel(siteKey) is null)
        {
            // JVM 通道超时后 RequestAsync 已经杀掉对应桥；重试一次，
            // 避免用户看到一次「详情加载失败」后又要手动点重试。
            LoadLog($"RETRY site={siteKey} method={method}：JVM 桥超时，重建后重试一次");
            await EnsureStartedAsync();
            return await CallCoreAsync(siteKey, method, args, timeout);
        }
        catch (InvalidOperationException ex) when (IsSiteNotLoaded(ex))
        {
            // guest 说「这个站点没装载」。桥重启会清空 _loaded，但已经发出去的请求
            // 仍可能落在旧 guest 上拿到这个错误。这里重新装载一次再重试。
            LoadLog($"RELOAD site={siteKey} method={method}：guest 报 site not loaded，重新装载后重试");
            DropLoaded(siteKey);
            var config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
            var site = TvBoxConfigService.FindSite(config, siteKey);
            if (site is null)
            {
                throw;
            }
            await LoadSiteAsync(site).ConfigureAwait(false);
            return await CallCoreAsync(siteKey, method, args, timeout);
        }
    }

    private static bool IsSiteNotLoaded(Exception ex)
        => ex.Message.Contains("site not loaded", StringComparison.OrdinalIgnoreCase);

    private static bool IsSiteNotLoadedMessage(string error)
        => error.Contains("site not loaded", StringComparison.OrdinalIgnoreCase);

    /// <summary>丢掉某个站点在所有通道上的「已装载」标记（通道 key 形如 <c>ch0|爱刷</c>）。</summary>
    private void DropLoaded(string siteKey)
    {
        var suffix = "|" + siteKey;
        foreach (var key in _loaded.Keys)
        {
            if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                _loaded.TryRemove(key, out _);
            }
        }
    }

    private async Task<string> CallCoreAsync(string siteKey, string method, object?[] args, TimeSpan? timeoutOverride = null)
    {
        await EnsureStartedAsync();
        var node = JsonSerializer.SerializeToNode(args);
        var useArt = _artSites.Contains(siteKey);
        var channelLabel = useArt ? $"ch{PickChannel(siteKey)?.Index ?? 0}" : "jvm";
        var jvmChannel = useArt ? null : PickJvmChannel(siteKey);
        LoadLog($"CALL {channelLabel} site={siteKey} method={method} args={node?.ToJsonString()}");
        // 默认 28s。--probe 时要等用户扫码登录网盘，用 CATCLAW_PROBE_TIMEOUT（秒）放宽；
        // 不设就保持 28s，正常播放路径行为不变。
        var callTimeout = timeoutOverride ?? TimeSpan.FromSeconds(28);
        if (timeoutOverride is null
            && Environment.GetEnvironmentVariable("CATCLAW_PROBE_TIMEOUT") is { Length: > 0 } ts
            && int.TryParse(ts, out var secs) && secs > 0)
        {
            callTimeout = TimeSpan.FromSeconds(secs);
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await RequestAsync(new JsonObject
            {
                ["op"] = "call",
                ["site"] = siteKey.ToLowerInvariant(),
                ["method"] = method,
                ["args"] = node,
            }, callTimeout, useArt, siteKey, jvmChannel);
            var preview = response.ToString();
            LoadLog($"CALL-RESP {method} {preview.Length}B {(preview.Length > 1600 ? preview[..1600] : preview)}");

            if (response.TryGetProperty("ok", out var ok) && ok.GetBoolean())
            {
                return response.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String
                    ? result.GetString() ?? ""
                    : result.ToString();
            }
            var error = response.TryGetProperty("error", out var err) ? err.ToString() : "未知错误";
            if (attempt == 0 && !useArt &&
                error.Contains("site not loaded", StringComparison.OrdinalIgnoreCase))
            {
                // 桥进程可能在 load 和 call 之间被重建；同通道重新 load 后重试一次。
                LoadLog($"RELOAD site={siteKey} method={method}：桥返回 site not loaded，装载后重试");
                var cfg = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
                var site = TvBoxConfigService.FindSite(cfg, siteKey);
                if (site is not null)
                {
                    DropLoaded(siteKey);
                    await LoadSiteAsync(site).ConfigureAwait(false);
                    continue;
                }
            }
            throw new InvalidOperationException($"{method} 失败：{error}");
        }
        throw new InvalidOperationException($"{method} 失败：重试后仍无有效应答");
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
        JvmChannel? jvmChannel = null;
        SemaphoreSlim gate;
        if (useArt)
        {
            if (!_artReady || _artOut is null || !ArtHostAlive())
            {
                LogUiResult($"ART 通道未就绪，丢弃 ui-result seq={seq} which={which}");
                return;
            }
            writer = _artOut;
            gate = _writeGate;
        }
        else
        {
            jvmChannel = _lastJvmUiChannel;
            if (jvmChannel is not { Alive: true })
            {
                jvmChannel = PickJvmChannel(null);
            }
            if (!jvmChannel.Alive)
            {
                await EnsureStartedAsync();
                jvmChannel = PickJvmChannel(null);
            }
            writer = jvmChannel.In;
            gate = jvmChannel.WriteGate;
        }

        var line = new JsonObject
        {
            ["id"] = -1,
            ["op"] = "ui-result",
            ["seq"] = seq,
            ["which"] = which,
        }.ToJsonString();
        if (writer is null)
        {
            LogUiResult($"ui-result 通道为空，丢弃 seq={seq} which={which}");
            return;
        }
        await gate.WaitAsync();
        try
        {
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
            LogUiResult($"sent ui-result seq={seq} which={which} art={ReferenceEquals(writer, _artOut)}");
        }
        finally
        {
            gate.Release();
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

    /// <summary>TVBox 的 id 一般是整数，个别壳回字符串；两种都认。</summary>
    private static bool idTryGetInt(JsonElement node, out int id)
    {
        id = 0;
        if (node.ValueKind == JsonValueKind.Number)
        {
            return node.TryGetInt32(out id);
        }
        if (node.ValueKind == JsonValueKind.String)
        {
            return int.TryParse(node.GetString(), out id);
        }
        return false;
    }

    private static void LogUiResult(string text)
    {
        try
        {
            RollingLog.Append(
                Path.Combine(DataDir(), "ui-host.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    private async Task<JsonElement> RequestAsync(JsonObject payload, TimeSpan timeout, bool useArt = false,
        string? siteKey = null, JvmChannel? jvmChannel = null)
    {
        BridgeChannel? channel = null;
        if (useArt)
        {
            if (!_artReady || _artOut is null || !ArtHostAlive())
            {
                _artReady = false;
                await EnsureArtAsync().ConfigureAwait(false);
            }
            channel = PickChannel(siteKey);
        }
        else
        {
            jvmChannel ??= PickJvmChannel(siteKey);
            if (!jvmChannel.Alive)
            {
                await EnsureStartedAsync();
                // 必须继续用调用方已选定的通道：LoadSiteCore 的 _loaded 缓存键
                // 是按这条通道记录的，临时换桥会导致「load 在 A，call 去 B」。
            }
        }

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (channel is not null)
        {
            channel.Pending[id] = tcs;
        }
        else
        {
            jvmChannel!.Pending[id] = tcs;
        }
        payload["id"] = id;

        var line = payload.ToJsonString();
        var writer = channel?.Out ?? jvmChannel!.In;
        var gate = channel?.WriteGate ?? jvmChannel!.WriteGate;
        await gate.WaitAsync();
        try
        {
            await writer!.WriteLineAsync(line);
            await writer.FlushAsync();
        }
        catch
        {
            if (channel is not null) channel.Pending.TryRemove(id, out _);
            else jvmChannel!.Pending.TryRemove(id, out _);
            if (useArt) _artReady = false; else jvmChannel!.Ready = false;
            throw;
        }
        finally
        {
            gate.Release();
        }

        var delay = Task.Delay(timeout);
        var completed = await Task.WhenAny(tcs.Task, delay);
        if (completed != tcs.Task)
        {
            if (channel is not null) channel.Pending.TryRemove(id, out _);
            else jvmChannel!.Pending.TryRemove(id, out _);
            // 超时的同时桥已经没了 → 根因是桥重启，不是站点慢。交给上层重试，
            // 而不是把「桥挂了」报成「站点超时」误导排查方向。
            if (useArt && channel is not null &&
                (!_artReady || !channel.Ready || !ArtHostAlive()))
            {
                throw new BridgeRestartingException(
                    $"通道 ch{channel.Index} 在请求期间断开（桥已退出），请求作废");
            }
            if (useArt) NoteArtCallTimeout(payload, timeout);
            // JVM 桥是单进程串行 load/call：某个站点的 load 卡死后，后面的
            // 所有站点都会继续 35s 超时。超时不能只抛异常，必须把桥进程一起
            // 重置，否则用户只能重启整个应用。
            if (!useArt)
            {
                ResetJvmChannelAfterTimeout(jvmChannel!);
            }
            throw new TimeoutException($"TVBox 桥响应超时（{timeout.TotalSeconds:0}s）");
        }
        return await tcs.Task;
    }

    /// <summary>超时后丢弃卡死的 JVM 桥；下一次 EnsureStartedAsync 会拉起新进程。</summary>
    private void ResetJvmChannelAfterTimeout(JvmChannel channel)
    {
        if (IsPinnedPlaybackChannel(channel))
        {
            LoadLog($"KEEP jvm ch{channel.Index}：播放期间请求超时，不关闭播放桥");
            return;
        }
        ResetJvmChannel(channel, "请求超时");
    }

    /// <summary>
    /// 处理新任务前调用：只终止仍有挂起 load/call 的 JVM 通道，
    /// 让旧站点调用立刻作废，不再排队拖住新的切站/播放。
    /// </summary>
    public void CancelActiveJvmWork(string reason = "新任务")
    {
        foreach (var channel in _jvmChannels)
        {
            if (IsPinnedPlaybackChannel(channel))
            {
                continue;
            }
            var busy = channel.Pending.Count > 0 || channel.LoadGate.CurrentCount == 0;
            if (busy)
            {
                ResetJvmChannel(channel, reason);
            }
        }
    }

    /// <summary>
    /// 播放解析成功后钉住该站点的 JVM 桥。播放期间无论切页、搜索、刷新首页，
    /// CancelActiveJvmWork 都不会关闭这条桥；其他站点也会避开它。
    /// </summary>
    public void PinPlaybackSite(string? siteKey)
    {
        if (string.IsNullOrWhiteSpace(siteKey)) return;
        EnsureJvmChannelsConfigured();
        var channel = PickJvmChannel(siteKey);
        lock (_playbackPinLock)
        {
            _pinnedPlaybackChannel = channel.Index;
            _pinnedPlaybackSite = siteKey;
        }
        LoadLog($"PIN playback site={siteKey} ch={channel.Index}：播放期间不关闭该桥");
    }

    /// <summary>真正停止播放时解钉；播放页隐藏/切 Tab 不要调用。</summary>
    public void UnpinPlaybackSite(string? siteKey = null)
    {
        lock (_playbackPinLock)
        {
            if (siteKey is not null &&
                !string.Equals(siteKey, _pinnedPlaybackSite, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (_pinnedPlaybackChannel >= 0)
            {
                LoadLog($"UNPIN playback site={_pinnedPlaybackSite} ch={_pinnedPlaybackChannel}");
            }
            _pinnedPlaybackChannel = -1;
            _pinnedPlaybackSite = "";
        }
    }

    private bool IsPinnedPlaybackChannel(JvmChannel channel)
    {
        lock (_playbackPinLock)
        {
            return _pinnedPlaybackChannel == channel.Index;
        }
    }

    private void ResetJvmChannel(JvmChannel channel, string reason)
    {
        channel.Generation++;
        try
        {
            channel.Process?.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        channel.Process = null;
        channel.In = null;
        channel.Reader = null;
        channel.Ready = false;
        // 旧 load 可能还占着旧 gate；换一把新 gate，让新任务立即开始。
        // 旧 load 捕获的是旧 gate，其 finally 不会误释放新 gate。
        channel.LoadGate = new SemaphoreSlim(1, 1);
        DropLoadedForJvmChannel(channel);
        LoadLog($"RESET jvm ch{channel.Index}：{reason}，已终止旧 JavaBridge，下一次请求重建");
        var ex = new BridgeRestartingException($"JVM 桥已重置（{reason}）");
        foreach (var key in channel.Pending.Keys)
        {
            if (channel.Pending.TryRemove(key, out var pending))
            {
                pending.TrySetException(ex);
            }
        }
    }

    private void DropLoadedForJvmChannel(JvmChannel channel)
    {
        var prefix = $"jvm{channel.Index}|";
        foreach (var key in _loaded.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                _loaded.TryRemove(key, out _);
            }
        }
    }

    private static string JvmLoadedKey(string siteKey, JvmChannel channel, int? generation = null)
        => $"jvm{channel.Index}|g{generation ?? channel.Generation}|{siteKey}";

    /// <summary>在**指定**通道上发一条请求并等同 id 应答（聚合搜索要先往同一通道灌 jar）。</summary>
    private async Task<JsonElement> RequestOnChannelAsync(BridgeChannel channel, JsonObject payload, TimeSpan timeout)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Pending[id] = tcs;
        payload["id"] = id;
        await channel.WriteGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await channel.Out!.WriteLineAsync(payload.ToJsonString()).ConfigureAwait(false);
            await channel.Out.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            channel.Pending.TryRemove(id, out _);
            throw new InvalidOperationException($"通道 ch{channel.Index} 发送失败：{ex.Message}", ex);
        }
        finally
        {
            channel.WriteGate.Release();
        }
        var delay = Task.Delay(timeout);
        var completed = await Task.WhenAny(tcs.Task, delay).ConfigureAwait(false);
        if (completed != tcs.Task)
        {
            channel.Pending.TryRemove(id, out _);
            if (!channel.Ready || !ArtHostAlive())
            {
                throw new BridgeRestartingException(
                    $"通道 ch{channel.Index} 在请求期间断开（桥已退出），请求作废");
            }
            NoteArtCallTimeout(payload, timeout);
            throw new TimeoutException($"通道 ch{channel.Index} 响应超时（{timeout.TotalSeconds:0}s）");
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// 聚合搜索（宿主侧并行）。
    /// <para>为什么不用 guest 的 `searchall`：那个 op 只走 JRE 桥，而现网订阅的站点几乎全是
    /// ftyguard 加固包（assets/*.guard + ARM64 so），只有 ART guest 能解壳。所以这里由宿主
    /// 自己并发地对每个站点跑「ART load → searchContent」，多桥通道自然形成并行。</para>
    /// </summary>
    /// <summary>
    /// 聚合搜索单站超时 12s（2026-12-19）。原来沿用通用 28s：一个卡死的网盘源 +
    /// 一个卡死的影视源各占一条通道，把 12 站的整轮搜索从 ~15s 拖到 33s。
    /// 实测正常站点 searchContent 都在 4s 内返回（手机端默认也是 20s 上限）。
    /// </summary>
    private static readonly TimeSpan SearchCallTimeout = TimeSpan.FromSeconds(12);

    /// <summary>
    /// 搜索超时的站点进入 5 分钟冷却：实测 12s 超时后 guest 里那条调用还在跑，
    /// 紧接的下一轮搜索会被拖到 40s+；跳过它（上一轮它也没给结果），后续搜索 5s 内返回。
    /// </summary>
    private static readonly TimeSpan SearchSlowCooldown = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTime> _searchSlowUntil = new(StringComparer.OrdinalIgnoreCase);

    public async Task SearchAllAsync(
        IEnumerable<TvBoxSiteConfig> targets,
        string keyword,
        Action<string, bool, string?, string?> onSite,
        int maxSites = 12,
        // 并发保持 3（= 桥通道数）。2026-12-19 实测改 5 后，首波 5 个并发里总有 1~3 个
        // 12s 无应答（比特 / 糯米 / seed / 粤迷 这些平时 1s 内就回的站也超时）——
        // guest 侧并发能力有限，盲目加并发反而更慢。3 是实测最稳的。
        int concurrency = 3,
        CancellationToken cancellationToken = default)
    {
        // 轻量方案没有 ART 桥：站点全部走 JVM，装载/调用路径已由 LoadSiteAsync/CallWithTimeoutAsync 处理。
        // 虚拟机/Tinydroid 方案但运行时还没下载时也不强拉：普通站点照样走 JVM，加固站点会在装载时给出下载指引。
        if (IsArtRuntimeReady())
        {
            await EnsureArtAsync().ConfigureAwait(false);
        }
        var all = targets
            .Where(s => !string.IsNullOrWhiteSpace(s.Key) && !string.IsNullOrWhiteSpace(s.ClassName))
            .ToList();

        // ① 类预检：分层 Guard 包只带自己那几个类。不在 jar 里的站点直接判无结果，
        //    省掉一次 20~40s 的无效装载（现网订阅里约 1/3 属于这种情况）。
        var verified = new List<TvBoxSiteConfig>();
        foreach (var site in all)
        {
            if (await IsClassAvailableAsync(site).ConfigureAwait(false))
            {
                verified.Add(site);
            }
            else
            {
                onSite(site.Key, false, null, $"该源里没有类 {site.ClassName}（订阅与 jar 不匹配）");
            }
        }
        var candidates = verified.Take(Math.Max(1, maxSites)).ToList();
        var nowUtc = DateTime.UtcNow;
        var cooling = candidates
            .Where(s => _searchSlowUntil.TryGetValue(s.Key, out var until) && until > nowUtc)
            .Select(s => s.Key)
            .ToList();
        var picked = candidates
            .Where(s => !cooling.Contains(s.Key, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (cooling.Count > 0)
        {
            LoadLog($"searchall 跳过冷却中的慢站：{string.Join(",", cooling)}");
        }
        LoadLog($"searchall 开始 kw={keyword} 全站={all.Count} 类可用={verified.Count} 本次搜={picked.Count}");

        // ② 边装边搜：装好一个就立刻搜，结果流式出现，不用等 50 个装完。
        var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        var jobs = picked.Select(async site =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                try
                {
                    await LoadSiteAsync(site).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LoadLog($"searchall 装载失败 {site.Key}：{ShortenForLog(ex.Message, 160)}");
                    onSite(site.Key, false, null, ex.Message);
                    return;
                }
                var raw = await CallWithTimeoutAsync(site.Key, "searchContent", SearchCallTimeout, keyword, "1")
                    .ConfigureAwait(false);
                LoadLog($"searchall 命中 {site.Key} ({site.ClassName}) len={raw?.Length ?? 0}");
                onSite(site.Key, true, raw, null);
            }
            catch (OperationCanceledException)
            {
            }
            catch (TimeoutException ex)
            {
                _searchSlowUntil[site.Key] = DateTime.UtcNow + SearchSlowCooldown;
                LoadLog($"searchall 搜索失败 {site.Key}：{ShortenForLog(ex.Message, 160)}" +
                        $"（冷却 {SearchSlowCooldown.TotalMinutes:0} 分钟）");
                onSite(site.Key, false, null, ex.Message);
            }
            catch (Exception ex)
            {
                LoadLog($"searchall 搜索失败 {site.Key}：{ShortenForLog(ex.Message, 160)}");
                onSite(site.Key, false, null, ex.Message);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(jobs).ConfigureAwait(false);
        gate.Dispose();
        LoadLog($"searchall 完成 本次搜={picked.Count}");
    }

    /// <summary>
    /// 搜索预热（2026-12-19）：聚合搜索最贵的一段不是 searchContent，而是 11~12 个加固壳
    /// 站点的 ART 装载 —— guest 里解壳（AssetManager 全局状态）必须全局串行，实测约 1.1s/站
    /// ≈ 14s（冷搜索 33s 里的大头）。在「片库就绪」「打开检索页」后先在后台把这批站点装好，
    /// 用户敲回车时就只剩 searchContent（实测 33s → 5s）。
    /// 只 load、不发任何搜索词；任何失败都静默（真搜索时会走原路径报错）。
    /// </summary>
    public async Task WarmSearchSitesAsync(
        IEnumerable<TvBoxSiteConfig> targets,
        int maxSites = 12,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // 预热只为摊薄加固站点在 ART 里解壳/装载的成本（约 1.1s/站）；
            // 轻量方案走 JVM，装载很快，不做预热以免白占资源；运行时没下载也不需要预热。
            if (!IsArtRuntimeReady())
            {
                return;
            }
            await EnsureArtAsync().ConfigureAwait(false);
            var all = targets
                .Where(s => !string.IsNullOrWhiteSpace(s.Key) && !string.IsNullOrWhiteSpace(s.ClassName))
                .ToList();
            var verified = new List<TvBoxSiteConfig>();
            foreach (var site in all)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                if (await IsClassAvailableAsync(site).ConfigureAwait(false))
                {
                    verified.Add(site);
                }
            }
            var picked = verified.Take(Math.Max(1, maxSites)).ToList();
            if (picked.Count == 0)
            {
                return;
            }
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            LoadLog($"searchwarm 开始 站点={picked.Count}");
            foreach (var site in picked)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                try
                {
                    await LoadSiteAsync(site).ConfigureAwait(false);
                }
                catch
                {
                    // 预热失败不影响用户真正的搜索（SearchAllAsync 会报真实错误）
                }
            }
            LoadLog($"searchwarm 完成 站点={picked.Count} 用时={stopwatch.Elapsed.TotalSeconds:0.0}s");
        }
        catch
        {
            // 预热是纯优化：任何失败都不能冒泡
        }
    }

    /// <summary>这个站点的类是否真的在它的 jar 里（避免拿错 jar 白装一次）。</summary>
    private static async Task<bool> IsClassAvailableAsync(TvBoxSiteConfig site)
    {
        try
        {
            var spec = string.IsNullOrWhiteSpace(site.Jar) ? TvBoxConfigService.CurrentSpider : site.Jar;
            if (string.IsNullOrWhiteSpace(spec))
            {
                return true; // 没有 jar 规格：交给默认 jar，不预判
            }
            var local = await TvBoxJarCache.PrepareAsync(spec).ConfigureAwait(false);
            if (TvBoxJarCache.LooksLikeNativeGuard(local))
            {
                local = TvBoxJarCache.RawPathOf(spec) ?? local;
            }
            return await Task.Run(() =>
            {
                try
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(local);
                    var want = "com/github/catvod/spider/" + site.ClassName + ".class";
                    if (zip.GetEntry(want) is not null)
                    {
                        return true;
                    }
                    // Guard 类可能在 dex 里（classes.dex），扫一遍字符串即可。
                    var dex = zip.GetEntry("classes.dex");
                    if (dex is null)
                    {
                        return false;
                    }
                    using var stream = dex.Open();
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    var text = System.Text.Encoding.ASCII.GetString(ms.ToArray());
                    return text.Contains(site.ClassName, StringComparison.Ordinal);
                }
                catch
                {
                    return true; // 读不了就不预判，让装载阶段给出真实错误
                }
            }).ConfigureAwait(false);
        }
        catch
        {
            return true;
        }
    }

    private static string ShortenForLog(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// 站点 → 通道的分配规则（纯函数，便于自检回归）。
    /// <para>规则三条：① 同一站点永远同一通道（spider 实例只活在当初 load 的那条桥）；
    /// ② 新站点按到达顺序轮转；③ 分配后固定，通道数后来变化也不重算。</para>
    /// </summary>
    /// <param name="siteKey">站点 key</param>
    /// <param name="channelCount">当前通道数</param>
    /// <param name="binding">现有绑定（会被就地更新）</param>
    /// <param name="cursor">轮转游标（会被就地更新）</param>
    /// <returns>通道下标</returns>
    internal static int AssignChannel(
        string? siteKey, int channelCount, Dictionary<string, int> binding, ref int cursor)
    {
        if (channelCount <= 0)
        {
            return 0;
        }
        if (string.IsNullOrEmpty(siteKey) || channelCount == 1)
        {
            return 0;
        }
        if (binding.TryGetValue(siteKey, out var bound) && bound < channelCount)
        {
            return bound;
        }
        var index = cursor++ % channelCount;
        binding[siteKey] = index;
        return index;
    }

    /// <summary>
    /// 按站点 key 稳定哈希选一条可用桥通道。同一站点永远落到同一通道：
    /// 每条桥是独立 ART 虚拟机，spider 实例与 jar 缓存不共享，换通道必须重新 load。
    /// </summary>
    /// <summary>
    /// 从「可用通道池」里按站点 key 稳定分配一条通道（纯函数，便于自检）。
    /// <para>binding 存的是**物理通道号**，不是池下标 —— 池会因某条通道挂掉而变化，
    /// 存池下标会让同一个站点指到另一条桥（spider 实例在原来的桥里，换了就找不到）。</para>
    /// </summary>
    /// <param name="siteKey">站点 key；空则取池里第一条</param>
    /// <param name="poolIndices">可用通道的物理号，例如主桥挂了就是 [1,2]</param>
    /// <param name="binding">站点 → 物理通道号</param>
    /// <param name="cursor">轮转游标（会被就地更新）</param>
    internal static int PickFromPool(
        string? siteKey, IReadOnlyList<int> poolIndices,
        Dictionary<string, int> binding, ref int cursor)
    {
        if (poolIndices.Count == 0)
        {
            return 0;
        }
        if (string.IsNullOrEmpty(siteKey) || poolIndices.Count == 1)
        {
            return poolIndices[0];
        }
        if (binding.TryGetValue(siteKey, out var bound) && poolIndices.Contains(bound))
        {
            return bound;
        }
        var pick = poolIndices[cursor++ % poolIndices.Count];
        binding[siteKey] = pick;
        return pick;
    }

    /// <summary>
    /// 从「可用通道池」里按站点 key 稳定分配一条通道。
    /// <para>binding 存的是**物理通道号**（BridgeChannel.Index），不是池下标 ——
    /// 池会因某条通道挂掉而变化，存池下标会导致同一个站点指到别的桥。</para>
    /// <para>如果站点原来绑的通道已经不可用，会重新绑到池里的一条（该站点需要重新 load，
    /// 因为 spider 实例只存在于原桥）。</para>
    /// </summary>
    private BridgeChannel? PickChannel(string? siteKey)
    {
        List<BridgeChannel> all;
        List<BridgeChannel> usable;
        lock (_channelBindingLock)
        {
            all = _channels.ToList();
            usable = _channels.Where(c => c.Usable).ToList();
        }
        if (all.Count == 0)
        {
            return null;
        }
        // 全都不通时退回全部通道（至少还能试，比直接失败好）
        var pool = usable.Count > 0 ? usable : all;
        if (pool.Count == 1)
        {
            return pool[0];
        }

        var poolIndices = pool.Select(c => c.Index).ToList();
        lock (_channelBindingLock)
        {
            var had = _channelBinding.TryGetValue(siteKey ?? "", out var boundIndex);
            var pick = PickFromPool(siteKey, poolIndices, _channelBinding, ref _channelBindCursor);
            var pickChannel = pool.FirstOrDefault(c => c.Index == pick) ?? pool[0];
            if (had && boundIndex != pick)
            {
                LoadLog($"通道重绑 site={siteKey}：原 ch{boundIndex} 已不可用 → ch{pickChannel.Index}");
            }
            else if (!had)
            {
                LoadLog($"通道绑定 site={siteKey} 共{all.Count}条(可用{usable.Count}) → ch{pickChannel.Index}");
            }
            return pickChannel;
        }
    }

    private void StartJvmChannel(JvmChannel channel)
    {
        channel.Generation++;
        // 进程一旦重启，旧进程里的 spider 实例全部消失；缓存必须同步失效，
        // 否则下一次 call 会误判为「已装载」而报 site not loaded。
        DropLoadedForJvmChannel(channel);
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
        // 发布目录被手工 dotnet publish/旧安装包覆盖时，常见只留下 bridge.jar 和 deps，
        // 缺 dex2jar。缺它时站点首次切换会卡到 35 秒桥超时，这里直接给出可修复的提示。
        if (!Directory.Exists(Path.Combine(bridgeRoot, "vendor", "dex2jar")))
        {
            throw new FileNotFoundException(
                "JavaBridge 发布不完整：缺少 vendor\\dex2jar。请重新运行 build-win-release.ps1 或重新安装完整版本。");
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
        // dex2jar 产出的 .class 是 v50 且多数方法没有 StackMapTable；JDK 21 的分裂验证器
        // 仍会在分支目标处要 stackmap frame（实测 sun.json 的 merge.c.c.e → VerifyError:
        // Expecting a stackmap frame at branch target 11）。蜘蛛 jar 本就是不可信第三方代码，
        // 字节码验证不是这里的安全边界，关掉验证让转换产物能跑（TVBox-on-JVM 通行做法）。
        psi.ArgumentList.Add("-noverify");
        psi.ArgumentList.Add("-Dcatclaw.setfields=com.github.catvod.spider.merge.A.N1#q=1");
        // 诊断：用 agent 打印 spider 发出的 OkHttp 请求 URL（网盘转存/直链接口）。
        // FishGuard 的 jar 是加密 dex，运行时才解壳，只有 agent 能拦到最终字节码。
        if (Environment.GetEnvironmentVariable("CATCLAW_AGENT") == "1")
        {
            var agentJar = Path.Combine(bridgeRoot, "agent", "catclaw-agent.jar");
            if (File.Exists(agentJar))
            {
                psi.ArgumentList.Add("-javaagent:" + agentJar + "=okhttp3/Request$Builder#url#0,okhttp3/Response#<init>#3,okhttp3/ResponseBody#string#exit");
            }
        }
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
            // jnihost 的诊断日志（"未实现 JNI 槽位 #N" 就写在这里）。
            // 解壳失败时靠它定位缺哪个 JNI 函数 —— 不打开的话只能看到笼统的异常。
            psi.ArgumentList.Add("-Darmlayer.log=" + Path.Combine(Path.GetTempPath(), "jnihost.log"));
            // qemu 起不来的原因只在它自己的输出里（找不到 rom / 参数错 / DLL 缺失），
            // 默认被 DISCARD 掉就完全看不到。
            psi.ArgumentList.Add("-Darmlayer.qemuErr=" + Path.Combine(Path.GetTempPath(), "arm_qemu.err"));
            // 诊断：spider（解壳后的 FishGuard 代码）会把 HTTP 出口指向 127.0.0.1:5266
            // （GoProxy 端口）。JVM 环境没有那个服务，先起 sniffer 看它请求什么。
            if (Environment.GetEnvironmentVariable("CATCLAW_SNIFF_PROXY") == "1")
            {
                psi.ArgumentList.Add("-Dcatclaw.sniffProxy=1");
            }
            // TLS 握手日志：打印每个 HTTPS 连接的目标域名（SNI）。
            // 排查「元数据拿到了但播放地址空」时，需要确认蜘蛛到底请求了哪些域。
            if (Environment.GetEnvironmentVariable("CATCLAW_TLS_DEBUG") == "1")
            {
                psi.ArgumentList.Add("-Djavax.net.debug=ssl:handshake");
            }
        }
        else
        {
            psi.ArgumentList.Add("-Darmlayer.qemu=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/qemu-aarch64-static");
            psi.ArgumentList.Add("-Darmlayer.sysroot=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/sysroot");
            psi.ArgumentList.Add("-Darmlayer.host=/mnt/d/Code/CatClawVideo/JavaBridge/armlayer/runtime/jnihost_arm64");
        }
        psi.ArgumentList.Add($"-Ddata.dir={DataDir()}");
        // 诊断：网盘调用没有读超时，卡住时把线程堆栈打出来（秒）。
        if (Environment.GetEnvironmentVariable("CATCLAW_CALLWATCH") is { Length: > 0 } cw)
        {
            psi.ArgumentList.Add("-Dcatclaw.callWatch=" + cw);
        }
        // 诊断：在 SystemClock.sleep 桩里打印调用点堆栈（每个点一次），
        // 直接看出网盘转存轮询卡在哪个混淆方法上。
        if (Environment.GetEnvironmentVariable("CATCLAW_LOGSLEEP") == "1")
        {
            psi.ArgumentList.Add("-Dcatclaw.logSleep=1");
        }
        // 实验：把 sleep 节拍压到 1ms，用来判断状态机是"节流"还是"等一个不变的状态"。
        if (Environment.GetEnvironmentVariable("CATCLAW_FASTSLEEP") == "1")
        {
            psi.ArgumentList.Add("-Dcatclaw.fastSleep=1");
        }
        // 诊断：追踪 moyu VM 分派器的指定 id（打印参数 + 返回值）。
        // CATCLAW_VMTRACE 的格式：<id>[,<id>...]；例：76782 是 A0.R() 开头那个判定。
        if (Environment.GetEnvironmentVariable("CATCLAW_VMTRACE") is { Length: > 0 } vt)
        {
            var traceFile = Path.Combine(DataDir(), "vm_trace.log");
            psi.ArgumentList.Add("-Dcatclaw.vmtrace=1");
            psi.ArgumentList.Add("-Dcatclaw.vmtrace.only=" + vt);
            psi.ArgumentList.Add("-Dcatclaw.vmtrace.file=" + traceFile);
        }
        psi.ArgumentList.Add("-cp");
        psi.ArgumentList.Add(cp);
        psi.ArgumentList.Add("bridge.Server");
        psi.Environment["bridge.keepStdio"] = "1";

        channel.Process = Process.Start(psi) ?? throw new InvalidOperationException("JavaBridge 进程启动失败");
        channel.In = channel.Process.StandardInput;
        channel.Ready = true;
        channel.Reader = Task.Run(() => ReadLoopAsync(channel.Process, channel));
        _ = Task.Run(() => DrainErrorAsync(channel.Process));
    }

    private async Task ReadLoopAsync(Process process, JvmChannel channel)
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
                DispatchLine(line, jvmChannel: channel);
            }
        }
        catch
        {
        }
        finally
        {
            channel.Ready = false;
            DropLoadedForJvmChannel(channel);
            // JVM 桥同样处理：连接断了就把挂起的请求立即失败，别让它们干等超时。
            var ex = new BridgeRestartingException("JVM 桥已断开，请求作废");
            foreach (var key in channel.Pending.Keys)
            {
                if (channel.Pending.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(ex);
                }
            }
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
            // 壳的本地流中转（Art.java GUEST_STREAM_PORT：guest 内 66xx，play URL 形如
            // http://127.0.0.1:6677/proxy/play/<盘>/<文件>）宿主直接连不到；必须也走 proxy 隧道。
            // 多壳共存时端口从 6677/6678 起往上扫，不能只认 6678..6686（6677 会被漏掉）。
            line = System.Text.RegularExpressions.Regex.Replace(
                line,
                @"(?:127\.0\.0\.1|localhost):66\d{2}",
                "127.0.0.1:" + _artProxyPort);
            // 夸父/玩偶这类壳会把流地址写成带 owner 前缀的路径：
            //   http://127.0.0.1:6678/_catvod_owner/<owner>/proxy/play/<盘>/<文件>
            // 经端口改写后变成 Art.java proxy 隧道端口，但 Art.serveOne 只透传
            // 以 /proxy/play/ 开头的路径；带 _catvod_owner 前缀会落入探活分支，
            // 返回 200 text/plain "ok"（2 字节），mpv 拿到空流后 20 秒自动换线、
            // 画面停在 00:00。实测壳的流服务（guest 66xx）接受去掉 owner 前缀的
            // /proxy/play/... 并返回正常 206/Content-Range，故在宿主改写时剥掉。
            // ART 原始行里 URL 的斜杠可能是未转义 / 或 org.json 转义的 \/。
            line = System.Text.RegularExpressions.Regex.Replace(
                line,
                @"/_catvod_owner/[^/\\?""\s]+/proxy/play/",
                "/proxy/play/",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            line = System.Text.RegularExpressions.Regex.Replace(
                line,
                @"\\/_catvod_owner\\/[^/\\?""\s]+\\/proxy\\/play\\/",
                "/proxy/play/",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        if (_artGoProxyPort > 0)
        {
            line = line.Replace("127.0.0.1:5266", "127.0.0.1:" + _artGoProxyPort, StringComparison.Ordinal)
                       .Replace("localhost:5266", "127.0.0.1:" + _artGoProxyPort, StringComparison.Ordinal);
        }
        return line;
    }

    /// <summary>ART 通道（TCP）读取循环，与进程版共用同一套消息分发。</summary>
    private async Task ReadLoopAsync(StreamReader reader, BridgeChannel channel)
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
                DispatchLine(RewriteArtEndpoints(line), fromArt: true, channel);
            }
        }
        catch
        {
        }
        finally
        {
            channel.Ready = false;
            if (channel.Index == 0)
            {
                _artReady = false;
            }
            // 这条通道已经断了：挂在上面的请求永远不会收到应答，
            // 必须立即失败掉 —— 否则它们要干等到各自的超时（实测桥退出时
            // 一次 CALL 白等 28 秒，最终报「TVBox 桥响应超时」）。
            var ex = new BridgeRestartingException($"通道 ch{channel.Index} 已断开，请求作废");
            foreach (var key in channel.Pending.Keys)
            {
                if (channel.Pending.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(ex);
                }
            }
            LoadLog($"通道 ch{channel.Index} 读循环结束（连接断开），已作废该通道挂起的请求");
        }
    }

    private void DispatchLine(string line, bool fromArt = false, BridgeChannel? channel = null,
        JvmChannel? jvmChannel = null)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{"))
        {
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idNode) || !idTryGetInt(idNode, out var id))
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
                        if (jvmChannel is not null)
                        {
                            _lastJvmUiChannel = jvmChannel;
                        }
                        UiEventReceived?.Invoke(this, new UiEventPayload(root.Clone(), fromArt));
                    }
                    catch
                    {
                        // 宿主渲染异常不能拖垮桥的读取循环
                    }
                }
                return;
            }
            // 流式请求（searchall）：同一个 id 多条应答，逐条投给订阅者。
            if (_streamSubs.TryGetValue(id, out var sink))
            {
                try { sink(root.Clone()); } catch { }
                if (root.TryGetProperty("done", out var doneNode) &&
                    doneNode.ValueKind == JsonValueKind.True)
                {
                    _streamSubs.TryRemove(id, out _);
                }
                return;
            }

            // 多桥：主桥的应答可能在主桥通道，副桥的应答必须在对应副桥通道里找。
            if (jvmChannel is not null && jvmChannel.Pending.TryRemove(id, out var jvmTcs))
            {
                jvmTcs.TrySetResult(root.Clone());
                return;
            }
            var owner = channel ?? (_channels.Count > 0 ? _channels[0] : null);
            if (owner is not null && owner.Pending.TryRemove(id, out var tcs))
            {
                tcs.TrySetResult(root.Clone());
            }
            else if (_pending.TryRemove(id, out var legacy))
            {
                legacy.TrySetResult(root.Clone());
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
            RollingLog.EnforceLimit(log);
            await using var writer = new StreamWriter(log, append: true, Encoding.UTF8)
            {
                AutoFlush = true,
            };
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
        StopChannelHealthMonitor();
        try { PythonSpiderRuntime.DisposeAll(); } catch { }
        foreach (var jvm in _jvmChannels)
        {
            try { jvm.Process?.Kill(entireProcessTree: true); } catch { }
            try { jvm.Process?.Dispose(); } catch { }
        }
        _jvmChannels.Clear();
        try
        {
            foreach (var ch in _channels)
            {
                try { ch.Out?.Dispose(); } catch { }
                try { ch.Client?.Dispose(); } catch { }
            }
            _channels.Clear();
            _artOut?.Dispose();
            _artClient?.Dispose();
            DisposeTinydroidResourcesLocked();
            KillArtHostProcess();
        }
        catch
        {
        }
        _artReady = false;
        _artOut = null;
        _artClient = null;
        _artHost = null;
        _artHostExternal = false;
    }
}
