using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CatClawVideo.Win.Services;

public static class AppServices
{
    private static CoreClient? _core;

    public static CoreClient Core => _core ??= new CoreClient();

    public static PendingDetail? PendingDetail { get; set; }

    public static PendingPlay? PendingPlay { get; set; }

    /// <summary>UI 空壳的播放请求；TVBox 接入后由真实播放地址替换演示媒体。</summary>
    public static PlayerRequest? PendingPlayer { get; set; }

    /// <summary>全屏播放页 → 详情小窗的播放器交接；只由 DetailPage 接管，接管后立即清掉。</summary>
    public static DetailPreviewHandoff? PendingDetailPreview { get; set; }

    /// <summary>详情小窗 → 全屏播放页的播放器交接（同一个 MpvHost + 同一条 mpv 会话）；只由 PlayerPage 接管。</summary>
    public static DetailPreviewHandoff? PendingFullScreenHandoff { get; set; }

    /// <summary>「继续播放」→ 详情页：详情加载完自动起播内嵌小窗；只由 DetailPage 消费，消费后立即清掉。</summary>
    public static DetailAutoPlayRequest? PendingDetailAutoPlay { get; set; }

    /// <summary>播放页失败后，进入详情页时直接打开跨源找回；值为请求来源 `sourceId#itemId`。</summary>
    public static string? PendingCrossSourceRequest { get; set; }

    /// <summary>
    /// 停止当前唯一的全局 mpv 播放器并释放所有宿主窗口。
    /// 由主窗口在导航到非 PlayerPage（首页/详情/搜索/片源/直播等）时兜底调用：
    /// 这些页面都不应继续播放声音，避免返回后后台残留音轨或孤立 mpv 子窗口。
    /// </summary>
    public static void StopAllPlayback()
    {
        try { TvBoxRuntime.Instance.UnpinPlaybackSite(); } catch { }
        PendingDetailPreview = null;
        PendingFullScreenHandoff = null;
        PendingDetailAutoPlay = null;
        try
        {
            if (_core is not null)
            {
                _core.Call("player.stop");
                _core.Call("player.destroy");
            }
        }
        catch
        {
        }
        MpvHost.DisposeAllActive();
    }
}

public sealed class PlayerRequest
{
    public Film Film { get; set; } = new();
    public int Episode { get; set; } = 1;
    public string EpisodeName { get; set; } = "";
    public string SourceName { get; set; } = "";
    public int LineIndex { get; set; }
    public int EpisodeIndex { get; set; }
    public PlayInfoDto? Info { get; set; }
    public bool IsTestSignal { get; set; }
    /// <summary>详情页小窗交接进全屏时带上的当前播放位置（秒）；0 = 按续播历史决定。</summary>
    public double StartPosition { get; set; }

    // ── 直播模式 ─────────────────────────────────────────────────
    /// <summary>直播：隐藏进度条与选集、显示 LIVE 标识、不记播放历史。</summary>
    public bool IsLive { get; set; }

    public string LiveChannelName { get; set; } = "";

    public string LiveGroup { get; set; } = "";

    /// <summary>直播：整台频道列表（展平、按总台号顺序），用于直播播放页内换台。</summary>
    public List<LiveChannel>? LiveChannels { get; set; }

    /// <summary>直播：当前频道在 <see cref="LiveChannels"/> 里的下标。</summary>
    public int LiveChannelIndex { get; set; }
}

/// <summary>
/// 「继续播放」进入影片详情页后的自动起播请求：
/// 详情页按历史记录里的线路 / 选集对齐后，自动起播内嵌小窗（播放位置由详情页从播放历史续上）。
/// </summary>
public sealed class DetailAutoPlayRequest
{
    public string FilmId { get; set; } = "";
    public int LineIndex { get; set; }
    public int EpisodeIndex { get; set; }
}

/// <summary>海报墙卡片：把字符串封面转成 BitmapImage，避免 XAML 直接绑 string 不生效。</summary>
public sealed class VodCard
{
    public VodCard(VodItemDto item)
    {
        Item = item;
        if (!string.IsNullOrWhiteSpace(item.Cover))
        {
            try
            {
                var bitmap = new BitmapImage
                {
                    UriSource = new Uri(item.Cover, UriKind.Absolute),
                    DecodePixelWidth = 320,
                };
                CoverImage = bitmap;
            }
            catch
            {
                CoverImage = null;
            }
        }
    }

    public VodItemDto Item { get; }
    public string Title => Item.Title;
    public string? Remarks => Item.Remarks;
    public string? Year => Item.Year;
    public ImageSource? CoverImage { get; }
}
