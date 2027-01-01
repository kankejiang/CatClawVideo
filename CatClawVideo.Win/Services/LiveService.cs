using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 直播源装载与 EPG。
/// <para>支持 TVBox 的两种文本源形态：</para>
/// <list type="bullet">
///   <item>TXT：<c>分组,#genre#</c> 段头 + <c>频道名,地址[#备用地址]</c> 行；</item>
///   <item>M3U/M3U8：<c>#EXTINF:-1 tvg-id tvg-name tvg-logo group-title,频道名</c> + 地址行，
///         另支持 <c>#EXTGRP:</c> 与 <c>#EXTVLCOPT:http-user-agent=</c>。</item>
/// </list>
/// <para>spider 型直播源（type=3 / .py / .js）需要 jar 运行时，本期直接给明确提示，
/// 不假装能播。</para>
/// </summary>
public static class LiveService
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly (string Url, DateTime At, List<LiveProgram> Programs)?[] EpgCache = new (string, DateTime, List<LiveProgram>)?[8];
    private static readonly object EpgGate = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TVBox/2.0");
        return client;
    }

    /// <summary>
    /// 载入直播源：优先用 <paramref name="overrideUrl"/>，否则用偏好里的地址，
    /// 再否则从当前订阅的 <c>lives</c> 段取第一条文本源。
    /// </summary>
    public static async Task<LiveLoadResult> LoadAsync(
        string? overrideUrl = null, CancellationToken cancellationToken = default)
    {
        var prefs = AppPrefs.Current;
        var address = !string.IsNullOrWhiteSpace(overrideUrl) ? overrideUrl! : prefs.LiveApiUrl;
        var fromSubscription = false;
        SubscriptionLive sub = default;

        if (string.IsNullOrWhiteSpace(address))
        {
            sub = ReadSubscriptionLive();
            address = sub.Url;
            fromSubscription = !string.IsNullOrWhiteSpace(address);
            if (string.IsNullOrWhiteSpace(address) && sub.IsSpider)
            {
                return await LoadSpiderLiveAsync(sub, cancellationToken).ConfigureAwait(false);
            }
        }

        if (string.IsNullOrWhiteSpace(address))
        {
            return LiveLoadResult.Fail(
                "还没有配置直播源\n在「直播」页填入一个 TXT / M3U 地址（或订阅里的 lives 段）");
        }

        string text;
        try
        {
            text = await FetchTextAsync(address, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return LiveLoadResult.Fail($"直播源打不开：{ex.Message}\n{address}");
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            return LiveLoadResult.Fail("直播源内容为空");
        }

        var groups = text.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)
            ? ParseM3u(text)
            : ParseTxt(text);

        if (groups.Count == 0)
        {
            return LiveLoadResult.Fail("没解析出频道\n确认是 TXT（分组,#genre#）或 M3U（#EXTM3U）格式");
        }

        var result = new LiveLoadResult
        {
            Groups = groups,
            Source = fromSubscription ? $"{address}（来自订阅 lives）" : address,
            EpgUrl = ReadTvgUrl(text),
            Catchup = sub.Catchup,
        };
        if (result.EpgUrl.Length == 0 && !string.IsNullOrWhiteSpace(sub.Epg))
        {
            result.EpgUrl = sub.Epg;
        }
        // M3U 头里自带 x-tvg-url（如 112114 的 xml.gz）而用户又没手动填过节目单地址：直接拿来用。
        if (result.EpgUrl.Length > 0 && string.IsNullOrWhiteSpace(prefs.LiveEpgUrl))
        {
            prefs.LiveEpgUrl = result.EpgUrl;
            AppPrefs.Save();
        }
        if (fromSubscription && string.IsNullOrEmpty(prefs.LiveApiUrl))
        {
            prefs.LiveApiUrl = address;
            AppPrefs.Save();
        }
        return result;
    }

    private readonly record struct SubscriptionLive(
        string Url, string Name, string Api, bool IsSpider, string Epg, LiveCatchup.Config? Catchup)
    {
        public bool HasAny => !string.IsNullOrWhiteSpace(Url) || IsSpider;
    }

    /// <summary>从当前订阅 JSON 的 lives 段取第一条文本源；全是 spider/.py/.js 时返回第一条 spider 源供 liveContent 解析。</summary>
    private static SubscriptionLive ReadSubscriptionLive()
    {
        try
        {
            var path = TvBoxConfigService.CurrentImportPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return default;
            }
            var text = File.ReadAllText(path).TrimStart('\uFEFF');
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            if (!doc.RootElement.TryGetProperty("lives", out var lives) ||
                lives.ValueKind != JsonValueKind.Array)
            {
                return default;
            }
            SubscriptionLive spiderFallback = default;
            foreach (var item in lives.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var url = ReadString(item, "url");
                var api = ReadString(item, "api");
                var name = ReadString(item, "name");
                var epg = ReadString(item, "epg");
                var probe = string.IsNullOrWhiteSpace(url) ? api : url;
                if (string.IsNullOrWhiteSpace(probe))
                {
                    continue;
                }
                var type = item.TryGetProperty("type", out var t) && JsonNum.TryGetInt32(t, out var n) ? n : 0;
                var isSpider = type == 3 ||
                               probe.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
                               probe.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                               api.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
                               api.EndsWith(".js", StringComparison.OrdinalIgnoreCase);
                var catchup = ParseCatchup(item);
                if (isSpider)
                {
                    if (!spiderFallback.HasAny)
                    {
                        spiderFallback = new SubscriptionLive(url, name, api, true, epg, catchup);
                    }
                    continue;
                }
                return new SubscriptionLive(url, name, api, false, epg, catchup);
            }
            return spiderFallback;
        }
        catch
        {
            // 订阅不可读时按「没配置直播源」处理
        }
        return default;
    }

    private static LiveCatchup.Config? ParseCatchup(JsonElement item)
    {
        if (!item.TryGetProperty("catchup", out var node))
        {
            return null;
        }
        var cfg = new LiveCatchup.Config();
        if (node.ValueKind == JsonValueKind.Object)
        {
            cfg.Type = ReadString(node, "type");
            cfg.Source = ReadString(node, "source");
            cfg.Replace = ReadString(node, "replace");
            cfg.Regex = ReadString(node, "regex");
        }
        else if (node.ValueKind == JsonValueKind.String)
        {
            cfg.Type = node.GetString() ?? "";
            cfg.Source = ReadString(item, "catchup-source");
            cfg.Replace = ReadString(item, "catchup-replace");
        }
        return cfg.HasSource ? cfg : null;
    }

    private static async Task<LiveLoadResult> LoadSpiderLiveAsync(
        SubscriptionLive entry, CancellationToken cancellationToken)
    {
        try
        {
            var config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
            var probe = !string.IsNullOrWhiteSpace(entry.Api) ? entry.Api : entry.Url;
            var site = config.Sites.FirstOrDefault(s =>
                           string.Equals(s.Api, probe, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(s.Key, entry.Api, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(s.Jar, entry.Api, StringComparison.OrdinalIgnoreCase))
                       ?? config.Sites.FirstOrDefault(s =>
                           !string.IsNullOrWhiteSpace(entry.Name) &&
                           (string.Equals(s.Name, entry.Name, StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Contains(entry.Name, StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.Contains(s.Name, StringComparison.OrdinalIgnoreCase)));
            if (site is null)
            {
                return LiveLoadResult.Fail(
                    $"「{entry.Name}」是 spider/脚本直播源（{probe}），但当前订阅里找不到对应站点；请先添加对应源");
            }
            var runtime = TvBoxRuntime.Instance;
            await runtime.LoadSiteAsync(site).ConfigureAwait(false);
            var raw = await runtime.CallAsync(site.Key, "liveContent", entry.Url).ConfigureAwait(false);
            var groups = ParseLiveContent(raw);
            if (groups.Count == 0)
            {
                return LiveLoadResult.Fail($"「{entry.Name}」的 liveContent 没有返回频道列表");
            }
            var result = new LiveLoadResult
            {
                Groups = groups,
                Source = $"{(string.IsNullOrWhiteSpace(entry.Name) ? site.Name : entry.Name)}（spider live）",
                Catchup = entry.Catchup,
            };
            if (!string.IsNullOrWhiteSpace(entry.Epg))
            {
                result.EpgUrl = entry.Epg;
            }
            return result;
        }
        catch (Exception ex)
        {
            return LiveLoadResult.Fail($"「{entry.Name}」直播源加载失败：{ex.Message}");
        }
    }

    /// <summary>解析 liveContent 返回值：TXT / M3U / TVBox 直播 JSON 数组。</summary>
    public static List<LiveGroup> ParseLiveContent(string raw)
    {
        var text = (raw ?? "").Trim().TrimStart('\uFEFF');
        if (text.Length == 0)
        {
            return new List<LiveGroup>();
        }
        if (text.StartsWith('[') || text.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
                var groups = ParseLiveJson(doc.RootElement);
                if (groups.Count > 0)
                {
                    return groups;
                }
            }
            catch
            {
                // 不是 JSON，继续按文本解析
            }
        }
        return text.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)
            ? ParseM3u(text)
            : ParseTxt(text);
    }

    private static List<LiveGroup> ParseLiveJson(JsonElement root)
    {
        var groups = new List<LiveGroup>();
        var elements = new List<(string Group, JsonElement Channels)>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in root.EnumerateArray())
            {
                if (g.ValueKind == JsonValueKind.Object &&
                    g.TryGetProperty("channels", out var ch) && ch.ValueKind == JsonValueKind.Array)
                {
                    var name = ReadString(g, "group");
                    if (string.IsNullOrWhiteSpace(name)) name = ReadString(g, "name");
                    elements.Add((string.IsNullOrWhiteSpace(name) ? "未分组" : name, ch));
                }
            }
        }
        else if (root.ValueKind == JsonValueKind.Object &&
                 root.TryGetProperty("channels", out var ch) && ch.ValueKind == JsonValueKind.Array)
        {
            var name = ReadString(root, "group");
            elements.Add((string.IsNullOrWhiteSpace(name) ? "未分组" : name, ch));
        }
        foreach (var (groupName, channels) in elements)
        {
            var group = groups.FirstOrDefault(g => g.Name == groupName);
            if (group is null)
            {
                group = new LiveGroup { Name = groupName };
                groups.Add(group);
            }
            foreach (var ch in channels.EnumerateArray())
            {
                if (ch.ValueKind != JsonValueKind.Object) continue;
                var name = ReadString(ch, "name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var urls = new List<string>();
                if (ch.TryGetProperty("urls", out var u))
                {
                    if (u.ValueKind == JsonValueKind.Array)
                    {
                        urls.AddRange(u.EnumerateArray().Select(x => x.GetString() ?? "").Where(LooksLikeStreamUrl));
                    }
                    else if (u.ValueKind == JsonValueKind.String)
                    {
                        var single = u.GetString() ?? "";
                        if (LooksLikeStreamUrl(single)) urls.Add(single);
                    }
                }
                if (urls.Count == 0)
                {
                    var single = ReadString(ch, "url");
                    if (LooksLikeStreamUrl(single)) urls.Add(single);
                }
                if (urls.Count == 0) continue;
                var existing = group.Channels.FirstOrDefault(c => c.Name == name);
                if (existing is not null)
                {
                    foreach (var url in urls)
                    {
                        if (!existing.Urls.Contains(url)) existing.Urls.Add(url);
                    }
                    continue;
                }
                group.Channels.Add(new LiveChannel
                {
                    Name = name,
                    Group = groupName,
                    Urls = urls,
                    UserAgent = ReadString(ch, "ua"),
                    Referer = ReadString(ch, "referer"),
                });
            }
        }
        groups.RemoveAll(g => g.Channels.Count == 0);
        return groups;
    }

    private static string ReadString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static async Task<string> FetchTextAsync(string address, CancellationToken ct)
    {
        var value = address.Trim();
        if (File.Exists(value))
        {
            return await File.ReadAllTextAsync(value, ct).ConfigureAwait(false);
        }
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            using var response = await Http.GetAsync(value, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            // XMLTV 常见 .xml.gz：HTTP 不一定带 Content-Encoding，自己看 gzip 魔数解压
            if (bytes.Length > 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var reader = new StreamReader(gz, Encoding.UTF8);
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            // 直播源常见 GBK（尤其大陆的 txt 列表）
            var encoding = DetectEncoding(bytes, response.Content.Headers.ContentType?.CharSet);
            return encoding.GetString(bytes);
        }
        // 直接粘贴的内容（多行 TXT / M3U）
        return value;
    }

    /// <summary>M3U 头里的 x-tvg-url（EPG 地址）。TXT 源没有这个。</summary>
    private static string ReadTvgUrl(string text)
    {
        if (!text.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        var head = text.Length > 4096 ? text[..4096] : text;
        var match = Regex.Match(head, "x-tvg-url\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : "";
    }

    private static Encoding DetectEncoding(byte[] bytes, string? charset)
    {
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim('"'));
            }
            catch
            {
            }
        }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return new UTF8Encoding(true);
        }
        try
        {
            // 严格 UTF-8：解不出来说明是 GBK 系（大陆直播源 txt 绝大多数是 GBK）
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding("GB18030");
            }
            catch
            {
                return new UTF8Encoding(false);
            }
        }
    }

    /// <summary>TXT：<c>分组,#genre#</c> + <c>频道名,地址[#地址2]</c>。</summary>
    public static List<LiveGroup> ParseTxt(string text)
    {
        var groups = new List<LiveGroup>();
        var byName = new Dictionary<string, LiveGroup>(StringComparer.Ordinal);
        var current = new LiveGroup { Name = "未分组" };
        groups.Add(current);
        byName[current.Name] = current;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            var comma = line.IndexOf(',');
            if (comma <= 0)
            {
                continue;
            }
            var left = line[..comma].Trim();
            var right = line[(comma + 1)..].Trim();
            if (right.Equals("#genre#", StringComparison.OrdinalIgnoreCase))
            {
                if (!byName.TryGetValue(left, out var group))
                {
                    group = new LiveGroup { Name = left };
                    byName[left] = group;
                    groups.Add(group);
                }
                current = group;
                continue;
            }
            if (right.Length == 0 || !LooksLikeStreamUrl(right.Split('#')[0]))
            {
                continue;
            }
            var urls = right.Split('#', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(LooksLikeStreamUrl)
                .ToList();
            if (urls.Count == 0)
            {
                continue;
            }
            var existing = current.Channels.FirstOrDefault(c => c.Name == left);
            if (existing is not null)
            {
                existing.Urls.AddRange(urls.Where(u => !existing.Urls.Contains(u)));
                continue;
            }
            current.Channels.Add(new LiveChannel
            {
                Name = left,
                Group = current.Name,
                Urls = urls,
            });
        }

        // 空分组（没有 #genre# 段的纯频道列表）用「未分组」
        groups.RemoveAll(g => g.Channels.Count == 0);
        return groups;
    }

    private static bool LooksLikeStreamUrl(string url)
        => url.Length > 4 &&
           (url.Contains("://", StringComparison.Ordinal) ||
            url.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("udp/", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("/", StringComparison.Ordinal));

    /// <summary>M3U：<c>#EXTINF</c> 属性 + 下一行地址。</summary>
    public static List<LiveGroup> ParseM3u(string text)
    {
        var groups = new List<LiveGroup>();
        var byName = new Dictionary<string, LiveGroup>(StringComparer.Ordinal);
        string? pendingName = null;
        string? pendingGroup = null;
        string? pendingLogo = null;
        string? pendingTvgId = null;
        string? pendingUa = null;
        string? pendingReferer = null;
        string? pendingCatchup = null;
        string? pendingCatchupSource = null;
        string? pendingCatchupReplace = null;

        LiveGroup GetGroup(string name)
        {
            if (!byName.TryGetValue(name, out var group))
            {
                group = new LiveGroup { Name = name };
                byName[name] = group;
                groups.Add(group);
            }
            return group;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }
            if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase))
            {
                var comma = line.LastIndexOf(',');
                pendingName = comma >= 0 && comma + 1 < line.Length
                    ? line[(comma + 1)..].Trim()
                    : "";
                pendingGroup = Attr(line, "group-title");
                pendingLogo = Attr(line, "tvg-logo");
                pendingTvgId = Attr(line, "tvg-id");
                if (string.IsNullOrWhiteSpace(pendingName))
                {
                    pendingName = Attr(line, "tvg-name");
                }
                pendingUa = null;
                pendingReferer = null;
                pendingCatchup = Attr(line, "catchup");
                pendingCatchupSource = Attr(line, "catchup-source");
                pendingCatchupReplace = Attr(line, "catchup-replace");
                continue;
            }
            if (line.StartsWith("#EXTGRP", StringComparison.OrdinalIgnoreCase))
            {
                var colon = line.IndexOf(':');
                pendingGroup = colon >= 0 ? line[(colon + 1)..].Trim() : pendingGroup;
                continue;
            }
            if (line.StartsWith("#EXTVLCOPT", StringComparison.OrdinalIgnoreCase))
            {
                var colon = line.IndexOf(':');
                var opt = colon >= 0 ? line[(colon + 1)..].Trim() : "";
                if (opt.StartsWith("http-user-agent=", StringComparison.OrdinalIgnoreCase))
                {
                    pendingUa = opt["http-user-agent=".Length..].Trim();
                }
                else if (opt.StartsWith("http-referrer=", StringComparison.OrdinalIgnoreCase))
                {
                    pendingReferer = opt["http-referrer=".Length..].Trim();
                }
                continue;
            }
            if (line.StartsWith('#'))
            {
                continue;
            }
            if (!LooksLikeStreamUrl(line))
            {
                continue;
            }
            if (pendingName is null)
            {
                // 没有 #EXTINF 的裸地址：用序号当频道名，至少能播
                pendingName = $"频道 {groups.Sum(g => g.Channels.Count) + 1}";
            }
            var groupName = string.IsNullOrWhiteSpace(pendingGroup) ? "未分组" : pendingGroup!;
            var group = GetGroup(groupName);
            var channel = new LiveChannel
            {
                Name = pendingName!,
                Group = groupName,
                Logo = pendingLogo ?? "",
                EpgId = pendingTvgId ?? "",
                UserAgent = pendingUa ?? "",
                Referer = pendingReferer ?? "",
                CatchupType = pendingCatchup ?? "",
                CatchupSource = pendingCatchupSource ?? "",
                CatchupReplace = pendingCatchupReplace ?? "",
                Urls = { line },
            };
            var same = group.Channels.FirstOrDefault(c => c.Name == channel.Name);
            if (same is not null)
            {
                if (!same.Urls.Contains(line))
                {
                    same.Urls.Add(line);
                }
                if (string.IsNullOrWhiteSpace(same.CatchupSource) && channel.CatchupSource.Length > 0)
                {
                    same.CatchupType = channel.CatchupType;
                    same.CatchupSource = channel.CatchupSource;
                    same.CatchupReplace = channel.CatchupReplace;
                }
            }
            else
            {
                group.Channels.Add(channel);
            }
            pendingName = null;
            pendingGroup = null;
            pendingLogo = null;
            pendingTvgId = null;
            pendingCatchup = null;
            pendingCatchupSource = null;
            pendingCatchupReplace = null;
        }
        groups.RemoveAll(g => g.Channels.Count == 0);
        return groups;
    }

    private static string? Attr(string line, string name)
    {
        var match = Regex.Match(line, name + "\\s*=\\s*\"(?<v>[^\"]*)\"", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            return match.Groups["v"].Value;
        }
        match = Regex.Match(line, name + "\\s*=\\s*(?<v>[^\\s,]+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["v"].Value : null;
    }

    // ── EPG ──────────────────────────────────────────────────────

    /// <summary>取某频道今天前后的节目单（XMLTV）。同 URL 30 分钟内复用缓存。</summary>
    public static async Task<List<LiveProgram>> LoadEpgAsync(
        string epgUrl, string channelName, string epgId = "", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(epgUrl))
        {
            return new List<LiveProgram>();
        }
        var programs = await LoadEpgAllAsync(epgUrl, ct).ConfigureAwait(false);
        if (programs.Count == 0)
        {
            return programs;
        }
        // 先精确匹配（epgId 相同 / 规范化后的频道名相同）。以前只用 contains 匹配，
        // 「湖南卫视」会把「湖南卫视国际」的节目也并进来（同一个节目出现两行「直播中」）。
        var exact = programs.Where(p => MatchChannelExact(p, channelName, epgId)).ToList();
        if (exact.Count > 0)
        {
            return exact;
        }
        return programs.Where(p => MatchChannel(p, channelName, epgId)).ToList();
    }

    private static bool MatchChannelExact(LiveProgram program, string channelName, string epgId)
    {
        var parts = program.Title.Split('\u0001', 2);
        if (parts.Length != 2)
        {
            return false;
        }
        var channel = parts[0];
        if (!string.IsNullOrWhiteSpace(epgId) &&
            channel.Equals(epgId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return Normalize(channel) == Normalize(channelName);
    }

    private static bool MatchChannel(LiveProgram program, string channelName, string epgId)
    {
        var title = program.Title;
        // programme 的 channel 属性被塞进 Title 前缀（见 LoadEpgAllAsync），这里拆出来比对
        var separators = title.Split('\u0001', 2);
        if (separators.Length != 2)
        {
            return false;
        }
        var channel = separators[0];
        if (!string.IsNullOrWhiteSpace(epgId) &&
            channel.Equals(epgId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return Normalize(channel) == Normalize(channelName) ||
               Normalize(channelName).Contains(Normalize(channel), StringComparison.Ordinal) ||
               Normalize(channel).Contains(Normalize(channelName), StringComparison.Ordinal);
    }

    private static async Task<List<LiveProgram>> LoadEpgAllAsync(string epgUrl, CancellationToken ct)
    {
        lock (EpgGate)
        {
            foreach (var slot in EpgCache)
            {
                if (slot is not null &&
                    slot.Value.Url == epgUrl &&
                    DateTime.UtcNow - slot.Value.At < TimeSpan.FromMinutes(30))
                {
                    return slot.Value.Programs;
                }
            }
        }

        var programs = new List<LiveProgram>();
        try
        {
            var text = await FetchTextAsync(epgUrl, ct).ConfigureAwait(false);
            if (text.Length == 0)
            {
                return programs;
            }
            using var reader = new StringReader(text);
            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var xml = System.Xml.XmlReader.Create(reader, settings);
            var doc = XDocument.Load(xml);
            foreach (var node in doc.Descendants().Where(x => x.Name.LocalName == "programme"))
            {
                var start = ParseXmltvTime(node.Attribute("start")?.Value);
                var stop = ParseXmltvTime(node.Attribute("stop")?.Value);
                var channel = node.Attribute("channel")?.Value ?? "";
                var title = node.Elements().FirstOrDefault(x => x.Name.LocalName == "title")?.Value ?? "";
                if (start is null || title.Length == 0)
                {
                    continue;
                }
                programs.Add(new LiveProgram
                {
                    // channel 放在 Title 前面用 \u0001 分隔：排序/显示都只用后半段
                    Title = channel + "\u0001" + title,
                    Start = start.Value,
                    End = stop ?? start.Value.AddHours(1),
                });
            }
        }
        catch
        {
            return programs;
        }

        // 保留今天前后 7 天，供多日节目单 / 回看使用（XMLTV 通常只给 3–7 天）
        var from = DateTimeOffset.Now.Date.AddDays(-7);
        var to = DateTimeOffset.Now.Date.AddDays(8);
        programs = programs.Where(p => p.End >= from && p.Start <= to).ToList();
        lock (EpgGate)
        {
            EpgCache[0] = (epgUrl, DateTime.UtcNow, programs);
        }
        return programs;
    }

    /// <summary>把 program 的显示标题还原（去掉 channel 前缀）。</summary>
    public static string DisplayTitle(LiveProgram program)
    {
        var parts = program.Title.Split('\u0001', 2);
        return parts.Length == 2 ? parts[1] : program.Title;
    }

    private static DateTimeOffset? ParseXmltvTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim();
        // 形如 20261202080000 +0800
        var space = text.IndexOf(' ');
        var zone = TimeSpan.Zero;
        if (space > 0)
        {
            var offset = text[(space + 1)..].Trim();
            text = text[..space];
            if (offset.Length == 5 && (offset[0] == '+' || offset[0] == '-'))
            {
                var sign = offset[0] == '-' ? -1 : 1;
                if (int.TryParse(offset.Substring(1, 2), out var hh) &&
                    int.TryParse(offset.Substring(3, 2), out var mm))
                {
                    zone = new TimeSpan(sign * hh, sign * mm, 0);
                }
            }
        }
        if (text.Length >= 14 &&
            DateTime.TryParseExact(text[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local))
        {
            return new DateTimeOffset(local, zone);
        }
        return null;
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch > 0x2E80)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }
        var result = sb.ToString();
        foreach (var noise in new[] { "高清", "超清", "标清", "hd", "sd", "fhd", "4k" })
        {
            result = result.Replace(noise, "", StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }
}
