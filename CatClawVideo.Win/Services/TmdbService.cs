using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>TMDB 补全的影片资料（只在用户配置了 API Key 时启用，豆瓣仍是默认零配置来源）。</summary>
public sealed record TmdbDetails(
    string Title,
    string? Overview,
    string? Director,
    IReadOnlyList<CastCredit> Actors,
    string? PosterUrl);

/// <summary>
/// 可选 TMDB v3 资料补全。API Key 保存在设置页（AppPrefs.TmdbApiKey），
/// 请求走 api.themoviedb.org/3，中文优先，简介为空时回退英文。
/// </summary>
public static class TmdbService
{
    private static readonly HttpClient Http = new(Ipv4FirstHttp.CreateHandler())
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static readonly Dictionary<string, TmdbDetails?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static string CurrentKey => (AppPrefs.Current.TmdbApiKey ?? "").Trim();

    public static async Task<TmdbDetails?> LookupAsync(string title, int year)
    {
        var key = CurrentKey;
        title = (title ?? "").Trim();
        if (key.Length == 0 || title.Length == 0)
        {
            return null;
        }
        var cacheKey = $"{title}|{year}|{key.GetHashCode()}";
        lock (Gate)
        {
            if (Cache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }
        TmdbDetails? result = null;
        try
        {
            var (mediaType, id) = await FindAsync(key, title, year).ConfigureAwait(false);
            if (id > 0)
            {
                result = await FetchDetailsAsync(key, mediaType, id).ConfigureAwait(false);
                if (result is not null && string.IsNullOrWhiteSpace(result.Overview))
                {
                    var en = await FetchDetailsAsync(key, mediaType, id, "en-US").ConfigureAwait(false);
                    if (en is not null && !string.IsNullOrWhiteSpace(en.Overview))
                    {
                        result = result with { Overview = en.Overview };
                    }
                }
            }
        }
        catch
        {
            result = null;
        }
        lock (Gate)
        {
            if (Cache.Count > 128)
            {
                Cache.Clear();
            }
            Cache[cacheKey] = result;
        }
        return result;
    }

    private static async Task<(string mediaType, int id)> FindAsync(string key, string title, int year)
    {
        var query = Uri.EscapeDataString(title);
        var yearPart = year > 1900 ? $"&year={year}" : "";
        var url = $"https://api.themoviedb.org/3/search/multi?api_key={Uri.EscapeDataString(key)}&language=zh-CN&include_adult=false&query={query}";
        var json = await GetJsonAsync(url).ConfigureAwait(false);
        var results = json?["results"] as JsonArray;
        if (results is null || results.Count == 0)
        {
            // 带年份没命中时去掉年份再试一次
            if (yearPart.Length > 0)
            {
                return await FindAsync(key, title, 0).ConfigureAwait(false);
            }
            return ("movie", 0);
        }
        JsonNode? best = null;
        foreach (var node in results)
        {
            if (node is null) continue;
            var type = node["media_type"]?.GetValue<string>() ?? "";
            if (type is not ("movie" or "tv")) continue;
            var name = node["title"]?.GetValue<string>() ?? node["name"]?.GetValue<string>() ?? "";
            if (best is null)
            {
                best = node;
            }
            if (string.Equals(name.Trim(), title, StringComparison.OrdinalIgnoreCase))
            {
                best = node;
                break;
            }
        }
        if (best is null)
        {
            return ("movie", 0);
        }
        var bestType = best["media_type"]?.GetValue<string>() ?? "movie";
        var bestId = best["id"]?.GetValue<int>() ?? 0;
        return (bestType, bestId);
    }

    private static async Task<TmdbDetails?> FetchDetailsAsync(string key, string mediaType, int id,
        string language = "zh-CN")
    {
        var url = $"https://api.themoviedb.org/3/{mediaType}/{id}?api_key={Uri.EscapeDataString(key)}" +
                  $"&language={language}&append_to_response=credits";
        var json = await GetJsonAsync(url).ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }
        var title = json["title"]?.GetValue<string>() ?? json["name"]?.GetValue<string>() ?? "";
        var overview = json["overview"]?.GetValue<string>() ?? "";
        var posterPath = json["poster_path"]?.GetValue<string>();
        var poster = string.IsNullOrWhiteSpace(posterPath) ? null : "https://image.tmdb.org/t/p/w500" + posterPath;

        var directors = new List<string>();
        var actors = new List<CastCredit>();
        if (json["credits"] is JsonObject credits)
        {
            if (credits["crew"] is JsonArray crew)
            {
                foreach (var c in crew)
                {
                    var job = c?["job"]?.GetValue<string>() ?? "";
                    if (string.Equals(job, "Director", StringComparison.OrdinalIgnoreCase))
                    {
                        var name = c?["name"]?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(name) && !directors.Contains(name))
                        {
                            directors.Add(name);
                        }
                    }
                }
            }
            if (credits["cast"] is JsonArray cast)
            {
                foreach (var c in cast.Take(12))
                {
                    var name = c?["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var character = c?["character"]?.GetValue<string>();
                    var profile = c?["profile_path"]?.GetValue<string>();
                    var avatar = string.IsNullOrWhiteSpace(profile) ? null : "https://image.tmdb.org/t/p/w185" + profile;
                    actors.Add(new CastCredit(name, string.IsNullOrWhiteSpace(character) ? null : character, avatar, null));
                }
            }
        }
        return new TmdbDetails(title, string.IsNullOrWhiteSpace(overview) ? null : overview,
            directors.Count > 0 ? string.Join(" / ", directors) : null, actors, poster);
    }

    private static async Task<JsonNode?> GetJsonAsync(string url)
    {
        using var response = await Http.GetAsync(url).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonNode.Parse(text);
    }
}
