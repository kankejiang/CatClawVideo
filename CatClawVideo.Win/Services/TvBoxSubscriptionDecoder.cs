using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace CatClawVideo.Win.Services;

/// <summary>
/// TVBox / 影视仓订阅解码。饭太硬这类源不会直接返回 JSON：
/// 常见是“一张封面图 + 图片尾部追加 base64 配置”，或者返回密文后
/// 需要走 jiemi.php 官方解密通道。手机端已有这套逻辑，桌面端之前只
/// 接受以 { 开头的纯文本，所以会表现为“源地址能打开但 0 个站点”。
/// </summary>
public static class TvBoxSubscriptionDecoder
{
    private const string UserAgent = "okhttp/4.x";
    private const string DecryptEndpoint = "http://www.xn--sss604efuw.net/jm/jiemi.php?url=";

    public sealed record Payload(string Text, string FinalUrl, string ContentType);

    public static async Task<Payload> FetchAsync(string rawUrl, CancellationToken cancellationToken = default)
    {
        var uri = NormalizeUri(rawUrl);
        // 132130.xyz 这类源站（Cloudflare 前置、慢速回源）实测很怪：响应头 200 很快回来，
        // 正文却常常只有几百 B/s、甚至卡住不动；换一条连接又可能 2~5 秒就下完。
        // 所以改成「单次 12 秒超时 + 最多 7 次重试 + 总预算 85 秒」：卡住的连接尽早掐掉重连，
        // 碰到快连接立刻成功；同时优先 HTTP/2（和手机 OkHttp 一致）。
        const int maxAttempts = 7;
        var perAttempt = TimeSpan.FromSeconds(12);
        var totalBudget = TimeSpan.FromSeconds(85);
        var started = DateTime.UtcNow;
        var attemptsDone = 0;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 1 && DateTime.UtcNow - started > totalBudget)
            {
                break;
            }
            attemptsDone = attempt;
            var attemptWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(perAttempt);
                using var client = new HttpClient(Ipv4FirstHttp.CreateHandler(), disposeHandler: true)
                {
                    Timeout = Timeout.InfiniteTimeSpan,
                };
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Version = HttpVersion.Version20;
                request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                // 饭太硬/影视仓的防直连会看 UA；okhttp/4.x 才会放行订阅内容。
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                using var response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is 408 or 429 or >= 500)
                {
                    throw new HttpRequestException($"源站返回 HTTP {status}");
                }
                response.EnsureSuccessStatusCode();

                var bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
                var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? uri.ToString();

                // 不能只看 Content-Type：王二小放牛娃等源把**明文 JSON 配置**挂在
                // image/jpeg 的 .jpg 地址上（302 到 OSS 图片名，但响应体以 `{"spider":...}` 开头）。
                // 只有真实字节魔数是 JPEG/PNG/BMP 时才走图片尾部隐写，否则按 UTF-8 文本解析。
                var text = IsImage(bytes)
                    ? TryExtractFromImage(bytes) ?? throw new InvalidOperationException(
                        $"订阅返回的是图片/二进制，且图片尾部没有可识别的配置。最终地址：{finalUrl}（{contentType}）")
                    : Encoding.UTF8.GetString(bytes);

                text = text.TrimStart('\uFEFF', '\u0000', ' ', '\t', '\r', '\n');
                if (text.StartsWith("{", StringComparison.Ordinal) || text.StartsWith("[", StringComparison.Ordinal))
                {
                    Diag($"SUBSCRIPTION-OK url={rawUrl} attempt={attempt}/{maxAttempts} {attemptWatch.ElapsedMilliseconds}ms len={bytes.Length}");
                    return new Payload(text, finalUrl, contentType);
                }

                // 防直连/限流时源站会回 200 + HTML 挑战页（location.replace(location.href.replace("https://","http://"))），
                // 这种情况等一会儿重试往往就恢复正常 JSON，不能直接判死。
                if (text.StartsWith("<", StringComparison.Ordinal))
                {
                    throw new HttpRequestException("订阅站返回了 HTML 页面（防直连/限流）");
                }

                var localEnvelope = DecodeHexEnvelope(text);
                if (localEnvelope is not null)
                {
                    Diag($"SUBSCRIPTION-OK url={rawUrl} attempt={attempt}/{maxAttempts} {attemptWatch.ElapsedMilliseconds}ms len={bytes.Length} (hex)");
                    return new Payload(localEnvelope, finalUrl, contentType);
                }

                var decrypted = await TryOfficialDecryptAsync(uri.ToString(), cancellationToken)
                    ?? throw new InvalidOperationException(
                        $"订阅返回的既不是 JSON 配置，也不是可解密的密文。最终地址：{finalUrl}（{contentType}）");
                return new Payload(decrypted, finalUrl, contentType);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new TimeoutException("源站超时");
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                // 网络层可能抛 HttpRequestException / IOException / SocketException（DNS 抖动）等，
                // 全部按可重试处理，避免裸异常（如 The requested name is valid…）直接冒到界面。
                lastError = ex;
            }
            Diag($"SUBSCRIPTION-ATTEMPT url={rawUrl} attempt={attempt}/{maxAttempts} {attemptWatch.ElapsedMilliseconds}ms fail={lastError?.GetType().Name}: {lastError?.Message}");

            if (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException(
            $"拉取失败（{attemptsDone} 次重试）：{DescribeFetchFailure(lastError)}", lastError);
    }

    private static void Diag(string text)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo", "tvbox");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "load-errors.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    /// <summary>把拉取异常压成一句短原因（列表行只显示 28 个字，太长会把关键信息截掉）。</summary>
    private static string DescribeFetchFailure(Exception? ex)
    {
        if (ex is null) return "未知错误";
        if (ex is TimeoutException) return "源站超时";
        if (ex is HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException })
            return "TLS 握手失败，地址可能有误";
        if (ex is System.Net.Sockets.SocketException ||
            ex is HttpRequestException { InnerException: System.Net.Sockets.SocketException })
            return "连不上源站，请检查地址或网络";
        if (ex is HttpRequestException http && http.StatusCode is { } code)
            return "HTTP " + (int)code;
        return ex.Message;
    }

    /// <summary>
    /// 解 sun.json / 9877 系的本地 AES 信封：`$#key#$ + AES-CBC 密文 + iv` 整体 hex。
    /// key / iv 右侧补 0 到 16 字节；解出来不是 JSON 时返回 null，交回 jiemi 通道。
    /// </summary>
    internal static string? DecodeHexEnvelope(string raw)
    {
        var hex = raw.Trim();
        if (hex.Length < 34 + 26 + 32 || hex.Length % 2 != 0) return null;
        foreach (var c in hex)
        {
            if (!Uri.IsHexDigit(c)) return null;
        }
        try
        {
            var headerEnd = hex.IndexOf("2324", StringComparison.Ordinal);
            if (headerEnd < 0) return null;
            var header = Encoding.UTF8.GetString(Convert.FromHexString(hex[..(headerEnd + 4)]));
            if (!header.StartsWith("$#", StringComparison.Ordinal) ||
                !header.EndsWith("#$", StringComparison.Ordinal) || header.Length <= 4) return null;
            var ivText = Encoding.UTF8.GetString(Convert.FromHexString(hex[^26..]));
            var key = Encoding.UTF8.GetBytes(header[2..^2].PadRight(16, '0'));
            var iv = Encoding.UTF8.GetBytes(ivText.PadRight(16, '0'));
            if (key.Length != 16 || iv.Length != 16) return null;
            using var aes = Aes.Create();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            aes.IV = iv;
            var cipher = Convert.FromHexString(hex[(headerEnd + 4)..^26]);
            using var plain = new MemoryStream();
            using (var crypto = new CryptoStream(new MemoryStream(cipher), aes.CreateDecryptor(), CryptoStreamMode.Read))
            {
                crypto.CopyTo(plain);
            }
            var text = Encoding.UTF8.GetString(plain.ToArray()).TrimStart('\uFEFF').TrimStart();
            return text.StartsWith("{", StringComparison.Ordinal) ||
                   text.StartsWith("[", StringComparison.Ordinal) ? text : null;
        }
        catch
        {
            return null;
        }
    }

    private static Uri NormalizeUri(string raw)
    {
        var uri = new Uri(raw.Trim(), UriKind.Absolute);
        if (IPAddress.TryParse(uri.Host, out _))
        {
            return uri;
        }

        // 中文域名（饭太硬.cc）在 Windows 的 Uri 上容易保留 Unicode host；
        // 显式转 punycode，避免 HttpClient/DNS 在不同机器上行为不一致。
        var idn = new IdnMapping();
        var builder = new UriBuilder(uri) { Host = idn.GetAscii(uri.Host) };
        return builder.Uri;
    }

    private static bool IsImage(byte[] bytes)
    {
        if (bytes.Length < 4)
        {
            return false;
        }
        return (bytes[0] == 0xFF && bytes[1] == 0xD8) ||
               (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) ||
               (bytes[0] == 0x42 && bytes[1] == 0x4D);
    }

    private static string? TryExtractFromImage(byte[] bytes)
    {
        var end = FindImageEnd(bytes);
        if (end < 0 || end + 8 >= bytes.Length)
        {
            return null;
        }

        var tail = Encoding.ASCII.GetString(bytes, end, bytes.Length - end);
        var clean = new string(tail.Where(IsBase64).ToArray());
        if (clean.Length < 16)
        {
            return null;
        }

        // 先按 4 字节对齐扫（配置前可能带一段定长盐）。
        for (var skip = 0; skip < Math.Min(256, clean.Length - 4); skip += 4)
        {
            var decoded = DecodeJsonAt(clean, skip);
            if (decoded is not null)
            {
                return decoded;
            }
        }

        // 盐长度不是 4 的倍数时，直接找 JSON 的 base64 开头特征。
        foreach (var marker in new[] { "eyJ", "W1si", "W3si" })
        {
            var at = clean.IndexOf(marker, StringComparison.Ordinal);
            while (at >= 0)
            {
                var decoded = DecodeJsonAt(clean, at);
                if (decoded is not null)
                {
                    return decoded;
                }
                at = clean.IndexOf(marker, at + marker.Length, StringComparison.Ordinal);
            }
        }
        return null;
    }

    private static bool IsBase64(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
        (c >= '0' && c <= '9') || c == '+' || c == '/';

    private static string? DecodeJsonAt(string clean, int from)
    {
        if (from >= clean.Length)
        {
            return null;
        }

        var segment = clean[from..];
        var remainder = segment.Length % 4;
        if (remainder != 0)
        {
            segment += new string('=', 4 - remainder);
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(segment))
                .TrimStart('\u0000', '\uFEFF', ' ', '\t', '\r', '\n');
            return decoded.StartsWith("{", StringComparison.Ordinal) ||
                   decoded.StartsWith("[", StringComparison.Ordinal)
                ? decoded
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static int FindImageEnd(byte[] bytes)
    {
        for (var i = 0; i + 8 <= bytes.Length; i++)
        {
            if (bytes[i] == 'I' && bytes[i + 1] == 'E' && bytes[i + 2] == 'N' && bytes[i + 3] == 'D')
            {
                return i + 8;
            }
        }
        for (var j = bytes.Length - 2; j >= 0; j--)
        {
            if (bytes[j] == 0xFF && bytes[j + 1] == 0xD9)
            {
                return j + 2;
            }
        }
        return -1;
    }

    private static async Task<string?> TryOfficialDecryptAsync(string subscriptionUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = new HttpClient(Ipv4FirstHttp.CreateHandler(), disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
            var url = DecryptEndpoint + Uri.EscapeDataString(subscriptionUrl);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var index = body.IndexOfAny(new[] { '{', '[' });
            if (index < 0)
            {
                return null;
            }
            var json = body[index..].TrimStart();
            return json.StartsWith("{", StringComparison.Ordinal) ||
                   json.StartsWith("[", StringComparison.Ordinal)
                ? json
                : null;
        }
        catch
        {
            return null;
        }
    }
}
