using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

public sealed class RealHomeResult
{
    public string SiteKey { get; init; } = "";
    public string SiteName { get; init; } = "";
    public int TotalSites { get; init; }
    public string? ActiveCategory { get; init; }
    public string ActiveCategoryId { get; init; } = "";
    public List<CategoryDto> Categories { get; init; } = new();
    public List<Film> Films { get; init; } = new();
    public string? Warning { get; init; }
}

/// <summary>
/// y456y 的 type=3 站点真实数据适配。首页与详情走同一个 JavaBridge，
/// 演示页仍可回退；真实片源失败时不会把应用变空。
/// </summary>
public static class RealCatalogService
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static readonly string[] FallbackPosters =
    {
        "poster-night.jpg", "poster-spring.jpg", "poster-orbit.jpg", "poster-letter.jpg",
        "poster-deep.jpg", "poster-market.jpg", "poster-field.jpg",
    };

    private static string PosterDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "posters");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static async Task<RealHomeResult> LoadHomeAsync(string? siteKey = null, bool allowFallback = true, string? categoryId = null)
    {
        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, siteKey) ??
                   throw new InvalidOperationException("y456y 配置里没有可用站点");

        var runtime = TvBoxRuntime.Instance;
        Exception? lastError = null;
        var candidates = allowFallback
            ? Candidates(config, site)
            : Enumerable.Repeat(site, 1);
        foreach (var candidate in candidates)
        {
            try
            {
                await runtime.LoadSiteAsync(candidate);
                var home = await runtime.CallAsync(candidate.Key, "homeContent", true);
                var homeDoc = ParseObject(home);
                var categories = ReadCategories(homeDoc);
                CategoryRow? chosen = null;
                var all = new List<JsonElement>();

                if (!string.IsNullOrWhiteSpace(categoryId))
                {
                    chosen = categories.FirstOrDefault(x => string.Equals(x.Id, categoryId, StringComparison.OrdinalIgnoreCase))
                             ?? throw new InvalidOperationException("订阅源里没有这个分类");
                    await LoadCategoryPageAsync(runtime, candidate, chosen, all);
                }
                else
                {
                    if (homeDoc.ValueKind == JsonValueKind.Object &&
                        homeDoc.TryGetProperty("list", out var homeList) && homeList.ValueKind == JsonValueKind.Array)
                    {
                        all.AddRange(homeList.EnumerateArray());
                    }
                    if (all.Count == 0 && categories.Count > 0)
                    {
                        chosen = categories[0];
                        await LoadCategoryPageAsync(runtime, candidate, chosen, all);
                    }
                }

                var films = all.Take(30)
                    .Select((item, index) => MapFilm(candidate, chosen?.Name ?? "", item, index))
                    .ToList();
                if (films.Count > 0)
                {
                    await DownloadPostersAsync(films);
                    TvBoxConfigService.SelectedKey = candidate.Key;
                    return new RealHomeResult
                    {
                        SiteKey = candidate.Key,
                        SiteName = candidate.CleanName,
                        TotalSites = config.Sites.Count,
                        ActiveCategory = chosen?.Name,
                        ActiveCategoryId = chosen?.Id ?? "",
                        Categories = categories
                            .Where(x => !string.IsNullOrWhiteSpace(x.Id))
                            .Select(x => new CategoryDto
                            {
                                Id = x.Id,
                                Name = string.IsNullOrWhiteSpace(x.Name) ? x.Id : x.Name,
                            })
                            .ToList(),
                        Films = films,
                    };
                }
                lastError = new InvalidOperationException($"{candidate.CleanName} 首页没有条目");
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException($"y456y 真实片源不可用：{lastError?.Message ?? "没有可用站点"}");
    }

    public static Task<RealHomeResult> LoadCategoryAsync(string siteKey, string categoryId)
        => LoadHomeAsync(siteKey, allowFallback: false, categoryId: categoryId);

    private static async Task LoadCategoryPageAsync(
        TvBoxRuntime runtime,
        TvBoxSiteConfig site,
        CategoryRow category,
        List<JsonElement> into)
    {
        var raw = await runtime.CallAsync(site.Key, "categoryContent", category.Id, "1", true, new { });
        var doc = ParseObject(raw);
        if (doc.ValueKind == JsonValueKind.Object &&
            doc.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            into.AddRange(list.EnumerateArray());
        }
    }

    public static async Task LoadDetailAsync(Film film)
    {
        if (!film.IsReal || string.IsNullOrWhiteSpace(film.RealSiteKey) || string.IsNullOrWhiteSpace(film.RealItemId))
        {
            return;
        }
        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, film.RealSiteKey)
                   ?? throw new InvalidOperationException("找不到详情所属站点");
        var runtime = TvBoxRuntime.Instance;
        await runtime.LoadSiteAsync(site);
        var raw = await runtime.CallAsync(site.Key, "detailContent", new object?[] { film.RealItemId });
        var doc = ParseObject(raw);
        if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            film.PlayNote = "详情接口没有返回内容";
            return;
        }
        var item = list[0];
        film.Description = FirstNonEmpty(GetString(item, "vod_content"), film.Description);
        film.Director = FirstNonEmpty(GetString(item, "vod_director"), film.Director);
        film.Cast = FirstNonEmpty(GetString(item, "vod_actor"), film.Cast);
        film.Region = FirstNonEmpty(GetString(item, "vod_area"), film.Region);
        film.Year = ParseYear(FirstNonEmpty(GetString(item, "vod_year"), film.Year.ToString()));
        film.Note = FirstNonEmpty(GetString(item, "vod_remarks"), film.Note);

        var from = GetString(item, "vod_play_from");
        var urls = GetString(item, "vod_play_url");
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(urls))
        {
            from = film.RawPlayFrom;
            urls = film.RawPlayUrl;
        }
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(urls))
        {
            // Wogg 的 jar 详情在 Cloud 层会筛掉没有登录态的网盘分享，导致桌面端
            // 明明网页有夸克/百度链接却返回空线路；这里直接读详情页兜底。
            var woggFallback = await WoggPageFallback.TryLoadAsync(film, site);
            if (woggFallback.Count > 0)
            {
                film.PlayLines = woggFallback;
                film.LineName = woggFallback[0].Name;
                film.Episodes = Math.Max(film.Episodes, woggFallback[0].Episodes.Count);
                film.PlayNote = null;
                return;
            }
            film.PlayNote = string.Equals(site.ClassName, "Wogg", StringComparison.OrdinalIgnoreCase)
                ? "玩偶网页有网盘分享，但桌面没有夸克/百度网盘登录态"
                : "订阅源没有返回播放线路";
            return;
        }


        var lines = new List<PlayLineDto>();
        var fromParts = from.Split("$$$", StringSplitOptions.RemoveEmptyEntries);
        var urlParts = urls.Split("$$$", StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < Math.Min(fromParts.Length, urlParts.Length); i++)
        {
            var line = new PlayLineDto { Name = fromParts[i].Trim() };
            foreach (var episode in urlParts[i].Split("#", StringSplitOptions.RemoveEmptyEntries))
            {
                var cut = episode.IndexOf('$');
                var name = cut >= 0 ? episode[..cut] : $"第 {line.Episodes.Count + 1} 集";
                var url = cut >= 0 ? episode[(cut + 1)..] : episode;
                if (!string.IsNullOrWhiteSpace(url))
                {
                    line.Episodes.Add(new EpisodeDto { Name = name.Trim(), Url = url.Trim() });
                }
            }
            if (line.Episodes.Count > 0)
            {
                lines.Add(line);
            }
        }

        film.PlayLines = lines;
        film.Episodes = lines.Count == 0 ? 0 : lines.Max(x => x.Episodes.Count);
        film.LineName = lines.FirstOrDefault()?.Name ?? "";
        film.PlayNote = lines.Count == 0 ? "订阅源没有可播放线路" : null;
    }

    public static async Task<PlayInfoDto> ResolvePlayAsync(Film film, int lineIndex, int episodeIndex)
    {
        if (!film.IsReal)
        {
            return new PlayInfoDto { Title = film.Title, Note = "演示片源没有真实播放地址" };
        }
        if (film.PlayLines.Count == 0)
        {
            return new PlayInfoDto { Title = film.Title, Note = film.PlayNote ?? "片源没有播放线路" };
        }
        var line = film.PlayLines[Math.Clamp(lineIndex, 0, film.PlayLines.Count - 1)];
        if (line.Episodes.Count == 0)
        {
            return new PlayInfoDto { Title = film.Title, Note = "线路没有选集" };
        }
        var episode = line.Episodes[Math.Clamp(episodeIndex, 0, line.Episodes.Count - 1)];
        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, film.RealSiteKey)
                   ?? throw new InvalidOperationException("找不到播放所属站点");
        var runtime = TvBoxRuntime.Instance;
        await runtime.LoadSiteAsync(site);
        var raw = await runtime.CallAsync(site.Key, "playerContent", line.Name, episode.Url, config.VipFlags);
        var doc = ParseObject(raw);
        if (doc.ValueKind != JsonValueKind.Object)
        {
            return new PlayInfoDto { Title = film.Title, Note = "playerContent 返回空内容" };
        }
        var url = GetString(doc, "url");
        if (string.IsNullOrWhiteSpace(url))
        {
            var reason = FirstNonEmpty(GetString(doc, "msg"), "playerContent 没有返回 url");
            if (line.Name.Contains("夸克", StringComparison.Ordinal) ||
                episode.Url.Contains("pan.quark.cn", StringComparison.OrdinalIgnoreCase))
            {
                reason = "夸克网盘线路需要桌面端登录夸克账号（手机端已登录，桌面目前没有登录态）";
            }
            return new PlayInfoDto
            {
                Title = film.Title,
                Note = reason,
            };
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (doc.TryGetProperty("header", out var header))
        {
            if (header.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in header.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String)
                    {
                        headers[p.Name] = p.Value.GetString() ?? "";
                    }
                }
            }
            else if (header.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(header.GetString()))
            {
                try
                {
                    using var hd = JsonDocument.Parse(header.GetString()!);
                    foreach (var p in hd.RootElement.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String)
                        {
                            headers[p.Name] = p.Value.GetString() ?? "";
                        }
                    }
                }
                catch
                {
                }
            }
        }
        return new PlayInfoDto
        {
            Title = film.Title,
            Url = url,
            Headers = headers,
            Referer = headers.TryGetValue("Referer", out var r) ? r : null,
            UserAgent = headers.TryGetValue("User-Agent", out var u) ? u : null,
        };
    }

    public static Film CreateTestSignal()
    {
        return new Film
        {
            Id = "test-signal",
            Title = "放映机自检",
            En = "TEST SIGNAL",
            Year = 2026,
            Kind = "测试",
            KindEn = "SIGNAL",
            Region = "本地",
            Language = "无",
            Duration = "10 分钟",
            Episodes = 0,
            CurrentEpisode = 1,
            Genres = "测试 / HLS",
            Quote = "先确认放映机是亮的，再谈片源。",
            Description = "用于验证 libmpv 播放链路的公开 HLS 测试信号（Big Buck Bunny）。它不属于 y456y 片源。",
            Director = "CatClaw",
            Writer = "CatClaw",
            Cast = "测试卡",
            Note = "HLS · 公开测试流",
            PosterFile = "poster-night.jpg",
            BackdropFile = "hero-night.jpg",
            SourceName = "放映机自检",
            PlayLines = new List<PlayLineDto>
            {
                new()
                {
                    Name = "HLS 测试信号",
                    Episodes = new List<EpisodeDto>
                    {
                        new() { Name = "Big Buck Bunny", Url = "https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8" },
                    },
                },
            },
        };
    }

    private static IEnumerable<TvBoxSiteConfig> Candidates(TvBoxConfigDoc config, TvBoxSiteConfig first)
    {
        yield return first;
        foreach (var key in new[] { "FishMuou", "Libvio", "Wogg", "DianYingYunJi", "ShuangXing" })
        {
            var found = config.Sites.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            if (found is not null && !string.Equals(found.Key, first.Key, StringComparison.OrdinalIgnoreCase))
            {
                yield return found;
            }
        }
    }

    private sealed class CategoryRow
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
    }

    private static List<CategoryRow> ReadCategories(JsonElement home)
    {
        var result = new List<CategoryRow>();
        if (home.ValueKind != JsonValueKind.Object)
        {
            return result;
        }
        if (home.TryGetProperty("class", out var classes) && classes.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in classes.EnumerateArray())
            {
                var id = GetString(item, "type_id");
                var name = GetString(item, "type_name");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    result.Add(new CategoryRow { Id = id, Name = name });
                }
            }
        }
        return result;
    }

    private static Film MapFilm(TvBoxSiteConfig site, string category, JsonElement item, int index)
    {
        var id = GetString(item, "vod_id");
        var title = GetString(item, "vod_name");
        var pic = SanitizePic(GetString(item, "vod_pic"));
        var year = ParseYear(GetString(item, "vod_year"));
        var remarks = GetString(item, "vod_remarks");
        var kind = MapKind(category, GetString(item, "vod_class"));
        var film = new Film
        {
            Id = $"tvbox:{site.Key}:{id}",
            Title = string.IsNullOrWhiteSpace(title) ? "未命名条目" : title,
            En = GetString(item, "vod_sub"),
            Year = year,
            Kind = kind,
            KindEn = KindEn(kind),
            Region = GetString(item, "vod_area"),
            Language = GetString(item, "vod_lang"),
            Duration = string.IsNullOrWhiteSpace(remarks) ? "—" : remarks,
            Genres = string.Join(" / ", new[] { category, GetString(item, "vod_class") }.Where(x => !string.IsNullOrWhiteSpace(x))),
            Quote = remarks,
            Description = StripHtml(GetString(item, "vod_content")),
            Director = GetString(item, "vod_director"),
            Writer = "",
            Cast = GetString(item, "vod_actor"),
            Note = remarks,
            PosterFile = FallbackPosters[index % FallbackPosters.Length],
            BackdropFile = "hero-night.jpg",
            SourceName = site.CleanName,
            RealSiteKey = site.Key,
            RealItemId = id,
            RawPlayFrom = GetString(item, "vod_play_from"),
            RawPlayUrl = GetString(item, "vod_play_url"),
            CurrentEpisode = 1,
            Episodes = ParseEpisodes(remarks),
        };
        film.PosterPath = null; // 由 DownloadPostersAsync 填
        film.BackdropPath = null;
        film.RemotePosterUrl = pic;
        return film;
    }

    private static async Task DownloadPostersAsync(List<Film> films)
    {
        using var gate = new SemaphoreSlim(5);
        var tasks = films.Select(async film =>
        {
            var url = film.RealItemId is null ? null : FindPic(film);
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }
            await gate.WaitAsync();
            try
            {
                var path = Path.Combine(PosterDir(), Hash(url) + ".jpg");
                if (!File.Exists(path) || new FileInfo(path).Length < 1200)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/122 Safari/537.36");
                    using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                    if (!response.IsSuccessStatusCode)
                    {
                        return;
                    }
                    var bytes = await response.Content.ReadAsByteArrayAsync();
                    if (bytes.Length < 1200)
                    {
                        return;
                    }
                    await File.WriteAllBytesAsync(path, bytes);
                }
                film.PosterPath = path;
                film.BackdropPath = path;
            }
            catch
            {
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks);
    }

    private static string? FindPic(Film film) => string.IsNullOrWhiteSpace(film.RemotePosterUrl) ? null : film.RemotePosterUrl;

    private static string Hash(string value)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string SanitizePic(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        var at = value.LastIndexOf('@');
        if (at > 8 && (value[(at + 1)..].Contains("Referer", StringComparison.OrdinalIgnoreCase) ||
                       value[(at + 1)..].Contains("Headers", StringComparison.OrdinalIgnoreCase)))
        {
            return value[..at];
        }
        return value;
    }

    private static string StripHtml(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        var text = Regex.Replace(value, "<[^>]+>", " ");
        return Regex.Replace(text, "\\s+", " ").Trim();
    }

    private static int ParseYear(string value)
        => int.TryParse(Regex.Match(value ?? "", "\\d{4}").Value, out var y) ? y : 0;

    private static int ParseEpisodes(string value)
    {
        var match = Regex.Match(value ?? "", "(\\d+)\\s*(集|话|期|集全)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var n) ? n : 0;
    }

    private static string MapKind(string category, string vodClass)
    {
        var text = $"{category} {vodClass}";
        if (text.Contains("动漫") || text.Contains("动画"))
        {
            return "动画";
        }
        if (text.Contains("综艺"))
        {
            return "综艺";
        }
        if (text.Contains("短剧"))
        {
            return "短剧";
        }
        if (text.Contains("剧") || text.Contains("电视"))
        {
            return "剧集";
        }
        return "电影";
    }

    private static string KindEn(string kind) => kind switch
    {
        "剧集" => "SERIES",
        "动画" => "ANIMATION",
        "综艺" => "VARIETY",
        "短剧" => "SHORT",
        _ => "FILM",
    };

    private static string FirstNonEmpty(string a, string b) => string.IsNullOrWhiteSpace(a) ? b : a;

    private static JsonElement ParseObject(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return default;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch
        {
            return default;
        }
    }

    private static string GetString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value))
        {
            return "";
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.ToString(),
            _ => "",
        };
    }
}
