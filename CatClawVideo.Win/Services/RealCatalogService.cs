using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 首页加载的阶段（给「等待片库」进度条用）。只是 UI 提示，不影响数据逻辑：
/// 首页只有真正拿到完整结果才会切 UI，进度只是「等的时候有点数」。
/// </summary>
public enum HomeLoadStage
{
    /// <summary>读取订阅配置（TvBoxConfigService.LoadAsync）。</summary>
    Config = 0,
    /// <summary>唤醒放映机（JVM / ART 桥启动，冷启最慢的一段）。</summary>
    Engine = 1,
    /// <summary>连接订阅源（homeContent 请求发出到返回）。</summary>
    Connect = 2,
    /// <summary>拉取片库（解析条目、补充分类、下载海报）。</summary>
    Fetch = 3,
}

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
    /// <summary>当前分类的多维筛选器（TVBox homeContent.filters[type_id]），空=该站不支持。</summary>
    public List<FilterGroupDto> Filters { get; init; } = new();
    /// <summary>当前已选筛选条件（key → value）。</summary>
    public Dictionary<string, string> ActiveFilters { get; init; } = new();
    public int Page { get; init; } = 1;
    public int PageCount { get; init; }
    public int Limit { get; init; }
}

/// <summary>
/// 订阅源 type=3 站点的真实数据适配。首页与详情走同一个 JavaBridge，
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

    /// <summary>短视 302 兜底用：不自动跟跳转，自己看 Location（见 TryResolveShortVideoRedirectAsync）。</summary>
    private static readonly HttpClient RedirectProbeHttp = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>
    /// 站点级 homeContent 冷缓存（5 分钟）：分类 / 筛选 / 翻页只需要其中的分类表 + 筛选器，
    /// 不必每次切分类都重新向爬虫要一遍 homeContent（少一次桥调用 + 站点网络请求）。
    /// </summary>
    private static readonly TtlLruCache<string, string> HomeMetaCache =
        new(capacity: 32, ttl: TimeSpan.FromMinutes(5), StringComparer.Ordinal);

    private static string HomeMetaKey(TvBoxSiteConfig site) => $"{site.Key}|{site.Api}|{site.ExtJson}";

    private static bool TryGetCachedHome(TvBoxSiteConfig site, out string json)
        => HomeMetaCache.TryGet(HomeMetaKey(site), out json);

    private static void RememberHome(TvBoxSiteConfig site, string json)
    {
        if (!string.IsNullOrWhiteSpace(json))
        {
            HomeMetaCache.Set(HomeMetaKey(site), json);
        }
    }

    private static string PosterDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(root, "CatClawVideo", "posters");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>等待动画里显示的站点简称（去掉 ┃ 后的描述/宣传语，避免连接提示过长）。</summary>
    private static string ShortSiteLabel(TvBoxSiteConfig site)
    {
        var raw = (string.IsNullOrWhiteSpace(site.Name) ? site.Key : site.Name).Trim();
        var cut = raw.IndexOfAny(new[] { '┃', '|', '｜' });
        if (cut > 0)
        {
            raw = raw[..cut].Trim();
        }
        if (raw.Length > 16)
        {
            raw = raw[..16] + "…";
        }
        return string.IsNullOrWhiteSpace(raw) ? site.Key : raw;
    }

    public static async Task<RealHomeResult> LoadHomeAsync(string? siteKey = null, string? categoryId = null,
        Dictionary<string, string>? filters = null, int page = 1, Action<HomeLoadStage>? onStage = null,
        Action<string>? onDetail = null, bool lazyPosters = false)
    {
        // 新页面加载是用户的新任务：旧站点的挂起 load/call 立即作废。
        TvBoxRuntime.Instance.CancelActiveJvmWork("加载首页");
        // 阶段回调只用于首页「等待片库」进度条；其它调用方不传 onStage 就行。
        onStage?.Invoke(HomeLoadStage.Config);
        onDetail?.Invoke("正在读取订阅配置");
        // 没有任何可用片源时不要回落到任何内置源：片源页是空的，首页却
        // 刷出一堆条目，用户会以为「删了还内置着」。快照文件丢了的残留记录也不算数。
        var hasUsableSource = TvBoxConfigService.HasUsableSource();
        if (!hasUsableSource)
        {
            throw new InvalidOperationException("还没有片源，先在「设置 → 片源管理」里接入一个订阅或 Python 脚本源");
        }
        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, siteKey) ??
                   throw new InvalidOperationException("当前片源里没有可用站点");
        var siteLabel = ShortSiteLabel(site);

        var runtime = TvBoxRuntime.Instance;
        Exception? lastError = null;
        // TVBox 契约：首页只取用户选中的那个站点，失败就报失败；
        // 不跨站点静默换源（以前会挑 FishMuou/Libvio/Wogg… 顶上，用户选的站被悄悄改掉）。
        var candidates = Enumerable.Repeat(site, 1);
        foreach (var candidate in candidates)
        {
            try
            {
                onStage?.Invoke(HomeLoadStage.Engine);
                await runtime.LoadSiteAsync(candidate);
                string home;
                if (!string.IsNullOrWhiteSpace(categoryId) && TryGetCachedHome(candidate, out var cachedHome))
                {
                    // 切分类 / 切筛选：复用本站刚拿到的 homeContent（分类表 + 筛选器），
                    // 直接发 categoryContent，省掉一次来回。
                    home = cachedHome;
                    onStage?.Invoke(HomeLoadStage.Fetch);
                    onDetail?.Invoke($"正在加载「{siteLabel}」分类列表");
                }
                else
                {
                    onStage?.Invoke(HomeLoadStage.Connect);
                    onDetail?.Invoke($"正在连接订阅源「{siteLabel}」");
                    home = await runtime.CallAsync(candidate.Key, "homeContent", true);
                    RememberHome(candidate, home);
                    onStage?.Invoke(HomeLoadStage.Fetch);
                    onDetail?.Invoke($"正在拉取「{siteLabel}」片库列表");
                }
                var homeDoc = ParseObject(home);
                var categories = ReadCategories(homeDoc);
                CategoryRow? chosen = null;
                var all = new List<JsonElement>();

                var pageInfo = (Page: 1, PageCount: 0, Limit: 0, Total: 0);
                if (!string.IsNullOrWhiteSpace(categoryId))
                {
                    chosen = categories.FirstOrDefault(x => string.Equals(x.Id, categoryId, StringComparison.OrdinalIgnoreCase))
                             ?? throw new InvalidOperationException("订阅源里没有这个分类");
                    pageInfo = await LoadCategoryPageAsync(runtime, candidate, chosen, all, page, filters);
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
                        pageInfo = await LoadCategoryPageAsync(runtime, candidate, chosen, all, page, filters);
                    }
                }

                var films = all
                    .GroupBy(x => GetString(x, "vod_id"))
                    .Select(g => g.First())
                    .Select(item => MapFilm(candidate, chosen?.Name ?? "", item))
                    .ToList();
                var filterGroups = ReadFilters(homeDoc, chosen?.Id ?? "");
                if (films.Count > 0)
                {
                    // 先把已在本地缓存的海报挂上（纯本地文件探测，零等待）；
                    // 首页传 lazyPosters=true：网络下载交给卡片可见时按需触发，列表先出。
                    AttachCachedPosters(films);
                    if (!lazyPosters)
                    {
                        await DownloadPostersAsync(films);
                    }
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
                        Filters = filterGroups,
                        ActiveFilters = filters is null
                            ? new Dictionary<string, string>()
                            : new Dictionary<string, string>(filters),
                        Page = pageInfo.Page,
                        PageCount = pageInfo.PageCount,
                        Limit = pageInfo.Limit,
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

    public static Task<RealHomeResult> LoadCategoryAsync(string siteKey, string categoryId,
        Dictionary<string, string>? filters = null, int page = 1, bool lazyPosters = false)
        => LoadHomeAsync(siteKey, categoryId: categoryId, filters: filters, page: page, lazyPosters: lazyPosters);

    /// <summary>
    /// 取一个分类（可带筛选）的一页。
    /// TVBox 语义：第 3 参恒为 true（表示「请求带筛选能力」），第 4 参才是筛选 map；
    /// 传 false 会让部分爬虫走「不支持筛选」分支直接返回空列表。
    /// </summary>
    private static async Task<(int Page, int PageCount, int Limit, int Total)> LoadCategoryPageAsync(
        TvBoxRuntime runtime,
        TvBoxSiteConfig site,
        CategoryRow category,
        List<JsonElement> into,
        int page = 1,
        Dictionary<string, string>? filters = null)
    {
        var raw = await runtime.CallAsync(site.Key, "categoryContent", category.Id, page.ToString(), true,
            filters is { Count: > 0 } ? filters : new { });
        var doc = ParseObject(raw);
        var pageNo = page;
        var pageCount = 0;
        var limit = 0;
        var total = 0;
        if (doc.ValueKind == JsonValueKind.Object)
        {
            pageNo = GetInt(doc, "page", page);
            pageCount = GetInt(doc, "pagecount", 0);
            limit = GetInt(doc, "limit", 0);
            total = GetInt(doc, "total", 0);
            if (doc.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                into.AddRange(list.EnumerateArray());
            }
        }
        return (pageNo, pageCount, limit, total);
    }

    public static async Task LoadDetailAsync(Film film)
    {
        TvBoxRuntime.Instance.CancelActiveJvmWork("加载详情");
        if (!film.IsReal || string.IsNullOrWhiteSpace(film.RealSiteKey) || string.IsNullOrWhiteSpace(film.RealItemId))
        {
            return;
        }
        // 详情缓存：同一部片 10 分钟内重复打开（从播放页返回、相关推荐来回切、重进详情页）直接复用，
        // 不再每次等壳的 detailContent（Tinydroid 上首次/冷调用可达数秒）。
        var detailKey = $"{film.RealSiteKey}|{film.RealItemId}";
        if (DetailCache.TryGet(detailKey, out var cached))
        {
            ApplyDetail(film, cached);
            return;
        }
        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, film.RealSiteKey)
                   ?? throw new InvalidOperationException("找不到详情所属站点");
        var runtime = TvBoxRuntime.Instance;
        await runtime.LoadSiteAsync(site);
        var raw = await runtime.CallAsync(site.Key, "detailContent", new object?[] { film.RealItemId });
        if (ApplyDetail(film, raw))
        {
            DetailCache.Set(detailKey, raw);
        }
    }

    private static readonly TtlLruCache<string, string> DetailCache =
        new(capacity: 64, ttl: TimeSpan.FromMinutes(10), StringComparer.Ordinal);

    /// <summary>详情接口返回的集数摘要（更新提醒后台扫描用，不打断用户正在进行的加载）。</summary>
    public sealed class DetailSummary
    {
        public int Episodes { get; init; }
        public string LatestEpisode { get; init; } = "";
    }

    /// <summary>
    /// 后台扫描专用：只取详情接口的最大线路集数与最后一集名称。
    /// 不调用 <see cref="LoadDetailAsync"/>，因此不会取消用户正在进行的首页/详情 JVM 请求。
    /// </summary>
    public static async Task<DetailSummary?> FetchDetailSummaryAsync(
        TvBoxSiteConfig site,
        string itemId,
        string title,
        string? remarks,
        TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return null;
        var runtime = TvBoxRuntime.Instance;
        await runtime.LoadSiteAsync(site).ConfigureAwait(false);
        var raw = await runtime.CallWithTimeoutAsync(
            site.Key, "detailContent", timeout, new object?[] { itemId }).ConfigureAwait(false);
        var probe = new Film
        {
            Title = title,
            Note = remarks ?? "",
            RealSiteKey = site.Key,
            RealItemId = itemId,
        };
        if (!ApplyDetail(probe, raw)) return null;
        var line = probe.PlayLines.OrderByDescending(x => x.Episodes.Count).FirstOrDefault();
        if (line is null || line.Episodes.Count == 0) return null;
        return new DetailSummary
        {
            Episodes = line.Episodes.Count,
            LatestEpisode = line.Episodes[^1].Name,
        };
    }

    /// <summary>把 detailContent 原始 JSON 应用到 film；返回是否解析出可播放线路（失败结果不进缓存）。</summary>
    private static bool ApplyDetail(Film film, string raw)
    {
        var doc = ParseObject(raw);
        if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            film.PlayNote = "详情接口没有返回内容";
            return false;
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
            // 线路完全由 jar 的 detailContent 给出（TVBox 契约）：宿主不抓网页、不补线路。
            film.PlayNote = "订阅源没有返回播放线路";
            return false;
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

        // 顺序照搬 jar 给的 vod_play_from，宿主不重排、不猜哪个网盘能播。
        film.PlayLines = lines;
        film.Episodes = lines.Count == 0 ? 0 : lines.Max(x => x.Episodes.Count);
        film.LineName = lines.FirstOrDefault()?.Name ?? "";
        film.PlayNote = lines.Count == 0 ? "订阅源没有可播放线路" : null;
        return lines.Count > 0;
    }

    public static async Task<PlayInfoDto> ResolvePlayAsync(Film film, int lineIndex, int episodeIndex)
    {
        TvBoxRuntime.Instance.CancelActiveJvmWork("解析播放");
        // 这是正在播放的站点：解析成功后钉住桥，后续切页/刷新/搜索不得关闭它。
        if (film.IsReal)
        {
            TvBoxRuntime.Instance.PinPlaybackSite(film.RealSiteKey);
        }
        // 用户开始播放：立刻停掉后台全站预热，别让 29 站 load 把 guest 占满（播放会被拖成黑屏）。
        CancelWarm();
        if (!film.IsReal)
        {
            return new PlayInfoDto { Title = film.Title, Note = "演示片源没有真实播放地址" };
        }
        if (film.PlayLines.Count == 0)
        {
            await LoadDetailAsync(film);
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
        // 解析缓存：同片源+同线路+同选集在 TTL 内只打一次 jar。切线路/来回切集时不再等壳。
        // 必须带选集序号：部分短视源（如「爱刷」）所有集共用一个随机视频接口 URL，只按 URL 缓存会让每一集都复用第一次解析的结果。
        var cacheKey = $"{film.RealSiteKey}|{film.RealItemId}|{line.Name}|{episodeIndex}|{episode.Url}";
        if (PlayCache.TryGet(cacheKey, out var cachedInfo))
        {
            return cachedInfo;
        }

        // 磁力 / BT 线路：优先迅雷 P2SP（TVBox 方案），失败回落 MonoTorrent 边下边播。
        var episodeMagnet = episode.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
            ? episode.Url.Trim()
            : null;
        if (episodeMagnet is null)
        {
            var decoded = TryDecodeThunderUrl(episode.Url);
            if (decoded is not null && decoded.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                episodeMagnet = decoded;
            }
        }
        if (episodeMagnet is not null)
        {
            return await ResolveMagnetPlayAsync(film, episodeMagnet, episode.Name).ConfigureAwait(false);
        }

        var config = await TvBoxConfigService.LoadAsync();
        var site = TvBoxConfigService.FindSite(config, film.RealSiteKey)
                   ?? throw new InvalidOperationException("找不到播放所属站点");


        var runtime = TvBoxRuntime.Instance;
        await runtime.LoadSiteAsync(site);
        JsonElement doc;
        try
        {
            var raw = await runtime.CallAsync(site.Key, "playerContent", line.Name, episode.Url, config.VipFlags);
            doc = ParseObject(raw);
        }
        catch (Exception ex)
        {
            return new PlayInfoDto
            {
                Title = film.Title,
                Note = "播放接口失败：" + ex.Message,
            };
        }
        if (doc.ValueKind != JsonValueKind.Object)
        {
            // 短视类源（爱刷「刷刷刷」/ SsspGuard）：ART guest 里 playerContent 返回空串，
            // 但 episode.Url 本身就是「302 → mp4」的接口，宿主跟一次跳到媒体就拿直链。
            var followed = await TryResolveShortVideoRedirectAsync(episode.Url).ConfigureAwait(false);
            if (followed.Length > 0)
            {
                return DirectMediaInfo(film.Title, followed);
            }
            return new PlayInfoDto { Title = film.Title, Note = "playerContent 返回空内容" };
        }
        var url = GetString(doc, "url");
        // 有的壳把提示语塞进 url（实测「此资源已被和谐，等好心人补」）——不能当播放地址喂给 mpv，
        // 否则界面显示「正在播放」但永远 00:00 黑屏。这类直接当原因回给界面。
        if (!string.IsNullOrWhiteSpace(url) && !url.Contains("://", StringComparison.Ordinal))
        {
            return new PlayInfoDto { Title = film.Title, Note = url };
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            var followed = await TryResolveShortVideoRedirectAsync(episode.Url).ConfigureAwait(false);
            if (followed.Length > 0)
            {
                return DirectMediaInfo(film.Title, followed);
            }
            var reason = FirstNonEmpty(GetString(doc, "msg"), "playerContent 没有返回 url");
            return new PlayInfoDto
            {
                Title = film.Title,
                Note = reason,
            };
        }
        // TVBox 爬虫站（新6V / 比特 / 磁力专区等）详情里的 episode.Url 只是普通标识，
        // 真正的磁力链接藏在 playerContent 返回的 url 里 —— 这里必须再拦一次，
        // 否则会被当作普通 HTTP 地址喂给解析器/mpv（表现就是点播放没反应/黑屏）。
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            return await ResolveMagnetPlayAsync(film, url.Trim(), episode.Name).ConfigureAwait(false);
        }
        if (url.StartsWith("thunder://", StringComparison.OrdinalIgnoreCase))
        {
            var thunderDecoded = TryDecodeThunderUrl(url);
            if (thunderDecoded is not null)
            {
                if (thunderDecoded.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                {
                    return await ResolveMagnetPlayAsync(film, thunderDecoded, episode.Name).ConfigureAwait(false);
                }
                url = thunderDecoded;
            }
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
        // 网页型线路：playerContent 给的是页面地址（TVBox 的 parse=1 / jx=1 / video://）。
        // 直接喂 mpv 只会卡在 00:00 黑屏，必须先走订阅顶层的 parses 规则换成直链。
        var parseNote = "";
        var parseExplicit = doc.TryGetProperty("parse", out var parseNode) &&
            (parseNode.ValueKind == JsonValueKind.Number ||
             (parseNode.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(parseNode.GetString())));
        var parseHint = GetInt(doc, "parse", 0);
        var forceParse = GetInt(doc, "jx", 0) == 1;
        if (ParseResolver.NeedsParse(url, parseHint, forceParse, out var parseReason, parseExplicit))
        {
            var outcome = await ParseResolver.ResolveAsync(url, line.Name, config.ParseRules, headers);
            if (!outcome.Ok)
            {
                return new PlayInfoDto
                {
                    Title = film.Title,
                    Note = $"{parseReason}，需要解析\n{outcome.Error}",
                };
            }
            url = outcome.Url;
            foreach (var pair in outcome.Headers)
            {
                headers[pair.Key] = pair.Value;
            }
            parseNote = string.IsNullOrWhiteSpace(outcome.Note) ? "已解析直链" : outcome.Note;
        }

        // 诊断（2026-11-29）：播放链路的黑屏要看真实 URL/头，别再靠界面猜。
        try
        {
            var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "tvbox");
            RollingLog.Append(Path.Combine(logDir, "play.log"),
                $"{DateTime.Now:HH:mm:ss} site={site.Key} line={line.Name} ep={episode.Name} parse={parseHint}/{forceParse} url={url} headers={string.Join(";", headers.Select(kv => kv.Key + "=" + kv.Value))}{Environment.NewLine}");
        }
        catch
        {
        }
        var info = new PlayInfoDto
        {
            Title = film.Title,
            Url = url,
            Headers = headers,
            Note = parseNote.Length > 0 ? parseNote : null,
            DanmakuUrl = GetString(doc, "danmaku"),
            Parse = parseHint,
            ForceParse = forceParse,
            Referer = headers.TryGetValue("Referer", out var r) ? r : null,
            UserAgent = headers.TryGetValue("User-Agent", out var u) ? u : null,
        };
        if (!string.IsNullOrWhiteSpace(info.Url))
        {
            Remember(cacheKey, info);
        }
        return info;
    }

    // —— 播放地址缓存：切线路/切集回来时省掉一次 jar playerContent（网盘源一次 1~3s）——
    private static readonly TtlLruCache<string, PlayInfoDto> PlayCache =
        new(capacity: 64, ttl: TimeSpan.FromMinutes(10), StringComparer.Ordinal);

    private static void Remember(string key, PlayInfoDto info)
    {
        PlayCache.Set(key, info);
    }

    /// <summary>磁力播放统一入口（不写入 PlayCache：迅雷本地转发地址随任务/桥重建失效）。</summary>
    private static async Task<PlayInfoDto> ResolveMagnetPlayAsync(Film film, string magnet, string? preferName)
    {
        try
        {
            var result = await MagnetEngine.OpenAsync(magnet, preferName).ConfigureAwait(false);
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "tvbox");
                RollingLog.Append(Path.Combine(logDir, "bt.log"),
                    $"{DateTime.Now:HH:mm:ss} play title={film.Title} engine={result.Engine} file={result.FileName} url={result.Url}{Environment.NewLine}");
            }
            catch
            {
            }
            return new PlayInfoDto
            {
                Title = film.Title,
                Url = result.Url,
                Note = result.Note,
            };
        }
        catch (Exception ex)
        {
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "tvbox");
                RollingLog.Append(Path.Combine(logDir, "bt.log"),
                    $"{DateTime.Now:HH:mm:ss} fail title={film.Title} err={ex.Message}{Environment.NewLine}");
            }
            catch
            {
            }
            return new PlayInfoDto
            {
                Title = film.Title,
                Note = "磁力解析失败：" + ex.Message,
            };
        }
    }

    /// <summary>解码 TVBox 常见的 thunder:// 链接（base64("AA" + 真实地址 + "ZZ")）。</summary>
    private static string? TryDecodeThunderUrl(string raw)
    {
        var s = (raw ?? "").Trim();
        if (!s.StartsWith("thunder://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            var b64 = s["thunder://".Length..].Trim();
            var bytes = Convert.FromBase64String(b64);
            var decoded = System.Text.Encoding.UTF8.GetString(bytes).Trim();
            if (decoded.StartsWith("AA", StringComparison.Ordinal) && decoded.EndsWith("ZZ", StringComparison.Ordinal) && decoded.Length >= 4)
            {
                decoded = decoded[2..^2];
            }
            return decoded.Length > 0 ? decoded : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>一个站点的聚合搜索结果摘要（逐站展示用）。</summary>
    public sealed class SiteSearchReport
    {
        public string SiteKey { get; init; } = "";
        public string SiteName { get; init; } = "";
        public int Count { get; init; }
        public double Seconds { get; init; }
        public string? Error { get; init; }
        public bool Ok => string.IsNullOrEmpty(Error);

        /// <summary>"光影 12 条 · 3.2s" / "小学课堂 失败"。界面直接用。</summary>
        public string Label => Ok
            ? $"{SiteName} {Count} 条 · {Seconds:0.0}s"
            : $"{SiteName} 失败";
    }

    /// <summary>
    /// 后台预热「本次搜索会用到的那批站」（站点选择规则与 SearchAllAsync 一致）。
    /// 由首页加载完成 / 打开检索页时调用；只 load，不发搜索词。见 TvBoxRuntime.WarmSearchSitesAsync。
    /// </summary>
    private static CancellationTokenSource? _warmCts;
    private static readonly object WarmGate = new();

    /// <summary>
    /// 开始播放时调用：停掉后台「预热全站」。29 站串行 load 会把 guest 占满
    /// （实测预热期间点播放：playerContent 21s、壳流中转卡住/502）→ 播放被拖成 00:00 黑屏。
    /// </summary>
    public static void CancelWarm()
    {
        lock (WarmGate)
        {
            try
            {
                _warmCts?.Cancel();
            }
            catch
            {
            }
        }
    }

    public static async Task WarmSearchSitesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            CancellationTokenSource cts;
            lock (WarmGate)
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _warmCts = cts;
            }
            var token = cts.Token;
            var config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
            var targets = config.Sites
                .Where(s => !string.IsNullOrWhiteSpace(s.Key) && s.Type == 3 && s.Searchable)
                .ToList();
            await TvBoxRuntime.Instance
                .WarmSearchSitesAsync(targets, AppPrefs.Current.SearchMaxSites, token)
                .ConfigureAwait(false);
        }
        catch
        {
            // 预热是纯优化：失败不影响搜索
        }
    }

    /// <summary>
    /// 聚合搜索：对当前订阅里的全部可搜索站点并发搜索，边出结果边回调。
    /// 与 TVBox 一致——搜索是「所有站一起搜」，不是只搜当前站点。
    /// </summary>
    public static async Task SearchAllAsync(
        string keyword,
        Action<Film> onResult,
        Action<string, string, string?>? onSiteDone = null,
        CancellationToken cancellationToken = default,
        Action<SiteSearchReport>? onSiteReport = null,
        IReadOnlyCollection<string>? selectedSiteKeys = null,
        Action<IReadOnlyList<Film>>? onPostersReady = null)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return;
        }
        var config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
        var runtime = TvBoxRuntime.Instance;
        // 不要按 jar 过滤：现网订阅的站点 jar 大多在顶层 spider 上（site.jar 为空），
        // 真正的 jar 由 TvBoxSiteConfig.EffectiveJar / LoadSiteAsync 回落解析。
        // 对齐安卓 SearchScreen：只搜索声明可搜索的站点；页面选了指定站点时再在其内过滤。
        var targets = config.Sites
            .Where(s => !string.IsNullOrWhiteSpace(s.Key) && s.Type == 3 && s.Searchable)
            .ToList();
        if (selectedSiteKeys is { Count: > 0 })
        {
            var wanted = new HashSet<string>(selectedSiteKeys, StringComparer.OrdinalIgnoreCase);
            var picked = targets.Where(s => wanted.Contains(s.Key)).ToList();
            if (picked.Count > 0)
            {
                targets = picked;
            }
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var gate = new object();
        // 逐站耗时：从开始搜索算起到该站返回（并发下就是这一站自己的往返时间）
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await runtime.SearchAllAsync(targets, keyword, (siteKey, ok, result, error) =>
        {
            var site = config.Sites.FirstOrDefault(s =>
                string.Equals(s.Key, siteKey, StringComparison.OrdinalIgnoreCase));
            var name = site?.CleanName ?? siteKey;
            if (!ok || string.IsNullOrWhiteSpace(result))
            {
                // 区分「真的报错」和「站点正常但没搜到」：前者进错误统计，后者只显示 0 条。
                var failed = !ok;
                onSiteDone?.Invoke(siteKey, name, failed ? error ?? "无结果" : null);
                onSiteReport?.Invoke(new SiteSearchReport
                {
                    SiteKey = siteKey,
                    SiteName = name,
                    Seconds = stopwatch.Elapsed.TotalSeconds,
                    Error = failed ? (string.IsNullOrWhiteSpace(error) ? "无结果" : error) : null,
                });
                return;
            }
            var doc = ParseObject(result);
            if (doc.ValueKind != JsonValueKind.Object ||
                !doc.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                onSiteDone?.Invoke(siteKey, name, null);
                onSiteReport?.Invoke(new SiteSearchReport
                {
                    SiteKey = siteKey,
                    SiteName = name,
                    Seconds = stopwatch.Elapsed.TotalSeconds,
                });
                return;
            }
            var count = 0;
            var siteFilms = new List<Film>();
            foreach (var item in list.EnumerateArray())
            {
                var film = MapFilm(site ?? new TvBoxSiteConfig { Key = siteKey, Name = name }, "", item);
                count++;
                lock (gate)
                {
                    if (!seen.Add(film.Id))
                    {
                        continue;
                    }
                }
                siteFilms.Add(film);
                onResult(film);
            }
            onSiteDone?.Invoke(siteKey, name, null);
            onSiteReport?.Invoke(new SiteSearchReport
            {
                SiteKey = siteKey,
                SiteName = name,
                Count = count,
                Seconds = stopwatch.Elapsed.TotalSeconds,
            });
            // 搜索接口只给封面 URL；后台补下载到本机海报缓存，完成后再通知页面换真实封面。
            if (siteFilms.Count > 0 && onPostersReady is not null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await DownloadPostersAsync(siteFilms).ConfigureAwait(false);
                        onPostersReady(siteFilms);
                    }
                    catch
                    {
                    }
                });
            }
        }, maxSites: AppPrefs.Current.SearchMaxSites, cancellationToken: cancellationToken).ConfigureAwait(false);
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
            Description = "用于验证 libmpv 播放链路的公开 HLS 测试信号（Big Buck Bunny）。它不属于任何片源。",
            Director = "CatClaw",
            Writer = "CatClaw",
            Cast = "测试卡",
            Note = "HLS · 公开测试流",
            PosterFile = ImageAssets.EmptyPoster,
            BackdropFile = ImageAssets.EmptyBackdrop,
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

    private static Film MapFilm(TvBoxSiteConfig site, string category, JsonElement item)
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
            Remarks = remarks,
            CategoryName = category,
            Tag = GetString(item, "vod_tag"),
            Score = double.TryParse(GetString(item, "vod_score"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsedScore) ? parsedScore : 0,
            // 2026-12-24：真实条目缺海报时不再轮播内置的 poster-*.jpg（那批假海报会把不同片子贴成同一张图），
            // 统一回落到一张中性空海报（深色底 + 胶片图标 + 暂无海报）；只有「动作卡」（如登录/设置）才用齿轮图。
            PosterFile = action.Length > 0 ? "poster-settings.jpg" : ImageAssets.EmptyPoster,
            BackdropFile = action.Length > 0 ? "poster-settings.jpg" : ImageAssets.EmptyBackdrop,
            SourceName = site.CleanName,
            RealSiteKey = site.Key,
            RealItemId = id,
            RawPlayFrom = GetString(item, "vod_play_from"),
            RawPlayUrl = GetString(item, "vod_play_url"),
            Action = action,
            CurrentEpisode = 1,
            Episodes = ParseEpisodes(remarks),
        };

        film.PosterPath = null; // 由 DownloadPostersAsync 填
        film.BackdropPath = null;
        film.RemotePosterUrl = pic;
        return film;
    }

    /// <summary>海报 host 熔断：某 host 超时一次后本次运行内不再试它。</summary>
    /// <para>踩过的坑（2026-12-22 七味|4K）：i1.vvmp4.com 走 IPv6 到 Cloudflare 时
    /// TLS 能握手、响应头能到，但 body 永远不来；<c>Http.Timeout</c> 只管到响应头
    /// （ResponseHeadersRead），<c>ReadAsByteArrayAsync</c> 无超时 → 5 个并发槽全被
    /// 吊死，168 张海报的 Task.WhenAll 永不完成，首页切换卡在「正在加载」十几分钟。
    /// 现在每张海报自带 20s 全链路取消，且超时 host 直接熔断跳过其余海报。</para>
    private static readonly ConcurrentDictionary<string, byte> BadPosterHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>全进程共享的海报下载并发闸（懒加载后多个卡片会同时触发，不能各开各的 5 并发）。</summary>
    private static readonly SemaphoreSlim PosterGate = new(5);
    /// <summary>同一张海报（按落盘路径）只允许一个在途下载，避免列表重排 / 翻页时重复请求。</summary>
    private static readonly ConcurrentDictionary<string, Task> PosterInflight = new(StringComparer.Ordinal);

    /// <summary>只挂本地已经下好的海报（不发网络）：让缓存命中的卡片立即有图可显示。</summary>
    public static bool AttachCachedPoster(Film? film)
    {
        if (film is null || film.RealItemId is null)
        {
            return false;
        }
        var url = FindPic(film);
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }
        var path = Path.Combine(PosterDir(), Hash(url) + ".jpg");
        if (File.Exists(path) && new FileInfo(path).Length >= 1200)
        {
            film.PosterPath = path;
            film.BackdropPath = path;
            return true;
        }
        return false;
    }

    private static void AttachCachedPosters(List<Film> films)
    {
        foreach (var film in films)
        {
            AttachCachedPoster(film);
        }
    }

    /// <summary>
    /// 按需为单部影片下载海报（懒加载入口）：卡片真正进入可视区时才调用。
    /// 已有本地文件 / 已熔断 host / 同海报正在下载都会直接复用，不重复发请求。
    /// </summary>
    public static Task EnsurePosterAsync(Film? film)
    {
        if (film is null || film.RealItemId is null)
        {
            return Task.CompletedTask;
        }
        var url = FindPic(film);
        if (string.IsNullOrWhiteSpace(url))
        {
            return Task.CompletedTask;
        }
        if (!string.IsNullOrWhiteSpace(film.PosterPath) && File.Exists(film.PosterPath))
        {
            return Task.CompletedTask;
        }
        if (Uri.TryCreate(url, UriKind.Absolute, out var probeUri) &&
            BadPosterHosts.ContainsKey(probeUri.Host))
        {
            return Task.CompletedTask;
        }
        var path = Path.Combine(PosterDir(), Hash(url) + ".jpg");
        if (File.Exists(path) && new FileInfo(path).Length >= 1200)
        {
            film.PosterPath = path;
            film.BackdropPath = path;
            return Task.CompletedTask;
        }
        // Task.Run 包一层：确保字典先登记 Task，下载即使同步失败也不会在 TryRemove 之后才 Add。
        return PosterInflight.GetOrAdd(path, _ => Task.Run(() => DownloadOnePosterAsync(film, url, path)));
    }

    private static async Task DownloadOnePosterAsync(Film film, string url, string path)
    {
        var acquired = false;
        try
        {
            await PosterGate.WaitAsync().ConfigureAwait(false);
            acquired = true;
            if (!File.Exists(path) || new FileInfo(path).Length < 1200)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/122 Safari/537.36");
                // 全链路（连接 + 响应头 + body）20s 上限，body trickle 也能被取消。
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return;
                }
                var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                if (bytes.Length < 1200)
                {
                    return;
                }
                await File.WriteAllBytesAsync(path, bytes, cts.Token).ConfigureAwait(false);
            }
            film.PosterPath = path;
            film.BackdropPath = path;
        }
        catch (OperationCanceledException)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var badUri))
            {
                BadPosterHosts.TryAdd(badUri.Host, 0);
            }
        }
        catch
        {
        }
        finally
        {
            if (acquired)
            {
                PosterGate.Release();
            }
            PosterInflight.TryRemove(path, out _);
        }
    }

    /// <summary>
    /// 批量预取（搜索预热等非首页场景）：最多等 12 秒预算，预算内下多少算多少，
    /// 缺的海报走占位图，不影响调用方继续使用列表。
    /// </summary>
    private static async Task DownloadPostersAsync(List<Film> films)
    {
        try
        {
            var all = Task.WhenAll(films.Select(EnsurePosterAsync));
            await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(12))).ConfigureAwait(false);
        }
        catch
        {
        }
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

    private static int GetInt(JsonElement obj, string name, int fallback = 0)
    {
        if (!obj.TryGetProperty(name, out var node))
        {
            return fallback;
        }
        if (node.ValueKind == JsonValueKind.Number && node.TryGetInt32(out var n))
        {
            return n;
        }
        if (node.ValueKind == JsonValueKind.String && int.TryParse(node.GetString(), out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    /// <summary>解析 homeContent.filters（key → {key,name,value:[{n,v}]}）与 categoryContent 里同名结构。</summary>
    private static List<FilterGroupDto> ReadFilters(JsonElement doc, string categoryId)
    {
        var groups = new List<FilterGroupDto>();
        if (doc.ValueKind != JsonValueKind.Object ||
            !doc.TryGetProperty("filters", out var filters) ||
            filters.ValueKind != JsonValueKind.Object)
        {
            return groups;
        }
        if (string.IsNullOrWhiteSpace(categoryId) ||
            !filters.TryGetProperty(categoryId, out var arr) ||
            arr.ValueKind != JsonValueKind.Array)
        {
            return groups;
        }
        foreach (var node in arr.EnumerateArray())
        {
            var group = new FilterGroupDto
            {
                Key = GetString(node, "key"),
                Name = GetString(node, "name"),
            };
            if (node.TryGetProperty("value", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in values.EnumerateArray())
                {
                    group.Values.Add(new FilterValueDto
                    {
                        Name = GetString(v, "n"),
                        Value = GetString(v, "v"),
                    });
                }
            }
            if (!string.IsNullOrWhiteSpace(group.Key))
            {
                if (string.IsNullOrWhiteSpace(group.Name))
                {
                    group.Name = group.Key;
                }
                groups.Add(group);
            }
        }
        return groups;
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

    private const string ShortVideoUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";

    /// <summary>
    /// 短视 / SsspGuard 类源（「爱刷」本站）的兜底：episode.Url 本身是「每次 302 到一条随机短视频」的接口
    /// （av.npcq.cn/api.php?action=next_video、api.yujn.cn/api/heisis.php?type=video）。
    /// Android 端壳自己跟跳转能播；ART guest 里 playerContent 返回空串，宿主这里跟一次 302 拿直链。
    /// 只认落点是媒体（video/*，或 .mp4/.m3u8/.flv/.ts/... 扩展名）的跳转；普通网页一律返回 ""，
    /// 保持原来的「playerContent 返回空内容」报错，不把网页地址喂给 mpv。
    /// </summary>
    private static async Task<string> TryResolveShortVideoRedirectAsync(string episodeUrl)
    {
        if (string.IsNullOrWhiteSpace(episodeUrl) ||
            !Uri.TryCreate(episodeUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "";
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", ShortVideoUserAgent);
            using var resp = await RedirectProbeHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                    mediaType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase))
                {
                    return uri.ToString();
                }
                return "";
            }
            var status = (int)resp.StatusCode;
            if (status is >= 300 and < 400 && resp.Headers.Location is { } location)
            {
                var target = location.IsAbsoluteUri ? location : new Uri(uri, location);
                var path = target.AbsolutePath.ToLowerInvariant();
                var isMediaPath = path.EndsWith(".mp4") || path.EndsWith(".m3u8") || path.EndsWith(".flv")
                                  || path.EndsWith(".ts") || path.EndsWith(".mkv") || path.EndsWith(".webm");
                if (isMediaPath)
                {
                    return target.ToString();
                }
            }
        }
        catch
        {
            // 兜底失败不改变原来的报错路径
        }
        return "";
    }

    private static PlayInfoDto DirectMediaInfo(string title, string url) => new()
    {
        Title = title,
        Url = url,
        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = ShortVideoUserAgent,
        },
        Note = "已跟 302 取直链（playerContent 为空）",
    };
}
