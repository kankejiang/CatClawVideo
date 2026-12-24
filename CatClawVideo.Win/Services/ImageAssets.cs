using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 本地静态图资源。只给 UI 自身用（动作卡的齿轮图等）。
/// 2026-12-24：不再拿内置插画（poster-*.jpg / hero-night.jpg）顶替缺海报的影片 ——
/// 真实条目没有海报就返回 null，由页面显示中性占位（胶片图标），不会再把同一批假海报轮着贴给不同片子。
/// </summary>
public static class ImageAssets
{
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

    public ImageSource? PosterSource => ImageFor(PosterPath, PosterFile, 420);
    public ImageSource? BackdropSource => ImageFor(BackdropPath ?? PosterPath, BackdropFile, 1600);

    private static ImageSource? ImageFor(string? absolutePath, string fallbackFile, int width)
    {
        if (!string.IsNullOrWhiteSpace(absolutePath) && File.Exists(absolutePath))
        {
            return new BitmapImage
            {
                DecodePixelWidth = width,
                UriSource = new Uri(absolutePath, UriKind.Absolute),
            };
        }
        if (string.IsNullOrWhiteSpace(fallbackFile))
        {
            return null;                    // 没真海报 → 页面显示中性占位，不再用内置插画顶替
        }
        return ImageAssets.Poster(fallbackFile, width);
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

public sealed class PosterVm
{
    public PosterVm(Film film, int no = 0)
    {
        Film = film;
        No = no;
        Cover = film.PosterSource;
    }

    public Film Film { get; }
    public int No { get; }
    public ImageSource? Cover { get; }
    public string Title => Film.Title;
    public string TypeLabel => Film.TypeLabel;
    public string Year => Film.Year.ToString();
    public string Meta => Film.PosterMeta;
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
