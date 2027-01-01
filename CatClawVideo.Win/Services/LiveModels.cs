namespace CatClawVideo.Win.Services;

/// <summary>直播频道（TXT 的「频道名,地址」或 M3U 的 #EXTINF 条目）。</summary>
public sealed class LiveChannel
{
    public string Name { get; set; } = "";

    /// <summary>所属分组（TXT 的 #genre# 段名 / M3U 的 group-title）。</summary>
    public string Group { get; set; } = "";

    /// <summary>台标地址（M3U tvg-logo 或 TXT 里的 logo 属性）。</summary>
    public string Logo { get; set; } = "";

    /// <summary>多条线路（TXT 用 # 分隔 / M3U 同名合并）。</summary>
    public List<string> Urls { get; set; } = new();

    /// <summary>EPG 频道 id（tvg-id）或频道名，用于对齐节目单。</summary>
    public string EpgId { get; set; } = "";

    public string UserAgent { get; set; } = "";

    public string Referer { get; set; } = "";

    /// <summary>频道级回看配置（M3U catchup/catchup-source/catchup-replace）。</summary>
    public string CatchupType { get; set; } = "";
    public string CatchupSource { get; set; } = "";
    public string CatchupReplace { get; set; } = "";

    public LiveCatchup.Config? CatchupConfig =>
        string.IsNullOrWhiteSpace(CatchupSource)
            ? null
            : new LiveCatchup.Config
            {
                Type = CatchupType,
                Source = CatchupSource,
                Replace = CatchupReplace,
            };

    public int CurrentUrl { get; set; }

    public string PlayUrl => Urls.Count == 0 ? "" : Urls[Math.Clamp(CurrentUrl, 0, Urls.Count - 1)];

    public void NextUrl()
    {
        if (Urls.Count <= 1)
        {
            return;
        }
        CurrentUrl = (CurrentUrl + 1) % Urls.Count;
    }

    public Dictionary<string, string> Headers()
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(UserAgent))
        {
            headers["User-Agent"] = UserAgent;
        }
        if (!string.IsNullOrWhiteSpace(Referer))
        {
            headers["Referer"] = Referer;
        }
        return headers;
    }

    /// <summary>收藏用的稳定键（分组|频道名）。</summary>
    public string Key => $"{Group}|{Name}";
}

public sealed class LiveGroup
{
    public string Name { get; set; } = "";
    public List<LiveChannel> Channels { get; set; } = new();
}

/// <summary>EPG 节目。</summary>
public sealed class LiveProgram
{
    public string Title { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }

    public string RangeText => $"{Start:HH:mm}–{End:HH:mm}";

    public bool IsNow(DateTimeOffset now) => now >= Start && now < End;
}

/// <summary>直播源加载结果。</summary>
public sealed class LiveLoadResult
{
    public List<LiveGroup> Groups { get; set; } = new();
    public string Source { get; set; } = "";
    public string Error { get; set; } = "";
    /// <summary>M3U 头里带的 x-tvg-url（EPG 地址，可能为空）；用户没填 liveEpgUrl 时拿它兜底。</summary>
    public string EpgUrl { get; set; } = "";
    /// <summary>订阅 lives[] 条目上的订阅级回看配置（频道没有自己的 catchup 时回退到它）。</summary>
    public LiveCatchup.Config? Catchup { get; set; }

    public bool Ok => string.IsNullOrEmpty(Error) && Groups.Count > 0;

    public int ChannelCount => Groups.Sum(g => g.Channels.Count);

    public static LiveLoadResult Fail(string error) => new() { Error = error };
}
