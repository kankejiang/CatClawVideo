namespace CatClawVideo.Win.Services;

/// <summary>
/// 从窗口拖入直接起播：本地视频文件 / http(s) 媒体直链。
/// 构造的 PlayerRequest 与 LocalFilesPage 的「本地文件」一致（同一套全屏播放页 + mpv），
/// 所以快捷键、截图、音量、退出回详情小窗都复用现有流程。
/// </summary>
public static class DirectPlayback
{
    private static readonly string[] VideoExtensions =
    {
        ".mp4", ".m4v", ".mkv", ".avi", ".rmvb", ".rm", ".wmv", ".mov", ".webm", ".flv",
        ".ts", ".m2ts", ".mpg", ".mpeg", ".iso", ".m3u8",
    };

    public static bool IsVideoFile(string path) =>
        VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool PlayFile(string path, string? titleOverride = null)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
        }
        catch
        {
            return false;
        }
        if (!info.Exists)
        {
            App.MainWindow?.ShowStatus("文件不存在：" + path);
            return false;
        }
        if (!IsVideoFile(path))
        {
            App.MainWindow?.ShowStatus("不是支持的视频文件：" + Path.GetFileName(path));
            return false;
        }
        var title = string.IsNullOrWhiteSpace(titleOverride)
            ? Path.GetFileNameWithoutExtension(path)
            : titleOverride.Trim();
        var film = new Film
        {
            Id = "local-" + path.GetHashCode().ToString("x8"),
            Title = title,
            En = "LOCAL",
            Kind = "本地",
            KindEn = "LOCAL",
            SourceName = "本地文件",
            Duration = FormatSize(info.Length),
        };
        CatalogStore.Register(film);
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = film,
            Episode = 1,
            EpisodeName = "本地文件",
            SourceName = "本地文件",
            Info = new PlayInfoDto
            {
                Title = title,
                Url = path,
                Note = "本地文件",
            },
        });
        return true;
    }

    /// <summary>http(s) 媒体直链（mp4 / m3u8 / flv …）。不是 http(s) URL 返回 false，由调用方给提示。</summary>
    public static bool PlayUrl(string raw, string? titleOverride = null)
    {
        raw = (raw ?? "").Trim();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }
        var tail = uri.Segments.Length > 0 ? uri.Segments[^1] : "";
        try
        {
            tail = Uri.UnescapeDataString(tail);
        }
        catch
        {
        }
        var title = titleOverride;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = Path.GetFileNameWithoutExtension(tail.Trim('/'));
        }
        if (string.IsNullOrWhiteSpace(title))
        {
            title = uri.Host;
        }
        if (title.Length > 60)
        {
            title = title[..60];
        }
        var film = new Film
        {
            Id = "url-" + raw.GetHashCode().ToString("x8"),
            Title = title,
            En = "LINK",
            Kind = "链接",
            KindEn = "LINK",
            SourceName = "网络地址",
            Description = "从窗口拖入的媒体直链",
        };
        CatalogStore.Register(film);
        App.MainWindow?.OpenPlayer(new PlayerRequest
        {
            Film = film,
            Episode = 1,
            EpisodeName = "媒体直链",
            SourceName = "网络地址",
            Info = new PlayInfoDto
            {
                Title = title,
                Url = raw,
                Note = "网络地址",
            },
        });
        return true;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / 1024.0 / 1024 / 1024:0.0} GB";
        }
        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / 1024.0 / 1024:0.0} MB";
        }
        if (bytes >= 1024)
        {
            return $"{bytes / 1024.0:0} KB";
        }
        return $"{bytes} B";
    }
}
