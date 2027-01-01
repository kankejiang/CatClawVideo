using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>一部影片的更新追踪记录：已确认的集数 + 已发现但用户还没查看的新增集数。</summary>
public sealed class TrackedVideoUpdate
{
    public string SourceId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Cover { get; set; }
    public int KnownEpisodes { get; set; }
    public int NewEpisodes { get; set; }
    public string? LatestEpisode { get; set; }
    public long CheckedAt { get; set; }
}

/// <summary>
/// 更新提醒：启动后延迟后台扫描观看历史与收藏里的影片，比对详情接口最新集数。
/// 状态单独落盘到 <c>%LOCALAPPDATA%\CatClawVideo\updates.json</c>，不改动 Rust core 的数据结构。
/// </summary>
public static class UpdateReminderService
{
    private static readonly object Gate = new();
    private static readonly string StatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CatClawVideo", "updates.json");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };
    /// <summary>同一部片两次追更检查的最小间隔：避免每次启动都把收藏/历史全站重扫一遍。</summary>
    private static readonly TimeSpan ScanThrottle = TimeSpan.FromHours(12);
    /// <summary>单次启动最多检查的条目数（收藏优先、历史按最近顺序）。</summary>
    private const int MaxScanEntries = 60;
    /// <summary>单次追更扫描总时间预算：到点就收工，剩余条目留给下次启动。</summary>
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(45);
    private static readonly Regex[] EpisodePatterns =
    {
        new(@"全\s*(\d+)\s*[集期话]", RegexOptions.Compiled),
        new(@"更新(?:至|到)?\s*第?\s*(\d+)\s*[集期话]", RegexOptions.Compiled),
        new(@"第?\s*(\d+)\s*[集期话]\s*全", RegexOptions.Compiled),
        new(@"共\s*(\d+)\s*[集期话]", RegexOptions.Compiled),
        new(@"(\d+)\s*[集期话]", RegexOptions.Compiled),
    };

    private static List<TrackedVideoUpdate> _items = new();
    private static bool _initialized;
    private static int _scanStarted;

    /// <summary>更新数量/内容变化时触发（可能在后台线程触发，界面需自行切回 UI 线程）。</summary>
    public static event Action? Changed;

    public static int TotalNewEpisodes
    {
        get
        {
            lock (Gate)
            {
                EnsureLoadedLocked();
                return _items.Sum(x => Math.Max(0, x.NewEpisodes));
            }
        }
    }

    public static int UpdatedFilmCount
    {
        get
        {
            lock (Gate)
            {
                EnsureLoadedLocked();
                return _items.Count(x => x.NewEpisodes > 0);
            }
        }
    }

    public static int GetNewEpisodes(string? sourceId, string? itemId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId)) return 0;
        lock (Gate)
        {
            EnsureLoadedLocked();
            var item = FindLocked(sourceId, itemId);
            return item is null ? 0 : Math.Max(0, item.NewEpisodes);
        }
    }

    public static void Initialize()
    {
        lock (Gate)
        {
            EnsureLoadedLocked();
        }
    }

    /// <summary>启动时调用一次：延后等待首页首次加载结束，再后台扫描。</summary>
    public static async Task ScanOnStartupAsync()
    {
        if (Interlocked.Exchange(ref _scanStarted, 1) != 0) return;
        try
        {
            Initialize();
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            // 首页首次列表/预热还在用 JVM 桥时先等一下（最多约 20 秒），避免和用户首屏抢通道。
            for (var i = 0; i < 20; i++)
            {
                if (CatalogStore.Films.Count > 0) break;
                await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            await ScanAsync().ConfigureAwait(false);
        }
        catch
        {
            // 后台提醒失败不影响主流程；下次启动会再试
        }
    }

    private sealed class ScanEntry
    {
        public string SourceId { get; init; } = "";
        public string ItemId { get; init; } = "";
        public string Title { get; init; } = "";
        public string? Cover { get; init; }
        public string? Remarks { get; init; }
    }

    private static async Task ScanAsync()
    {
        List<HistoryItemDto> history;
        List<FavoriteItemDto> favorites;
        try
        {
            var historyTask = PlaybackStore.ListAsync(200);
            var favTask = PlaybackStore.ListFavoritesAsync();
            await Task.WhenAll(historyTask, favTask).ConfigureAwait(false);
            history = historyTask.Result ?? new List<HistoryItemDto>();
            favorites = favTask.Result ?? new List<FavoriteItemDto>();
        }
        catch
        {
            return;
        }

        var entries = new Dictionary<string, ScanEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var fav in favorites)
        {
            if (string.IsNullOrWhiteSpace(fav.SourceId) || string.IsNullOrWhiteSpace(fav.ItemId)) continue;
            entries[KeyOf(fav.SourceId, fav.ItemId)] = new ScanEntry
            {
                SourceId = fav.SourceId,
                ItemId = fav.ItemId,
                Title = fav.Title,
                Cover = fav.Cover,
                Remarks = fav.Remarks,
            };
        }
        foreach (var row in history)
        {
            if (string.IsNullOrWhiteSpace(row.SourceId) || string.IsNullOrWhiteSpace(row.ItemId)) continue;
            var key = KeyOf(row.SourceId, row.ItemId);
            if (!entries.ContainsKey(key))
            {
                entries[key] = new ScanEntry
                {
                    SourceId = row.SourceId,
                    ItemId = row.ItemId,
                    Title = row.Title,
                    Cover = row.Cover,
                    Remarks = null,
                };
            }
        }

        var pruned = false;
        lock (Gate)
        {
            EnsureLoadedLocked();
            for (var i = _items.Count - 1; i >= 0; i--)
            {
                if (!entries.ContainsKey(KeyOf(_items[i].SourceId, _items[i].ItemId)))
                {
                    _items.RemoveAt(i);
                    pruned = true;
                }
            }
            if (pruned) SaveLocked();
        }
        if (pruned) Changed?.Invoke();
        if (entries.Count == 0) return;

        TvBoxConfigDoc config;
        try
        {
            config = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
        }
        catch
        {
            return;
        }
        var sites = new Dictionary<string, TvBoxSiteConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in config.Sites)
        {
            if (!string.IsNullOrWhiteSpace(site.Key)) sites.TryAdd(site.Key, site);
        }
        if (sites.Count == 0) return;

        var failedSites = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Dictionary<string, long> checkedAt;
        lock (Gate)
        {
            EnsureLoadedLocked();
            checkedAt = _items.ToDictionary(x => KeyOf(x.SourceId, x.ItemId), x => x.CheckedAt, StringComparer.OrdinalIgnoreCase);
        }
        var deadline = Environment.TickCount64 + (long)ScanBudget.TotalMilliseconds;
        var attempted = 0;
        foreach (var entry in entries.Values)
        {
            if (attempted >= MaxScanEntries || Environment.TickCount64 >= deadline)
            {
                break;
            }
            var entryKey = KeyOf(entry.SourceId, entry.ItemId);
            if (checkedAt.TryGetValue(entryKey, out var lastChecked) &&
                lastChecked > 0 &&
                nowMs - lastChecked < (long)ScanThrottle.TotalMilliseconds)
            {
                continue;
            }
            var candidates = new List<(TvBoxSiteConfig Site, string ItemId)>();
            if (sites.TryGetValue(entry.SourceId, out var sourceSite))
            {
                candidates.Add((sourceSite, entry.ItemId));
            }
            try
            {
                var alias = CrossSourceAliasStore.Find(entry.SourceId, entry.ItemId);
                if (alias is not null &&
                    sites.TryGetValue(alias.TargetSourceId, out var targetSite) &&
                    !candidates.Any(x => string.Equals(x.Site.Key, targetSite.Key, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(x.ItemId, alias.TargetItemId, StringComparison.Ordinal)))
                {
                    candidates.Add((targetSite, alias.TargetItemId));
                }
            }
            catch
            {
                // 别名记录损坏时忽略，只用原站点查
            }

            attempted++;
            RealCatalogService.DetailSummary? summary = null;
            foreach (var (site, itemId) in candidates)
            {
                if (Environment.TickCount64 >= deadline)
                {
                    break;
                }
                if (failedSites.TryGetValue(site.Key, out var failCount) && failCount >= 2) continue;
                var remainingMs = Math.Max(2000, deadline - Environment.TickCount64);
                try
                {
                    summary = await RealCatalogService.FetchDetailSummaryAsync(
                        site, itemId, entry.Title, entry.Remarks,
                        TimeSpan.FromMilliseconds(Math.Min(12000, remainingMs))).ConfigureAwait(false);
                }
                catch
                {
                    summary = null;
                }
                if (summary is not null)
                {
                    failedSites[site.Key] = 0;
                    break;
                }
                failedSites[site.Key] = failCount + 1;
            }
            if (summary is null) continue;
            ApplyScanResult(entry, summary);
        }
    }

    private static void ApplyScanResult(ScanEntry entry, RealCatalogService.DetailSummary summary)
    {
        if (summary.Episodes <= 0) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changed = false;
        lock (Gate)
        {
            EnsureLoadedLocked();
            var existing = FindLocked(entry.SourceId, entry.ItemId);
            if (existing is null)
            {
                var baseline = ParseEpisodeCount(entry.Remarks);
                var added = baseline > 0 && summary.Episodes > baseline ? summary.Episodes - baseline : 0;
                _items.Add(new TrackedVideoUpdate
                {
                    SourceId = entry.SourceId,
                    ItemId = entry.ItemId,
                    Title = entry.Title,
                    Cover = entry.Cover,
                    KnownEpisodes = summary.Episodes,
                    NewEpisodes = added,
                    LatestEpisode = summary.LatestEpisode,
                    CheckedAt = now,
                });
                changed = true;
            }
            else
            {
                if (summary.Episodes > existing.KnownEpisodes)
                {
                    existing.NewEpisodes += summary.Episodes - existing.KnownEpisodes;
                    existing.KnownEpisodes = summary.Episodes;
                }
                if (!string.IsNullOrWhiteSpace(entry.Title)) existing.Title = entry.Title;
                if (entry.Cover is not null) existing.Cover = entry.Cover;
                if (!string.IsNullOrWhiteSpace(summary.LatestEpisode)) existing.LatestEpisode = summary.LatestEpisode;
                existing.CheckedAt = now;
                changed = true;
            }
            if (changed) SaveLocked();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>用户打开某片详情：清掉它的待更新数，并把已知集数推进到当前最新。</summary>
    public static void MarkSeen(string? sourceId, string? itemId, string title, string? cover,
        int currentEpisodes, string? latestEpisode)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId) || currentEpisodes <= 0)
        {
            return;
        }
        var changed = false;
        lock (Gate)
        {
            EnsureLoadedLocked();
            var existing = FindLocked(sourceId, itemId);
            if (existing is null)
            {
                _items.Add(new TrackedVideoUpdate
                {
                    SourceId = sourceId,
                    ItemId = itemId,
                    Title = title,
                    Cover = cover,
                    KnownEpisodes = currentEpisodes,
                    NewEpisodes = 0,
                    LatestEpisode = latestEpisode,
                    CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                changed = true;
            }
            else
            {
                var targetKnown = Math.Max(existing.KnownEpisodes, currentEpisodes);
                var titleChanged = !string.IsNullOrWhiteSpace(title) && existing.Title != title;
                var coverChanged = cover is not null && existing.Cover != cover;
                var latestChanged = !string.IsNullOrWhiteSpace(latestEpisode) &&
                                    existing.LatestEpisode != latestEpisode;
                changed = existing.NewEpisodes != 0 ||
                          existing.KnownEpisodes != targetKnown ||
                          titleChanged || coverChanged || latestChanged;
                existing.Title = string.IsNullOrWhiteSpace(title) ? existing.Title : title;
                existing.Cover = cover ?? existing.Cover;
                existing.KnownEpisodes = targetKnown;
                existing.NewEpisodes = 0;
                existing.LatestEpisode = string.IsNullOrWhiteSpace(latestEpisode)
                    ? existing.LatestEpisode
                    : latestEpisode;
                if (changed)
                {
                    existing.CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
            }
            if (changed) SaveLocked();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>收藏/历史被删除或清空后调用：移除已经不在片库里的追踪记录。</summary>
    public static async Task PruneAsync()
    {
        List<HistoryItemDto> history;
        List<FavoriteItemDto> favorites;
        try
        {
            var historyTask = PlaybackStore.ListAsync(200);
            var favTask = PlaybackStore.ListFavoritesAsync();
            await Task.WhenAll(historyTask, favTask).ConfigureAwait(false);
            history = historyTask.Result ?? new List<HistoryItemDto>();
            favorites = favTask.Result ?? new List<FavoriteItemDto>();
        }
        catch
        {
            return;
        }
        var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fav in favorites)
        {
            if (!string.IsNullOrWhiteSpace(fav.SourceId) && !string.IsNullOrWhiteSpace(fav.ItemId))
            {
                valid.Add(KeyOf(fav.SourceId, fav.ItemId));
            }
        }
        foreach (var row in history)
        {
            if (!string.IsNullOrWhiteSpace(row.SourceId) && !string.IsNullOrWhiteSpace(row.ItemId))
            {
                valid.Add(KeyOf(row.SourceId, row.ItemId));
            }
        }
        var removed = false;
        lock (Gate)
        {
            EnsureLoadedLocked();
            for (var i = _items.Count - 1; i >= 0; i--)
            {
                if (!valid.Contains(KeyOf(_items[i].SourceId, _items[i].ItemId)))
                {
                    _items.RemoveAt(i);
                    removed = true;
                }
            }
            if (removed) SaveLocked();
        }
        if (removed) Changed?.Invoke();
    }

    /// <summary>从收藏备注（如「更新至12集」「全24集」「12集全」）解析集数基线。</summary>
    public static int ParseEpisodeCount(string? remarks)
    {
        var text = remarks?.Trim();
        if (string.IsNullOrEmpty(text)) return 0;
        foreach (var pattern in EpisodePatterns)
        {
            var match = pattern.Match(text);
            if (!match.Success) continue;
            if (int.TryParse(match.Groups[1].Value, out var value) && value > 0) return value;
        }
        return 0;
    }

    private static string KeyOf(string sourceId, string itemId) => $"{sourceId}\u001f{itemId}";

    private static TrackedVideoUpdate? FindLocked(string sourceId, string itemId)
        => _items.FirstOrDefault(x =>
            string.Equals(x.SourceId, sourceId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.ItemId, itemId, StringComparison.Ordinal));

    private static void EnsureLoadedLocked()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            if (!File.Exists(StatePath)) return;
            var json = File.ReadAllText(StatePath);
            var loaded = JsonSerializer.Deserialize<List<TrackedVideoUpdate>>(json, JsonOptions);
            if (loaded is not null)
            {
                _items = loaded
                    .Where(x => !string.IsNullOrWhiteSpace(x.SourceId) && !string.IsNullOrWhiteSpace(x.ItemId))
                    .ToList();
            }
        }
        catch
        {
            _items = new List<TrackedVideoUpdate>();
        }
    }

    private static void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(StatePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, JsonOptions));
            File.Move(tmp, StatePath, overwrite: true);
        }
        catch
        {
            // 写入失败只影响本次提醒状态持久化，不打断用户操作
        }
    }
}