using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using QRCoder;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 夸克网盘扫码登录：直接走夸克网页版的二维码协议，不依赖 TVBox 的
/// Guard 加密实现（桌面 JavaBridge 的 Guard 解密入口目前返回空）。
///
/// 登录成功后 Cookie 以明文保存在本机，供 Wogg 兜底线路和网盘设置卡片使用。
/// </summary>
public static class QuarkLoginService
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/139.0.0.0 Safari/537.36";

    private static readonly HttpClient Http = CreateClient();

    public static string CookiePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(root, "CatClawVideo", "cloud");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "quark-cookie.json");
        }
    }

    public static QuarkLoginSession Start()
    {
        var requestId = Guid.NewGuid().ToString();
        var url = "https://uop.quark.cn/cas/ajax/getTokenForQrcodeLogin" +
                  "?client_id=532&v=1.2&request_id=" + Uri.EscapeDataString(requestId);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        using var response = Http.Send(request);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        if (doc.RootElement.TryGetProperty("status", out var status) && status.GetInt32() != 2000000)
        {
            throw new InvalidOperationException("夸克没有返回登录 token");
        }
        var token = doc.RootElement.GetProperty("data").GetProperty("members").GetProperty("token").GetString();
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("夸克登录 token 为空");
        }

        var qrUrl = "https://su.quark.cn/4_eMHBJ?" + BuildQuery(new Dictionary<string, string>
        {
            ["token"] = token,
            ["client_id"] = "532",
            ["ssb"] = "weblogin",
            ["uc_param_str"] = "",
            ["uc_biz_str"] = "S:custom|OPT:SAREA@0|OPT:IMMERSIVE@1|OPT:BACK_BTN_STYLE@0",
        });
        return new QuarkLoginSession(token, requestId, qrUrl, DateTimeOffset.Now);
    }

    public static byte[] CreateQrPng(string content, int pixelsPerModule = 10)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data);
        return png.GetGraphic(pixelsPerModule);
    }

    public static async Task<QuarkPollResult> PollAsync(QuarkLoginSession session, CancellationToken ct)
    {
        if (DateTimeOffset.Now - session.CreatedAt > TimeSpan.FromMinutes(3))
        {
            return QuarkPollResult.Expired;
        }

        var url = "https://uop.quark.cn/cas/ajax/getServiceTicketByQrcodeToken" +
                  "?client_id=532&v=1.2&token=" + Uri.EscapeDataString(session.Token) +
                  "&request_id=" + Uri.EscapeDataString(Guid.NewGuid().ToString());
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            return QuarkPollResult.Waiting;
        }
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var status = doc.RootElement.TryGetProperty("status", out var s) ? s.GetInt32() : 0;
        if (status == 2000000)
        {
            var ticket = doc.RootElement.GetProperty("data").GetProperty("members").GetProperty("service_ticket").GetString();
            return string.IsNullOrWhiteSpace(ticket)
                ? QuarkPollResult.Waiting
                : QuarkPollResult.Scanned(ticket);
        }
        return status switch
        {
            50004002 => QuarkPollResult.Expired,
            _ => QuarkPollResult.Waiting,
        };
    }

    /// <summary>用 service_ticket 换 pan.quark.cn 的登录 Cookie。</summary>
    public static async Task<QuarkAccount> CompleteAsync(string serviceTicket, CancellationToken ct)
    {
        var cookies = new CookieContainer();
        using var handler = new HttpClientHandler
        {
            CookieContainer = cookies,
            UseCookies = true,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(35) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");

        var url = "https://pan.quark.cn/account/info?st=" + Uri.EscapeDataString(serviceTicket) + "&lw=scan";
        using var response = await client.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("夸克账号信息读取失败：" + Short(body));
        }

        var cookieHeader = BuildCookieHeader(cookies);
        if (string.IsNullOrWhiteSpace(cookieHeader))
        {
            throw new InvalidOperationException("夸克登录成功，但没有拿到 Cookie");
        }

        var nickname = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            var data = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;
            nickname = FirstString(data, "nickname", "nick_name", "name");
        }
        catch
        {
            // 账号信息结构变化不影响登录
        }

        var account = new QuarkAccount(cookieHeader, nickname, DateTimeOffset.Now);
        Save(account);
        return account;
    }

    public static QuarkAccount? Load()
    {
        try
        {
            if (!File.Exists(CookiePath))
            {
                return null;
            }
            var account = JsonSerializer.Deserialize<QuarkAccount>(File.ReadAllText(CookiePath, Encoding.UTF8));
            return string.IsNullOrWhiteSpace(account?.Cookie) ? null : account;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(QuarkAccount account)
    {
        File.WriteAllText(CookiePath, JsonSerializer.Serialize(account, new JsonSerializerOptions
        {
            WriteIndented = true,
        }), Encoding.UTF8);
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(CookiePath))
            {
                File.Delete(CookiePath);
            }
        }
        catch
        {
        }
    }

    public static async Task<QuarkAccount?> ValidateAsync(QuarkAccount account, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://pan.quark.cn/account/info");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Cookie", account.Cookie);
            using var response = await Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var data = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;
            var nickname = FirstString(data, "nickname", "nick_name", "name");
            var refreshed = account with
            {
                DisplayName = string.IsNullOrWhiteSpace(nickname) ? account.DisplayName : nickname,
                VerifiedAt = DateTimeOffset.Now,
            };
            Save(refreshed);
            return refreshed;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> GetCookieAsync()
    {
        var account = Load();
        if (account is null)
        {
            return null;
        }
        var valid = await ValidateAsync(account, CancellationToken.None);
        return valid?.Cookie;
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    private static string BuildCookieHeader(CookieContainer container)
    {
        var pairs = new List<(string Name, string Value, int DomainLength)>();
        foreach (var uri in new[]
        {
            new Uri("https://pan.quark.cn/"),
            new Uri("https://drive-pc.quark.cn/"),
            new Uri("https://uop.quark.cn/"),
        })
        {
            foreach (Cookie cookie in container.GetCookies(uri))
            {
                pairs.Add((cookie.Name, cookie.Value, cookie.Domain.Length));
            }
        }
        // 同一个 Cookie 名可能同时出现在 .quark.cn 和 pan.quark.cn，保留域更具体的那一份。
        return string.Join("; ", pairs
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.DomainLength).First())
            .Select(x => $"{x.Name}={x.Value}"));
    }

    private static string BuildQuery(Dictionary<string, string> values)
        => string.Join("&", values.Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value)));

    private static string FirstString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? "";
            }
        }
        return "";
    }

    private static string Short(string text)
        => text.Length <= 160 ? text : text[..160] + "…";
}

public sealed record QuarkLoginSession(string Token, string RequestId, string QrUrl, DateTimeOffset CreatedAt);

public sealed record QuarkAccount(string Cookie, string DisplayName, DateTimeOffset SavedAt)
{
    public DateTimeOffset VerifiedAt { get; init; } = SavedAt;
}

public enum QuarkPollState
{
    Waiting,
    Scanned,
    Expired,
}

public sealed record QuarkPollResult(QuarkPollState State, string? ServiceTicket = null)
{
    public static QuarkPollResult Waiting { get; } = new(QuarkPollState.Waiting);
    public static QuarkPollResult Expired { get; } = new(QuarkPollState.Expired);
    public static QuarkPollResult Scanned(string ticket) => new(QuarkPollState.Scanned, ticket);
}
