using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace CatClawVideo.Win.Services;

public enum AboutUpdateStatus
{
    UpToDate,
    Available,
    Unreachable,
}

public sealed record AboutUpdateResult(
    AboutUpdateStatus Status,
    string CurrentVersion,
    string LatestVersion,
    string? ReleaseUrl,
    string? Error);

/// <summary>
/// 关于页的轻量更新检查（与 Android About 行同语义）：
/// 成功才判断新旧；网络/解析失败返回 Unreachable，绝不说成「已是最新」。
/// 直连失败时回退与 Android 相同的 gh-proxy / ghfast / ghproxy 镜像。
/// </summary>
public static class AboutUpdateService
{
    public const string RepoUrl = "https://github.com/kankejiang/CatClawVideo";
    public const string ReleasesPageUrl = RepoUrl + "/releases";
    public const string LicenseUrl = RepoUrl + "/blob/master/LICENSE";
    public const string GroupUrl = "https://qm.qq.com/q/Fhu3IEzqa4";
    public const string QqChannelUrl = "https://pd.qq.com/s/5jcvxut102?b=5";
    private const string LatestApiUrl = "https://api.github.com/repos/kankejiang/CatClawVideo/releases/latest";

    private static readonly string[] Mirrors =
    {
        "",
        "https://gh-proxy.com/",
        "https://ghfast.top/",
        "https://ghproxy.net/",
    };

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CatClawVideo-Windows/" + CurrentVersion);
        return client;
    }

    public static string CurrentVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }

    public static string RuntimeLabel()
    {
        var os = Environment.OSVersion.Version;
        var name = os.Build >= 22000 ? "Windows 11" : $"Windows {os.Major}.{os.Minor}";
        return $"WinUI 3 · {name} (Build {os.Build})";
    }

    public static string Copyright(int? year = null) =>
        $"© 2024-{year ?? DateTime.Now.Year} CatClawVideo. All rights reserved.";

    public static string NormalizeVersion(string raw) =>
        raw.Trim().TrimStart('v', 'V').Trim();

    /// <summary>比较数字版本核心（忽略 -debug 等后缀）；大于 0 表示 latest 更新。</summary>
    public static int CompareVersions(string latest, string current)
    {
        static int[] Parts(string raw) =>
            NormalizeVersion(raw).Split('-')[0].Split('+')[0]
                .Split('.').Select(x => int.TryParse(x.Trim(), out var n) ? n : 0).ToArray();
        var a = Parts(latest);
        var b = Parts(current);
        for (var i = 0; i < Math.Max(Math.Max(a.Length, b.Length), 3); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public static async Task<AboutUpdateResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var current = CurrentVersion;
        string? lastError = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        foreach (var mirror in Mirrors)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, mirror + LatestApiUrl);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)response.StatusCode}";
                    continue;
                }
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
                var root = doc.RootElement;
                var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
                var latest = NormalizeVersion(tag);
                if (latest.Length == 0 || !latest.Any(char.IsDigit))
                {
                    lastError = "更新接口没有返回版本号";
                    continue;
                }
                var releaseUrl = root.TryGetProperty("html_url", out var html) ? html.GetString() : null;
                if (string.IsNullOrWhiteSpace(releaseUrl) || !releaseUrl.StartsWith("https://", StringComparison.Ordinal))
                    releaseUrl = ReleasesPageUrl + "/tag/v" + latest;
                return new AboutUpdateResult(
                    CompareVersions(latest, current) > 0 ? AboutUpdateStatus.Available : AboutUpdateStatus.UpToDate,
                    current,
                    latest,
                    releaseUrl,
                    null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = "连接超时";
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }
        return new AboutUpdateResult(AboutUpdateStatus.Unreachable, current, "", null, lastError ?? "无法连接更新源");
    }
}
