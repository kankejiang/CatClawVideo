using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Streaming;

namespace CatClawVideo.Win.Services;

/// <summary>磁力播放解析结果：最终喂给 mpv 的本地流地址、实际使用的引擎与选中的文件名。</summary>
public sealed record MagnetPlayResult(string Url, string Engine, string? FileName, string Note);

/// <summary>
/// Windows 磁力 / BT 边下边播引擎：
/// 优先复刻 TVBox 的迅雷 P2SP 方案 —— Tinydroid 桥 APK 内置 ThunderBridge + 迅雷 SDK，
/// 返回设备侧本地 HTTP 流地址，再由宿主动态 adb 转发给 mpv；
/// 迅雷桥不可用或解析失败时回落到 MonoTorrent（公共 BT 网络）兜底。
/// </summary>
public static class MagnetEngine
{
    private static readonly object Gate = new();
    private static ClientEngine? _engine;
    private static string _httpPrefix = "";
    private static readonly List<TorrentManager> Managers = new();
    private static readonly List<IHttpStream> Streams = new();

    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".flv", ".rmvb", ".rm", ".webm", ".mpg", ".mpeg", ".vob",
    };

    public static bool IsAvailable => true;

    private static string SaveRoot
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "bt");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static void BtLog(string text)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo", "tvbox");
            Directory.CreateDirectory(dir);
            RollingLog.Append(Path.Combine(dir, "bt.log"), $"{DateTime.Now:HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    private static ClientEngine EnsureEngine()
    {
        lock (Gate)
        {
            if (_engine is not null)
            {
                return _engine;
            }
            var port = FindFreePort(19876);
            _httpPrefix = $"http://127.0.0.1:{port}/";
            var builder = new EngineSettingsBuilder
            {
                HttpStreamingPrefix = _httpPrefix,
                AllowPortForwarding = false,
                MaximumConnections = 80,
                CacheDirectory = Path.Combine(SaveRoot, ".cache"),
                AutoSaveLoadDhtCache = true,
                AutoSaveLoadMagnetLinkMetadata = true,
            };
            Directory.CreateDirectory(builder.CacheDirectory!);
            _engine = new ClientEngine(builder.ToSettings());
            return _engine;
        }
    }

    private static int FindFreePort(int start)
    {
        for (var port = start; port < start + 100; port++)
        {
            try
            {
                var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();
                return port;
            }
            catch
            {
            }
        }
        var any = new TcpListener(IPAddress.Loopback, 0);
        any.Start();
        var picked = ((IPEndPoint)any.LocalEndpoint).Port;
        any.Stop();
        return picked;
    }

    /// <summary>
    /// 解析磁力并返回可直接喂给 mpv 的本地 HTTP 流地址。
    /// 先走 Tinydroid 迅雷引擎（TVBox 同款 P2SP）；失败再回落到 MonoTorrent。
    /// preferName 用于多文件种子挑选匹配的视频（为空则选体积最大的视频文件）。
    /// </summary>
    public static async Task<MagnetPlayResult> OpenAsync(string magnet, string? preferName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(magnet) || !magnet.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("不是有效的磁力链接");
        }

        string? thunderError = null;
        try
        {
            var thunder = await OpenWithThunderAsync(magnet, preferName, ct).ConfigureAwait(false);
            if (thunder is not null)
            {
                BtLog($"THUNDER ok file={thunder.FileName} url={thunder.Url}");
                return thunder;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            thunderError = ex.Message;
            BtLog($"THUNDER failed: {ex.Message}");
        }

        try
        {
            var mono = await OpenWithMonoTorrentAsync(magnet, preferName, ct).ConfigureAwait(false);
            var note = thunderError is null
                ? "BT 边下边播 · MonoTorrent"
                : $"BT 边下边播 · MonoTorrent（迅雷桥不可用：{Shorten(thunderError, 60)}）";
            BtLog($"MONO ok file={mono.FileName} url={mono.Url}");
            return new MagnetPlayResult(mono.Url, "MonoTorrent", mono.FileName, note);
        }
        catch (Exception monoEx)
        {
            BtLog($"MONO failed: {monoEx.Message}");
            var prefix = thunderError is null ? "" : "迅雷引擎：" + thunderError + "；";
            throw new InvalidOperationException(prefix + "BT 兜底失败：" + monoEx.Message);
        }
    }

    // ─────────────────────── ① 迅雷 P2SP（TVBox 方案）───────────────────────

    private sealed record ThunderFile(int Index, long Size, string Name);

    private static async Task<MagnetPlayResult?> OpenWithThunderAsync(string magnet, string? preferName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var runtime = TvBoxRuntime.Instance;
        var init = await runtime.ThunderCallAsync("init", null, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        if (!init.StartsWith("OK", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(init) ? "迅雷引擎初始化无响应" : init);
        }

        // 对齐 TVBox：种子文件名交给迅雷 SDK 从磁力 dn 推导；推不出来时再用选集名兜底。
        var list = await runtime.ThunderCallAsync("list", p =>
        {
            p["magnet"] = magnet;
            p["preferName"] = "";
        }, TimeSpan.FromSeconds(25)).ConfigureAwait(false);
        if (list.StartsWith("ERR:", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(preferName))
        {
            BtLog($"THUNDER list needs name: {list}");
            list = await runtime.ThunderCallAsync("list", p =>
            {
                p["magnet"] = magnet;
                p["preferName"] = SanitizeFileName(preferName);
            }, TimeSpan.FromSeconds(25)).ConfigureAwait(false);
        }
        if (list.StartsWith("ERR:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(list.Length > 4 ? list[4..] : "迅雷解析种子失败");
        }

        var files = ParseThunderFiles(list);
        if (files.Count == 0)
        {
            throw new InvalidOperationException("迅雷种子没有返回可用文件");
        }
        var videos = files.Where(f => VideoExt.Contains(Path.GetExtension(f.Name) ?? "")).ToList();
        if (videos.Count == 0)
        {
            throw new InvalidOperationException("迅雷引擎只支持视频文件，种子内未找到可识别的视频");
        }
        var picked = PickThunderFile(videos, preferName);
        if (picked is null)
        {
            throw new InvalidOperationException("迅雷种子内没有可播放的视频文件");
        }

        ct.ThrowIfCancellationRequested();
        var play = await runtime.ThunderCallAsync("play", p => p["index"] = picked.Index,
            TimeSpan.FromSeconds(80)).ConfigureAwait(false);
        if (play.StartsWith("ERR:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(play.Length > 4 ? play[4..] : "迅雷创建播放任务失败");
        }
        if (!play.StartsWith("OK:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("迅雷返回异常：" + Shorten(play, 80));
        }
        var deviceUrl = play[3..].Trim();
        if (deviceUrl.Length == 0)
        {
            throw new InvalidOperationException("迅雷没有返回本地流地址");
        }
        var forwardUrl = await runtime.ForwardThunderUrlAsync(deviceUrl).ConfigureAwait(false);
        return new MagnetPlayResult(forwardUrl, "Thunder", picked.Name, "BT 边下边播 · 迅雷引擎");
    }

    private static List<ThunderFile> ParseThunderFiles(string list)
    {
        var files = new List<ThunderFile>();
        foreach (var raw in list.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }
            var parts = line.Split('\t', 3);
            if (parts.Length < 3 || !int.TryParse(parts[0].Trim(), out var index))
            {
                continue;
            }
            long.TryParse(parts[1].Trim(), out var size);
            var name = parts[2].Trim();
            if (name.Length == 0)
            {
                continue;
            }
            files.Add(new ThunderFile(index, size, name));
        }
        return files;
    }

    private static ThunderFile? PickThunderFile(List<ThunderFile> files, string? preferName)
    {
        if (files.Count == 0)
        {
            return null;
        }
        if (files.Count == 1)
        {
            return files[0];
        }
        var hint = (preferName ?? "").Trim();
        if (hint.Length > 0)
        {
            var exact = files.FirstOrDefault(f =>
                Path.GetFileNameWithoutExtension(f.Name).Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
            var digits = new string(hint.Where(char.IsDigit).ToArray());
            if (digits.Length > 0 && int.TryParse(digits, out var num))
            {
                var byNum = files.FirstOrDefault(f =>
                {
                    var name = Path.GetFileNameWithoutExtension(f.Name);
                    var fileDigits = new string(name.Where(char.IsDigit).ToArray());
                    return fileDigits.Contains(num.ToString("D2"), StringComparison.Ordinal) ||
                           digits.Contains(fileDigits, StringComparison.Ordinal) ||
                           name.Contains($"第{num}集", StringComparison.Ordinal) ||
                           name.Contains($"E{num:D2}", StringComparison.OrdinalIgnoreCase);
                });
                if (byNum is not null)
                {
                    return byNum;
                }
            }
        }
        return files.OrderByDescending(f => f.Size).First();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray();
        var s = new string(chars).Trim();
        return s.Length == 0 ? "video" : (s.Length > 80 ? s[..80] : s);
    }

    private static string Shorten(string text, int max)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    // ─────────────────────── ② MonoTorrent 兜底 ───────────────────────

    private static async Task<MagnetPlayResult> OpenWithMonoTorrentAsync(string magnet, string? preferName, CancellationToken ct)
    {
        var link = MagnetLink.Parse(magnet);
        var engine = EnsureEngine();
        var infoHash = link.InfoHashes.V1?.ToHex() ?? link.InfoHashes.V2?.ToHex() ?? Guid.NewGuid().ToString("N");
        var saveDir = Path.Combine(SaveRoot, infoHash.ToLowerInvariant());
        Directory.CreateDirectory(saveDir);

        TorrentManager? manager;
        lock (Gate)
        {
            manager = Managers.FirstOrDefault(m =>
                string.Equals(m.InfoHashes.V1?.ToHex() ?? m.InfoHashes.V2?.ToHex(), infoHash,
                    StringComparison.OrdinalIgnoreCase));
        }
        if (manager is null)
        {
            manager = await engine.AddStreamingAsync(link, saveDir).ConfigureAwait(false);
            lock (Gate)
            {
                Managers.Add(manager);
            }
        }
        if (manager.State == TorrentState.Stopped)
        {
            await manager.StartAsync().ConfigureAwait(false);
        }
        if (!manager.HasMetadata)
        {
            using var metaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            metaCts.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                await manager.WaitForMetadataAsync(metaCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("磁力元数据获取超时（90 秒内没有连上任何做种节点）");
            }
        }
        if (!manager.HasMetadata || manager.Files.Count == 0)
        {
            throw new InvalidOperationException("种子没有返回可用文件");
        }
        var videos = manager.Files.Where(f => VideoExt.Contains(Path.GetExtension(f.Path ?? "") ?? "")).ToList();
        var candidates = videos.Count > 0 ? videos : manager.Files.ToList();
        var picked = PickFile(candidates, preferName);
        if (picked is null)
        {
            throw new InvalidOperationException("种子内没有可播放的视频文件");
        }
        var provider = manager.StreamProvider
                       ?? throw new InvalidOperationException("BT 引擎没有启用流式播放（请用 AddStreamingAsync 添加磁力）");
        var stream = await provider.CreateHttpStreamAsync(picked, ct).ConfigureAwait(false);
        lock (Gate)
        {
            Streams.Add(stream);
            // 只保留最近 8 个流引用，避免长时间运行后内存积压
            while (Streams.Count > 8)
            {
                Streams.RemoveAt(0);
            }
        }
        return new MagnetPlayResult(stream.FullUri, "MonoTorrent", picked.Path, "BT 边下边播 · MonoTorrent");
    }

    private static ITorrentManagerFile? PickFile(List<ITorrentManagerFile> files, string? preferName)
    {
        if (files.Count == 0)
        {
            return null;
        }
        if (files.Count == 1)
        {
            return files[0];
        }
        var hint = (preferName ?? "").Trim();
        if (hint.Length > 0)
        {
            // 先按完整片名/集名匹配文件名
            var exact = files.FirstOrDefault(f =>
                Path.GetFileNameWithoutExtension(f.Path ?? "").Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
            var digits = new string(hint.Where(char.IsDigit).ToArray());
            if (digits.Length > 0)
            {
                var num = int.Parse(digits);
                var byNum = files.FirstOrDefault(f =>
                {
                    var name = Path.GetFileNameWithoutExtension(f.Path ?? "");
                    var fileDigits = new string(name.Where(char.IsDigit).ToArray());
                    return fileDigits.Contains(num.ToString("D2"), StringComparison.Ordinal) ||
                           name.Contains($"第{num}集", StringComparison.Ordinal) ||
                           name.Contains($"E{num:D2}", StringComparison.OrdinalIgnoreCase);
                });
                if (byNum is not null)
                {
                    return byNum;
                }
            }
        }
        return files.OrderByDescending(f => f.Length).First();
    }
}
