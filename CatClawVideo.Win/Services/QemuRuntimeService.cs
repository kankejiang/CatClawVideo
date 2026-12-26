using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace CatClawVideo.Win.Services;

/// <summary>虚拟机运行时的当前状态快照（供界面绑定）。</summary>
public sealed record QemuRuntimeStatus(
    string Stage, long BytesReceived, long TotalBytes, string Message, string Source = "")
{
    /// <summary>正在下载或解压（此时不能删除已安装目录，也不应重复触发下载）。</summary>
    public bool IsBusy => Stage is "downloading" or "extracting";

    public bool IsExtracting => Stage == "extracting";

    /// <summary>0–100；总长度未知时返回 0（界面改用不确定进度条）。</summary>
    public double Percent => TotalBytes > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0, 100)
        : 0;
}

/// <summary>
/// 可选「虚拟机方案」运行时（QEMU + 内核 + Android 13 rootfs）的下载与安装，包直接取自
/// 兄弟仓库 CatClaw.Qemu 的 Release <c>vm-assets-v2/qemu-guest-win64.zip</c>。
/// <para>0.5.1 及之前这份约 350 MB 的运行时随主安装包一起分发；现在主安装包只带轻量方案所需的
/// JavaBridge，用户在首次启动向导或设置里选择虚拟机方案时再按需下载。</para>
/// <para>安装位置放在用户数据目录（<c>%LOCALAPPDATA%\CatClawVideo\runtime\QemuGuest</c>），
/// 不需要管理员权限，也不受升级安装影响。旧版本随包放在安装目录的 <c>QemuGuest</c> 仍然兼容识别。</para>
/// </summary>
public static class QemuRuntimeService
{
    /// <summary>运行时包就是 CatClaw.Qemu 仓库 vm-assets-v2 的 qemu-guest-win64.zip（265.8 MB，解压约 350 MB）。</summary>
    public const string AssetName = "qemu-guest-win64.zip";
    public const string ReleaseBaseUrl =
        "https://github.com/kankejiang/CatClaw.Qemu/releases/download/vm-assets-v2/" + AssetName;

    /// <summary>解压后的运行时磁盘占用（界面展示用估计值）。</summary>
    public const long ApproxSizeBytes = 350L * 1024 * 1024;

    /// <summary>
    /// GitHub 镜像加速源（与 AboutUpdateService / 安卓更新器同一组 gh-proxy / ghfast / ghproxy）。
    /// 下载时所有镜像并行拉取同一个运行时，谁先完整下完且校验通过就用谁；
    /// 慢于阈值的镜像自动断开，避免用户被一个慢镜像拖住几十分钟。
    /// <c>CATCLAW_QEMU_RUNTIME_URL</c> 可覆盖为自定义地址（多个候选可用逗号分隔，自检 / 排障用）。
    /// </summary>
    private static readonly (string Prefix, string Label)[] Mirrors =
    {
        ("https://gh-proxy.com/", "gh-proxy 镜像"),
        ("https://ghfast.top/", "ghfast 镜像"),
        ("https://ghproxy.net/", "ghproxy 镜像"),
    };

    private const int ProbeBytes = 64 * 1024;
    /// <summary>测速超时：要覆盖镜像的首次建连 + 可能的 302 跳转 + TLS 握手，4 秒内经常来不及读完 64 KB。</summary>
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(8);
    /// <summary>下载中连续这么久收不到任何数据就判定该源卡住，自动换下一个源。</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(25);

    /// <summary>速度下限守护：开跑一会儿后如果均速低于该值且还有备选源，就判定这个源太慢、换下一个（internal 供自检缩短等待）。</summary>
    internal static TimeSpan SpeedWarmup { get; set; } = TimeSpan.FromSeconds(15);
    internal static TimeSpan SpeedWindow { get; set; } = TimeSpan.FromSeconds(8);
    internal static long MinSpeedBytesPerSecond { get; set; } = 150 * 1024;

    private static string UserAgent => "CatClawVideo-Windows/" + AboutUpdateService.CurrentVersion;

    /// <summary>一个下载候选源。FallbackOnly = 直连 GitHub，只在所有镜像都尝试之后作最后兜底。</summary>
    private sealed record DownloadSource(string Url, string Label, bool FallbackOnly = false);

    /// <summary>判断运行时是否完整的必要文件（与打包脚本 build-win-release.ps1 的校验列表一致）。</summary>
    private static readonly string[] RequiredFiles =
    {
        "qemu-system-x86_64.exe",
        Path.Combine("x86guest", "art_initrd_x64.gz"),
        Path.Combine("x86guest", "vmlinuz-6.1.0-50-amd64"),
    };

    private static readonly object Gate = new();
    private static Task? _downloadTask;
    private static CancellationTokenSource? _cts;
    private static QemuRuntimeStatus _status = new("idle", 0, 0, "");

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AllowAutoRedirect = true,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(60) };
    }

    /// <summary>运行时安装根目录。可用 <c>CATCLAW_RUNTIME_ROOT</c> 指向别处（自检 / 排障用）。</summary>
    public static string InstallRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("CATCLAW_RUNTIME_ROOT");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return custom.Trim();
            }
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "CatClawVideo", "runtime");
        }
    }

    public static string InstallDir => Path.Combine(InstallRoot, "QemuGuest");

    public static string DownloadDir => Path.Combine(InstallRoot, "downloads");

    public static string DownloadZipPath => Path.Combine(DownloadDir, AssetName);

    /// <summary>旧版本随主安装包放在程序目录里的运行时（绿色版 / 保留旧文件的升级用户）。</summary>
    private static string LegacyBundledDir => Path.Combine(AppContext.BaseDirectory, "QemuGuest");

    public static QemuRuntimeStatus Status
    {
        get
        {
            lock (Gate)
            {
                return _status;
            }
        }
    }

    public static bool IsBusy => Status.IsBusy;

    /// <summary>运行时状态变化（下载进度 / 安装完成 / 失败 / 删除）。事件可能来自后台线程。</summary>
    public static event Action? Changed;

    /// <summary>已安装的运行时目录（用户数据目录优先，其次旧版随包的安装目录）；没装返回 null。</summary>
    public static string? ResolveRuntimeDir()
    {
        if (ValidateDir(InstallDir))
        {
            return InstallDir;
        }
        if (ValidateDir(LegacyBundledDir))
        {
            return LegacyBundledDir;
        }
        return null;
    }

    public static bool IsInstalled => ResolveRuntimeDir() is not null;

    /// <summary>已安装的运行时是否位于用户数据目录（只有这份能由应用删除）。</summary>
    public static bool IsInstalledInAppData => ValidateDir(InstallDir);

    public static long InstalledSizeBytes
    {
        get
        {
            var dir = ResolveRuntimeDir();
            if (dir is null)
            {
                return 0;
            }
            try
            {
                long total = 0;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        total += new FileInfo(file).Length;
                    }
                    catch
                    {
                    }
                }
                return total;
            }
            catch
            {
                return 0;
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / 1024.0 / 1024 / 1024:0.0} GB";
        }
        if (bytes >= 1024 * 1024)
        {
            return $"{bytes / 1024.0 / 1024:0.0} MB";
        }
        return $"{Math.Max(1, bytes / 1024)} KB";
    }

    /// <summary>开始下载并安装运行时（后台任务，可重复调用；已有任务在跑时返回同一个任务）。</summary>
    public static Task StartDownloadAsync()
    {
        lock (Gate)
        {
            if (_downloadTask is { IsCompleted: false })
            {
                return _downloadTask;
            }
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _downloadTask = Task.Run(() => RunDownloadAsync(_cts.Token));
            return _downloadTask;
        }
    }

    public static void CancelDownload()
    {
        lock (Gate)
        {
            try
            {
                _cts?.Cancel();
            }
            catch
            {
            }
        }
    }

    private static async Task RunDownloadAsync(CancellationToken ct)
    {
        try
        {
            if (IsInstalledInAppData)
            {
                UpdateStatus("idle", 0, 0, "");
                return;
            }
            CleanupStaleDirs();
            Directory.CreateDirectory(DownloadDir);
            UpdateStatus("downloading", 0, 0, "正在同时连接 GitHub 镜像…");
            var zip = await DownloadWithMirrorsAsync(ct).ConfigureAwait(false);
            UpdateStatus("extracting", 0, 100, "正在解压虚拟机运行时…");
            await InstallZipCoreAsync(zip, deleteZipAfter: true, ct, (done, total) =>
            {
                UpdateStatus("extracting", done, Math.Max(1, total), "正在解压虚拟机运行时…");
            }).ConfigureAwait(false);
            UpdateStatus("idle", 0, 0, "");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(DownloadZipPath + ".part");
            UpdateStatus("idle", 0, 0, "");
        }
        catch (Exception ex)
        {
            TryDeleteFile(DownloadZipPath + ".part");
            UpdateStatus("failed", 0, 0, ex.Message);
        }
        finally
        {
            lock (Gate)
            {
                _downloadTask = null;
                try
                {
                    _cts?.Dispose();
                }
                catch
                {
                }
                _cts = null;
            }
        }
    }

    /// <summary>候选下载源：默认 = GitHub 镜像优先 + 直连兜底；环境变量覆盖时按给定的候选列表。</summary>
    private static List<DownloadSource> BuildSources()
    {
        var custom = Environment.GetEnvironmentVariable("CATCLAW_QEMU_RUNTIME_URL");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            return custom
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(url => new DownloadSource(url, LabelOf(url)))
                .ToList();
        }
        var list = Mirrors
            .Select(m => new DownloadSource(m.Prefix + ReleaseBaseUrl, m.Label))
            .ToList();
        list.Add(new DownloadSource(ReleaseBaseUrl, "GitHub 直连", FallbackOnly: true));
        return list;
    }

    private static string LabelOf(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        }
        return url;
    }

    /// <summary>
    /// 小流量测速（读取开头 64 KB）给各源排序：可用的镜像按吞吐从高到低排前面，
    /// 测速失败的镜像居中，直连 GitHub 固定放最后兜底（慢但通常能连，不能让它在镜像之前顶掉镜像）。
    /// </summary>
    private static async Task<List<DownloadSource>> RankSourcesAsync(List<DownloadSource> sources, CancellationToken ct)
    {
        if (sources.Count <= 1)
        {
            return sources;
        }
        var targets = sources.Where(s => !s.FallbackOnly).ToList();
        var probes = targets
            .Select(async s => (Source: s, Score: await ProbeSourceAsync(s, ct).ConfigureAwait(false)))
            .ToArray();
        var results = await Task.WhenAll(probes).ConfigureAwait(false);
        var ordered = new List<DownloadSource>();
        ordered.AddRange(results.Where(r => r.Score > 0).OrderByDescending(r => r.Score).Select(r => r.Source));
        ordered.AddRange(results.Where(r => r.Score <= 0).Select(r => r.Source));
        ordered.AddRange(sources.Where(s => s.FallbackOnly));
        return ordered;
    }

    private static async Task<double> ProbeSourceAsync(DownloadSource source, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ProbeTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Range = new RangeHeaderValue(0, ProbeBytes - 1);
            var stopwatch = Stopwatch.StartNew();
            using var response = await Http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return -1;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            long got = 0;
            while (got < ProbeBytes)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }
                got += read;
            }
            stopwatch.Stop();
            if (got <= 0)
            {
                return -1;
            }
            // 字节 / 毫秒：越大表示这个源越快
            return got / Math.Max(1.0, stopwatch.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return -1;
        }
    }

    private static async Task<string> DownloadWithMirrorsAsync(CancellationToken ct)
    {
        var sources = BuildSources();
        var failures = new List<string>();
        if (sources.Count == 0)
        {
            throw new InvalidOperationException("没有可用的虚拟机运行时下载地址");
        }

        UpdateStatus("downloading", 0, 0,
            $"正在并行连接 {sources.Count} 个镜像，慢源会自动断开…",
            $"{sources.Count} 个镜像并行");
        var progress = new ParallelDownloadProgress(sources.Count);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var parts = new List<string>();
        var workers = new List<Task<string>>();
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var part = $"{DownloadZipPath}.{i}.part";
            parts.Add(part);
            workers.Add(RunDownloadWorkerAsync(source, part, progress, linked.Token));
        }
        var pending = new List<Task<string>>(workers);
        try
        {
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);
                try
                {
                    var winner = await finished.ConfigureAwait(false);
                    ValidateDownloadedZip(winner);
                    linked.Cancel();
                    // 等其它 worker 退出并关闭文件句柄后再改名，否则 Windows 会报文件被占用。
                    foreach (var other in pending)
                    {
                        try
                        {
                            await other.ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }
                    if (File.Exists(DownloadZipPath))
                    {
                        File.Delete(DownloadZipPath);
                    }
                    File.Move(winner, DownloadZipPath, overwrite: true);
                    return DownloadZipPath;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failures.Add(ex.Message);
                }
            }
        }
        finally
        {
            linked.Cancel();
            try
            {
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            catch
            {
            }
            foreach (var part in parts)
            {
                TryDeleteFile(part);
            }
        }

        var detail = failures.Count == 0
            ? "没有可用的下载地址"
            : string.Join("；", failures.Take(2)) + (failures.Count > 2 ? $" 等 {failures.Count} 个源" : "");
        throw new InvalidOperationException(
            "虚拟机运行时下载失败：" + detail +
            "。可稍后重试，或下载 qemu-guest-win64.zip 后用「从本地包安装」。");
    }

    /// <summary>并行 worker：每个镜像写自己的 .part，最先校验通过的就是赢家。</summary>
    private static async Task<string> RunDownloadWorkerAsync(
        DownloadSource source,
        string part,
        ParallelDownloadProgress progress,
        CancellationToken ct)
    {
        try
        {
            await DownloadOneAsync(source, part, ct, (received, total) =>
            {
                progress.Report(source.Label, received, total);
            }).ConfigureAwait(false);
            ValidateDownloadedZip(part);
            return part;
        }
        catch
        {
            TryDeleteFile(part);
            throw;
        }
        finally
        {
            progress.Remove(source.Label);
        }
    }

    private sealed class ParallelDownloadProgress
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, (long Received, long Total)> _workers = new();
        private readonly int _count;
        private long _lastReport;

        public ParallelDownloadProgress(int count) => _count = count;

        public void Report(string label, long received, long total)
        {
            lock (_gate)
            {
                _workers[label] = (received, total);
                var now = Environment.TickCount64;
                if (now - _lastReport < 200)
                {
                    return;
                }
                _lastReport = now;
                var active = Math.Max(1, _workers.Count);
                var bestReceived = _workers.Values.Select(x => x.Received).DefaultIfEmpty(0).Max();
                var maxTotal = _workers.Values.Select(x => x.Total).DefaultIfEmpty(0).Max();
                UpdateStatus("downloading", bestReceived, maxTotal,
                    $"{active} 个镜像并行下载，慢源自动断开",
                    $"{_count} 个镜像并行");
            }
        }

        public void Remove(string label)
        {
            lock (_gate)
            {
                _workers.Remove(label);
            }
        }
    }

    /// <summary>从单个源下载到 .part；卡住（25 秒无数据）、速度过慢、内容不完整或 HTTP 错误都会结束该 worker。</summary>
    private static async Task DownloadOneAsync(
        DownloadSource source,
        string part,
        CancellationToken ct,
        Action<long, long>? onProgress = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }
        var total = response.Content.Headers.ContentLength ?? -1;
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(part, FileMode.Create, FileAccess.Write,
            FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long received = 0;
        var lastReport = Environment.TickCount64;
        var downloadStart = lastReport;
        var windowStart = lastReport;
        long windowBytes = 0;
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            readCts.CancelAfter(StallTimeout);
            int read;
            try
            {
                read = await input.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException($"{StallTimeout.TotalSeconds:0} 秒没有收到数据");
            }
            if (read <= 0)
            {
                break;
            }
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            received += read;
            var now = Environment.TickCount64;
            if (now - windowStart >= (long)SpeedWindow.TotalMilliseconds)
            {
                if (now - downloadStart >= (long)SpeedWarmup.TotalMilliseconds)
                {
                    var speed = (received - windowBytes) * 1000.0 / Math.Max(1, now - windowStart);
                    if (speed < MinSpeedBytesPerSecond)
                    {
                        throw new IOException($"速度过慢（{FormatBytes((long)speed)}/s）");
                    }
                }
                windowStart = now;
                windowBytes = received;
            }
            if (now - lastReport >= 200)
            {
                lastReport = now;
                onProgress?.Invoke(received, total);
            }
        }
        onProgress?.Invoke(received, total);
        if (total > 0 && received != total)
        {
            throw new IOException($"下载不完整（{received}/{total} 字节）");
        }
    }

    /// <summary>
    /// 下载完成后的内容校验：镜像偶尔会返回 200 的拦截页/错误页，先确认里面确实有运行时必要文件，
    /// 不合法就当作这个源失败，自动换下一个源（真正解压安装时还会再校验一次）。
    /// </summary>
    private static void ValidateDownloadedZip(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        static string Normalize(string raw)
        {
            var name = raw.Replace('\\', '/');
            while (name.StartsWith("./", StringComparison.Ordinal))
            {
                name = name[2..];
            }
            return name;
        }
        var names = zip.Entries.Select(e => Normalize(e.FullName)).ToList();
        var prefix = names.Any(n =>
            n.Equals("QemuGuest/qemu-system-x86_64.exe", StringComparison.OrdinalIgnoreCase))
            ? "QemuGuest/"
            : "";
        foreach (var rel in RequiredFiles)
        {
            var wanted = rel.Replace('\\', '/');
            var found = names.Any(n =>
            {
                if (prefix.Length > 0)
                {
                    if (!n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    n = n[prefix.Length..];
                }
                return n.Equals(wanted, StringComparison.OrdinalIgnoreCase);
            });
            if (!found)
            {
                throw new InvalidDataException("下载内容不是有效的虚拟机运行时压缩包");
            }
        }
    }

    private static string Shorten(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// 从本地压缩包安装运行时（设置页「从本地包安装」/ 离线安装）。
    /// <para>压缩包根目录可以是 QemuGuest 的内容，也可以自带一层 <c>QemuGuest/</c>；
    /// 解压到临时目录并校验必要文件后原子替换，失败不会破坏已有运行时。</para>
    /// </summary>
    public static async Task InstallFromZipAsync(string zipPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            throw new FileNotFoundException("找不到运行时压缩包", zipPath);
        }
        if (IsBusy)
        {
            throw new InvalidOperationException("正在下载或解压虚拟机运行时，请稍候。");
        }
        CleanupStaleDirs();
        UpdateStatus("extracting", 0, 100, "正在解压虚拟机运行时…");
        try
        {
            await InstallZipCoreAsync(zipPath, deleteZipAfter: false, ct, (done, total) =>
            {
                UpdateStatus("extracting", done, Math.Max(1, total), "正在解压虚拟机运行时…");
            }).ConfigureAwait(false);
            UpdateStatus("idle", 0, 0, "");
        }
        catch (OperationCanceledException)
        {
            UpdateStatus("idle", 0, 0, "");
            throw;
        }
        catch (Exception ex)
        {
            UpdateStatus("failed", 0, 0, ex.Message);
            throw;
        }
    }

    /// <summary>删除安装在用户数据目录的运行时（安装目录自带的旧版运行时不能在这里删）。</summary>
    public static void RemoveInstalled()
    {
        if (IsBusy)
        {
            throw new InvalidOperationException("正在下载或解压虚拟机运行时，请先取消。");
        }
        if (!Directory.Exists(InstallDir))
        {
            if (ValidateDir(LegacyBundledDir))
            {
                throw new InvalidOperationException("运行时位于程序安装目录（旧版本自带），不能在应用内删除。");
            }
            return;
        }
        Exception? last = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                Directory.Delete(InstallDir, recursive: true);
                UpdateStatus("idle", 0, 0, "");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(250);
            }
        }
        throw new IOException("删除失败（运行时可能仍被占用，请先切回轻量方案或退出应用后再试）：" + last?.Message);
    }

    /// <summary>目录里是否有完整的虚拟机运行时（必要文件都在且非空）。</summary>
    public static bool ValidateDir(string? dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                return false;
            }
            foreach (var rel in RequiredFiles)
            {
                var file = Path.Combine(dir, rel);
                if (!File.Exists(file) || new FileInfo(file).Length <= 0)
                {
                    return false;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task InstallZipCoreAsync(
        string zipPath,
        bool deleteZipAfter,
        CancellationToken ct,
        Action<long, long> onProgress)
    {
        Directory.CreateDirectory(InstallRoot);
        var staging = Path.Combine(InstallRoot, "QemuGuest.staging-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                static string Normalize(string raw)
                {
                    var name = raw.Replace('\\', '/');
                    while (name.StartsWith("./", StringComparison.Ordinal))
                    {
                        name = name[2..];
                    }
                    return name;
                }

                // 兼容两种包结构：顶层直接是 qemu-system-x86_64.exe，或顶层多一层 QemuGuest/。
                var prefix = zip.Entries.Any(e =>
                    Normalize(e.FullName).Equals("QemuGuest/qemu-system-x86_64.exe", StringComparison.OrdinalIgnoreCase))
                    ? "QemuGuest/"
                    : "";

                var files = new List<ZipArchiveEntry>();
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                        entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var name = Normalize(entry.FullName);
                    if (name.StartsWith("__MACOSX/", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (prefix.Length > 0)
                    {
                        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        name = name[prefix.Length..];
                    }
                    if (name.Length == 0 || name.StartsWith('/') || name.Contains(':'))
                    {
                        continue;
                    }
                    if (name.Split('/').Any(seg => seg is ".." or "."))
                    {
                        continue; // 拒绝 zip-slip 路径
                    }
                    files.Add(entry);
                    total += entry.Length;
                }
                if (files.Count == 0)
                {
                    throw new InvalidDataException("压缩包是空的");
                }

                try
                {
                    var root = Path.GetPathRoot(Path.GetFullPath(InstallRoot));
                    if (!string.IsNullOrEmpty(root))
                    {
                        var drive = new DriveInfo(root);
                        var needed = total + total / 5 + 32L * 1024 * 1024;
                        if (drive.IsReady && drive.AvailableFreeSpace < needed)
                        {
                            throw new InvalidOperationException(
                                $"磁盘空间不足：解压需要约 {FormatBytes(needed)}，当前可用 {FormatBytes(drive.AvailableFreeSpace)}");
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch
                {
                    // 拿不到磁盘信息时不做空间预检，交给系统在写入时报错
                }

                Directory.CreateDirectory(staging);
                var stagingFull = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                long done = 0;
                var lastReport = Environment.TickCount64;
                foreach (var entry in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Normalize(entry.FullName);
                    if (prefix.Length > 0)
                    {
                        rel = rel[prefix.Length..];
                    }
                    var target = Path.GetFullPath(Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("压缩包包含非法路径：" + entry.FullName);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var src = entry.Open();
                    await using var dst = new FileStream(target, FileMode.Create, FileAccess.Write,
                        FileShare.None, 81920, useAsync: true);
                    await src.CopyToAsync(dst, ct).ConfigureAwait(false);
                    done += entry.Length;
                    var now = Environment.TickCount64;
                    if (now - lastReport >= 150)
                    {
                        lastReport = now;
                        onProgress(done, total);
                    }
                }
                onProgress(done, total);
            }

            if (!ValidateDir(staging))
            {
                throw new InvalidDataException("压缩包不是有效的虚拟机运行时（缺少 qemu-system-x86_64.exe / x86guest 等文件）");
            }
            ct.ThrowIfCancellationRequested();

            // 原子换入：已有旧运行时先挪开，新目录就位后再删旧的；中途失败把旧的挪回来。
            var old = InstallDir + ".old-" + Guid.NewGuid().ToString("N")[..8];
            var movedOld = false;
            if (Directory.Exists(InstallDir))
            {
                Directory.Move(InstallDir, old);
                movedOld = true;
            }
            try
            {
                Directory.Move(staging, InstallDir);
            }
            catch
            {
                if (movedOld && !Directory.Exists(InstallDir) && Directory.Exists(old))
                {
                    try
                    {
                        Directory.Move(old, InstallDir);
                    }
                    catch
                    {
                    }
                }
                throw;
            }
            if (movedOld)
            {
                try
                {
                    Directory.Delete(old, recursive: true);
                }
                catch
                {
                }
            }
            if (deleteZipAfter)
            {
                TryDeleteFile(zipPath);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private static void UpdateStatus(string stage, long received, long total, string message,
        string source = "")
    {
        lock (Gate)
        {
            _status = new QemuRuntimeStatus(stage, received, total, message, source);
        }
        try
        {
            Changed?.Invoke();
        }
        catch
        {
            // 订阅者异常不能让下载/安装失败
        }
    }

    /// <summary>删掉上次被中断留下的解压/替换临时目录（保留正在使用或已安装的目录）。</summary>
    private static void CleanupStaleDirs()
    {
        try
        {
            if (!Directory.Exists(InstallRoot))
            {
                return;
            }
            foreach (var dir in Directory.EnumerateDirectories(InstallRoot, "QemuGuest.staging-*"))
            {
                TryDeleteDir(dir);
            }
            foreach (var dir in Directory.EnumerateDirectories(InstallRoot, "QemuGuest.old-*"))
            {
                TryDeleteDir(dir);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
