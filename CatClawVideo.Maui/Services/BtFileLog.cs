namespace CatClawVideo.Maui.Services;

/// <summary>
/// BT 链路持久化日志（流式播放 + 下载管理器共用）：
/// 写入 {AppData}/logs/bt.log，诊断"下载不动/注册冲突/节点为零"这类只能靠现场证据的问题。
/// </summary>
internal static class BtFileLog
{
    private static readonly object Lock = new();

    /// <summary>单文件上限：超过就轮转成 bt.1.log（只留 1 份）。
    /// <para>2026-10-22 实测 bt.log 长到 **175 MB**（FFmpeg 逐 NAL 的警告 + 磁力探针刷屏），
    /// 既拖慢磁盘、也让「导出诊断包」变慢 —— 之前完全没有上限。</para></summary>
    private const long MaxBytes = 32L * 1024 * 1024;

    private static long _lastSizeCheckMs;

    public static void Write(string msg)
    {
        try
        {
            var dir = CatClawVideo.Core.AppPaths.Sub("logs");
            Directory.CreateDirectory(dir);
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
            lock (Lock)
            {
                RotateIfOversized(dir);
                try
                {
                    File.AppendAllText(Path.Combine(dir, "bt.log"), line + Environment.NewLine);
                }
                catch
                {
                    // bt.log 被残留实例以独占方式锁住时（僵尸进程），降级写备份文件，保住现场证据
                    File.AppendAllText(Path.Combine(dir, "bt-fallback.log"), line + Environment.NewLine);
                }
            }
            System.Diagnostics.Debug.WriteLine("[bt] " + msg);

            // 镜像进「诊断日志」（tag=BT）：磁力链路的问题现场（节点数/供数/seek）最需要随
            // 诊断包一起交出来。仅开启时写入，且服务侧有限流，不会把诊断日志刷爆。
            DiagnosticLog.WriteTagged("D", "BT", msg);
        }
        catch
        {
            // 日志失败不影响业务
        }
    }

    /// <summary>超过 <see cref="MaxBytes"/> 就轮转：bt.log → bt.1.log（旧的 bt.1.log 覆盖）。
    /// 每 5 秒最多 stat 一次，避免每行日志都碰磁盘元数据。</summary>
    private static void RotateIfOversized(string dir)
    {
        var now = Environment.TickCount64;
        if (now - _lastSizeCheckMs < 5000) return;
        _lastSizeCheckMs = now;
        try
        {
            var path = Path.Combine(dir, "bt.log");
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < MaxBytes) return;
            var bak = Path.Combine(dir, "bt.1.log");
            try { File.Move(path, bak, overwrite: true); } catch { }
            File.AppendAllText(path,
                $"[{DateTime.Now:HH:mm:ss.fff}] [log] bt.log 超过 {MaxBytes / 1024 / 1024}MB，已轮转为 bt.1.log{Environment.NewLine}");
        }
        catch { }
    }

    /// <summary>日志文件完整路径（设置页"查看日志"或用户排障用）</summary>
    public static string LogFilePath
    {
        get
        {
            var dir = CatClawVideo.Core.AppPaths.Sub("logs");
            return Path.Combine(dir, "bt.log");
        }
    }
}
