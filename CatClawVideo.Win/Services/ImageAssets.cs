using System.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 本地静态图资源。2026-12-24：不再拿内置插画（poster-*.jpg / hero-night.jpg）顶替缺海报的影片 ——
/// 那些图是「假海报」（同一批插画轮着贴给不同片子）。现在统一改用一张中性的空海报
/// <c>poster-empty.jpg</c>（深色底 + 胶片图标 + 暂无海报）和 <c>backdrop-empty.jpg</c>（宽幅空背景）：
/// 新接的源没给封面 / 封面下载失败时，卡片与详情页仍是完整好看的海报位，但不会再冒充某部片子的海报。
/// </summary>
public static class ImageAssets
{
    /// <summary>缺海报时统一回落到这张中性空海报（而不是不显示图，或轮播内置假海报）。</summary>
    public const string EmptyPoster = "poster-empty.jpg";
    /// <summary>缺海报时的宽幅空背景（首页主视觉氛围底 / 详情页背景 / 播放页背景）。</summary>
    public const string EmptyBackdrop = "backdrop-empty.jpg";

    public static ImageSource Poster(string file, int width = 420) => Image("Assets", file, width);

    public static ImageSource WideImage(string file, int width = 1600) => Image("Assets", file, width);

    private static ImageSource Image(string folder, string file, int width)
    {
        var path = Path.Combine(AppContext.BaseDirectory, folder, file);
        var bitmap = new BitmapImage
        {
            DecodePixelWidth = width,
            UriSource = new Uri(path, UriKind.Absolute),
        };
        return bitmap;
    }
}

public sealed class Film
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string En { get; set; } = "";
    public string Kind { get; set; } = "";
    public string KindEn { get; set; } = "";
    public int Year { get; set; }
    public string Genres { get; set; } = "";
    public int Episodes { get; set; }
    public string Duration { get; set; } = "";
    public string PosterFile { get; set; } = "";
    public string BackdropFile { get; set; } = "";
    public string Description { get; set; } = "";
    public string Quote { get; set; } = "";
    public string Director { get; set; } = "";
    public string Writer { get; set; } = "";
    public string Cast { get; set; } = "";
    /// <summary>外部演职员接口补出的头像 / 角色；源通常只有 Cast 姓名。</summary>
    public List<CastCredit> CastCredits { get; set; } = new();
    public string Region { get; set; } = "";
    public string Language { get; set; } = "";
    public string Note { get; set; } = "";
    public string LineName { get; set; } = "";
    public int CurrentEpisode { get; set; } = 1;

    // ── 真实片源字段 ───────────────────────────────────────────
    public string SourceName { get; set; } = "";
    /// <summary>搜索结果的站点 key / 条目标签 / 展示元数据（对齐安卓 VodItem）。</summary>
    public string Tag { get; set; } = "";
    public string CategoryName { get; set; } = "";
    public string Remarks { get; set; } = "";
    public double Score { get; set; }
    public string? RealSiteKey { get; set; }
    public string? RealItemId { get; set; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public string? RemotePosterUrl { get; set; }
    public string RawPlayFrom { get; set; } = "";
    public string RawPlayUrl { get; set; } = "";
    public string Action { get; set; } = "";
    public List<PlayLineDto> PlayLines { get; set; } = new();
    public string? PlayNote { get; set; }
    public bool IsReal => !string.IsNullOrEmpty(RealItemId);

    public ImageSource? PosterSource => ImageFor(PosterPath, PosterFile, 420, ImageAssets.EmptyPoster);
    public ImageSource? BackdropSource => ImageFor(BackdropPath ?? PosterPath, BackdropFile, 1600, ImageAssets.EmptyBackdrop);

    private static ImageSource? ImageFor(string? absolutePath, string fallbackFile, int width,
        string defaultFallback)
    {
        if (!string.IsNullOrWhiteSpace(absolutePath) && File.Exists(absolutePath))
        {
            return new BitmapImage
            {
                DecodePixelWidth = width,
                UriSource = new Uri(absolutePath, UriKind.Absolute),
            };
        }
        var file = string.IsNullOrWhiteSpace(fallbackFile) ? defaultFallback : fallbackFile;
        return ImageAssets.Poster(file, width);
    }

    public string Meta => $"{Year} · {Genres} · {(Episodes > 0 ? $"全 {Episodes} 集" : Duration)}";
    public string PosterMeta => $"{(Episodes > 0 ? $"{Episodes} 集" : Duration)}";
    public string TypeLabel => Kind == "纪录片" ? "纪录"
        : Kind is "剧集" or "动画" or "短剧" or "综艺" ? "剧集" : "电影";
    public string TypeFilter => Kind == "纪录片" ? "doc"
        : Kind is "剧集" or "动画" or "短剧" or "综艺" ? "series" : "movie";
    public string EpisodeText => Episodes > 0 ? $"共 {Episodes} 集 · 当前第 {CurrentEpisode} 集" : "单集正片";
    public string FactType => Kind == "纪录片" ? "纪录片 · 单片"
        : Episodes > 0 ? $"{Kind} · {Episodes} 集" : $"{Kind} · 单片";
    public string FactDuration => Episodes > 0 ? Duration.Replace(" / 集", "") : Duration;
}

public sealed class PosterVm : INotifyPropertyChanged
{
    private ImageSource? _cover;

    public PosterVm(Film film, int no = 0)
    {
        Film = film;
        No = no;
        _cover = film.PosterSource;
    }

    public Film Film { get; }
    public int No { get; }
    /// <summary>海报懒加载完成后会替换成真实本地图，并通知卡片单独刷新（不重建整面网格）。</summary>
    public ImageSource? Cover
    {
        get => _cover;
        private set
        {
            if (ReferenceEquals(_cover, value))
            {
                return;
            }
            _cover = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
        }
    }
    public string Title => Film.Title;
    public string TypeLabel => Film.TypeLabel;
    public string Year => Film.Year.ToString();
    public string Meta => Film.PosterMeta;

    /// <summary>海报落盘后刷新封面绑定。</summary>
    public void RefreshCover() => Cover = Film.PosterSource;

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class ResultVm
{
    public ResultVm(Film film, int no)
    {
        Film = film;
        NoText = no.ToString("00");
        Cover = film.PosterSource;
    }

    public Film Film { get; }
    public string NoText { get; }
    public ImageSource? Cover { get; }
    public string Title => Film.Title;
    public string Sub => $"{Film.Year} · {Film.Genres} · {(Film.Episodes > 0 ? $"全 {Film.Episodes} 集" : Film.Duration)}";
    public string LineName => Film.LineName;
}
