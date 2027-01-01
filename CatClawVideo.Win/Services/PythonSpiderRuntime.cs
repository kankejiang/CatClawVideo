using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// Windows Python 源侧车。TVBox 的 .py 爬虫走 base.spider，和 Android 的
/// Chaquopy/Pyramid 是同一套 Python 模块；这里启动一个 CPython 子进程，
/// 用 JSON-lines 取代 JNI 调用。Python 解析不依赖 JRE/ART，所有源都走同一条侧车路径。
/// </summary>
public sealed class PythonSpiderRuntime : IDisposable
{
    private static readonly ConcurrentDictionary<string, PythonSpiderRuntime> Pool =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient Http = new(Ipv4FirstHttp.CreateHandler())
    {
        Timeout = TimeSpan.FromSeconds(120),
    };

    private readonly TvBoxSiteConfig _site;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private StreamWriter? _input;
    private StreamReader? _output;
    private int _nextId;
    private bool _initialized;

    private PythonSpiderRuntime(TvBoxSiteConfig site) => _site = site;

    public static bool IsPythonSite(TvBoxSiteConfig? site)
    {
        if (site is null) return false;
        var api = site.Api.Trim();
        if (api.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
            api.Contains(".py?", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var jar = site.Jar?.Trim() ?? "";
        return jar.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
               jar.Contains(".py?", StringComparison.OrdinalIgnoreCase);
    }

    public static PythonSpiderRuntime ForSite(TvBoxSiteConfig site)
        => Pool.GetOrAdd(site.Key, _ => new PythonSpiderRuntime(site));

    public static void DisposeAll()
    {
        foreach (var runtime in Pool.Values)
        {
            runtime.Dispose();
        }
        Pool.Clear();
    }

    public async Task EnsureInitializedAsync(TimeSpan? timeout = null)
    {
        if (_initialized) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            StartProcess();
            var source = await ResolveSourceAsync(_site).ConfigureAwait(false);
            await RequestAsync("init", new object?[] { source, _site.ExtJson },
                timeout ?? TimeSpan.FromSeconds(90)).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> CallAsync(string method, object?[] args, TimeSpan? timeout = null)
    {
        await EnsureInitializedAsync(timeout).ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var result = await RequestCoreAsync(method, args,
                timeout ?? TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            return result ?? "";
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> RequestAsync(string method, object?[] args, TimeSpan timeout)
    {
        // caller already holds _gate for CallAsync; init path uses gate too.
        var result = await RequestCoreAsync(method, args, timeout).ConfigureAwait(false);
        return result ?? "";
    }

    private async Task<string?> RequestCoreAsync(string method, object?[] args, TimeSpan timeout)
    {
        if (_process is null || _input is null || _output is null)
        {
            throw new InvalidOperationException("Python 侧车尚未启动");
        }
        var id = Interlocked.Increment(ref _nextId);
        var request = new JsonObject
        {
            ["id"] = id,
            ["method"] = method,
            ["args"] = JsonSerializer.SerializeToNode(args),
        };
        await _input.WriteLineAsync(request.ToJsonString()).ConfigureAwait(false);
        await _input.FlushAsync().ConfigureAwait(false);

        var lineTask = _output.ReadLineAsync();
        var line = await lineTask.WaitAsync(timeout).ConfigureAwait(false);
        if (line is null)
        {
            throw new InvalidOperationException("Python 侧车已退出");
        }
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            if (root.TryGetProperty("result", out var result))
            {
                return result.ValueKind == JsonValueKind.String
                    ? result.GetString()
                    : result.GetRawText();
            }
            return "";
        }
        var error = root.TryGetProperty("error", out var err) ? err.GetString() : "Python 侧车错误";
        throw new InvalidOperationException(error ?? "Python 侧车错误");
    }

    private void StartProcess()
    {
        var bridgeDir = Path.Combine(AppContext.BaseDirectory, "PythonBridge");
        var sidecar = Path.Combine(bridgeDir, "sidecar.py");
        if (!File.Exists(sidecar))
        {
            throw new FileNotFoundException("缺少 Python 侧的 sidecar.py", sidecar);
        }
        var python = FindPython();
        if (python is null)
        {
            throw new FileNotFoundException(
                "没有找到内置 Python 运行时（PythonBridge/python）或本机 Python 3.11+；可重新安装完整版，或设置 CATCLAW_PYTHON 指向 python.exe。");
        }
        var cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CatClawVideo", "python-cache");
        Directory.CreateDirectory(cacheDir);

        var psi = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = bridgeDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(sidecar);
        psi.ArgumentList.Add("--bridge-dir");
        psi.ArgumentList.Add(bridgeDir);
        psi.ArgumentList.Add("--cache-dir");
        psi.ArgumentList.Add(cacheDir);
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        _process = Process.Start(psi) ?? throw new InvalidOperationException("Python 侧车启动失败");
        _input = _process.StandardInput;
        _output = _process.StandardOutput;
        _ = DrainErrorAsync(_process);
    }

    private async Task DrainErrorAsync(Process process)
    {
        try
        {
            while (!process.HasExited)
            {
                var line = await process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                var log = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CatClawVideo", "python-bridge.log");
                RollingLog.Append(log, line + Environment.NewLine);
            }
        }
        catch
        {
        }
    }

    private async Task<string> ResolveSourceAsync(TvBoxSiteConfig site)
    {
        var raw = site.Api.Trim();
        if (!raw.EndsWith(".py", StringComparison.OrdinalIgnoreCase) &&
            !raw.Contains(".py?", StringComparison.OrdinalIgnoreCase))
        {
            var jar = site.Jar?.Trim() ?? "";
            if (jar.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ||
                jar.Contains(".py?", StringComparison.OrdinalIgnoreCase))
            {
                raw = jar;
            }
        }
        if (raw.Length == 0)
        {
            raw = site.Jar?.Trim() ?? "";
        }
        if (raw.Length == 0)
        {
            throw new InvalidOperationException("Python 站点没有脚本地址");
        }
        raw = raw.Split(';')[0].Trim();
        if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            var local = new Uri(raw).LocalPath;
            if (!File.Exists(local))
            {
                throw new FileNotFoundException("Python 脚本文件不存在", local);
            }
            return Path.GetFullPath(local);
        }
        if (File.Exists(raw))
        {
            return Path.GetFullPath(raw);
        }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Python 源地址不是绝对 URL：" + raw);
        }
        var cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CatClawVideo", "python-cache");
        Directory.CreateDirectory(cacheDir);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))
            .ToLowerInvariant()[..16];
        var path = Path.Combine(cacheDir, hash + ".py");
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            Exception? lastError = null;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Version = HttpVersion.Version20;
                    request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
                    request.Headers.TryAddWithoutValidation("User-Agent", "okhttp/4.x");
                    using var response = await Http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    var bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
                    var first = 0;
                    while (first < bytes.Length && char.IsWhiteSpace((char)bytes[first])) first++;
                    if (first < bytes.Length && bytes[first] == (byte)'<')
                    {
                        throw new InvalidOperationException("Python 源返回了网页而不是脚本");
                    }
                    await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
                    lastError = null;
                    break;
                }
                catch (Exception ex) when (attempt < 3)
                {
                    lastError = ex;
                    await Task.Delay(300).ConfigureAwait(false);
                }
            }
            if (lastError is not null)
            {
                throw new InvalidOperationException("Python 源下载失败：" + lastError.Message, lastError);
            }
        }
        return path;
    }

    /// <summary>随程序内置的 CPython 3.12 embeddable 路径（PythonBridge/python）。</summary>
    public static string BundledPythonPath =>
        Path.Combine(AppContext.BaseDirectory, "PythonBridge", "python", "python.exe");

    public static bool IsBundledPythonAvailable => File.Exists(BundledPythonPath);

    private static string? FindPython()
    {
        var candidates = new List<string?>
        {
            Environment.GetEnvironmentVariable("CATCLAW_PYTHON"),
            BundledPythonPath,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CatClawVideo", "runtime", "python", "python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Python", "Python311", "python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Python", "Python312", "python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Python", "Python313", "python.exe"),
            @"C:\Program Files\Python311\python.exe",
            @"C:\Program Files\Python312\python.exe",
            @"C:\Program Files\Python313\python.exe",
        };
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var part in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(part.Trim(), "python.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
            }
        }
        return null;
    }

    public void Dispose()
    {
        try
        {
            _input?.Close();
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
            }
            _process?.Dispose();
        }
        catch
        {
        }
        _process = null;
        _input = null;
        _output = null;
        _initialized = false;
    }
}
