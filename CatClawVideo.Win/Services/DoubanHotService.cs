using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CatClawVideo.Win.Services;

/// <summary>豆瓣公开榜单的一条年度热门（对齐安卓 DoubanApi.HotVideo）。</summary>
public sealed record DoubanHotVideo(string Title, string Rate, string Url, string? PosterPath);

/// <summary>
/// 豆瓣年度热门（对齐安卓 DoubanApi.yearlyHot）：按天内存缓存 + 本机海报缓存。
/// 豆瓣图床无 Referer 会返回 418，下载海报时必须同时带 Referer 与浏览器 UA。
/// </summary>
public static class DoubanHotService
{
    private const string BrowserUa =
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36";
    private const string Referer = "https://www.douban.com/";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static string _day = "";
    private static IReadOnlyList<DoubanHotVideo> _cache = Array.Empty<DoubanHotVideo>();

    public static async Task<IReadOnlyList<DoubanHotVideo>> YearlyHotAsync()
    {
        var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (_day == today && _cache.Count > 0) return _cache;
        try
        {
            var year = DateTime.Now.Year;
            var url = "https://movie.douban.com/j/new_search_subjects?sort=U&range=0,10&tags=&playable=1&start=0&year_range=" +
                      $"{year},{year}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            request.Headers.TryAddWithoutValidation("Referer", Referer);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return _cache;
            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                return _cache;
            }
            var items = new List<DoubanHotVideo>();
            foreach (var node in data.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object) continue;
                var title = node.TryGetProperty("title", out var t) ? (t.GetString() ?? "").Trim() : "";
                if (title.Length == 0) continue;
                var rate = node.TryGetProperty("rate", out var r) ? (r.GetString() ?? "").Trim() : "";
                var cover = node.TryGetProperty("cover", out var c) ? (c.GetString() ?? "").Trim() : "";
                var subjectUrl = node.TryGetProperty("url", out var u) ? (u.GetString() ?? "").Trim() : "";
                var poster = cover.Length > 0 ? await DownloadPosterAsync(cover) : null;
                items.Add(new DoubanHotVideo(title, rate, subjectUrl, poster));
            }
            if (items.Count > 0)
            {
                _cache = items;
                _day = today;
            }
            return _cache;
        }
        catch
        {
            return _cache;
        }
    }

    private static string PosterDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "posters");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<string?> DownloadPosterAsync(string url)
    {
        try
        {
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
            var path = Path.Combine(PosterDir(), "douban-" + hash + ".jpg");
            if (!File.Exists(path) || new FileInfo(path).Length < 1200)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
                request.Headers.TryAddWithoutValidation("Referer", Referer);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode) return null;
                var bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length < 1200) return null;
                await File.WriteAllBytesAsync(path, bytes);
            }
            return path;
        }
        catch
        {
            return null;
        }
    }
}
