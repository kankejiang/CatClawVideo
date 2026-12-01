using System.Net;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>在线字幕搜索结果。</summary>
public sealed class SubtitleResult
{
    public string Title { get; init; } = "";
    public string Path { get; init; } = "";
    public string Detail { get; init; } = "";
}

/// <summary>
/// 在线字幕：移植 Android <c>SubtitleSearch</c> 的 assrt.net 约定
/// （搜索页 → 字幕包页 → 下载链接）。
/// <para>assrt 的整包是 <c>.rar</c>，Windows 没有内置解压；本期只自动使用直接给出
/// <c>.srt/.ass/.ssa/.vtt</c> 的结果，RAR 包会明确提示“请手动挂载”，而不是假装成功。
/// 本地字幕挂载始终可用（播放器菜单 → 挂载本地字幕）。</para>
/// </summary>
public static class SubtitleService
{
    private const string SearchEndpoint = "https://secure.assrt.net/sub/?searchword=";
    private const string Referer = "https://secure.assrt.net/";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", Referer);
        return client;
    }

    private static string CacheDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "subtitles");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>按片名找一条可直接使用的字幕（找不到返回 null）。</summary>
    public static async Task<SubtitleResult?> FindAsync(string title, double durationSeconds)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }
        var results = await SearchAsync(title).ConfigureAwait(false);
        foreach (var item in results.Take(4))
        {
            if (IsDirectSubtitle(item.Path))
            {
                var saved = await DownloadAsync(item.Path, item.Title).ConfigureAwait(false);
                if (saved is not null)
                {
                    return new SubtitleResult { Title = item.Title, Path = saved, Detail = "assrt" };
                }
            }
        }
        return null;
    }

    /// <summary>搜索 assrt，返回字幕包列表（名称 + 页面/下载地址）。</summary>
    public static async Task<List<SubtitleResult>> SearchAsync(string keyword)
    {
        var list = new List<SubtitleResult>();
        try
        {
            var url = SearchEndpoint + Uri.EscapeDataString(keyword);
            var html = await Http.GetStringAsync(url).ConfigureAwait(false);
            // 结果项：<a href="/sub/12345.html" ...>片名</a>
            foreach (Match m in Regex.Matches(html,
                         "href=\"(/sub/\\d+\\.html)\"[^>]*>(?<name>[^<]{1,120})</a>",
                         RegexOptions.IgnoreCase).Cast<Match>().Take(8))
            {
                var name = WebUtility.HtmlDecode(m.Groups["name"].Value).Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                list.Add(new SubtitleResult
                {
                    Title = name,
                    Path = "https://secure.assrt.net" + m.Groups[1].Value,
                    Detail = "字幕包",
                });
            }
        }
        catch
        {
            // 站点不可达 / 反爬：返回空表，调用方给「手动挂载」提示
        }
        return list;
    }

    private static bool IsDirectSubtitle(string url)
    {
        var lower = url.ToLowerInvariant();
        return lower.EndsWith(".srt") || lower.EndsWith(".ass") ||
               lower.EndsWith(".ssa") || lower.EndsWith(".vtt");
    }

    private static async Task<string?> DownloadAsync(string url, string title)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            if (bytes.Length < 64)
            {
                return null;
            }
            var ext = Path.GetExtension(new Uri(url).AbsolutePath);
            if (ext.Length == 0)
            {
                ext = ".srt";
            }
            var safe = Regex.Replace(title, "[\\\\/:*?\"<>|]", "_");
            if (safe.Length > 60)
            {
                safe = safe[..60];
            }
            var path = Path.Combine(CacheDir(), $"{safe}{ext}");
            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
            return path;
        }
        catch
        {
            return null;
        }
    }
}
