using System.Net;
using System.Text;
using System.Text.Json;

namespace CatClawVideo.Win.Services;

/// <summary>解析结果：能喂给 mpv 的直链，或一条可读的失败原因。</summary>
public sealed class ParseOutcome
{
    public string Url { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string Note { get; init; } = "";
    public string Error { get; init; } = "";

    /// <summary>解析用的是哪条规则（写日志 / 提示用）。</summary>
    public string RuleLabel { get; init; } = "";

    public bool Ok => Url.Length > 0 && string.IsNullOrEmpty(Error);

    public static ParseOutcome Fail(string error) => new() { Error = error };

    public static ParseOutcome Success(string url, Dictionary<string, string> headers, string note, string rule)
        => new() { Url = url, Headers = headers, Note = note, RuleLabel = rule };
}

/// <summary>
/// TVBox 解析规则（playerContent 返回网页地址而不是直链时用）。
/// <para>本期实现 <c>type=1</c> 的 JSON 解析接口：把网页地址 POST/GET 给解析服务，
/// 拿回 <c>{"url": "m3u8/mp4..."}</c>。WebView 嗅探（<c>type=0</c>）需要真实浏览器内核，
/// 这里明确告诉用户「未启用嗅探」并给出可操作建议，绝不把网页地址直接丢给 mpv
/// （那样只会卡在 00:00 黑屏）。</para>
/// </summary>
public static class ParseResolver
{
    private static readonly HttpClient Http = CreateClient();

    /// <summary>解析接口多为手机端站点，桌面 UA 会被部分 WAF 直接 403。</summary>
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/120.0.0.0 Mobile Safari/537.36";

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        return client;
    }

    private static readonly string[] DirectMediaSuffixes =
    {
        ".mp4", ".m4v", ".mkv", ".avi", ".wmv", ".flv", ".mov", ".webm", ".rmvb", ".ts", ".m2ts",
        ".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg",
        ".m3u8", ".mpd", ".ism",
    };

    private static readonly string[] DirectMediaSchemes =
    {
        "rtmp://", "rtsp://", "rtp://", "udp://", "file://", "content://", "p2p://", "thunder://",
    };

    /// <summary>这个地址看起来能不能直接喂 mpv（有明确媒体后缀 / 流协议）。</summary>
    public static bool LooksLikeDirectMedia(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }
        var value = url.Trim();
        foreach (var scheme in DirectMediaSchemes)
        {
            if (value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        // 去掉 query / fragment 再看后缀（m3u8 常带 ?token=…）
        var cut = value.IndexOfAny(new[] { '?', '#' });
        var path = cut >= 0 ? value[..cut] : value;
        foreach (var suffix in DirectMediaSuffixes)
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        // 有的 CDN 直链把文件名放在查询串里（字节跳动签名直链 ...?x-expires=…&name=bgm.mp4），
        // 路径本身没有扩展名 —— 再查一遍查询参数值是否以媒体后缀结尾。
        if (cut >= 0 && value[cut] == '?')
        {
            var query = value[(cut + 1)..];
            var hash = query.IndexOf('#');
            if (hash >= 0)
            {
                query = query[..hash];
            }
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0 || eq >= pair.Length - 1)
                {
                    continue;
                }
                string paramValue;
                try
                {
                    paramValue = Uri.UnescapeDataString(pair[(eq + 1)..]);
                }
                catch
                {
                    paramValue = pair[(eq + 1)..];
                }
                var pcut = paramValue.IndexOfAny(new[] { '?', '#' });
                if (pcut >= 0)
                {
                    paramValue = paramValue[..pcut];
                }
                foreach (var suffix in DirectMediaSuffixes)
                {
                    if (paramValue.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>
    /// 判断这条线路是否需要先走解析。
    /// <para>TVBox 契约：<c>jx=1</c> 强制解析；<c>parse=1</c> 需要解析；
    /// <c>parse=0</c> 直连；缺省时按 URL 形态判断（网页地址 → 解析）。</para>
    /// </summary>
    public static bool NeedsParse(string url, int parseHint, bool force, out string reason,
        bool parseExplicit = false)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }
        var trimmed = url.Trim();
        if (trimmed.StartsWith("video://", StringComparison.OrdinalIgnoreCase))
        {
            reason = "线路是 video:// 嗅探地址";
            return true;
        }
        if (force)
        {
            reason = "playerContent 标记了强制解析（jx=1）";
            return true;
        }
        if (parseHint == 1)
        {
            reason = "playerContent 标记了 parse=1";
            return true;
        }
        // 壳在 playerContent 里明确写了 parse=0：按 TVBox 契约就是直连，
        // 哪怕 URL 没有媒体扩展名（如字节跳动签名 CDN ...?x-expires=…&name=bgm.mp4）。
        if (parseHint == 0 && parseExplicit)
        {
            return false;
        }
        if (LooksLikeDirectMedia(trimmed))
        {
            return false;
        }
        // 不是媒体地址、但确实是 http(s) 页面：TVBox 默认交给解析/嗅探。
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            reason = "播放地址是网页而不是媒体直链";
            return true;
        }
        return false;
    }

    /// <summary>
    /// 逐条尝试匹配的解析规则，返回第一条成功的结果。
    /// </summary>
    public static async Task<ParseOutcome> ResolveAsync(
        string pageUrl,
        string? flag,
        IReadOnlyList<ParseRule> rules,
        IReadOnlyDictionary<string, string>? playerHeaders = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pageUrl))
        {
            return ParseOutcome.Fail("解析前拿到的地址为空");
        }
        if (rules.Count == 0)
        {
            return ParseOutcome.Fail(
                "这条线路返回的是网页地址，但订阅里没有 parses 解析规则\n" +
                "换一条线路，或在订阅里补上 parses 段");
        }

        var candidates = rules.Where(r => r.IsJsonApi && r.MatchesFlag(flag)).ToList();
        if (candidates.Count == 0)
        {
            var sniffers = rules.Where(r => r.IsSniffer).ToList();
            if (sniffers.Count > 0)
            {
                // 有嗅探规则：用离屏 WebView2 打开播放页，抓它自己发出的媒体请求。
                var sniff = await WebSniffer.SniffAsync(pageUrl, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (sniff.Ok)
                {
                    return ParseOutcome.Success(
                        sniff.Url, sniff.Headers, $"嗅探 · {sniff.RuleLabel}", sniff.RuleLabel);
                }
                return ParseOutcome.Fail(
                    $"「{ShortenUrl(pageUrl)}」需要网页嗅探（规则：{string.Join(" / ", sniffers.Take(2).Select(r => r.Label))}）\n" +
                    sniff.Error);
            }
            var all = rules.Where(r => r.IsJsonApi).ToList();
            if (all.Count == 0)
            {
                return ParseOutcome.Fail("订阅里的 parses 没有可用的解析接口");
            }
            // flag 对不上：TVBox 会退化成「用任意 type=1」——照做，但记下提示。
            candidates = all;
        }

        var errors = new List<string>();
        foreach (var rule in candidates.Take(3))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var outcome = await CallJsonApiAsync(rule, pageUrl, playerHeaders, cancellationToken)
                    .ConfigureAwait(false);
                if (outcome.Ok)
                {
                    return outcome;
                }
                errors.Add($"{rule.Label}：{outcome.Error}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{rule.Label}：{ex.Message}");
            }
        }

        // JSON 接口全军覆没时，最后再试一次网页嗅探（很多订阅同时给了两种规则）。
        if (rules.Any(r => r.IsSniffer) && WebSniffer.RuntimeAvailable())
        {
            var sniff = await WebSniffer.SniffAsync(pageUrl, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (sniff.Ok)
            {
                return ParseOutcome.Success(
                    sniff.Url, sniff.Headers, "解析接口失败，改用网页嗅探", "WebView2 嗅探");
            }
        }
        return ParseOutcome.Fail("解析接口没有给出直链\n· " + string.Join("\n· ", errors.Take(3)));
    }

    /// <summary>错误提示里不要把超长 URL 整条吐出来。</summary>
    private static string ShortenUrl(string url)
        => url.Length <= 90 ? url : url[..90] + "…";

    /// <summary>调一个 JSON 解析接口：先 GET，失败再 POST 表单（两种实现都常见）。</summary>
    private static async Task<ParseOutcome> CallJsonApiAsync(
        ParseRule rule,
        string pageUrl,
        IReadOnlyDictionary<string, string>? playerHeaders,
        CancellationToken cancellationToken)
    {
        var payload = "url=" + Uri.EscapeDataString(pageUrl);
        var join = rule.Url.Contains('?') ? '&' : '?';
        var getUrl = rule.Url + join + payload;

        var headers = new Dictionary<string, string>(rule.Headers, StringComparer.OrdinalIgnoreCase);
        if (playerHeaders is not null)
        {
            foreach (var pair in playerHeaders)
            {
                if (!headers.ContainsKey(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    headers[pair.Key] = pair.Value;
                }
            }
        }

        var getFailure = "";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, getUrl);
            var text = await SendAsync(request, headers, cancellationToken).ConfigureAwait(false);
            var parsed = ReadResponse(text, rule, headers);
            if (parsed.Ok)
            {
                return parsed;
            }
            getFailure = parsed.Error;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            getFailure = ex.Message;
        }

        // POST 表单兜底
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, rule.Url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/x-www-form-urlencoded"),
            };
            var text = await SendAsync(request, headers, cancellationToken).ConfigureAwait(false);
            var parsed = ReadResponse(text, rule, headers);
            if (parsed.Ok)
            {
                return parsed;
            }
            return ParseOutcome.Fail(
                string.IsNullOrWhiteSpace(parsed.Error) ? getFailure : $"{getFailure}；POST：{parsed.Error}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ParseOutcome.Fail(string.IsNullOrWhiteSpace(getFailure) ? ex.Message : getFailure);
        }
    }

    private static async Task<string> SendAsync(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        foreach (var pair in headers)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                continue;
            }
            // 内容相关的头交给 HttpClient 自己算，手塞会抛
            if (pair.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (request.Headers.TryAddWithoutValidation(pair.Key, pair.Value))
            {
                continue;
            }
            request.Content?.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var mediaType = response.Content.Headers.ContentType;
        if (mediaType is not null)
        {
            mediaType.CharSet ??= "utf-8";
        }
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>从解析接口的响应里取直链。兼容 {"url"} / {"data":{"url"}} / {"result"} / 纯文本。</summary>
    private static ParseOutcome ReadResponse(string text, ParseRule rule, Dictionary<string, string> requestHeaders)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ParseOutcome.Fail("解析接口返回空内容");
        }
        var body = text.Trim();
        if (body.StartsWith("{", StringComparison.Ordinal) || body.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
                {
                    root = root[0];
                }
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var url = FindUrl(root, 0);
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        var headers = new Dictionary<string, string>(requestHeaders, StringComparer.OrdinalIgnoreCase);
                        if (root.TryGetProperty("header", out var headerNode) && headerNode.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var h in headerNode.EnumerateObject())
                            {
                                if (h.Value.ValueKind == JsonValueKind.String)
                                {
                                    headers[h.Name] = h.Value.GetString() ?? "";
                                }
                            }
                        }
                        return ParseOutcome.Success(url!, headers, $"解析 · {rule.Label}", rule.Label);
                    }
                    var msg = ReadMessage(root);
                    return ParseOutcome.Fail(msg.Length > 0 ? msg : "解析接口没有返回 url 字段");
                }
            }
            catch (JsonException)
            {
                // 不是 JSON：继续按纯文本处理
            }
        }
        if (body.Contains("://", StringComparison.Ordinal) && body.Length < 2048 && !body.Contains('<'))
        {
            return ParseOutcome.Success(body, new Dictionary<string, string>(requestHeaders, StringComparer.OrdinalIgnoreCase),
                $"解析 · {rule.Label}", rule.Label);
        }
        return ParseOutcome.Fail("解析接口返回的内容里没有播放地址");
    }

    private static string? FindUrl(JsonElement root, int depth)
    {
        if (depth > 3)
        {
            return null;
        }
        foreach (var name in new[] { "url", "play_url", "playUrl", "video", "m3u8", "src" })
        {
            if (root.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String)
            {
                var value = node.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value) && value.Contains("://", StringComparison.Ordinal))
                {
                    return value;
                }
            }
        }
        foreach (var name in new[] { "data", "result", "content" })
        {
            if (!root.TryGetProperty(name, out var node))
            {
                continue;
            }
            if (node.ValueKind == JsonValueKind.Object)
            {
                var nested = FindUrl(node, depth + 1);
                if (nested is not null)
                {
                    return nested;
                }
            }
            else if (node.ValueKind == JsonValueKind.String)
            {
                var value = node.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    if (value.Contains("://", StringComparison.Ordinal))
                    {
                        return value;
                    }
                    if (value.StartsWith("{", StringComparison.Ordinal))
                    {
                        try
                        {
                            using var inner = JsonDocument.Parse(value);
                            var nested = FindUrl(inner.RootElement, depth + 1);
                            if (nested is not null)
                            {
                                return nested;
                            }
                        }
                        catch (JsonException)
                        {
                        }
                    }
                }
            }
        }
        return null;
    }

    private static string ReadMessage(JsonElement root)
    {
        foreach (var name in new[] { "msg", "message", "error", "err" })
        {
            if (root.TryGetProperty(name, out var node))
            {
                if (node.ValueKind == JsonValueKind.String)
                {
                    return node.GetString() ?? "";
                }
                if (node.ValueKind == JsonValueKind.Number)
                {
                    return node.ToString();
                }
            }
        }
        return "";
    }
}
