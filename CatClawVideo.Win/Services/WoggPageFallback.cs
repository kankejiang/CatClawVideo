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
/// 这里绕过 Cloud 的过滤，直接把详情页公开的网盘分享链接解析成线路。
/// 夸克分享的播放由 QuarkShareResolver 在点击播放时转存并取 HLS 直链，
/// 与手机端 TVBox 的 Quark 线路走同一套接口。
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
        @"<div class=""module-row-one"">.*?data-clipboard-text=""(?<url>https://pan\.(?:quark\.cn|baidu\.com)/[^""]+)""[^>]*>.*?<h4>(?<title>.*?)</h4>",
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
                    ExpandShareEpisodes(lines, film);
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
        var lines = new List<PlayLineDto>();

        foreach (Match match in PanRow.Matches(html))
        {
            var url = WebUtility.HtmlDecode(match.Groups["url"].Value.Trim());
            if (!seen.Add(url))
            {
                continue;
            }

            var title = Regex.Replace(match.Groups["title"].Value, "<.*?>", "").Trim();
            var episodeName = string.IsNullOrWhiteSpace(title) ? "打开网盘" : title;
            if (url.Contains("pan.quark.cn", StringComparison.OrdinalIgnoreCase))
            {
                // 玩偶的 jar 层 Cloud 会把同一个夸克分享映射成两条播放线路：
                // 夸克原画 / 夸克无限。桌面兜底也保留这两条，避免只显示一条。
                lines.Add(NewShareLine("夸克原画", url, episodeName));
                lines.Add(NewShareLine("夸克无限", url, episodeName));
            }
            else
            {
                lines.Add(NewShareLine("百度原画", url, episodeName));
                lines.Add(NewShareLine("百度无限", url, episodeName));
            }
        }

        return lines;
    }

    private static PlayLineDto NewShareLine(string name, string url, string episodeName)
        => new()
        {
            Name = name,
            Episodes = new List<EpisodeDto>
            {
                new() { Name = episodeName, Url = url },
            },
        };

    /// <summary>
    /// Wogg 的详情页一条线路通常对应一个网盘分享文件夹，而不是逐集链接
    /// （例如「恐怖收」是文件夹名）。如果详情元数据已经写明“更新至第 8 集”，
    /// 就按集数展开成 01…08；它们共享同一个分享 URL，播放时由
    /// QuarkShareResolver 的 episodeIndex 从网盘目录里挑对应文件。
    /// </summary>
    private static void ExpandShareEpisodes(List<PlayLineDto> lines, Film film)
    {
        if (lines.Count == 0 || film.Episodes <= 1)
        {
            return;
        }

        var target = film.Episodes;
        foreach (var line in lines)
        {
            if (line.Episodes.Count != 1)
            {
                continue;
            }
            var share = line.Episodes[0];
            if (!IsFolderShare(share.Url))
            {
                continue;
            }

            line.Episodes = Enumerable.Range(1, target)
                .Select(n => new EpisodeDto
                {
                    Name = n.ToString("00"),
                    Url = share.Url,
                })
                .ToList();
        }
    }

    private static bool IsFolderShare(string url)
        => url.Contains("pan.quark.cn/s/", StringComparison.OrdinalIgnoreCase)
           || url.Contains("pan.baidu.com/s/", StringComparison.OrdinalIgnoreCase)
           || url.Contains("pan.baidu.com/share/", StringComparison.OrdinalIgnoreCase);
}
