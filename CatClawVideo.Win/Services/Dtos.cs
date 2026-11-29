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
