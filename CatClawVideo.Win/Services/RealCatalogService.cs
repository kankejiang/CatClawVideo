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
        // 没有任何可用片源时不要再偷偷回落到内置 y456y：片源页是空的，首页却
        // 刷出一堆条目，用户会以为「删了还内置着」。快照文件丢了的残留记录也不算数。
        var hasUsableSource = !string.IsNullOrWhiteSpace(TvBoxConfigService.CurrentImportPath)
                              || TvBoxConfigService.LoadImports().Any(x => File.Exists(x.CachePath));
        if (!hasUsableSource)
        {
            throw new InvalidOperationException("还没有片源，先在「片源」里接入一个订阅");
        }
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
                await runtime.LoadSiteAsync(CloudCookieInjector.WithQuark(candidate));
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

        if (lastError is NativeGuardRequiredException guard)
        {
            // 这类源在手机（ART + ARM64 so）能跑，桌面 JVM 结构上装不起来——
            // 直接把原因说清楚，不要伪装成「网络/片源不可用」。
            throw new InvalidOperationException(guard.Message);
        }
        throw new InvalidOperationException($"当前片源不可用：{lastError?.Message ?? "没有可用站点"}");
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
        await runtime.LoadSiteAsync(CloudCookieInjector.WithQuark(site));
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

        // 默认线路要能播：饭太硬这族的线路顺序是 优汐(UC)/夸父(夸克)/嘟嘟(百度)，
        // 桌面端只接了夸克。稳定排序把夸父线路顶到第一位，用户点「播放」就能出画面，
        // 而不是先吃一条 28 秒超时的 UC 线路。
        var ordered = lines.OrderBy(LineRank).ToList();
        film.PlayLines = ordered;
        film.Episodes = ordered.Count == 0 ? 0 : ordered.Max(x => x.Episodes.Count);
        film.LineName = ordered.FirstOrDefault()?.Name ?? "";
        film.PlayNote = ordered.Count == 0 ? "订阅源没有可播放线路" : null;
    }

    private static int LineRank(PlayLineDto line)
    {
        var url = (line.Episodes.FirstOrDefault()?.Url ?? "").Trim();
        if (!url.StartsWith("{", StringComparison.Ordinal) ||
            !QuarkShareResolver.TryParseKv(url, out _, out _, out _, out _))
        {
            return 2;
        }
        return line.Name.Contains("夸", StringComparison.Ordinal) ? 0 : 1;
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

        // 饭太硬壳站点的网盘线路：episode.Url 是一段 JSON（分享 id + stoken + fid），
        // 不是 URL。壳自己的 playerContent 在桌面端没有网盘登录态，会一个盘一个盘地
        // 试到 28 秒超时；这里直接用宿主侧夸克登录态转存取直链。
        var kvText = (episode.Url ?? "").Trim();
        if (kvText.StartsWith("{", StringComparison.Ordinal))
        {
            if (QuarkShareResolver.TryParseKv(kvText, out _, out _, out _, out _))
            {
                var kvPlay = await QuarkShareResolver.ResolveKvAsync(kvText, episodeIndex);
                if (kvPlay is not null && !string.IsNullOrWhiteSpace(kvPlay.Url))
                {
                    return kvPlay;
                }
                return kvPlay ?? new PlayInfoDto
                {
                    Title = film.Title,
                    Note = QuarkLoginService.Load() is null
                        ? "这条网盘线路要夸克登录 · 设置中心扫码后再播"
                        : "网盘线路解析失败 · 换一条「夸父」线路或稍后重试",
                };
            }
            // 嘟嘟那类是百度盘参数（share_id/uk/surl），桌面端没有百度登录态。
            return new PlayInfoDto
            {
                Title = film.Title,
                Note = $"「{line.Name}」是百度网盘分享 · 桌面端暂只接了夸克，换「夸父」线路",
            };
        }

        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, film.RealSiteKey)
                   ?? throw new InvalidOperationException("找不到播放所属站点");

        // Wogg 的夸克线路本身就是分享页 URL，Cloud.playerContent 在桌面 JRE
        // 里会抛 IllegalMonitorStateException；直接走我们已经验证过的
        // QuarkShareResolver，绕过 jar 的 Cloud 分支。
        var isQuarkShare = episode.Url.Contains("pan.quark.cn/s/", StringComparison.OrdinalIgnoreCase);
        if (isQuarkShare)
        {
            var quarkDirect = await QuarkShareResolver.ResolveAsync(episode.Url, episodeIndex);
            if (quarkDirect is not null)
            {
                return quarkDirect;
            }
        }

        var runtime = TvBoxRuntime.Instance;
        await runtime.LoadSiteAsync(CloudCookieInjector.WithQuark(site));
        JsonElement doc;
        try
        {
            var raw = await runtime.CallAsync(site.Key, "playerContent", line.Name, episode.Url, config.VipFlags);
            doc = ParseObject(raw);
        }
        catch (Exception ex)
        {
            // 播放接口异常不能直接把未处理异常丢给 WinUI；尽量退到夸克直连。
            if (isQuarkShare)
            {
                var quarkAfterError = await QuarkShareResolver.ResolveAsync(episode.Url, episodeIndex);
                if (quarkAfterError is not null) return quarkAfterError;
            }
            return new PlayInfoDto
            {
                Title = film.Title,
                Note = "播放接口失败：" + ex.Message,
            };
        }
        if (doc.ValueKind != JsonValueKind.Object)
        {
            return new PlayInfoDto { Title = film.Title, Note = "playerContent 返回空内容" };
        }
        var url = GetString(doc, "url");
        // 有的壳把提示语塞进 url（实测「此资源已被和谐，等好心人补」）——不能当播放地址喂给 mpv，
        // 否则界面显示「正在播放」但永远 00:00 黑屏。这类直接当原因回给界面。
        if (!string.IsNullOrWhiteSpace(url) && !url.Contains("://", StringComparison.Ordinal))
        {
            return new PlayInfoDto { Title = film.Title, Note = url };
        }
        if (!string.IsNullOrWhiteSpace(url) &&
            url.Contains("pan.quark.cn/s/", StringComparison.OrdinalIgnoreCase))
        {
            var quarkFromUrl = await QuarkShareResolver.ResolveAsync(url, episodeIndex);
            if (quarkFromUrl is not null && !string.IsNullOrWhiteSpace(quarkFromUrl.Url))
            {
                return quarkFromUrl;
            }
        }
        if (string.IsNullOrWhiteSpace(url))
        {
            var reason = FirstNonEmpty(GetString(doc, "msg"), "playerContent 没有返回 url");
            if (episode.Url.Contains("pan.quark.cn", StringComparison.OrdinalIgnoreCase))
            {
                var quark = await QuarkShareResolver.ResolveAsync(episode.Url, episodeIndex);
                if (quark is not null)
                {
                    return quark;
                }
                reason = QuarkLoginService.Load() is null
                    ? "夸克网盘未登录 · 在设置中心点「扫码登录」"
                    : "夸克网盘解析失败 · 请重试或重新扫码";
            }
            else if (line.Name.Contains("夸克", StringComparison.Ordinal))
            {
                reason = "夸克网盘线路没有返回播放地址";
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
        // 诊断（2026-11-29）：播放链路的黑屏要看真实 URL/头，别再靠界面猜。
        try
        {
            var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "tvbox");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "play.log"),
                $"{DateTime.Now:HH:mm:ss} site={site.Key} line={line.Name} ep={episode.Name} url={url} headers={string.Join(";", headers.Select(kv => kv.Key + "=" + kv.Value))}{Environment.NewLine}");
        }
        catch
        {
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
        var action = GetString(item, "action");
        var pic = ResolvePic(site, GetString(item, "vod_pic"), action);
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
            PosterFile = action.Length > 0 ? "poster-settings.jpg" : FallbackPosters[index % FallbackPosters.Length],
            BackdropFile = action.Length > 0 ? "poster-settings.jpg" : "hero-night.jpg",
            SourceName = site.CleanName,
            RealSiteKey = site.Key,
            RealItemId = id,
            RawPlayFrom = GetString(item, "vod_play_from"),
            RawPlayUrl = GetString(item, "vod_play_url"),
            Action = action,
            CurrentEpisode = 1,
            Episodes = ParseEpisodes(remarks),
        };
        if (film.Action == "quark_status")
        {
            film.Duration = QuarkLoginService.Load() is { } account
                ? $"已登录 · {account.DisplayName}"
                : "未登录";
        }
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

    private static string ResolvePic(TvBoxSiteConfig site, string value, string action)
    {
        var pic = SanitizePic(value);
        if (string.IsNullOrWhiteSpace(pic))
        {
            return "";
        }
        if (Uri.TryCreate(pic, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            return pic;
        }

        // 设置项的 vod_pic 只是 health0.jpg 这样的资源名，不是 URL。
        // 优先按源给的图片基址补全；没有基址就不下载，避免把相对路径当绝对 URL 请求。
        var baseUrl = ResolvePicBase(site.ExtJson);
        if (baseUrl is not null && Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
        {
            return new Uri(baseUri, pic).ToString();
        }
        return "";
    }

    private static string? ResolvePicBase(string extJson)
    {
        if (string.IsNullOrWhiteSpace(extJson))
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(extJson);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
            {
                var raw = doc.RootElement.GetString();
                return IsHttp(raw) ? raw : null;
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            foreach (var key in new[] { "picBase", "imageBase", "imgBase", "posterBase", "pic", "image" })
            {
                if (doc.RootElement.TryGetProperty(key, out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    IsHttp(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }
        catch
        {
        }
        return null;

        static bool IsHttp(string? value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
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
