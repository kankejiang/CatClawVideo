using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

public enum OfflineDownloadStatus
{
    Queued,
    Downloading,
    Completed,
    Failed,
}

/// <summary>离线下载任务：直链（mp4/mkv/…）或 HLS（m3u8，自动下载分片并重写本地播放列表）。</summary>
public sealed class OfflineDownloadTask
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string FilePath { get; set; } = "";
    public Dictionary<string, string> Headers { get; set; } = new();
    public OfflineDownloadStatus Status { get; set; } = OfflineDownloadStatus.Queued;
    public string Error { get; set; } = "";
    public long TotalBytes { get; set; }
    public long DownloadedBytes { get; set; }
    public bool IsHls { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// 离线下载队列：串行下载、直链断点续传（HTTP Range）、HLS 分片本地化，
/// 任务状态持久化到 downloads/tasks.json，重启后自动继续未完成任务。
/// </summary>
public static class OfflineDownloadService
{
    private static readonly object Gate = new();
    private static readonly List<OfflineDownloadTask> Tasks = new();
    private static readonly Dictionary<string, CancellationTokenSource> Running = new();
    private static readonly SemaphoreSlim Signal = new(0);
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
    private static bool _loaded;
    private static bool _workerStarted;
    private static long _lastChangeTicks;

    public static event Action? Changed;

    public static string Root
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "downloads");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string TasksFile => Path.Combine(Root, "tasks.json");

    public static IReadOnlyList<OfflineDownloadTask> Snapshot()
    {
        EnsureLoaded();
        lock (Gate)
        {
            return Tasks.Select(Clone).OrderByDescending(t => t.CreatedAt).ToList();
        }
    }

    public static bool Enqueue(string title, string url, IDictionary<string, string>? headers = null)
    {
        EnsureLoaded();
        url = (url ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }
        var isHls = url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
        var id = Guid.NewGuid().ToString("N")[..12];
        var dir = Path.Combine(Root, id);
        Directory.CreateDirectory(dir);
        var ext = isHls ? ".m3u8" : Path.GetExtension(uri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 5)
        {
            ext = ".mp4";
        }
        var task = new OfflineDownloadTask
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim(),
            Url = url,
            IsHls = isHls,
            FilePath = Path.Combine(dir, isHls ? "index.m3u8" : "video" + ext.ToLowerInvariant()),
            Headers = headers is null ? new() : new Dictionary<string, string>(headers),
        };
        lock (Gate)
        {
            Tasks.Add(task);
        }
        Save();
        Notify(force: true);
        EnsureWorker();
        Signal.Release();
        return true;
    }

    public static void Retry(string id)
    {
        EnsureLoaded();
        lock (Gate)
        {
            var task = Tasks.FirstOrDefault(t => t.Id == id);
            if (task is null) return;
            task.Status = OfflineDownloadStatus.Queued;
            task.Error = "";
        }
        Save();
        Notify(force: true);
        EnsureWorker();
        Signal.Release();
    }

    public static void Remove(string id)
    {
        EnsureLoaded();
        lock (Gate)
        {
            if (Running.TryGetValue(id, out var cts))
            {
                try { cts.Cancel(); } catch { }
            }
            Tasks.RemoveAll(t => t.Id == id);
        }
        try
        {
            var dir = Path.Combine(Root, id);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
        Save();
        Notify(force: true);
    }

    private static OfflineDownloadTask Clone(OfflineDownloadTask t) => new()
    {
        Id = t.Id,
        Title = t.Title,
        Url = t.Url,
        FilePath = t.FilePath,
        Headers = new Dictionary<string, string>(t.Headers),
        Status = t.Status,
        Error = t.Error,
        TotalBytes = t.TotalBytes,
        DownloadedBytes = t.DownloadedBytes,
        IsHls = t.IsHls,
        CreatedAt = t.CreatedAt,
    };

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(TasksFile))
                {
                    var list = JsonSerializer.Deserialize<List<OfflineDownloadTask>>(File.ReadAllText(TasksFile));
                    if (list is not null)
                    {
                        foreach (var t in list)
                        {
                            if (t.Status == OfflineDownloadStatus.Downloading)
                            {
                                t.Status = OfflineDownloadStatus.Queued;
                            }
                            Tasks.Add(t);
                        }
                    }
                }
            }
            catch
            {
            }
        }
        if (Tasks.Any(t => t.Status == OfflineDownloadStatus.Queued))
        {
            EnsureWorker();
            Signal.Release();
        }
    }

    private static void EnsureWorker()
    {
        if (_workerStarted) return;
        lock (Gate)
        {
            if (_workerStarted) return;
            _workerStarted = true;
        }
        _ = Task.Run(WorkerLoopAsync);
    }

    private static async Task WorkerLoopAsync()
    {
        while (true)
        {
            await Signal.WaitAsync().ConfigureAwait(false);
            while (true)
            {
                OfflineDownloadTask? task;
                lock (Gate)
                {
                    task = Tasks.FirstOrDefault(t => t.Status == OfflineDownloadStatus.Queued);
                }
                if (task is null) break;
                await RunTaskAsync(task).ConfigureAwait(false);
            }
        }
    }

    private static async Task RunTaskAsync(OfflineDownloadTask task)
    {
        var cts = new CancellationTokenSource();
        lock (Gate)
        {
            task.Status = OfflineDownloadStatus.Downloading;
            task.Error = "";
            Running[task.Id] = cts;
        }
        Notify(force: true);
        try
        {
            if (task.IsHls)
            {
                await DownloadHlsAsync(task, cts.Token).ConfigureAwait(false);
            }
            else
            {
                await DownloadDirectAsync(task, cts.Token).ConfigureAwait(false);
            }
            lock (Gate)
            {
                task.Status = OfflineDownloadStatus.Completed;
                task.Error = "";
                task.DownloadedBytes = Math.Max(task.DownloadedBytes, task.TotalBytes);
            }
        }
        catch (OperationCanceledException)
        {
            lock (Gate)
            {
                task.Status = OfflineDownloadStatus.Failed;
                task.Error = "已取消";
            }
        }
        catch (Exception ex)
        {
            lock (Gate)
            {
                task.Status = OfflineDownloadStatus.Failed;
                task.Error = ex.Message;
            }
        }
        finally
        {
            lock (Gate)
            {
                Running.Remove(task.Id);
            }
            cts.Dispose();
            Save();
            Notify(force: true);
        }
    }

    private static HttpRequestMessage BuildRequest(string url, Dictionary<string, string> headers, string? range = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var pair in headers)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key))
            {
                request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
            }
        }
        if (!request.Headers.Contains("User-Agent"))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", "okhttp/4.x");
        }
        if (range is not null)
        {
            request.Headers.TryAddWithoutValidation("Range", range);
        }
        return request;
    }

    private static async Task DownloadDirectAsync(OfflineDownloadTask task, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(task.FilePath)!);
        var existing = File.Exists(task.FilePath) ? new FileInfo(task.FilePath).Length : 0;
        var range = existing > 0 ? $"bytes={existing}-" : null;
        using var request = BuildRequest(task.Url, task.Headers, range);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
        {
            task.DownloadedBytes = existing;
            task.TotalBytes = existing;
            return;
        }
        response.EnsureSuccessStatusCode();
        var append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        var total = response.Content.Headers.ContentLength ?? 0;
        lock (Gate)
        {
            task.TotalBytes = append ? existing + total : total;
            task.DownloadedBytes = append ? existing : 0;
        }
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(task.FilePath, append ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.Read);
        var buffer = new byte[65536];
        long written = append ? existing : 0;
        var lastReport = 0L;
        while (true)
        {
            var read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) break;
            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            written += read;
            lock (Gate)
            {
                task.DownloadedBytes = written;
            }
            if (written - lastReport > 512 * 1024)
            {
                lastReport = written;
                Notify();
            }
        }
        lock (Gate)
        {
            task.DownloadedBytes = written;
            if (task.TotalBytes <= 0) task.TotalBytes = written;
        }
    }

    private static async Task DownloadHlsAsync(OfflineDownloadTask task, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(task.FilePath)!;
        Directory.CreateDirectory(dir);
        var playlistUrl = task.Url;
        var playlist = await GetTextAsync(playlistUrl, task.Headers, ct).ConfigureAwait(false);
        if (playlist.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal))
        {
            // 主播放列表：取码率最高的一路
            var lines = playlist.Split('\n').Select(l => l.Trim()).ToList();
            string? bestUri = null;
            long bestBandwidth = -1;
            for (var i = 0; i < lines.Count; i++)
            {
                if (!lines[i].StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)) continue;
                var bwMatch = Regex.Match(lines[i], @"BANDWIDTH=(\d+)");
                var bw = bwMatch.Success && long.TryParse(bwMatch.Groups[1].Value, out var v) ? v : 0;
                var next = lines.Skip(i + 1).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
                if (next is not null && bw > bestBandwidth)
                {
                    bestBandwidth = bw;
                    bestUri = next;
                }
            }
            if (bestUri is not null)
            {
                playlistUrl = new Uri(new Uri(playlistUrl), bestUri).ToString();
                playlist = await GetTextAsync(playlistUrl, task.Headers, ct).ConfigureAwait(false);
            }
        }
        var baseUri = new Uri(playlistUrl);
        var rawLines = playlist.Replace("\r\n", "\n").Split('\n');
        var outLines = new List<string>();
        var keyIndex = 0;
        var mapIndex = 0;
        var segIndex = 0;
        var totalSegments = rawLines.Count(l =>
            l.Trim().Length > 0 && !l.TrimStart().StartsWith('#'));
        lock (Gate)
        {
            task.TotalBytes = totalSegments;
            task.DownloadedBytes = 0;
        }
        foreach (var rawLine in rawLines)
        {
            ct.ThrowIfCancellationRequested();
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                outLines.Add("");
                continue;
            }
            if (line.StartsWith('#'))
            {
                var rewritten = line;
                if (line.StartsWith("#EXT-X-KEY", StringComparison.Ordinal) ||
                    line.StartsWith("#EXT-X-SESSION-KEY", StringComparison.Ordinal))
                {
                    var uriMatch = Regex.Match(line, "URI=\"([^\"]+)\"");
                    if (uriMatch.Success)
                    {
                        var remote = new Uri(baseUri, uriMatch.Groups[1].Value).ToString();
                        var keyFile = $"key_{keyIndex++}.key";
                        await DownloadFileAsync(remote, task.Headers, Path.Combine(dir, keyFile), ct).ConfigureAwait(false);
                        rewritten = line.Replace(uriMatch.Value, $"URI=\"{keyFile}\"");
                    }
                }
                else if (line.StartsWith("#EXT-X-MAP", StringComparison.Ordinal))
                {
                    var uriMatch = Regex.Match(line, "URI=\"([^\"]+)\"");
                    if (uriMatch.Success)
                    {
                        var remote = new Uri(baseUri, uriMatch.Groups[1].Value).ToString();
                        var ext = Path.GetExtension(new Uri(remote).AbsolutePath);
                        if (string.IsNullOrWhiteSpace(ext) || ext.Length > 6) ext = ".mp4";
                        var mapFile = $"init_{mapIndex++}{ext}";
                        await DownloadFileAsync(remote, task.Headers, Path.Combine(dir, mapFile), ct).ConfigureAwait(false);
                        rewritten = line.Replace(uriMatch.Value, $"URI=\"{mapFile}\"");
                    }
                }
                outLines.Add(rewritten);
                continue;
            }
            var segUri = new Uri(baseUri, line);
            var segExt = Path.GetExtension(segUri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(segExt) || segExt.Length > 6) segExt = ".ts";
            var segName = $"seg_{segIndex++:D5}{segExt}";
            await DownloadFileAsync(segUri.ToString(), task.Headers, Path.Combine(dir, segName), ct).ConfigureAwait(false);
            outLines.Add(segName);
            lock (Gate)
            {
                task.DownloadedBytes = segIndex;
            }
            Notify();
        }
        await File.WriteAllTextAsync(task.FilePath, string.Join("\n", outLines), Encoding.UTF8, ct).ConfigureAwait(false);
        lock (Gate)
        {
            task.DownloadedBytes = segIndex;
            task.TotalBytes = Math.Max(segIndex, totalSegments);
        }
    }

    private static async Task<string> GetTextAsync(string url, Dictionary<string, string> headers, CancellationToken ct)
    {
        using var request = BuildRequest(url, headers);
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static async Task DownloadFileAsync(string url, Dictionary<string, string> headers, string path,
        CancellationToken ct)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            return;
        }
        using var request = BuildRequest(url, headers);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var tmp = path + ".part";
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var file = File.Create(tmp))
        {
            await source.CopyToAsync(file, 65536, ct).ConfigureAwait(false);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static void Save()
    {
        try
        {
            List<OfflineDownloadTask> copy;
            lock (Gate)
            {
                copy = Tasks.Select(Clone).ToList();
            }
            File.WriteAllText(TasksFile, JsonSerializer.Serialize(copy, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
        }
        catch
        {
        }
    }

    private static void Notify(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastChangeTicks) < 500)
        {
            return;
        }
        Interlocked.Exchange(ref _lastChangeTicks, now);
        try
        {
            Changed?.Invoke();
        }
        catch
        {
        }
    }
}
