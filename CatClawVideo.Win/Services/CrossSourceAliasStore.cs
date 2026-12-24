using System.Text;
using System.Text.Json;

namespace CatClawVideo.Win.Services;

public sealed class CrossSourceAlias
{
    public string OriginSourceId { get; set; } = "";
    public string OriginItemId { get; set; } = "";
    public string TargetSourceId { get; set; } = "";
    public string TargetItemId { get; set; } = "";
    public string TargetTitle { get; set; } = "";
    public string TargetCover { get; set; } = "";
    public string TargetYear { get; set; } = "";
    public string TargetRemarks { get; set; } = "";
    public string TargetSiteName { get; set; } = "";
    public string TargetKind { get; set; } = "";
    public string TargetCategory { get; set; } = "";
    public double TargetScore { get; set; }
    public long UpdatedAt { get; set; }

    public Film ToFilm() => new()
    {
        Id = $"tvbox:{TargetSourceId}:{TargetItemId}",
        Title = TargetTitle,
        En = TargetKind,
        Year = int.TryParse(TargetYear, out var year) ? year : 0,
        Kind = TargetKind,
        KindEn = TargetKind,
        Remarks = TargetRemarks,
        Note = TargetRemarks,
        Quote = TargetRemarks,
        Genres = TargetCategory,
        CategoryName = TargetCategory,
        Duration = string.IsNullOrWhiteSpace(TargetRemarks) ? "—" : TargetRemarks,
        SourceName = TargetSiteName,
        RealSiteKey = TargetSourceId,
        RealItemId = TargetItemId,
        RemotePosterUrl = string.IsNullOrWhiteSpace(TargetCover) ? null : TargetCover,
        Score = TargetScore,
        PosterFile = ImageAssets.EmptyPoster,
        BackdropFile = ImageAssets.EmptyBackdrop,
    };
}

/// <summary>
/// 跨源别名落盘（独立 JSON，不改 Rust favorites.json/history.json 的 schema）。
/// 原收藏/历史仍保留 origin 身份；别名只记录已验证过的目标源。
/// </summary>
public static class CrossSourceAliasStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static string FilePath()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CatClawVideo");
        Directory.CreateDirectory(root);
        return Path.Combine(root, "cross-source-aliases.json");
    }

    public static List<CrossSourceAlias> LoadAll()
    {
        lock (Gate)
        {
            try
            {
                var path = FilePath();
                if (!File.Exists(path)) return new List<CrossSourceAlias>();
                return JsonSerializer.Deserialize<List<CrossSourceAlias>>(
                    File.ReadAllText(path, Encoding.UTF8), JsonOptions) ?? new List<CrossSourceAlias>();
            }
            catch
            {
                return new List<CrossSourceAlias>();
            }
        }
    }

    public static CrossSourceAlias? Find(string sourceId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId)) return null;
        return LoadAll().FirstOrDefault(x =>
            string.Equals(x.OriginSourceId, sourceId, StringComparison.Ordinal) &&
            string.Equals(x.OriginItemId, itemId, StringComparison.Ordinal));
    }

    public static CrossSourceAlias? FindByTarget(string sourceId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId)) return null;
        return LoadAll().FirstOrDefault(x =>
            string.Equals(x.TargetSourceId, sourceId, StringComparison.Ordinal) &&
            string.Equals(x.TargetItemId, itemId, StringComparison.Ordinal));
    }

    public static bool Save(string originSourceId, string originItemId, Film target)
    {
        if (string.IsNullOrWhiteSpace(originSourceId) || string.IsNullOrWhiteSpace(originItemId) ||
            string.IsNullOrWhiteSpace(target.RealSiteKey) || string.IsNullOrWhiteSpace(target.RealItemId))
        {
            return false;
        }
        var alias = new CrossSourceAlias
        {
            OriginSourceId = originSourceId,
            OriginItemId = originItemId,
            TargetSourceId = target.RealSiteKey!,
            TargetItemId = target.RealItemId!,
            TargetTitle = target.Title,
            TargetCover = target.RemotePosterUrl ?? "",
            TargetYear = target.Year > 0 ? target.Year.ToString() : "",
            TargetRemarks = target.Remarks ?? target.Note ?? "",
            TargetSiteName = target.SourceName,
            TargetKind = target.Kind,
            TargetCategory = target.CategoryName,
            TargetScore = target.Score,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        lock (Gate)
        {
            try
            {
                var list = LoadAll();
                var index = list.FindIndex(x =>
                    string.Equals(x.OriginSourceId, originSourceId, StringComparison.Ordinal) &&
                    string.Equals(x.OriginItemId, originItemId, StringComparison.Ordinal));
                if (index >= 0) list[index] = alias;
                else list.Add(alias);
                var path = FilePath();
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(list, JsonOptions), new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Remove(string sourceId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId)) return;
        lock (Gate)
        {
            try
            {
                var list = LoadAll();
                if (list.RemoveAll(x =>
                        string.Equals(x.OriginSourceId, sourceId, StringComparison.Ordinal) &&
                        string.Equals(x.OriginItemId, itemId, StringComparison.Ordinal)) == 0)
                {
                    return;
                }
                var path = FilePath();
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(list, JsonOptions), new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
            }
        }
    }
}
