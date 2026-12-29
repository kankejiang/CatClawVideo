using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CatClawVideo.Win.Services;

/// <summary>一位演职员：姓名、角色名和豆瓣头像 URL。</summary>
public sealed record CastCredit(string Name, string? Character, string? AvatarUrl, string? DoubanId);

/// <summary>豆瓣移动端 celebrities 接口补齐的导演 / 演员（含真实头像与角色）。</summary>
public sealed record DoubanCredits(string Director, IReadOnlyList<CastCredit> Actors);

public sealed record DoubanWork(string Title, string? Year, string? Rating, string? Role, string? Subtype);

public sealed record DoubanCelebrityInfo(
    string Name,
    string? LatinName,
    string? Cover,
    IReadOnlyList<KeyValuePair<string, string>> Info,
    string? ShortInfo,
    IReadOnlyList<DoubanWork> Works);

/// <summary>
/// 订阅源通常只有播放线路，不带演职员。这里用豆瓣公开的 title suggest + celebrities
/// 接口补齐姓名、角色和演员头像（不依赖 API Key），并做「片名精确匹配 + 年份优先」。
/// 头像是 doubanio 图床，请求必须带 Referer，因此单独下载并缓存到本地。
/// </summary>
public static class DoubanCreditsService
{
    private const string BrowserUa =
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36";
    private const string Referer = "https://www.douban.com/";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
    };

    private static readonly ConcurrentDictionary<string, DoubanCredits> Cache = new();
    private static readonly ConcurrentDictionary<string, DoubanCelebrityInfo> CelebrityCache = new();

    public static async Task<DoubanCredits?> LookupAsync(string title, int year)
    {
        var clean = (title ?? "").Trim();
        if (clean.Length == 0) return null;
        var key = $"{clean}|{year}";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        var suggestUrl = "https://movie.douban.com/j/subject_suggest?q=" +
                         Uri.EscapeDataString(clean);
        var suggest = await GetAsync(suggestUrl);
        if (suggest is null) return null;

        string? subjectId = null;
        try
        {
            using var doc = JsonDocument.Parse(suggest);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var normalized = NormalizeTitle(clean);
            foreach (var node in doc.RootElement.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object) continue;
                var candidateTitle = node.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "";
                if (NormalizeTitle(candidateTitle) != normalized) continue;
                var candidateYear = ParseYear(node);
                if (year > 0 && candidateYear > 0 && candidateYear != year) continue;
                subjectId = node.TryGetProperty("id", out var id) ? (id.GetString() ?? "").Trim() : "";
                if (subjectId.Length > 0) break;
            }
        }
        catch
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(subjectId)) return null;

        // 移动端 celebrities 比 subject_abstract 多头像和角色；Referer 必须是该条目页。
        var celebritiesXml = await GetAsync(
            "https://m.douban.com/rexxar/api/v2/movie/" + Uri.EscapeDataString(subjectId) +
            "/celebrities?start=0&count=100",
            "https://movie.douban.com/subject/" + Uri.EscapeDataString(subjectId) + "/");
        if (celebritiesXml is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(celebritiesXml);
                var actors = ReadCast(doc.RootElement, "actors");
                var directors = ReadNames(doc.RootElement, "directors");
                if (actors.Count > 0 || directors.Count > 0)
                {
                    var result = new DoubanCredits(string.Join(" / ", directors), actors);
                    Cache[key] = result;
                    return result;
                }
            }
            catch
            {
                // fall through to name-only fallback
            }
        }

        var abstractJson = await GetAsync(
            "https://movie.douban.com/j/subject_abstract?subject_id=" + Uri.EscapeDataString(subjectId));
        if (abstractJson is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(abstractJson);
            if (!doc.RootElement.TryGetProperty("subject", out var subject) ||
                subject.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var actorNames = ReadNames(subject, "actors");
            var directors = ReadNames(subject, "directors");
            if (actorNames.Count == 0 && directors.Count == 0) return null;
            var fallback = new DoubanCredits(
                string.Join(" / ", directors),
                actorNames.Select(n => new CastCredit(n, null, null, null)).ToList());
            Cache[key] = fallback;
            return fallback;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下载并缓存豆瓣演职员头像；返回本地文件路径，失败返回 null。</summary>
    public static async Task<string?> CacheAvatarAsync(string avatarUrl)
    {
        if (string.IsNullOrWhiteSpace(avatarUrl)) return null;
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo",
                "avatars");
            Directory.CreateDirectory(dir);
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(avatarUrl))).ToLowerInvariant();
            var path = Path.Combine(dir, "douban-" + hash + ".jpg");
            if (File.Exists(path) && new FileInfo(path).Length > 1200) return path;

            using var request = new HttpRequestMessage(HttpMethod.Get, avatarUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            request.Headers.TryAddWithoutValidation("Referer", Referer);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length < 1200) return null;
            await File.WriteAllBytesAsync(path, bytes);
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> GetAsync(string url, string referer = Referer)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            request.Headers.TryAddWithoutValidation("Referer", referer);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsStringAsync();
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<CastCredit> ReadCast(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<CastCredit>();
        }
        var list = new List<CastCredit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in array.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object) continue;
            var name = Str(node, "name");
            if (name.Length == 0 || !seen.Add(name)) continue;
            var character = Str(node, "character");
            if (character == "演员") character = "";
            string? avatar = null;
            if (node.TryGetProperty("avatar", out var avatarNode) &&
                avatarNode.ValueKind == JsonValueKind.Object)
            {
                avatar = FirstNonEmpty(avatarNode, "large", "normal");
            }
            var doubanId = Str(node, "id");
            list.Add(new CastCredit(
                name,
                character.Length == 0 ? null : character,
                avatar,
                doubanId.Length == 0 ? null : doubanId));
        }
        return list;
    }

    /// <summary>演员弹窗用：影人详情 + 代表作品；失败返回 null。</summary>
    public static async Task<DoubanCelebrityInfo?> LookupCelebrityAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (CelebrityCache.TryGetValue(id, out var cached)) return cached;
        try
        {
            var referer = "https://movie.douban.com/celebrity/" + Uri.EscapeDataString(id) + "/";
            var profileJson = await GetAsync(
                "https://m.douban.com/rexxar/api/v2/celebrity/" + Uri.EscapeDataString(id),
                referer);
            if (profileJson is null) return null;
            using var doc = JsonDocument.Parse(profileJson);
            var root = doc.RootElement;
            var name = Str(root, "title");
            if (name.Length == 0) return null;
            var latin = Str(root, "latin_title");
            string? cover = null;
            if (root.TryGetProperty("cover", out var coverNode) &&
                coverNode.ValueKind == JsonValueKind.Object)
            {
                cover = FirstNonEmpty(coverNode, "large", "normal");
            }
            var info = new List<KeyValuePair<string, string>>();
            string? shortInfo = null;
            if (root.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Object)
            {
                if (extra.TryGetProperty("info", out var infoNode) &&
                    infoNode.ValueKind == JsonValueKind.Array)
                {
                    foreach (var pair in infoNode.EnumerateArray())
                    {
                        if (pair.ValueKind != JsonValueKind.Array) continue;
                        var values = pair.EnumerateArray()
                            .Where(v => v.ValueKind == JsonValueKind.String)
                            .Select(v => v.GetString()?.Trim() ?? "")
                            .Where(v => v.Length > 0)
                            .ToList();
                        if (values.Count >= 2) info.Add(new(values[0], values[1]));
                    }
                }
                if (extra.TryGetProperty("short_info", out var shortNode))
                {
                    var text = shortNode.ValueKind == JsonValueKind.String
                        ? (shortNode.GetString() ?? "").Trim()
                        : "";
                    if (text.Length > 0) shortInfo = text;
                }
            }
            var works = await FetchCelebrityWorksAsync(id, referer);
            var result = new DoubanCelebrityInfo(
                name,
                latin.Length == 0 ? null : latin,
                cover,
                info,
                shortInfo,
                works);
            CelebrityCache[id] = result;
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<DoubanWork>> FetchCelebrityWorksAsync(string id, string referer)
    {
        var json = await GetAsync(
            "https://m.douban.com/rexxar/api/v2/celebrity/" + Uri.EscapeDataString(id) +
            "/works?start=0&count=12",
            referer);
        if (json is null) return Array.Empty<DoubanWork>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("works", out var works) ||
                works.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<DoubanWork>();
            }
            var list = new List<DoubanWork>();
            foreach (var node in works.EnumerateArray())
            {
                if (!node.TryGetProperty("work", out var work) ||
                    work.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var title = Str(work, "title");
                if (title.Length == 0) continue;
                var year = Str(work, "year");
                var rating = "";
                if (work.TryGetProperty("rating", out var ratingNode) &&
                    ratingNode.ValueKind == JsonValueKind.Object &&
                    ratingNode.TryGetProperty("value", out var valueNode) &&
                    JsonNum.TryGetDouble(valueNode, out var ratingValue) &&
                    ratingValue > 0)
                {
                    rating = ratingValue.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                }
                var role = "";
                if (node.TryGetProperty("roles", out var rolesNode) &&
                    rolesNode.ValueKind == JsonValueKind.Array)
                {
                    role = rolesNode.EnumerateArray()
                        .Where(v => v.ValueKind == JsonValueKind.String)
                        .Select(v => v.GetString()?.Trim() ?? "")
                        .FirstOrDefault(v => v.Length > 0) ?? "";
                }
                var subtype = Str(work, "subtype");
                list.Add(new DoubanWork(
                    title,
                    year.Length == 0 ? null : year,
                    rating.Length == 0 ? null : rating,
                    role.Length == 0 ? null : role,
                    subtype.Length == 0 ? null : subtype));
            }
            return list;
        }
        catch
        {
            return Array.Empty<DoubanWork>();
        }
    }

    private static IReadOnlyList<string> ReadNames(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }
        var names = new List<string>();
        foreach (var node in array.EnumerateArray())
        {
            string? name = null;
            if (node.ValueKind == JsonValueKind.String)
            {
                name = node.GetString()?.Trim();
            }
            else if (node.ValueKind == JsonValueKind.Object &&
                     node.TryGetProperty("name", out var n))
            {
                name = n.GetString()?.Trim();
            }
            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
        }
        return names;
    }

    private static string? FirstNonEmpty(JsonElement node, params string[] properties)
    {
        foreach (var property in properties)
        {
            if (node.TryGetProperty(property, out var value))
            {
                var text = value.ValueKind == JsonValueKind.String
                    ? value.GetString()?.Trim()
                    : null;
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
        }
        return null;
    }

    private static string Str(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? "").Trim()
            : "";

    private static int ParseYear(JsonElement node)
    {
        if (!node.TryGetProperty("year", out var value)) return 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt32(out var n) ? n : 0,
            JsonValueKind.String => int.TryParse(value.GetString(), out var n) ? n : 0,
            _ => 0,
        };
    }

    private static string NormalizeTitle(string raw) =>
        (raw ?? "")
            .Replace(" ", "")
            .Replace("\u3000", "")
            .Replace('（', '(')
            .Replace('）', ')')
            .Replace('：', ':')
            .Trim();
}
