namespace CatClawVideo.Win.Services;

/// <summary>
/// 启动时的磁盘缓存与日志整理：按配额淘汰最久未用的海报 / 弹幕 / 字幕 / 备份，
/// 并把旧版无限增长的日志文件轮转掉。手动「清理缓存」仍保留在设置页。
/// </summary>
public static class CacheManager
{
    private const long PosterMaxBytes = 128L * 1024 * 1024;
    private const long DanmakuMaxBytes = 64L * 1024 * 1024;
    private const long SubtitleMaxBytes = 32L * 1024 * 1024;
    private const long BackupMaxBytes = 64L * 1024 * 1024;
    private const int BackupKeepFiles = 8;

    private static string DataRoot()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");

    public static void PruneOnStartup()
    {
        try
        {
            var root = DataRoot();
            PruneDirectory(Path.Combine(root, "posters"), PosterMaxBytes);
            PruneDirectory(Path.Combine(root, "danmaku"), DanmakuMaxBytes);
            PruneDirectory(Path.Combine(root, "subtitles"), SubtitleMaxBytes);
            PruneBackups(Path.Combine(root, "backups"));
            PruneLogs(root);
        }
        catch
        {
            // 清理失败不影响启动
        }
    }

    private static void PruneDirectory(string dir, long maxBytes)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }
        var files = new DirectoryInfo(dir)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => (f.Attributes & FileAttributes.Hidden) == 0)
            .OrderBy(f => f.LastWriteTimeUtc)
            .ToList();
        long total = files.Sum(f => f.Length);
        foreach (var file in files)
        {
            if (total <= maxBytes)
            {
                break;
            }
            var len = file.Length;
            try
            {
                file.Delete();
                total -= len;
            }
            catch
            {
            }
        }
    }

    private static void PruneBackups(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }
        var files = new DirectoryInfo(dir)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        long total = 0;
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            total += file.Length;
            if (i < BackupKeepFiles && total <= BackupMaxBytes)
            {
                continue;
            }
            try
            {
                file.Delete();
            }
            catch
            {
            }
        }
    }

    private static void PruneLogs(string root)
    {
        var tvbox = Path.Combine(root, "tvbox");
        foreach (var path in new[]
                 {
                     Path.Combine(root, "lifecycle.log"),
                     Path.Combine(root, "action.log"),
                     Path.Combine(root, "ui-host.log"),
                     Path.Combine(root, "python-bridge.log"),
                     Path.Combine(tvbox, "load-errors.log"),
                     Path.Combine(tvbox, "play.log"),
                     Path.Combine(tvbox, "bridge.log"),
                     Path.Combine(tvbox, "ui-host.log"),
                 })
        {
            RollingLog.EnforceLimit(path);
        }
    }
}
