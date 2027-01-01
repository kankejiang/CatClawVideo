using System.Text.Json;
using System.Text.Json.Serialization;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 用户偏好（<c>%LOCALAPPDATA%\CatClawVideo\prefs.json</c>）。
/// <para>以前设置页只改内存变量，重启就丢；业务数据（历史/收藏）仍走 Rust core，
/// 这里只放「用户选择」这一类不需要事务的配置。</para>
/// <para>写入是原子替换（tmp + rename），读失败一律回落到默认值 —— 坏掉的 prefs.json
/// 不能让 app 起不来。</para>
/// </summary>
public static class AppPrefs
{
    private static readonly object Gate = new();
    private static PrefsData _current = new();
    private static bool _loaded;

    public static string FilePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "CatClawVideo", "prefs.json");
        }
    }

    /// <summary>当前偏好对象。改完字段后调用 <see cref="Save"/> 落盘。</summary>
    public static PrefsData Current
    {
        get
        {
            lock (Gate)
            {
                if (!_loaded)
                {
                    _current = Read();
                    _loaded = true;
                }
                return _current;
            }
        }
    }

    /// <summary>偏好变化后触发（设置页改项、导入恢复都走它）。</summary>
    public static event Action? Changed;

    public static void Save()
    {
        PrefsData snapshot;
        lock (Gate)
        {
            snapshot = _current;
        }
        Write(snapshot);
        Changed?.Invoke();
    }

    /// <summary>用另一份偏好整体替换（配置恢复用）。</summary>
    public static void Replace(PrefsData data)
    {
        lock (Gate)
        {
            _current = data ?? new PrefsData();
            _loaded = true;
        }
        Write(_current);
        Changed?.Invoke();
    }

    public static void Reload()
    {
        lock (Gate)
        {
            _current = Read();
            _loaded = true;
        }
        Changed?.Invoke();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static PrefsData Read()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path))
            {
                return new PrefsData();
            }
            var text = File.ReadAllText(path).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(text))
            {
                return new PrefsData();
            }
            var data = JsonSerializer.Deserialize<PrefsData>(text, JsonOptions);
            return data is null ? new PrefsData() : Clamp(data);
        }
        catch
        {
            return new PrefsData();
        }
    }

    public static void Write(PrefsData data)
    {
        try
        {
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var text = JsonSerializer.Serialize(Clamp(data), JsonOptions);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // 偏好写不进去只影响下次启动，不能中断正在进行的播放/设置
        }
    }

    /// <summary>把越界值夹回合法区间：外部编辑 / 旧版本文件都可能带离谱数字。</summary>
    internal static PrefsData Clamp(PrefsData d)
    {
        d.Theme = string.IsNullOrWhiteSpace(d.Theme) ? "theater" : d.Theme.Trim().ToLowerInvariant();
        if (d.Theme is not ("theater" or "black" or "warm" or "light"))
        {
            // 不认识就回默认色板，免得设置页四个主题按钮全不亮。
            d.Theme = "theater";
        }
        d.StartPage = string.IsNullOrWhiteSpace(d.StartPage) ? "home" : d.StartPage.Trim().ToLowerInvariant();
        // 旧版本的片源页已并入设置：以前存过 sources 的启动页迁移为 settings。
        if (d.StartPage == "sources")
        {
            d.StartPage = "settings";
        }
        // 运行方案统一为 tinydroid（旧的 lite / vm 自动迁移）。
        d.SpiderRuntime = SpiderRuntimeMode.Tinydroid;
        d.DefaultSpeed = Math.Clamp(d.DefaultSpeed <= 0 ? 1.0 : d.DefaultSpeed, 0.25, 4.0);
        d.SubtitleScale = Math.Clamp(d.SubtitleScale <= 0 ? 1.0 : d.SubtitleScale, 0.5, 4.0);
        d.SubtitleFontSize = Math.Clamp(d.SubtitleFontSize <= 0 ? 44 : d.SubtitleFontSize, 20, 120);
        d.HistoryLimit = Math.Clamp(d.HistoryLimit <= 0 ? 100 : d.HistoryLimit, 10, 500);
        // 2026-12-19：旧的「12 站」上限被证实把订阅后半段的大源全截掉了
        // （安卓搜 53 条，Windows 只有 5 条：盘她×2 / 哔哩合集都在第 29 位之后）。
        // 对齐安卓「所有可搜索站点都搜」：旧默认 12 / 未设置都升到 64（= 全部）。
        if (d.SearchMaxSites <= 0 || d.SearchMaxSites == 12)
        {
            d.SearchMaxSites = 64;
        }
        d.SearchMaxSites = Math.Clamp(d.SearchMaxSites, 1, 64);
        d.SearchColumns = Math.Clamp(d.SearchColumns <= 0 ? 4 : d.SearchColumns, 2, 8);
        d.DanmakuFontSize = Math.Clamp(d.DanmakuFontSize <= 0 ? 42 : d.DanmakuFontSize, 16, 96);
        d.DanmakuOpacity = Math.Clamp(d.DanmakuOpacity <= 0 ? 0.85 : d.DanmakuOpacity, 0.2, 1.0);
        d.DanmakuSeconds = Math.Clamp(d.DanmakuSeconds <= 0 ? 10.0 : d.DanmakuSeconds, 4.0, 20.0);
        d.DanmakuApi = (d.DanmakuApi ?? "").Trim();
        d.DanmakuBlockWords = NormalizeBlockWords(d.DanmakuBlockWords);
        d.LiveApiUrl = (d.LiveApiUrl ?? "").Trim();
        d.LiveEpgUrl = (d.LiveEpgUrl ?? "").Trim();
        d.TmdbApiKey = (d.TmdbApiKey ?? "").Trim();
        d.WebDavUrl = (d.WebDavUrl ?? "").Trim();
        d.WebDavUser = (d.WebDavUser ?? "").Trim();
        d.WebDavPassword ??= "";
        // 老版本只有单条 LiveApiUrl → 迁移成列表；列表与活动源保持同步
        d.LiveApiUrls = (d.LiveApiUrls ?? new List<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        d.SyncLiveUrls();
        d.LiveFavorites ??= new List<string>();
        d.SearchHistory = (d.SearchHistory ?? new List<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        d.SearchSiteKeys = (d.SearchSiteKeys ?? new List<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        d.VideoAspect = string.IsNullOrWhiteSpace(d.VideoAspect) ? "fit" : d.VideoAspect.Trim();
        d.DecoderMode = string.IsNullOrWhiteSpace(d.DecoderMode) ? "auto-safe" : d.DecoderMode.Trim();
        d.FilmSkips = NormalizeSkips(d.FilmSkips);
        d.FilmPlayback = NormalizeFilmPlayback(d.FilmPlayback);
        return d;
    }

    // ── 按影片记忆：片头片尾 / 播放偏好 ─────────────────────────

    /// <summary>影片级 key（站点#条目）；本地文件 / 测试信号等非真实条目返回空串（不记忆）。</summary>
    public static string FilmKey(Film? film)
    {
        if (film is not { IsReal: true }) return "";
        var site = (film.RealSiteKey ?? "").Trim();
        var item = (film.RealItemId ?? "").Trim();
        return site.Length == 0 || item.Length == 0 ? "" : $"{site}#{item}";
    }

    public static SkipMarkData? GetSkip(string filmKey)
        => filmKey.Length > 0 && Current.FilmSkips.TryGetValue(filmKey, out var value) ? value : null;

    /// <summary>更新某部片的片头 / 片尾（毫秒）；两项都为 0 就删掉这条记录。</summary>
    public static void SetSkip(string filmKey, int startMs, int endMs)
    {
        if (filmKey.Length == 0) return;
        var start = Math.Clamp(startMs, 0, 6 * 3600 * 1000);
        var end = Math.Clamp(endMs, 0, 2 * 3600 * 1000);
        if (start == 0 && end == 0)
        {
            Current.FilmSkips.Remove(filmKey);
        }
        else
        {
            Current.FilmSkips[filmKey] = new SkipMarkData { StartMs = start, EndMs = end };
        }
        Save();
    }

    public static FilmPlaybackData? GetFilmPlayback(string filmKey)
        => filmKey.Length > 0 && Current.FilmPlayback.TryGetValue(filmKey, out var value) ? value : null;

    /// <summary>修改并落盘某部片的倍速 / 画面比例 / 音轨 / 字幕轨记忆。</summary>
    public static void UpdateFilmPlayback(string filmKey, Action<FilmPlaybackData> mutate)
    {
        if (filmKey.Length == 0 || mutate is null) return;
        if (!Current.FilmPlayback.TryGetValue(filmKey, out var data))
        {
            data = new FilmPlaybackData();
            Current.FilmPlayback[filmKey] = data;
        }
        mutate(data);
        if (data.Speed is null && data.Aspect is null && data.AudioTrack is null && data.SubTrack is null)
        {
            Current.FilmPlayback.Remove(filmKey);
        }
        Save();
    }

    private static string NormalizeBlockWords(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(200);
        return string.Join("\n", lines);
    }

    private static Dictionary<string, SkipMarkData> NormalizeSkips(Dictionary<string, SkipMarkData>? source)
    {
        var result = new Dictionary<string, SkipMarkData>(StringComparer.Ordinal);
        if (source is null) return result;
        foreach (var (rawKey, value) in source)
        {
            var key = rawKey?.Trim() ?? "";
            if (key.Length == 0 || value is null) continue;
            var start = Math.Clamp(value.StartMs, 0, 6 * 3600 * 1000);
            var end = Math.Clamp(value.EndMs, 0, 2 * 3600 * 1000);
            if (start == 0 && end == 0) continue;
            if (result.Count >= 400) break;
            result[key] = new SkipMarkData { StartMs = start, EndMs = end };
        }
        return result;
    }

    private static Dictionary<string, FilmPlaybackData> NormalizeFilmPlayback(Dictionary<string, FilmPlaybackData>? source)
    {
        var result = new Dictionary<string, FilmPlaybackData>(StringComparer.Ordinal);
        if (source is null) return result;
        foreach (var (rawKey, value) in source)
        {
            var key = rawKey?.Trim() ?? "";
            if (key.Length == 0 || value is null) continue;
            var aspect = value.Aspect?.Trim();
            if (aspect is not ("fit" or "fill" or "16:9" or "4:3" or "original")) aspect = null;
            var data = new FilmPlaybackData
            {
                Speed = value.Speed is > 0 ? Math.Clamp(value.Speed.Value, 0.25, 4.0) : null,
                Aspect = aspect,
                AudioTrack = CleanTrackKey(value.AudioTrack),
                SubTrack = CleanTrackKey(value.SubTrack),
            };
            if (data.Speed is null && data.Aspect is null && data.AudioTrack is null && data.SubTrack is null) continue;
            if (result.Count >= 400) break;
            result[key] = data;
        }
        return result;
    }

    private static string? CleanTrackKey(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return null;
        return text.Length > 200 ? text[..200] : text;
    }
}

/// <summary>
/// prefs.json 的结构。新增字段必须带默认值 —— 老文件里没有这个键时要用默认行为，
/// 不能让用户升级后被「关闭」这种意外状态打过。
/// </summary>
public sealed class PrefsData
{
    // ── 外观 / 启动 ───────────────────────────────────────────────
    /// <summary>theater | black | warm | light（与 ThemeService 的色板键一致）</summary>
    public string Theme { get; set; } = "theater";

    /// <summary>启动默认页：home | search | live | library | settings（旧值 sources 读取时迁移为 settings）</summary>
    public string StartPage { get; set; } = "home";

    /// <summary>解析方案：统一为 tinydroid（旧的 lite / vm 读取时自动迁移）。</summary>
    public string SpiderRuntime { get; set; } = SpiderRuntimeMode.Tinydroid;

    // ── 播放 ─────────────────────────────────────────────────────
    /// <summary>硬解：auto-safe / auto / no</summary>
    public string DecoderMode { get; set; } = "auto-safe";

    /// <summary>默认倍速</summary>
    public double DefaultSpeed { get; set; } = 1.0;

    /// <summary>默认画面比例：fit | fill | 16:9 | 4:3 | original</summary>
    public string VideoAspect { get; set; } = "fit";

    /// <summary>一集放完自动下一集</summary>
    public bool AutoNext { get; set; } = true;

    /// <summary>首帧超时 / 解析失败时自动换下一条线路</summary>
    public bool AutoSwitchLine { get; set; } = true;

    /// <summary>收藏/历史在当前源失效时，自动跨当前订阅的可搜站点找回同名影片。默认关，避免同名误切。</summary>
    public bool AutoCrossSourceRecover { get; set; }

    /// <summary>进入播放时从上次位置续播</summary>
    public bool ResumePlayback { get; set; } = true;

    /// <summary>字幕字号（ASS 样式里用，单位 px）</summary>
    public int SubtitleFontSize { get; set; } = 44;

    /// <summary>字幕缩放（sub-scale）</summary>
    public double SubtitleScale { get; set; } = 1.0;

    /// <summary>字幕延迟步进（秒，± 按钮用）</summary>
    public double SubtitleDelayStep { get; set; } = 0.1;

    // ── 弹幕 ─────────────────────────────────────────────────────
    public bool DanmakuEnabled { get; set; } = true;

    /// <summary>自定义弹幕接口，空 = 用内置 danmaku 接口</summary>
    public string DanmakuApi { get; set; } = "";

    /// <summary>可选 TMDB v3 API Key：填写后详情缺演职员/简介时回退 TMDB，留空继续只用豆瓣。</summary>
    public string TmdbApiKey { get; set; } = "";

    /// <summary>WebDAV 配置备份/恢复地址（如坚果云 / Nextcloud 的 WebDAV 根目录或完整文件地址）。</summary>
    public string WebDavUrl { get; set; } = "";
    public string WebDavUser { get; set; } = "";
    public string WebDavPassword { get; set; } = "";

    /// <summary>弹幕屏蔽词：每行一条，命中的弹幕不显示；/正则/ 写法按正则匹配。</summary>
    public string DanmakuBlockWords { get; set; } = "";

    public int DanmakuFontSize { get; set; } = 42;

    public double DanmakuOpacity { get; set; } = 0.85;

    /// <summary>一条弹幕滚过屏幕的秒数</summary>
    public double DanmakuSeconds { get; set; } = 10.0;

    /// <summary>弹幕区域占比（0.25/0.5/0.75/1.0 三档常用）</summary>
    public double DanmakuArea { get; set; } = 0.5;

    // ── 按影片记忆：片头片尾跳过 / 手选播放偏好 ─────────────────
    /// <summary>片头片尾跳过（key = 站点#条目；对齐 Android Prefs.skip.start/skip.end）。</summary>
    public Dictionary<string, SkipMarkData> FilmSkips { get; set; } = new();

    /// <summary>按影片记住的手选倍速 / 画面比例 / 音轨 / 字幕轨。</summary>
    public Dictionary<string, FilmPlaybackData> FilmPlayback { get; set; } = new();

    // ── 搜索 / 片库 ───────────────────────────────────────────────
    /// <summary>聚合搜索最多搜多少个站点（64 = 全部；对齐安卓「所有可搜索站点都搜」）</summary>
    public int SearchMaxSites { get; set; } = 64;

    public int SearchColumns { get; set; } = 4;

    /// <summary>历史最多保留条数</summary>
    public int HistoryLimit { get; set; } = 100;

    /// <summary>首页是否默认全站聚合搜索（false = 只搜当前站点）</summary>
    public bool SearchAllByDefault { get; set; } = true;

    /// <summary>搜索结果视图：false = 列表，true = 缩略图网格（对齐安卓 search.gridView）。</summary>
    public bool SearchGridView { get; set; }

    /// <summary>最近搜索历史（去重、最新在前，最多 8 条，对齐安卓 search.history）。</summary>
    public List<string> SearchHistory { get; set; } = new();

    /// <summary>参与搜索的站点 key；空 = 全部可搜索站点（对齐安卓 search.siteKeys）。</summary>
    public List<string> SearchSiteKeys { get; set; } = new();

    /// <summary>启动时顺手检查一次片源可用性</summary>
    public bool CheckSourceOnStartup { get; set; } = true;

    // ── 直播 ─────────────────────────────────────────────────────
    public string LiveApiUrl { get; set; } = "";

    /// <summary>
    /// 已保存的直播源列表（对齐 Android 的 `Prefs.liveUrls`）。
    /// <para>[LiveApiUrl] 始终是**当前使用中的那一条**；列表只负责管理多条源。
    /// 老版本只有单条 [LiveApiUrl]，读取时自动迁移进列表。</para>
    /// </summary>
    public List<string> LiveApiUrls { get; set; } = new();

    public string LiveEpgUrl { get; set; } = "";

    /// <summary>把当前使用的直播源同步进列表（保持第一位是活动源）。</summary>
    public void SyncLiveUrls()
    {
        LiveApiUrls ??= new List<string>();
        var active = (LiveApiUrl ?? "").Trim();
        LiveApiUrls = LiveApiUrls
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (active.Length == 0)
        {
            LiveApiUrl = LiveApiUrls.FirstOrDefault() ?? "";
            return;
        }
        // 只补齐缺失，不重排已有顺序：用户看到的列表顺序应当稳定
        if (!LiveApiUrls.Any(x => string.Equals(x, active, StringComparison.OrdinalIgnoreCase)))
        {
            LiveApiUrls.Insert(0, active);
        }
        LiveApiUrl = active;
    }

    /// <summary>收藏的频道名（"组|频道"）</summary>
    public List<string> LiveFavorites { get; set; } = new();

    /// <summary>上次播放的直播频道</summary>
    public string LiveLastChannel { get; set; } = "";

    // ── 其它 ─────────────────────────────────────────────────────
    /// <summary>上次选择的本地文件目录</summary>
    public string LocalFolder { get; set; } = "";

    /// <summary>是否已看过首次使用引导</summary>
    public bool FirstRunDone { get; set; }
}

/// <summary>片头 / 片尾跳过（毫秒）：片头 = 起播下限；片尾 = 距结尾剩余该值时自动下一集。</summary>
public sealed class SkipMarkData
{
    public int StartMs { get; set; }
    public int EndMs { get; set; }
}

/// <summary>按影片记住的播放偏好；null 字段 = 没选过，沿用全局默认。</summary>
public sealed class FilmPlaybackData
{
    public double? Speed { get; set; }
    public string? Aspect { get; set; }
    /// <summary>音轨签名（lang|title|codec）或 "off"。</summary>
    public string? AudioTrack { get; set; }
    /// <summary>字幕轨签名（lang|title|codec）或 "off"。</summary>
    public string? SubTrack { get; set; }
}
