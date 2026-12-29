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

        if (string.IsNullOrWhiteSpace(address))
        {
            address = ReadSubscriptionLiveUrl();
            fromSubscription = !string.IsNullOrWhiteSpace(address);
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
        };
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

    /// <summary>从当前订阅 JSON 的 <c>lives</c> 段取第一条文本源（跳过 spider 型）。</summary>
    private static string ReadSubscriptionLiveUrl()
    {
        try
        {
            var path = TvBoxConfigService.CurrentImportPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return "";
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
                return "";
            }
            foreach (var item in lives.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var url = ReadString(item, "url");
                if (string.IsNullOrWhiteSpace(url))
                {
                    url = ReadString(item, "api");
                }
                var type = item.TryGetProperty("type", out var t) && JsonNum.TryGetInt32(t, out var n) ? n : 0;
                var isSpider = type == 3 ||
                               url.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
                               url.EndsWith(".js", StringComparison.OrdinalIgnoreCase);
                if (isSpider || string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }
                return url;
            }
        }
        catch
        {
            // 订阅不可读时按「没配置直播源」处理
        }
        return "";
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
                Urls = { line },
            };
            var same = group.Channels.FirstOrDefault(c => c.Name == channel.Name);
            if (same is not null)
            {
                if (!same.Urls.Contains(line))
                {
                    same.Urls.Add(line);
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

        // 只保留今天 ±1 天的节目，避免几十万条全带着
        var from = DateTimeOffset.Now.Date.AddDays(-1);
        var to = DateTimeOffset.Now.Date.AddDays(2);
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
