using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 播放历史与收藏的落盘入口。业务数据统一走 Rust core（history.json / favorites.json），
/// 用户偏好才走 <see cref="AppPrefs"/>。
/// <para>所有方法都在线程池执行（<see cref="CoreClient.CallAsync{T}"/>），UI 线程直接 await。</para>
/// </summary>
public static class PlaybackStore
{
    /// <summary>播放位置上报的最小间隔；太频繁会写盘几百次/集。</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(10);

    public static Task<List<HistoryItemDto>> ListAsync(int limit = 100)
        => AppServices.Core.CallAsync<List<HistoryItemDto>>(
            "history.list", new JsonObject { ["limit"] = Math.Clamp(limit, 1, 200) });

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>找「同一站点 + 同一影片」的上次观看记录（Rust 侧精确查询，不再拉 200 条列表）。</summary>
    public static async Task<HistoryItemDto?> FindAsync(string sourceId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId))
        {
            return null;
        }
        var data = await AppServices.Core.CallAsync("history.get", new JsonObject
        {
            ["sourceId"] = sourceId,
            ["itemId"] = itemId,
        }).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return JsonSerializer.Deserialize<HistoryItemDto>(data.GetRawText(), JsonOptions);
    }

    public static Task SaveAsync(
        string sourceId,
        string itemId,
        string title,
        string? cover,
        int lineIndex,
        int episodeIndex,
        string episodeName,
        double position,
        double duration)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId))
        {
            return Task.CompletedTask;
        }
        return AppServices.Core.CallAsync("history.save", new JsonObject
        {
            ["sourceId"] = sourceId,
            ["itemId"] = itemId,
            ["title"] = title,
            ["cover"] = cover ?? "",
            ["lineIndex"] = Math.Max(0, lineIndex),
            ["episodeIndex"] = Math.Max(0, episodeIndex),
            ["episodeName"] = episodeName,
            ["position"] = Math.Max(0, position),
            ["duration"] = Math.Max(0, duration),
        });
    }

    public static Task RemoveAsync(string sourceId, string itemId)
        => AppServices.Core.CallAsync("history.remove", new JsonObject
        {
            ["sourceId"] = sourceId,
            ["itemId"] = itemId,
        });

    public static Task ClearHistoryAsync()
        => AppServices.Core.CallAsync("history.clear");

    // ── 收藏 ─────────────────────────────────────────────────────

    public static Task<List<FavoriteItemDto>> ListFavoritesAsync(int limit = 0)
        => AppServices.Core.CallAsync<List<FavoriteItemDto>>(
            "favorites.list", new JsonObject { ["limit"] = Math.Max(0, limit) });

    public static async Task<bool> IsFavoriteAsync(string sourceId, string itemId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(itemId))
        {
            return false;
        }
        var data = await AppServices.Core.CallAsync("favorites.has", new JsonObject
        {
            ["sourceId"] = sourceId,
            ["itemId"] = itemId,
        }).ConfigureAwait(false);
        return data.ValueKind == System.Text.Json.JsonValueKind.Object &&
               data.TryGetProperty("has", out var has) &&
               has.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    /// <summary>心形按钮：一次调用完成「有则删、无则加」，返回最新状态。</summary>
    public static async Task<bool> ToggleFavoriteAsync(Film film)
    {
        var data = await AppServices.Core.CallAsync("favorites.toggle", new JsonObject
        {
            ["sourceId"] = film.RealSiteKey,
            ["itemId"] = film.RealItemId,
            ["title"] = film.Title,
            ["cover"] = film.RemotePosterUrl ?? "",
            ["year"] = film.Year > 0 ? film.Year.ToString() : null,
            ["remarks"] = film.Note,
            ["siteName"] = film.SourceName,
        }).ConfigureAwait(false);
        return data.ValueKind == System.Text.Json.JsonValueKind.Object &&
               data.TryGetProperty("favorited", out var favorited) &&
               favorited.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    public static Task RemoveFavoriteAsync(string sourceId, string itemId)
        => AppServices.Core.CallAsync("favorites.remove", new JsonObject
        {
            ["sourceId"] = sourceId,
            ["itemId"] = itemId,
        });

    public static Task ClearFavoritesAsync()
        => AppServices.Core.CallAsync("favorites.clear");
}
