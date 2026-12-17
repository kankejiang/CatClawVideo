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
