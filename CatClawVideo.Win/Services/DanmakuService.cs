using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>弹幕下载 + ASS 生成结果。</summary>
public sealed class DanmakuBuildResult
{
    public string FilePath { get; init; } = "";

    /// <summary>本分片内的弹幕条数（挂到字幕轨上的实际数量）。</summary>
    public int Count { get; init; }

    /// <summary>全片弹幕条数（跨分片用；未分片时与 Count 相同）。</summary>
    public int TotalCount { get; init; }

    /// <summary>当前是第几段（0 起）。</summary>
    public int Chunk { get; init; }

    /// <summary>被本机屏蔽词过滤掉的条数（0 = 没配屏蔽词或没命中）。</summary>
    public int Blocked { get; init; }

    public string Message { get; init; } = "";
    public bool Ok => FilePath.Length > 0 && Count > 0;
}

/// <summary>
/// 弹幕：拉取（内置弹弹play 镜像 / 自定义接口 / 订阅 &lt;c&gt;danmaku&lt;/c&gt; 模板 / playerContent 钩子）
/// → 生成 ASS → 交给 mpv 用 <c>sub-add</c> 当第二条字幕轨挂上去。
/// <para><b>为什么走 ASS 而不是 XAML 覆盖层</b>：mpv 是置顶子 HWND，XAML 覆盖层会被压在下面，
/// 只有 mpv 自己的字幕渲染能出现在画面上。</para>
/// <para>取数逻辑按 Android <c>DanmakuApi</c>/<c>DanmakuSource</c> 的约定移植：
/// 接口可以含 <c>{name}</c>/<c>{episode}</c> 占位符（GET），也可以直接 POST 表单；
/// 响应可以是弹幕内容本身，也可以是「再取一次」的地址。</para>
/// </summary>
public static class DanmakuService
{
    /// <summary>TVBox 内置的弹弹play 镜像（与 Android 端同一个）。</summary>
    private const string BuiltinApi = "https://logvardanmu.konfan.cn/87654321";

    private const int MaxCues = 20000;

    private static readonly HttpClient Http = CreateClient();

    /// <summary>最近一次挂上去的弹幕 ASS（关闭弹幕时要按路径判断是否只剩它）。</summary>
    public static string? LastTrackPath { get; private set; }

    /// <summary>弹幕轨被摘掉后清空记录（下次开弹幕重新挂）。</summary>
    public static void ClearLastTrack() => LastTrackPath = null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Mobile Safari/537.36");
        return client;
    }

    private static string CacheDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "danmaku");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>分片窗口长度（秒）。长片上整片弹幕可达数万条，一次生成整份 ASS 会让
    /// 文件很大、mpv 每次 seek 都要重解析整条字幕轨。改成按窗口分片，跨段时重挂。</summary>
    public const double ChunkSeconds = 600;

    /// <summary>Cue 缓存：下载到的原始弹幕按影片+集缓存在内存，切分片不必重新拉。</summary>
    private static readonly Dictionary<string, List<DanmakuCue>> CueCache = new(StringComparer.Ordinal);
    private static readonly object CueCacheGate = new();

    /// <summary>
    /// 拉弹幕并生成 ASS（按 <paramref name="positionSeconds"/> 所在分片）。
    /// 缓存按「站点 + 影片 + 集 + 分片号」，同一段不重复生成。
    /// </summary>
    public static async Task<DanmakuBuildResult> BuildAssForAsync(
        Film film,
        string episodeName,
        double durationSeconds,
        string? danmakuHookUrl,
        double positionSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        PrefsData prefs = AppPrefs.Current;
        var name = film.Title;
        var episode = string.IsNullOrWhiteSpace(episodeName) ? "正片" : episodeName;
        var key = Key(film, episode);
        // 分片号：0,1,2…
        var chunk = Math.Max(0, (int)Math.Floor(positionSeconds / ChunkSeconds));
        // 屏蔽词指纹进文件名：改了屏蔽词不复用旧 ASS 缓存（原始 cue 缓存不受影响）
        var blockTag = BlockTag(prefs.DanmakuBlockWords);
        var assPath = Path.Combine(CacheDir(), $"{key}-b{blockTag}-c{chunk}.ass");
        if (File.Exists(assPath))
        {
            var cached = ReadCachedAss(assPath);
            if (cached.Count > 0)
            {
                LastTrackPath = assPath;
                return new DanmakuBuildResult
                {
                    FilePath = assPath,
                    Count = cached.Count,
                    Chunk = chunk,
                    Message = $"弹幕已就绪（缓存 {cached.Count} 条 · 第 {chunk + 1} 段）",
                };
            }
        }

        // 原始 cue 只在第一次拉取时下载，后续分片直接用内存缓存
        List<DanmakuCue>? cues;
        var errors = new List<string>();
        lock (CueCacheGate)
        {
            CueCache.TryGetValue(key, out cues);
        }
        if (cues is null || cues.Count == 0)
        {
            cues = new List<DanmakuCue>();

            // ① playerContent 的 danmaku 钩子：Guard 系源用它触发网盘配置，也可能直出弹幕文件。
            if (!string.IsNullOrWhiteSpace(danmakuHookUrl))
            {
                cues = await TryFetchAsync(danmakuHookUrl!, errors, cancellationToken).ConfigureAwait(false);
            }

            // ② 自定义 / 订阅 / 内置接口
            if (cues.Count == 0)
            {
                var template = !string.IsNullOrWhiteSpace(prefs.DanmakuApi) ? prefs.DanmakuApi : "";
                var subscription = TvBoxConfigService.CurrentDanmakuTemplate;
                var api = !string.IsNullOrWhiteSpace(template)
                    ? template
                    : !string.IsNullOrWhiteSpace(subscription) && !IsLocalAddress(subscription)
                        ? subscription
                        : BuiltinApi;
                cues = await SearchApiAsync(api, name, episode, errors, cancellationToken).ConfigureAwait(false);
                if (cues.Count == 0 && !SameApi(api, BuiltinApi))
                {
                    cues = await SearchApiAsync(BuiltinApi, name, episode, errors, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            if (cues.Count == 0)
            {
                return new DanmakuBuildResult
                {
                    Message = errors.Count > 0
                        ? "没有取到弹幕：" + string.Join("；", errors.Take(2))
                        : $"没有找到《{name}》{episode} 的弹幕",
                };
            }

            lock (CueCacheGate)
            {
                // 只留最近 4 部的 cue，避免长时间使用后内存无限涨
                if (CueCache.Count > 4)
                {
                    CueCache.Clear();
                }
                CueCache[key] = cues;
            }
        }

        // 本机屏蔽词：只过滤发给 mpv 的副本，CueCache 仍保留原始弹幕（改了屏蔽词不用重拉接口）
        var blockRules = ParseBlockRules(prefs.DanmakuBlockWords);
        var totalRaw = cues.Count;
        var blocked = 0;
        if (blockRules.Count > 0)
        {
            var kept = new List<DanmakuCue>(cues.Count);
            foreach (var cue in cues)
            {
                if (IsBlocked(cue.Text, blockRules))
                {
                    blocked++;
                }
                else
                {
                    kept.Add(cue);
                }
            }
            cues = kept;
        }
        if (cues.Count == 0)
        {
            return new DanmakuBuildResult
            {
                Blocked = blocked,
                Message = $"弹幕全部被屏蔽词过滤（共 {blocked} 条）",
            };
        }

        var from = chunk * ChunkSeconds;
        var ass = BuildAss(cues, durationSeconds, prefs, from, ChunkSeconds);
        await File.WriteAllTextAsync(assPath, ass, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);
        LastTrackPath = assPath;
        var inChunk = ass.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));
        var blockedText = blocked > 0 ? $" · 已屏蔽 {blocked} 条" : "";
        return new DanmakuBuildResult
        {
            FilePath = assPath,
            Count = inChunk,
            TotalCount = totalRaw,
            Blocked = blocked,
            Chunk = chunk,
            Message = $"弹幕已生成（本段 {inChunk} 条 · 全片 {totalRaw} 条{blockedText} · 第 {chunk + 1} 段）",
        };
    }

    // ── 本机屏蔽词（对齐 Android DanmakuFilter）────────────────────
    // 每行一条：`/正则/` 按正则匹配（忽略大小写），其余按不区分大小写的包含匹配。
    // 非法正则整条忽略，避免一条写错的规则让整份屏蔽词失效。

    internal sealed record DanmakuBlockRule(bool IsRegex, string Pattern, Regex? Regex);

    internal static List<DanmakuBlockRule> ParseBlockRules(string? text)
    {
        var rules = new List<DanmakuBlockRule>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return rules;
        }
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            if (line.Length > 2 && line.StartsWith('/') && line.EndsWith('/'))
            {
                try
                {
                    var regex = new Regex(
                        line[1..^1],
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(120));
                    rules.Add(new DanmakuBlockRule(true, line[1..^1], regex));
                }
                catch
                {
                    // 非法正则：整条忽略
                }
            }
            else
            {
                rules.Add(new DanmakuBlockRule(false, line, null));
            }
        }
        return rules;
    }

    internal static bool IsBlocked(string text, List<DanmakuBlockRule> rules)
    {
        foreach (var rule in rules)
        {
            try
            {
                var hit = rule.IsRegex
                    ? rule.Regex!.IsMatch(text)
                    : text.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase);
                if (hit)
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // 病态正则超时按「没命中」处理，不能卡住整份弹幕生成
            }
        }
        return false;
    }

    internal static string BlockTag(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "0";
        }
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text.Trim())))[..8].ToLowerInvariant();
    }

    private static (int Count, string Path) ReadCachedAss(string path)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            var count = lines.Count(x => x.StartsWith("Dialogue:", StringComparison.Ordinal));
            return (count, path);
        }
        catch
        {
            return (0, path);
        }
    }

    private static string Key(Film film, string episode)
    {
        var raw = $"{film.RealSiteKey}|{film.RealItemId}|{film.Title}|{episode}";
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
        return "dm-" + hash;
    }

    private static bool IsLocalAddress(string url)
    {
        var lower = url.ToLowerInvariant();
        return lower.Contains("127.0.0.1") || lower.Contains("localhost") || lower.Contains("[::1]");
    }

    private static bool SameApi(string a, string b)
        => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    // ── 取数 ─────────────────────────────────────────────────────

    private static async Task<List<DanmakuCue>> SearchApiAsync(
        string api, string name, string episode, List<string> errors, CancellationToken ct)
    {
        try
        {
            string text;
            if (api.Contains("{name}", StringComparison.OrdinalIgnoreCase) ||
                api.Contains("{episode}", StringComparison.OrdinalIgnoreCase))
            {
                var url = api
                    .Replace("{name}", Uri.EscapeDataString(name), StringComparison.OrdinalIgnoreCase)
                    .Replace("{episode}", Uri.EscapeDataString(episode), StringComparison.OrdinalIgnoreCase)
                    .Replace("{title}", Uri.EscapeDataString(name), StringComparison.OrdinalIgnoreCase);
                text = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            }
            else if (api.TrimEnd('/').EndsWith("/danmaku", StringComparison.OrdinalIgnoreCase))
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["name"] = name,
                    ["episode"] = episode,
                });
                using var response = await Http.PostAsync(api, content, ct).ConfigureAwait(false);
                text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            else
            {
                // 弹弹play 风格：先搜剧集拿 episodeId，再取评论
                return await DandanplayAsync(api, name, episode, errors, ct).ConfigureAwait(false);
            }
            return await FollowAsync(text, errors, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
            return new List<DanmakuCue>();
        }
    }

    /// <summary>两段式：/api/v2/search/episodes → /api/v2/comment/{id}?format=json。</summary>
    private static async Task<List<DanmakuCue>> DandanplayAsync(
        string api, string name, string episode, List<string> errors, CancellationToken ct)
    {
        var root = api.Trim().TrimEnd('/');
        if (root.EndsWith("/87654321", StringComparison.Ordinal))
        {
            root = root[..^"/87654321".Length];
        }
        var number = ExtractEpisodeNumber(episode);
        var queries = new List<string>();
        if (number > 0)
        {
            queries.Add(number.ToString(CultureInfo.InvariantCulture));
        }
        queries.Add("");

        foreach (var query in queries)
        {
            var url = $"{root}/api/v2/search/episodes?anime={Uri.EscapeDataString(name)}" +
                      (query.Length > 0 ? $"&episode={Uri.EscapeDataString(query)}" : "");
            string body;
            try
            {
                body = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                continue;
            }
            var episodeId = FindEpisodeId(body, episode);
            if (episodeId.Length > 0)
            {
                var comment = await Http.GetStringAsync(
                    $"{root}/api/v2/comment/{episodeId}?format=json", ct).ConfigureAwait(false);
                var parsed = ParseAny(comment);
                if (parsed.Count > 0)
                {
                    return parsed;
                }
            }
        }
        // 兜底：按番剧名搜
        try
        {
            var animeBody = await Http.GetStringAsync(
                $"{root}/api/v2/search/anime?keyword={Uri.EscapeDataString(name)}", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(animeBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var animeId = FirstString(doc.RootElement, "animes", "anime", "data");
                if (animeId.Length > 0)
                {
                    var bangumi = await Http.GetStringAsync($"{root}/api/v2/bangumi/{animeId}", ct)
                        .ConfigureAwait(false);
                    var id = FindEpisodeId(bangumi, episode, allowFirst: true);
                    if (id.Length > 0)
                    {
                        var comment = await Http.GetStringAsync(
                            $"{root}/api/v2/comment/{id}?format=json", ct).ConfigureAwait(false);
                        return ParseAny(comment);
                    }
                }
            }
        }
        catch
        {
            // 兜底失败不影响主结论（没弹幕）
        }
        return new List<DanmakuCue>();
    }

    private static string FirstString(JsonElement root, params string[] arrayNames)
    {
        foreach (var arrayName in arrayNames)
        {
            if (!root.TryGetProperty(arrayName, out var array) ||
                array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            {
                continue;
            }
            var first = array[0];
            if (first.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            foreach (var key in new[] { "animeId", "id" })
            {
                if (first.TryGetProperty(key, out var value))
                {
                    var text = value.ValueKind switch
                    {
                        JsonValueKind.Number => value.ToString(),
                        JsonValueKind.String => value.GetString() ?? "",
                        _ => "",
                    };
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }
            }
        }
        return "";
    }

    /// <summary>在搜索/番剧响应里找与当前集匹配的 episodeId。</summary>
    private static string FindEpisodeId(string body, string episode, bool allowFirst = false)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "";
            }
            var target = ExtractEpisodeNumber(episode);
            string firstId = "";
            foreach (var array in EnumerateEpisodeArrays(root))
            {
                foreach (var item in array.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var id = ReadId(item);
                    if (id.Length == 0)
                    {
                        continue;
                    }
                    if (firstId.Length == 0)
                    {
                        firstId = id;
                    }
                    var title = ReadString(item, "episodeTitle", "title", "name");
                    if (episode.Length > 0 && title.Contains(episode, StringComparison.Ordinal))
                    {
                        return id;
                    }
                    var number = ParseNumber(ReadString(item, "episodeNumber", "number", "sort"));
                    if (target > 0 && number == target)
                    {
                        return id;
                    }
                    if (target > 0 && ExtractNumber(title) == target)
                    {
                        return id;
                    }
                }
            }
            return allowFirst ? firstId : "";
        }
        catch
        {
            return "";
        }
    }

    private static IEnumerable<JsonElement> EnumerateEpisodeArrays(JsonElement root)
    {
        if (root.TryGetProperty("episodes", out var direct) && direct.ValueKind == JsonValueKind.Array)
        {
            yield return direct;
        }
        if (root.TryGetProperty("bangumi", out var bangumi) && bangumi.ValueKind == JsonValueKind.Object &&
            bangumi.TryGetProperty("episodes", out var bangumiEpisodes) &&
            bangumiEpisodes.ValueKind == JsonValueKind.Array)
        {
            yield return bangumiEpisodes;
        }
        foreach (var key in new[] { "animes", "anime", "data" })
        {
            if (!root.TryGetProperty(key, out var array) || array.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var anime in array.EnumerateArray())
            {
                if (anime.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                if (anime.TryGetProperty("episodes", out var eps) && eps.ValueKind == JsonValueKind.Array)
                {
                    yield return eps;
                }
                if (anime.TryGetProperty("bangumi", out var b) && b.ValueKind == JsonValueKind.Object &&
                    b.TryGetProperty("episodes", out var bEps) && bEps.ValueKind == JsonValueKind.Array)
                {
                    yield return bEps;
                }
            }
        }
    }

    private static string ReadId(JsonElement item)
    {
        foreach (var key in new[] { "episodeId", "id" })
        {
            if (!item.TryGetProperty(key, out var value))
            {
                continue;
            }
            var text = value.ValueKind switch
            {
                JsonValueKind.Number => value.ToString(),
                JsonValueKind.String => value.GetString() ?? "",
                _ => "",
            };
            if (text.Length > 0)
            {
                return text;
            }
        }
        return "";
    }

    private static string ReadString(JsonElement item, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (item.TryGetProperty(key, out var value))
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString() ?? "";
                }
                if (value.ValueKind == JsonValueKind.Number)
                {
                    return value.ToString();
                }
            }
        }
        return "";
    }

    /// <summary>响应可能是弹幕内容本身，也可能只是一个「再取一次」的地址。</summary>
    private static async Task<List<DanmakuCue>> FollowAsync(
        string text, List<string> errors, CancellationToken ct)
    {
        var body = text.Trim();
        if (IsDanmakuContent(body))
        {
            return ParseAny(body);
        }
        var inner = ExtractUrl(body);
        if (inner is null)
        {
            errors.Add("接口没有返回弹幕内容");
            return new List<DanmakuCue>();
        }
        try
        {
            var content = await Http.GetStringAsync(inner, ct).ConfigureAwait(false);
            return ParseAny(content);
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
            return new List<DanmakuCue>();
        }
    }

    private static async Task<List<DanmakuCue>> TryFetchAsync(
        string url, List<string> errors, CancellationToken ct)
    {
        try
        {
            var text = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
            return await FollowAsync(text, errors, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            errors.Add("弹幕钩子：" + ex.Message);
            return new List<DanmakuCue>();
        }
    }

    private static bool IsDanmakuContent(string body)
        => body.StartsWith('<') ||
           (body.StartsWith('{') &&
            (body.Contains("\"comments\"", StringComparison.Ordinal) ||
             body.Contains("\"data\"", StringComparison.Ordinal)));

    private static string? ExtractUrl(string body)
    {
        var match = Regex.Match(body, "https?://[^\\s\"'<>\\\\]+");
        return match.Success ? match.Value : null;
    }

    // ── 解析 ─────────────────────────────────────────────────────

    /// <summary>一条弹幕（对位 Android <c>DanmakuSource.Cue</c>）。</summary>
    internal readonly record struct DanmakuCue(double Time, int Mode, int FontSize, int Color, string Text);

    /// <summary>
    /// 自检用：把 <c>"时间,模式,字号,颜色\t文本"</c> 每行一条转成 cue。
    /// 生产路径不经过它，纯粹为了在不联网的情况下验证 ASS 生成。
    /// </summary>
    internal static List<DanmakuCue> MakeCuesForTest(string spec)
    {
        var list = new List<DanmakuCue>();
        foreach (var line in spec.Split('\n'))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }
            var cue = ToCue(line[..tab], line[(tab + 1)..]);
            if (cue is not null)
            {
                list.Add(cue.Value);
            }
        }
        return list;
    }

    internal static List<DanmakuCue> ParseAny(string text)
    {
        var body = text.Trim();
        if (body.Length == 0)
        {
            return new List<DanmakuCue>();
        }
        return body.StartsWith('<') ? ParseXml(body) : ParseDandanplayJson(body);
    }

    internal static List<DanmakuCue> ParseXml(string xml)
    {
        var cues = new List<DanmakuCue>();
        foreach (Match m in Regex.Matches(
                     xml, "<d\\s+[^>]*p\\s*=\\s*(['\"])(?<p>.*?)\\1[^>]*>(?<t>.*?)</d>",
                     RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var cue = ToCue(m.Groups["p"].Value, WebUtility.HtmlDecode(m.Groups["t"].Value));
            if (cue is not null)
            {
                cues.Add(cue.Value);
            }
        }
        cues.Sort((a, b) => a.Time.CompareTo(b.Time));
        return cues;
    }

    internal static List<DanmakuCue> ParseDandanplayJson(string json)
    {
        var cues = new List<DanmakuCue>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return cues;
            }
            JsonElement comments;
            if (!root.TryGetProperty("comments", out comments))
            {
                if (!root.TryGetProperty("data", out comments) ||
                    comments.ValueKind != JsonValueKind.Array)
                {
                    return cues;
                }
            }
            if (comments.ValueKind != JsonValueKind.Array)
            {
                return cues;
            }
            foreach (var item in comments.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var p = ReadString(item, "p");
                var m = ReadString(item, "m");
                var cue = ToCue(p, WebUtility.HtmlDecode(m));
                if (cue is not null)
                {
                    cues.Add(cue.Value);
                }
            }
        }
        catch
        {
            return cues;
        }
        cues.Sort((a, b) => a.Time.CompareTo(b.Time));
        return cues;
    }

    private static DanmakuCue? ToCue(string p, string text)
    {
        if (string.IsNullOrWhiteSpace(p) || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var parts = p.Split(',');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
        {
            return null;
        }
        var mode = parts.Length > 1 && int.TryParse(parts[1], out var m) ? m : 1;
        var size = parts.Length > 2 && int.TryParse(parts[2], out var s) ? s : 25;
        var color = parts.Length > 3 && long.TryParse(parts[3], out var c) ? (int)(c & 0xFFFFFF) : 0xFFFFFF;
        return new DanmakuCue(time, mode, size, color, text.Trim());
    }

    private static int ExtractEpisodeNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return -1;
        }
        var m = Regex.Match(text, "S\\d{1,2}E(\\d{1,3})", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var se))
        {
            return se;
        }
        m = Regex.Match(text, "第\\s*(\\d+)\\s*[集话期]");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var cn))
        {
            return cn;
        }
        m = Regex.Match(text, "[Ee][Pp]?\\s*(\\d{1,4})");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var ep))
        {
            return ep;
        }
        return ExtractNumber(text);
    }

    private static int ParseNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return -1;
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return (int)value;
        }
        return ExtractNumber(text);
    }

    private static int ExtractNumber(string text)
    {
        var digits = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsAsciiDigit(ch))
            {
                digits.Append(ch);
            }
        }
        return digits.Length > 0 && int.TryParse(digits.ToString(), out var n) ? n : -1;
    }

    // ── ASS 生成 ─────────────────────────────────────────────────

    private const int PlayResX = 1920;
    private const int PlayResY = 1080;

    /// <summary>
    /// 把弹幕生成 ASS：滚动 / 顶部 / 底部三种模式 + 简单避让轨道。
    /// </summary>
    /// <param name="cues">全部弹幕</param>
    /// <param name="durationSeconds">片长（用于丢掉明显越界的 cue）</param>
    /// <param name="prefs">弹幕样式偏好</param>
    /// <param name="windowStart">只生成 [windowStart, windowEnd] 内的 cue；null=不限（见 fromSeconds）</param>
    /// <param name="fromSeconds">从第几秒开始生成（分片用）</param>
    /// <param name="spanSeconds">生成多长时间（分片用）</param>
    internal static string BuildAss(
        List<DanmakuCue> cues, double durationSeconds, PrefsData prefs,
        double fromSeconds = 0, double spanSeconds = 0)
    {
        // 分片：长片上一部剧的弹幕动辄上万条，一次性生成整份 ASS 会让文件很大、
        // mpv 每次 seek 都要重解析整条字幕轨。这里只生成「当前播放位置之后一段」，
        // 由调用方在跨段时重新挂载（见 DanmakuService.MaxCues 的注释）。
        var windowEnd = spanSeconds > 0 ? fromSeconds + spanSeconds : double.MaxValue;
        var fontName = "Microsoft YaHei";
        var fontSize = Math.Clamp(prefs.DanmakuFontSize, 16, 96);
        var opacity = Math.Clamp(prefs.DanmakuOpacity, 0.2, 1.0);
        var scrollSeconds = Math.Clamp(prefs.DanmakuSeconds, 4.0, 20.0);
        var area = Math.Clamp(prefs.DanmakuArea, 0.25, 1.0);

        var lineHeight = fontSize + 8;
        var usable = (int)(PlayResY * area) - 24;
        var laneCount = Math.Max(3, usable / lineHeight);
        var alpha = (int)Math.Round((1.0 - opacity) * 255);
        // 分片时时间轴要归零（ASS 的 Start 是相对字幕轨起点的）
        var timeBase = spanSeconds > 0 ? fromSeconds : 0;

        var sb = new StringBuilder(Math.Min(cues.Count, 4096) * 96);
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {PlayResX}");
        sb.AppendLine($"PlayResY: {PlayResY}");
        sb.AppendLine("WrapStyle: 2");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, " +
                      "BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, " +
                      "BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine(
            $"Style: DM,{fontName},{fontSize},&H{alpha:X2}FFFFFF,&H{alpha:X2}FFFFFF,&H{alpha:X2}101010," +
            $"&H{alpha:X2}000000,0,0,0,0,100,100,0,0,1,2,0,7,0,0,0,1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

        var lanes = new double[laneCount];
        var emitted = 0;
        // 分片窗口：只保留 [fromSeconds, windowEnd] 内的 cue。
        // 交叉段要多留一点（滚动弹幕可能从上段跨进来），故起点放宽 1 个滚动时长。
        var windowBegin = spanSeconds > 0 ? Math.Max(0, fromSeconds - scrollSeconds) : 0;
        foreach (var cue in cues)
        {
            if (cue.Time < 0 || (durationSeconds > 0 && cue.Time > durationSeconds + 60))
            {
                continue;
            }
            if (cue.Time < windowBegin || cue.Time > windowEnd)
            {
                continue;
            }
            if (emitted >= MaxCues)
            {
                break;
            }
            var text = Escape(cue.Text);
            if (text.Length == 0)
            {
                continue;
            }

            // 选最早空出来的轨道（简单避让，不追求弹幕引擎级排布）
            var lane = 0;
            for (var i = 1; i < laneCount; i++)
            {
                if (lanes[i] < lanes[lane])
                {
                    lane = i;
                }
            }

            var y = 18 + lane * lineHeight;
            var color = $"&H{alpha:X2}{cue.Color & 0xFF:X2}{(cue.Color >> 8) & 0xFF:X2}{(cue.Color >> 16) & 0xFF:X2}";
            var mode = cue.Mode;
            string tag;
            double endTime;
            if (mode is 4 or 5)
            {
                // 4=底部 5=顶部；固定弹幕停留 4 秒
                var alignment = mode == 4 ? 2 : 8;
                tag = $"{{\\an{alignment}\\pos({PlayResX / 2},{y})\\c{color}\\bord2}}";
                endTime = cue.Time + 4.0;
                lanes[lane] = endTime + 0.2;
            }
            else
            {
                // 滚动：按文本长度估个宽度，从右到左
                var width = EstimateWidth(cue.Text, fontSize);
                tag = $"{{\\an8\\move({PlayResX + width / 2},{(int)(PlayResY * area) - y},{-width / 2},{(int)(PlayResY * area) - y})\\c{color}}}";
                endTime = cue.Time + scrollSeconds;
                lanes[lane] = endTime + 0.2;
            }

            sb.Append("Dialogue: 0,")
                .Append(AssTime(cue.Time - timeBase)).Append(',')
                .Append(AssTime(endTime - timeBase)).Append(",DM,,0,0,0,,")
                .Append(tag)
                .Append(text)
                .AppendLine();
            emitted++;
        }
        return sb.ToString();
    }

    private static int EstimateWidth(string text, int fontSize)
    {
        var width = 0.0;
        foreach (var ch in text)
        {
            width += ch > 0x2E80 ? fontSize : fontSize * 0.55;
        }
        return (int)Math.Clamp(width, fontSize, PlayResX * 2);
    }

    /// <summary>ASS 时间：H:MM:SS.cc。</summary>
    private static string AssTime(double seconds)
    {
        var total = Math.Max(0, seconds);
        var h = (int)(total / 3600);
        var m = (int)(total % 3600 / 60);
        var s = total % 60;
        return $"{h}:{m:00}:{s:00.00}";
    }

    /// <summary>ASS 里 { } \ 是控制字符，换行也要转义。</summary>
    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '{':
                    sb.Append('（');
                    break;
                case '}':
                    sb.Append('）');
                    break;
                case '\\':
                    sb.Append('/');
                    break;
                case '\r':
                    break;
                case '\n':
                    sb.Append("\\N");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
        return sb.ToString().Trim();
    }
}
