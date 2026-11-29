using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>
/// Wogg（玩偶）详情页的网页兜底解析。
///
/// 玩偶的 jar 详情走 Cloud 层：它先从详情页取出夸克/百度网盘分享链接，
/// 再要求对应网盘已有登录 Cookie 才把链接变成播放线路。桌面端没有夸克
/// 登录态时，Cloud 会把所有分享链接过滤掉，detailContent 就只剩元数据，
/// 页面显示“订阅源没有返回播放线路”。手机端登录过夸克，所以同一部片有线路。
///
/// 这里绕过 Cloud 的过滤，直接把详情页公开的网盘分享链接解析成线路，
/// 让桌面端至少能看到和手机端相同的线路入口；真正播放仍需要对应网盘登录。
/// </summary>
internal static class WoggPageFallback
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36";

    private static readonly Regex PanRow = new(
        @"data-clipboard-text=""(?<url>https://pan\.(?:quark\.cn|baidu\.com)/[^""]+)""[^>]*>.*?<h4>(?<title>.*?)</h4>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public static async Task<List<PlayLineDto>> TryLoadAsync(Film film, TvBoxSiteConfig site)
    {
        if (!IsWogg(site) || string.IsNullOrWhiteSpace(film.RealItemId))
        {
            return [];
        }

        var itemId = film.RealItemId.Trim();
        if (!itemId.StartsWith('/'))
        {
            itemId = "/" + itemId;
        }

        foreach (var host in Hosts(site))
        {
            try
            {
                var url = host.TrimEnd('/') + itemId;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                request.Headers.TryAddWithoutValidation("Referer", host.TrimEnd('/') + "/");
                using var response = await Http.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }
                var html = await response.Content.ReadAsStringAsync();
                if (html.Length < 500 || !html.Contains("data-clipboard-text", StringComparison.Ordinal))
                {
                    continue;
                }

                var lines = ParseLines(html);
                if (lines.Count > 0)
                {
                    return lines;
                }
            }
            catch
            {
                // 换下一个镜像
            }
        }

        return [];
    }

    private static bool IsWogg(TvBoxSiteConfig site)
        => string.Equals(site.ClassName, "Wogg", StringComparison.OrdinalIgnoreCase)
           || string.Equals(site.Key, "Wogg", StringComparison.OrdinalIgnoreCase)
           || site.Name.Contains("玩偶", StringComparison.Ordinal);

    private static List<string> Hosts(TvBoxSiteConfig site)
    {
        var hosts = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(site.ExtJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("site", out var siteNode) &&
                siteNode.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in siteNode.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var host = item.GetString()?.Trim() ?? "";
                        if (host.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            hosts.Add(host);
                        }
                    }
                }
            }
        }
        catch
        {
            // ext 不是 JSON 时使用公开镜像
        }

        hosts.Add("https://www.wogg.live");
        hosts.Add("https://woggpan.888484.xyz");
        hosts.Add("https://wogg.xxooo.cf");
        hosts.Add("https://woggpan.xxooo.cf");

        return hosts
            .Where(x => x.Length > 0)
            .Select(x => x.TrimEnd('/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<PlayLineDto> ParseLines(string html)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var quarkIndex = 0;
        var lines = new List<PlayLineDto>();

        foreach (Match match in PanRow.Matches(html))
        {
            var url = WebUtility.HtmlDecode(match.Groups["url"].Value.Trim());
            if (!seen.Add(url))
            {
                continue;
            }

            var title = Regex.Replace(match.Groups["title"].Value, "<.*?>", "").Trim();
            string lineName;
            string episodeName;
            if (url.Contains("pan.quark.cn", StringComparison.OrdinalIgnoreCase))
            {
                lineName = quarkIndex == 0 ? "夸克原画" : quarkIndex == 1 ? "夸克智" : $"夸克网盘 {quarkIndex + 1}";
                episodeName = string.IsNullOrWhiteSpace(title) ? "打开夸克网盘" : title;
                quarkIndex++;
            }
            else
            {
                lineName = "百度网盘";
                episodeName = string.IsNullOrWhiteSpace(title) ? "打开百度网盘" : title;
            }

            lines.Add(new PlayLineDto
            {
                Name = lineName,
                Episodes = new List<EpisodeDto>
                {
                    new() { Name = episodeName, Url = url },
                },
            });
        }

        return lines;
    }
}
