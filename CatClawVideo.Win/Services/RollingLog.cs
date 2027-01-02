using System.Text;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 轻量滚动日志：单文件超过上限时轮转为 <c>xxx.log.1</c>、<c>xxx.log.2</c>…，保留最近若干份。
/// 所有写入走同一把锁，避免桥/UI 多线程同时 Append 时互相踩。失败一律吞掉，日志不能影响主流程。
/// </summary>
public static class RollingLog
{
    public const long DefaultMaxBytes = 2 * 1024 * 1024;
    public const int DefaultBackups = 3;
    private static readonly object Gate = new();

    public static void Append(string path, string text,
        long maxBytes = DefaultMaxBytes, int backups = DefaultBackups)
    {
        try
        {
            lock (Gate)
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                RotateIfNeededLocked(path, maxBytes, backups);
                File.AppendAllText(path, text, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 诊断日志失败不能影响主流程
        }
    }

    /// <summary>仅检查并轮转（用于已有持久写入器 / 启动清理大日志）。</summary>
    public static void EnforceLimit(string path,
        long maxBytes = DefaultMaxBytes, int backups = DefaultBackups)
    {
        try
        {
            lock (Gate)
            {
                if (File.Exists(path))
                {
                    RotateIfNeededLocked(path, maxBytes, backups);
                }
            }
        }
        catch
        {
        }
    }

    private static void RotateIfNeededLocked(string path, long maxBytes, int backups)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < maxBytes)
        {
            return;
        }
        var keep = Math.Max(0, backups);
        if (keep > 0)
        {
            var oldest = $"{path}.{keep}";
            if (File.Exists(oldest))
            {
                File.Delete(oldest);
            }
            for (var i = keep - 1; i >= 1; i--)
            {
                var from = $"{path}.{i}";
                if (File.Exists(from))
                {
                    File.Move(from, $"{path}.{i + 1}", overwrite: true);
                }
            }
            File.Move(path, $"{path}.1", overwrite: true);
        }
        else
        {
            File.WriteAllText(path, "", new UTF8Encoding(false));
        }
    }
}
