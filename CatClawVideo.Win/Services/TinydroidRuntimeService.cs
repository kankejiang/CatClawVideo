using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace CatClawVideo.Win.Services;

/// <summary>Tinydroid 运行时安装状态快照（供界面绑定）。</summary>
public sealed record TinydroidRuntimeStatus(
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
/// 片源运行方案「Tinydroid」的运行时与桥 APK 管理。
/// <para>Tinydroid 是单进程 Android 11 (API 30) 兼容层（arm64-v8a），加固壳的 ARM64 so
/// 可直接运行；本服务负责：运行时 zip（tinydroid-v0.11.5.zip，约 50 MB）的下载/解压/
/// 校验/删除，以及随包 bridge APK（tinydroid\catclaw-bridge.apk）的定位。</para>
/// <para>安装位置：<c>%LOCALAPPDATA%\CatClawVideo\runtime\Tinydroid</c>，可由
/// <c>CATCLAW_RUNTIME_ROOT</c> 覆盖；<c>CATCLAW_TINYDROID_DIR</c> 可直接指向已有目录（排障用）。</para>
/// </summary>
public static class TinydroidRuntimeService
{
    public const string Version = "v0.11.5";

    /// <summary>
    /// Tinydroid 内置 adb 的监听端口（启动参数 <c>--adb PORT</c>）。
    /// <para>2027-01-02：从默认 5555 改到 23333 —— 本机 5555 被别的 Android 模拟器（实测 Androws.exe）
    /// 占着时，Tinydroid 绑不上（tinydroid.log：<c>adb: port 5555: os error 10013</c>），应用会永远卡在
    /// 「等待 Tinydroid 的 adb 就绪」。改用小众端口避免和模拟器撞车。</para>
    /// </summary>
    public const int AdbPort = 23333;
    public const string AssetName = "tinydroid-" + Version + ".zip";
    public const string ReleaseBaseUrl =
        "https://github.com/zhinea/tinydroid/releases/download/" + Version + "/" + AssetName;

    /// <summary>解压后磁盘占用（界面展示估计值）。</summary>
    public const long ApproxSizeBytes = 130L * 1024 * 1024;

    /// <summary>GitHub 镜像加速源（与 AboutUpdateService 同一组）。</summary>
    private static readonly (string Prefix, string Label)[] Mirrors =
    {
        ("https://gh-proxy.com/", "gh-proxy 镜像"),
        ("https://ghfast.top/", "ghfast 镜像"),
        ("https://ghproxy.net/", "ghproxy 镜像"),
    };

    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(25);

    private static string UserAgent => "CatClawVideo-Windows/" + AboutUpdateService.CurrentVersion;

    private static readonly object Gate = new();
    private static Task? _downloadTask;
    private static CancellationTokenSource? _cts;
    private static TinydroidRuntimeStatus _status = new("idle", 0, 0, "");
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AllowAutoRedirect = true,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
    }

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

    public static string InstallDir => Path.Combine(InstallRoot, "Tinydroid");

    public static string DownloadDir => Path.Combine(InstallRoot, "downloads");

    public static string DownloadZipPath => Path.Combine(DownloadDir, AssetName);

    /// <summary>随程序目录放置的运行时（可选，绿色版）。</summary>
    private static string BundledDir => Path.Combine(AppContext.BaseDirectory, "Tinydroid");

    /// <summary>安装包内置的运行时压缩包（tinydroid\tinydroid-v0.11.5.zip），首次启动自动解压到用户数据目录。</summary>
    public static string? BundledZipPath
    {
        get
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "tinydroid", AssetName),
                Path.Combine(AppContext.BaseDirectory, "runtime", AssetName),
            };
            return candidates.FirstOrDefault(File.Exists);
        }
    }

    /// <summary>安装包是否内置了运行时压缩包（内置时无需联网下载）。</summary>
    public static bool HasBundledZip => BundledZipPath is not null;

    public static TinydroidRuntimeStatus Status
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

    /// <summary>下载/安装状态变化（可能来自后台线程）。</summary>
    public static event Action? Changed;

    /// <summary>已安装的运行时目录：环境变量 → 用户数据目录 → 随程序目录；没有返回 null。</summary>
    public static string? ResolveRuntimeDir()
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_TINYDROID_DIR");
        if (!string.IsNullOrWhiteSpace(env) && ValidateDir(env.Trim()))
        {
            return env.Trim();
        }
        if (ValidateDir(InstallDir))
        {
            return InstallDir;
        }
        if (ValidateDir(BundledDir))
        {
            return BundledDir;
        }
        return null;
    }

    public static bool IsInstalled => ResolveRuntimeDir() is not null;

    public static bool IsInstalledInAppData => ValidateDir(InstallDir);

    /// <summary>
    /// 当前已安装的运行时版本（例如 `v0.11.5`）。
    ///
    /// <p>优先读安装时写入的 `.catclaw-version`；旧版本没有这个标记，就从
    /// `tinydroid-v*.exe` 的文件名推断。推断失败返回 null，调用方按「需要升级」处理。</p>
    /// </summary>
    public static string? InstalledVersion
    {
        get
        {
            var dir = ResolveRuntimeDir();
            if (dir is null)
            {
                return null;
            }
            try
            {
                var marker = Path.Combine(dir, ".catclaw-version");
                if (File.Exists(marker))
                {
                    var text = File.ReadAllText(marker).Trim();
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }
                var exe = Directory.EnumerateFiles(dir, "tinydroid-v*.exe", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileNameWithoutExtension)
                    .FirstOrDefault(name => !string.IsNullOrEmpty(name));
                if (exe is null)
                {
                    return null;
                }
                var idx = exe.IndexOf("-v", StringComparison.OrdinalIgnoreCase);
                return idx >= 0 ? exe[(idx + 1)..] : null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>已安装的运行时是否就是当前内置版本（决定能否安全使用新版命令行参数）。</summary>
    public static bool IsCurrentVersion =>
        string.Equals(InstalledVersion, Version, StringComparison.OrdinalIgnoreCase);

    /// <summary>运行时目录里的 Tinydroid 可执行文件（tinydroid-v*.exe）。</summary>
    public static string? ResolveExe()
    {
        var dir = ResolveRuntimeDir();
        if (dir is null)
        {
            return null;
        }
        try
        {
            var exact = Path.Combine(dir, "tinydroid-" + Version + ".exe");
            if (File.Exists(exact))
            {
                return exact;
            }
            return Directory.EnumerateFiles(dir, "tinydroid*.exe", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>随程序分发的桥 APK（真 Android 侧 bridge.Server 入口）。</summary>
    public static string? ResolveBridgeApk()
    {
        var env = Environment.GetEnvironmentVariable("CATCLAW_TINYDROID_APK");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
        {
            return env;
        }
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "tinydroid", "catclaw-bridge.apk"),
            Path.Combine(AppContext.BaseDirectory, "catclaw-bridge.apk"),
            Path.Combine(AppContext.BaseDirectory, "JavaBridge", "tinydroid", "catclaw-bridge.apk"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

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

    private const int SwHide = 0;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// 隐藏所有 Tinydroid 顶层窗口：桥运行不需要界面，窗口隐藏后进程仍常驻、adb/桥照常工作，
    /// 且不占任务栏（Tinydroid 启动应用时会自重启进程，新进程可能重新显示窗口，需要再调一次）。
    /// </summary>
    public static void HideWindows()
    {
        try
        {
            EnumWindows((hWnd, _) =>
            {
                try
                {
                    GetWindowThreadProcessId(hWnd, out var pid);
                    if (pid == 0 || !IsWindowVisible(hWnd))
                    {
                        return true;
                    }
                    using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                    if (p.ProcessName.StartsWith("tinydroid", StringComparison.OrdinalIgnoreCase))
                    {
                        ShowWindow(hWnd, SwHide);
                    }
                }
                catch
                {
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
        }
    }

    private static readonly object HideGate = new();
    private static CancellationTokenSource? _hideCts;
    private static Task? _hideTask;

    /// <summary>
    /// 后台看守 Tinydroid 窗口：每 800ms 检查一次，发现可见窗口就隐藏。
    /// Tinydroid 在启动应用（am start）时会自重启进程并重新显示窗口，一次性隐藏盖不住，所以常驻看守。
    /// </summary>
    public static void StartWindowWatcher()
    {
        lock (HideGate)
        {
            if (_hideTask is { IsCompleted: false })
            {
                HideWindows();
                return;
            }
            _hideCts?.Dispose();
            _hideCts = new CancellationTokenSource();
            var token = _hideCts.Token;
            HideWindows();
            _hideTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        HideWindows();
                        await Task.Delay(800, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                    }
                }
            });
        }
    }

    public static void StopWindowWatcher()
    {
        lock (HideGate)
        {
            try { _hideCts?.Cancel(); } catch { }
            _hideCts?.Dispose();
            _hideCts = null;
            _hideTask = null;
        }
    }

    /// <summary>目录里是否有完整的 Tinydroid 运行时（exe + image 目录）。</summary>
    public static bool ValidateDir(string? dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                return false;
            }
            if (!Directory.EnumerateFiles(dir, "tinydroid*.exe", SearchOption.TopDirectoryOnly).Any())
            {
                return false;
            }
            var image = Path.Combine(dir, "image");
            return Directory.Exists(image) && Directory.EnumerateFileSystemEntries(image).Any();
        }
        catch
        {
            return false;
        }
    }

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

    /// <summary>
    /// 安装包内置了运行时压缩包时，启动后后台静默解压到用户数据目录（不联网）。
    /// 已是当前版本 / 无内置包时直接返回；旧版本会覆盖升级（保留 Tinydroid 的应用数据）。
    /// </summary>
    public static Task EnsureBundledInstalledAsync()
    {
        if (BundledZipPath is null)
        {
            return Task.CompletedTask;
        }
        // CATCLAW_TINYDROID_DIR 是排障用的自定义目录，不自动替换
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CATCLAW_TINYDROID_DIR")))
        {
            return Task.CompletedTask;
        }
        if (IsInstalled && IsCurrentVersion)
        {
            return Task.CompletedTask;
        }
        return StartDownloadAsync();
    }

    private static async Task RunDownloadAsync(CancellationToken ct)
    {
        try
        {
            if (IsInstalledInAppData && IsCurrentVersion)
            {
                UpdateStatus("idle", 0, 0, "");
                return;
            }
            // 安装包内置了运行时压缩包：直接解压，无需联网下载。
            var bundled = BundledZipPath;
            if (bundled is not null)
            {
                var bundledValid = false;
                try
                {
                    ValidateZip(bundled);
                    bundledValid = true;
                }
                catch
                {
                    // 内置包损坏时退回联网下载
                }
                if (bundledValid)
                {
                    const string bundledMessage = "正在解压内置 Tinydroid 运行时…";
                    UpdateStatus("extracting", 0, 0, bundledMessage, "内置运行时");
                    await InstallZipCoreAsync(bundled, deleteZipAfter: false, ct, bundledMessage).ConfigureAwait(false);
                    UpdateStatus("idle", 0, 0, "");
                    return;
                }
            }
            Directory.CreateDirectory(DownloadDir);
            UpdateStatus("downloading", 0, 0, "正在连接下载源…");
            var zip = await DownloadAsync(ct).ConfigureAwait(false);
            UpdateStatus("extracting", 0, 100, "正在解压 Tinydroid 运行时…");
            await InstallZipCoreAsync(zip, deleteZipAfter: true, ct).ConfigureAwait(false);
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

    private static List<(string Url, string Label)> BuildSources()
    {
        var custom = Environment.GetEnvironmentVariable("CATCLAW_TINYDROID_URL");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            return custom
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(url => (url, LabelOf(url)))
                .ToList();
        }
        var list = Mirrors.Select(m => (m.Prefix + ReleaseBaseUrl, m.Label)).ToList();
        list.Add((ReleaseBaseUrl, "GitHub 直连"));
        return list;
    }

    private static string LabelOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

    /// <summary>依次尝试各下载源（镜像优先，直连兜底），第一个完整下载并校验通过的胜出。</summary>
    private static async Task<string> DownloadAsync(CancellationToken ct)
    {
        var failures = new List<string>();
        var part = DownloadZipPath + ".part";
        foreach (var (url, label) in BuildSources())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                UpdateStatus("downloading", 0, 0, "正在连接 " + label + "…", label);
                await DownloadOneAsync(url, label, part, ct).ConfigureAwait(false);
                ValidateZip(part);
                if (File.Exists(DownloadZipPath))
                {
                    File.Delete(DownloadZipPath);
                }
                File.Move(part, DownloadZipPath, overwrite: true);
                return DownloadZipPath;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                TryDeleteFile(part);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteFile(part);
                failures.Add(label + "：" + ex.Message);
            }
        }
        throw new InvalidOperationException(
            "Tinydroid 运行时下载失败：" + string.Join("；", failures.Take(3)) +
            "。可稍后重试，或下载 " + AssetName + " 后用「本地包安装」。");
    }

    private static async Task DownloadOneAsync(string url, string label, string part, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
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
            if (now - lastReport >= 200)
            {
                lastReport = now;
                UpdateStatus("downloading", received, total, "正在下载 Tinydroid 运行时…", label);
            }
        }
        if (total > 0 && received != total)
        {
            throw new IOException($"下载不完整（{received}/{total} 字节）");
        }
        UpdateStatus("downloading", received, Math.Max(total, received), "正在下载 Tinydroid 运行时…", label);
    }

    private static string NormalizeEntry(string raw)
    {
        var name = raw.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name[2..];
        }
        return name;
    }

    private static void ValidateZip(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var names = zip.Entries.Select(e => NormalizeEntry(e.FullName)).ToList();
        var hasExe = names.Any(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                    Path.GetFileName(n).StartsWith("tinydroid", StringComparison.OrdinalIgnoreCase));
        var hasImage = names.Any(n => n.Contains("image/apex/", StringComparison.OrdinalIgnoreCase));
        if (!hasExe || !hasImage)
        {
            throw new InvalidDataException("下载内容不是有效的 Tinydroid 运行时压缩包");
        }
    }

    public static async Task InstallFromZipAsync(string zipPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            throw new FileNotFoundException("找不到运行时压缩包", zipPath);
        }
        if (IsBusy)
        {
            throw new InvalidOperationException("正在下载或解压 Tinydroid 运行时，请稍候。");
        }
        UpdateStatus("extracting", 0, 100, "正在解压 Tinydroid 运行时…");
        try
        {
            await InstallZipCoreAsync(zipPath, deleteZipAfter: false, ct).ConfigureAwait(false);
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

    /// <summary>
    /// 把 <paramref name="sourceDir"/> 下的文件覆盖复制到 <paramref name="targetDir"/>，
    /// target 里多出来的文件（Tinydroid 的 apps / data 等）保持不动。
    /// </summary>
    private static void CopyDirectoryOverlay(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var dir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, dir);
            Directory.CreateDirectory(Path.Combine(targetDir, rel));
        }
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(targetDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static async Task InstallZipCoreAsync(string zipPath, bool deleteZipAfter, CancellationToken ct,
        string extractingMessage = "正在解压 Tinydroid 运行时…")
    {
        Directory.CreateDirectory(InstallRoot);
        var staging = Path.Combine(InstallRoot, "Tinydroid.staging-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var names = zip.Entries.Select(e => NormalizeEntry(e.FullName)).ToList();
                // 压缩包顶层是 tinydroid-windows/（或 tinydroid-v...-windows/），剥掉这一层
                var prefix = "";
                var firstExe = names.FirstOrDefault(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                                         Path.GetFileName(n).StartsWith("tinydroid", StringComparison.OrdinalIgnoreCase));
                if (firstExe is not null && firstExe.Contains('/'))
                {
                    prefix = firstExe[..(firstExe.LastIndexOf('/') + 1)];
                }
                var files = new List<(ZipArchiveEntry Entry, string Rel)>();
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                        entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var name = NormalizeEntry(entry.FullName);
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
                    if (name.Length == 0 || name.StartsWith('/') || name.Contains(':') ||
                        name.Split('/').Any(seg => seg is ".." or "."))
                    {
                        continue;
                    }
                    files.Add((entry, name));
                    total += entry.Length;
                }
                if (files.Count == 0)
                {
                    throw new InvalidDataException("压缩包是空的");
                }

                Directory.CreateDirectory(staging);
                var stagingFull = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                long done = 0;
                var lastReport = Environment.TickCount64;
                foreach (var (entry, rel) in files)
                {
                    ct.ThrowIfCancellationRequested();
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
                    if (now - lastReport >= 200)
                    {
                        lastReport = now;
                        UpdateStatus("extracting", done, Math.Max(1, total), extractingMessage);
                    }
                }
            }

            if (!ValidateDir(staging))
            {
                throw new InvalidDataException("压缩包不是有效的 Tinydroid 运行时（缺少 tinydroid*.exe / image）");
            }
            ct.ThrowIfCancellationRequested();

            if (Directory.Exists(InstallDir))
            {
                // 已安装：覆盖复制，保留 apps / accounts / settings 等运行时数据。
                // 整目录替换会把用户在 Tinydroid 里的应用和数据一起清掉。
                CopyDirectoryOverlay(staging, InstallDir);
            }
            else
            {
                Directory.Move(staging, InstallDir);
            }
            try
            {
                File.WriteAllText(Path.Combine(InstallDir, ".catclaw-version"), Version);
            }
            catch
            {
                // 标记写不进去只影响下次重复覆盖，不影响启动
            }
            try
            {
                // 升级后清掉旧版 exe，避免目录里同时躺着 v0.11.4 / v0.11.5
                foreach (var exe in Directory.EnumerateFiles(InstallDir, "tinydroid-v*.exe",
                             SearchOption.TopDirectoryOnly))
                {
                    if (!string.Equals(Path.GetFileName(exe), "tinydroid-" + Version + ".exe",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(exe);
                    }
                }
            }
            catch
            {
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

    public static void RemoveInstalled()
    {
        if (IsBusy)
        {
            throw new InvalidOperationException("正在下载或解压 Tinydroid 运行时，请先取消。");
        }
        if (!Directory.Exists(InstallDir))
        {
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
        throw new IOException("删除失败（Tinydroid 可能仍在运行，请先退出应用后再试）：" + last?.Message);
    }

    private static void UpdateStatus(string stage, long received, long total, string message,
        string source = "")
    {
        lock (Gate)
        {
            _status = new TinydroidRuntimeStatus(stage, received, total, message, source);
        }
        try
        {
            Changed?.Invoke();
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
