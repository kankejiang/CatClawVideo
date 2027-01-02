using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 诊断页：环境自检 + 日志汇总 + 流探测 + 一键导出。
/// <para>日志文件由各层直接写盘（bridge.log / load-errors.log / art-bridge.log /
/// tvbox/play.log），这里只读末尾若干行 —— 不去改日志实现，免得诊断本身成为故障源。</para>
/// </summary>
public sealed partial class DiagnosticPage : Page
{
    private readonly List<LogFile> _logs = new();
    private readonly StringBuilder _report = new();
    private bool _busy;

    public DiagnosticPage()
    {
        InitializeComponent();
        Loaded += DiagnosticPage_Loaded;
    }

    private async void DiagnosticPage_Loaded(object sender, RoutedEventArgs e)
    {
        DiscoverLogs();
        await RefreshChecksAsync();
        LoadLog(_logs.FirstOrDefault());
    }

    private static string DataDir()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private void DiscoverLogs()
    {
        _logs.Clear();
        var root = DataDir();
        // 日志分两处：桥/播放日志在 tvbox\ 下（TvBoxRuntime.DataDir），UI 宿主日志在根目录。
        var candidates = new[]
        {
            Path.Combine(root, "tvbox", "bridge.log"),
            Path.Combine(root, "tvbox", "load-errors.log"),
            Path.Combine(root, "tvbox", "art-bridge.log"),
            Path.Combine(root, "tvbox", "play.log"),
            Path.Combine(root, "ui-host.log"),
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                _logs.Add(new LogFile(Path.GetFileName(path), path));
            }
        }
        LogPicker.Items.Clear();
        foreach (var log in _logs)
        {
            LogPicker.Items.Add(log.Name);
        }
        if (_logs.Count == 0)
        {
            LogPicker.Items.Add("（还没有日志文件）");
            LogPicker.SelectedIndex = 0;
            LogText.Text = "当前没有日志。跑一次播放或切换一次站点，日志就会出现在这里。";
            LogMeta.Text = "";
            return;
        }
        LogPicker.SelectedIndex = 0;
    }

    private void LogPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = LogPicker.SelectedIndex;
        if (index >= 0 && index < _logs.Count)
        {
            LoadLog(_logs[index]);
        }
    }

    private void LoadLog(LogFile? log)
    {
        if (log is null)
        {
            return;
        }
        try
        {
            var info = new FileInfo(log.Path);
            using var stream = new FileStream(
                log.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
                if (lines.Count > 800)
                {
                    lines.RemoveAt(0);
                }
            }
            LogText.Text = lines.Count == 0 ? "（文件是空的）" : string.Join('\n', lines);
            LogMeta.Text = $"{info.Length / 1024} KB · {info.LastWriteTime:HH:mm:ss} 更新 · 显示末尾 {lines.Count} 行";
            LogScroll.ChangeView(null, double.MaxValue, null, true);
        }
        catch (Exception ex)
        {
            LogText.Text = "读取日志失败：" + ex.Message;
        }
    }

    private async Task RefreshChecksAsync()
    {
        CheckList.Children.Clear();
        _report.Clear();
        _report.AppendLine($"# CatClawVideo 诊断报告 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        _report.AppendLine($"版本: {ConfigBackupService.AppVersion} / OS: {Environment.OSVersion}");
        _report.AppendLine($"数据目录: {DataDir()}");
        _report.AppendLine();

        // 1) Rust 核心 + mpv
        var coreVersion = "";
        var mpvOk = false;
        try
        {
            var info = await AppServices.Core.CallAsync("app.info");
            if (info.TryGetProperty("version", out var v))
            {
                coreVersion = v.GetString() ?? "";
            }
            mpvOk = info.TryGetProperty("mpv", out var mpv) &&
                    mpv.ValueKind == System.Text.Json.JsonValueKind.True;
            AddCheck("Rust 核心", true, $"版本 {coreVersion}");
        }
        catch (Exception ex)
        {
            AddCheck("Rust 核心", false, ex.Message);
        }
        AddCheck("mpv 渲染内核", mpvOk,
            mpvOk ? "mpv-2.dll 已加载" : "找不到 mpv-2.dll（播放会失败）");

        // 2) 多桥：区分「连上」和「真能用」。
        //    guest 侧桥进程可能因为 guardctrl 端口冲突起不来：TCP 连接在、服务不在。
        //    只报 channels>0 会让用户以为多桥正常，实际全都挤在主桥上排队。
        try
        {
            var runtime = TvBoxRuntime.Instance;
            var channels = runtime.BridgeChannelCount;
            if (channels == 0 && !runtime.IsReady)
            {
                AddCheck("ART 桥通道", true, "尚未启动（首次播放站点时按需拉起）");
            }
            else
            {
                var (alive, total) = await runtime.ProbeChannelsAsync();
                var summary = runtime.BridgeChannelSummary();
                if (alive >= total && total > 0)
                {
                    AddCheck("ART 桥通道", true, $"{alive}/{total} 条可用 · {summary}");
                }
                else
                {
                    // 连上了但探测不通：不是致命错误（主桥通常还能用），但要让用户知道
                    AddCheck("ART 桥通道", true,
                        $"{alive}/{total} 条可用 · {summary}\n" +
                        "  注：副桥不可用时站点会回退主桥串行处理，功能正常但并发受限");
                }
            }
        }
        catch (Exception ex)
        {
            AddCheck("ART 桥通道", false, ex.Message);
        }

        // 3) Tinydroid 运行时
        var tinyDir = TinydroidRuntimeService.ResolveRuntimeDir();
        var tinyApk = TinydroidRuntimeService.ResolveBridgeApk();
        AddCheck("Tinydroid 运行时", tinyDir is not null && tinyApk is not null,
            tinyDir is null
                ? (TinydroidRuntimeService.HasBundledZip
                    ? "内置 Tinydroid 运行时待解压（首次启动自动解压）"
                    : "未下载 Tinydroid 运行时（设置 → 运行方案 下载）")
                : tinyApk is null
                    ? "缺少 tinydroid\\catclaw-bridge.apk"
                    : $"已就绪 · {tinyDir}");

        // 4) 片源
        var sourcePath = TvBoxConfigService.CurrentImportPath;
        var hasSource = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath);
        AddCheck("订阅片源", hasSource,
            hasSource ? $"{TvBoxConfigService.ActiveSourceLabel} · {Path.GetFileName(sourcePath)}" : "还没有导入订阅");

        // 5) 网络
        var netOk = await CheckNetworkAsync();
        AddCheck("网络", netOk, netOk ? "外网可达" : "外网不通（或全部超时）");

        // 6) 直播源
        var live = AppPrefs.Current.LiveApiUrl;
        AddCheck("直播源", !string.IsNullOrWhiteSpace(live),
            string.IsNullOrWhiteSpace(live) ? "未配置（直播页可用订阅 lives 段）" : live);

        DiagIntro.Text = $"自检完成 · {DateTime.Now:HH:mm:ss}";
    }

    private async Task<bool> CheckNetworkAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var response = await client.GetAsync("https://www.baidu.com/");
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private void AddCheck(string name, bool ok, string detail)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = (Brush)Application.Current.Resources[ok ? "OkBrush" : "BadBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = name,
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["PaperBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var detailText = new TextBlock
        {
            Text = detail,
            FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
            FontSize = 10,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dot, 0);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(detailText, 2);
        row.Children.Add(dot);
        row.Children.Add(label);
        row.Children.Add(detailText);
        CheckList.Children.Add(row);

        _report.AppendLine($"[{(ok ? "OK" : "!!")}] {name}: {detail}");
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        try
        {
            DiscoverLogs();
            await RefreshChecksAsync();
            LoadLog(_logs.FirstOrDefault());
        }
        finally
        {
            _busy = false;
        }
    }

    private async void Probe_Click(object sender, RoutedEventArgs e)
    {
        var url = ProbeBox.Text.Trim();
        if (url.Length == 0)
        {
            ProbeResult.Text = "先贴一条播放地址";
            return;
        }
        ProbeRing.IsActive = true;
        ProbeRing.Visibility = Visibility.Visible;
        ProbeResult.Text = "正在探测…";
        try
        {
            ProbeResult.Text = await ProbeAsync(url);
        }
        catch (Exception ex)
        {
            ProbeResult.Text = "探测失败：" + ex.Message;
        }
        finally
        {
            ProbeRing.IsActive = false;
            ProbeRing.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>网页嗅探：打开 H5 播放页，抓它发出的媒体请求（网页型线路排障用）。</summary>
    private async void Sniff_Click(object sender, RoutedEventArgs e)
    {
        var url = ProbeBox.Text.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            ProbeResult.Text = "先贴一条 http(s) 播放页地址";
            return;
        }
        ProbeRing.IsActive = true;
        ProbeRing.Visibility = Visibility.Visible;
        ProbeResult.Text = "正在打开播放页并嗅探媒体请求（最多 20 秒）…";
        try
        {
            var outcome = await WebSniffer.SniffAsync(url, TimeSpan.FromSeconds(20));
            if (!outcome.Ok)
            {
                ProbeResult.Text = "嗅探失败：" + outcome.Error;
                return;
            }
            var headers = outcome.Headers.Count == 0
                ? "（无）"
                : string.Join("; ", outcome.Headers.Select(kv => $"{kv.Key}={kv.Value}"));
            ProbeResult.Text = $"嗅探到直链（{outcome.RuleLabel}）：\n{outcome.Url}\n请求头：{headers}";
            App.MainWindow?.ShowStatus("嗅探成功，可以直接拿这条地址排障");
        }
        catch (Exception ex)
        {
            ProbeResult.Text = "嗅探失败：" + ex.Message;
        }
        finally
        {
            ProbeRing.IsActive = false;
            ProbeRing.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>只取前 8KB：既能看到状态/类型，又不会把整部片子拉下来。</summary>
    private static async Task<string> ProbeAsync(string url)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TVBox/2.0");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(0, 8191);
        var started = DateTime.UtcNow;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var elapsed = (DateTime.UtcNow - started).TotalMilliseconds;
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var sb = new StringBuilder();
        sb.AppendLine($"HTTP {(int)response.StatusCode} {response.ReasonPhrase} · {elapsed:0} ms");
        sb.AppendLine($"Content-Type: {response.Content.Headers.ContentType?.MediaType ?? "—"}");
        sb.AppendLine($"Length: {(response.Content.Headers.ContentLength?.ToString() ?? "未知")}");
        sb.AppendLine($"前 {bytes.Length} 字节: {Preview(bytes)}");
        if (bytes.Length == 0)
        {
            sb.AppendLine("⚠ 返回 0 字节：壳流没挂上（网盘登录态/线路问题），不是播放器问题。");
        }
        else if (bytes.Length > 7 && bytes[0] == (byte)'#' && bytes[1] == (byte)'E')
        {
            sb.AppendLine("看起来是 M3U8 清单。");
        }
        return sb.ToString();
    }

    private static string Preview(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return "（空）";
        }
        var take = Math.Min(bytes.Length, 160);
        var text = Encoding.UTF8.GetString(bytes, 0, take);
        var printable = new string(text.Select(ch => ch is >= ' ' or '\n' or '\r' or '\t' ? ch : '·').ToArray());
        return printable.Replace("\r", " ").Replace("\n", " ⏎ ");
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(DataDir(), "diagnostics");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            await Task.Run(() =>
            {
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                var entry = zip.CreateEntry("report.txt", CompressionLevel.Optimal);
                using (var stream = entry.Open())
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(_report.ToString());
                }
                foreach (var log in _logs)
                {
                    try
                    {
                        zip.CreateEntryFromFile(log.Path, "logs/" + log.Name, CompressionLevel.Optimal);
                    }
                    catch
                    {
                        // 日志被占用时跳过，不影响其余打包
                    }
                }
                var prefs = Path.Combine(DataDir(), "prefs.json");
                if (File.Exists(prefs))
                {
                    zip.CreateEntryFromFile(prefs, "prefs.json", CompressionLevel.Optimal);
                }
            });
            DiagIntro.Text = $"诊断包已导出：{path}";
            App.MainWindow?.ShowStatus("诊断包已导出");
        }
        catch (Exception ex)
        {
            DiagIntro.Text = "导出失败：" + ex.Message;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft });
        }
        else
        {
            App.MainWindow?.NavigateRoot("library");
        }
    }

    private sealed record LogFile(string Name, string Path);
}
