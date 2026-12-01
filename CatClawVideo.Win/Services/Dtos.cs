using System.Text.Json.Serialization;

namespace CatClawVideo.Win.Services;

public sealed class SourceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Location { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public string KindLabel => Kind switch
    {
        "catclaw" => "猫爪源",
        "maccms" => "MacCMS",
        _ => Kind,
    };

    public override string ToString() => Name;
}

public sealed class CategoryDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class VodItemDto
{
    public string Id { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Cover { get; set; }
    public string? Category { get; set; }
    public string? Year { get; set; }
    public string? Area { get; set; }
    public string? Remarks { get; set; }
    public double Score { get; set; }
    public string? Actors { get; set; }
    public string? Director { get; set; }
    public string? Description { get; set; }
}

public sealed class EpisodeDto
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class PlayLineDto
{
    public string Name { get; set; } = "";
    public List<EpisodeDto> Episodes { get; set; } = new();
}

public sealed class PlayInfoDto
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public Dictionary<string, string> Headers { get; set; } = new();
    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public string? Note { get; set; }

    /// <summary>playerContent 的 danmaku 钩子（Guard 源用它触发网盘配置，也可能直出弹幕）。</summary>
    public string? DanmakuUrl { get; set; }

    /// <summary>playerContent 的原始 parse / jx 标记，排查播放链时用。</summary>
    public int Parse { get; set; }
    public bool ForceParse { get; set; }
}

/// <summary>TVBox homeContent 的多维筛选器（filters[type_id]）：key/name + 可选值。</summary>
public sealed class FilterGroupDto
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public List<FilterValueDto> Values { get; set; } = new();
}

public sealed class FilterValueDto
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>一个分类/筛选组合下的一页结果。</summary>
public sealed class CategoryPageDto
{
    public List<VodItemDto> Items { get; set; } = new();
    public int Page { get; set; } = 1;
    public int PageCount { get; set; }
    public int Limit { get; set; }
    public int Total { get; set; }
}

public sealed class HomeDto
{
    public SourceDto Source { get; set; } = new();
    public List<CategoryDto> Categories { get; set; } = new();
    public string ActiveCategoryId { get; set; } = "";
    public List<VodItemDto> Items { get; set; } = new();
}

public sealed class ItemsDto
{
    public List<VodItemDto> Items { get; set; } = new();
    public int Page { get; set; }
}

public sealed class SearchDto
{
    public List<VodItemDto> Items { get; set; } = new();
    public List<SearchErrorDto> Errors { get; set; } = new();
}

public sealed class SearchErrorDto
{
    public string Source { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class DetailDto
{
    public VodItemDto Item { get; set; } = new();
    public List<PlayLineDto> Lines { get; set; } = new();
    public SourceDto Source { get; set; } = new();
}

public sealed class AddedSourcesDto
{
    public List<SourceDto> Added { get; set; } = new();
    public List<SkippedDto> Skipped { get; set; } = new();
}

public sealed class SkippedDto
{
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class PlayerStateDto
{
    public double? TimePos { get; set; }
    public double? Duration { get; set; }
    public bool Paused { get; set; }
    public bool Idle { get; set; }
    public bool Eof { get; set; }
    public double Volume { get; set; }
    public long Width { get; set; }
    public long Height { get; set; }
    public string Title { get; set; } = "";
    public double Speed { get; set; } = 1.0;
    public string Aid { get; set; } = "";
    public string Sid { get; set; } = "";
    public string Aspect { get; set; } = "";
    public double SubDelay { get; set; }
    public double SubScale { get; set; } = 1.0;
    public bool SubVisibility { get; set; }
    public string VideoFormat { get; set; } = "";
    public string AudioCodec { get; set; } = "";
    public double Bitrate { get; set; }

    /// <summary>"1920×1080" 形式的分辨率标签。</summary>
    public string Resolution => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "";

    /// <summary>码率标签（Mbps，mpv 给的是 bit/s）。</summary>
    public string BitrateText => Bitrate > 0 ? $"{Bitrate / 1_000_000:0.0} Mbps" : "";
}

/// <summary>mpv 的轨道枚举结果（player.tracks）。</summary>
public sealed class PlayerTracksDto
{
    public List<PlayerTrackDto> Audio { get; set; } = new();
    public List<PlayerTrackDto> Sub { get; set; } = new();
    public List<PlayerTrackDto> Video { get; set; } = new();
    public int Count { get; set; }
}

public sealed class PlayerTrackDto
{
    public int Id { get; set; }
    public string Type { get; set; } = "";
    public string Lang { get; set; } = "";
    public string Title { get; set; } = "";
    public string Codec { get; set; } = "";
    public bool Selected { get; set; }
    public bool External { get; set; }

    /// <summary>菜单里显示的文字：标题优先，其次语言/编码，最后才用轨道号。</summary>
    public string Display
    {
        get
        {
            var name = Title.Length > 0
                ? Title
                : Lang.Length > 0
                    ? Lang.ToUpperInvariant()
                    : Codec.Length > 0 ? Codec : $"轨道 {Id}";
            return External ? name + " · 外挂" : name;
        }
    }
}

/// <summary>历史条目（Rust core history.*）。sourceId 存站点 key，itemId 存 vod_id。</summary>
public sealed class HistoryItemDto
{
    public string SourceId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Cover { get; set; }
    public int LineIndex { get; set; }
    public int EpisodeIndex { get; set; }
    public string EpisodeName { get; set; } = "";
    public double Position { get; set; }
    public double Duration { get; set; }
    public long UpdatedAt { get; set; }

    public string ProgressText
    {
        get
        {
            if (Duration <= 0)
            {
                return EpisodeName;
            }
            var percent = Math.Clamp(Position / Duration * 100, 0, 100);
            return $"{EpisodeName} · {percent:0}%";
        }
    }

    public string PositionText => Duration > 0
        ? $"{Format(Position)} / {Format(Duration)}"
        : Format(Position);

    private static string Format(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }
}

/// <summary>收藏条目（Rust core favorites.*）。</summary>
public sealed class FavoriteItemDto
{
    public string SourceId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Cover { get; set; }
    public string? Year { get; set; }
    public string? Remarks { get; set; }
    public string SiteName { get; set; } = "";
    public long CreatedAt { get; set; }
}

public sealed class FavoriteToggleDto
{
    public bool Favorited { get; set; }
}

public sealed class PendingDetail
{
    public string SourceId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Cover { get; set; }
}

public sealed class PendingPlay
{
    public string SourceId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Cover { get; set; }
    public int LineIndex { get; set; }
    public int EpisodeIndex { get; set; }
    public PlayInfoDto Info { get; set; } = new();
}
