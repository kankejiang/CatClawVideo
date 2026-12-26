using System.Diagnostics;
using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 设置页：每一项都直接落到 <see cref="AppPrefs"/>（prefs.json），改完立刻生效。
/// <para>加载期间用 <c>_loading</c> 抑制事件回写，避免「打开设置页就把用户的旧偏好覆盖成默认值」。</para>
/// </summary>
public sealed partial class SettingsPage : Page
{
    /// <summary>
    /// 初值必须是 true：XAML 初始化时 Slider/ComboBox 会把值钳到各自默认值并触发
    /// ValueChanged，那时 _loading 还是 false 的话，一进设置页就会把用户偏好覆盖成控件默认值
    /// （实测：弹幕透明度被写成 0.2，弹幕几乎看不见）。
    /// </summary>
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        Unloaded += (_, _) => QemuRuntimeService.Changed -= OnRuntimeChanged;
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        try
        {
            BuildOptions();
            LoadValues();
            await RefreshEnvironmentAsync();
        }
        finally
        {
            _loading = false;
        }
        RefreshLiveText();
        RefreshSourceText();
        RefreshCacheSize();

        // 运行方案：订阅下载/解压进度，页面离开时在 Unloaded 里取消。
        QemuRuntimeService.Changed -= OnRuntimeChanged;
        QemuRuntimeService.Changed += OnRuntimeChanged;
        RefreshRuntimeUi();
    }

    private void RefreshSourceText()
    {
        try
        {
            var imports = TvBoxConfigService.LoadImports();
            var path = TvBoxConfigService.CurrentImportPath;
            var active = string.IsNullOrWhiteSpace(path)
                ? null
                : imports.FirstOrDefault(x => string.Equals(x.CachePath, path, StringComparison.OrdinalIgnoreCase));
            if (imports.Count == 0)
            {
                SourceSummaryText.Text = "尚未接入片源";
            }
            else
            {
                var name = active?.Name ?? TvBoxConfigService.ActiveSourceLabel;
                SourceSummaryText.Text = $"{imports.Count} 个已接入片源 · 当前：{name}";
            }
        }
        catch
        {
            SourceSummaryText.Text = "片源状态未知";
        }
    }

    /// <summary>下拉项：显示 Label，保存 Value。</summary>
    private sealed record Option(string Label, string Value)
    {
        public override string ToString() => Label;
    }

    private static void Fill(ComboBox combo, params Option[] options)
    {
        combo.Items.Clear();
        foreach (var option in options)
        {
            combo.Items.Add(option);
        }
    }

    private static void Select(ComboBox combo, string value)
    {
        foreach (var item in combo.Items)
        {
            if (item is Option option && option.Value == value)
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private static string SelectedValue(ComboBox combo, string fallback)
        => combo.SelectedItem is Option option ? option.Value : fallback;

    private void BuildOptions()
    {
        Fill(StartPageCombo,
            new Option("首页", "home"), new Option("搜索", "search"),
            new Option("直播", "live"), new Option("我的", "library"), new Option("设置", "settings"));
        Fill(DecoderCombo,
            new Option("自动（硬解优先）", "auto-safe"), new Option("强制硬解", "auto"),
            new Option("软解（CPU）", "no"));
        Fill(SpeedCombo,
            new Option("0.75×", "0.75"), new Option("1.0×", "1"),
            new Option("1.25×", "1.25"), new Option("1.5×", "1.5"), new Option("2.0×", "2"));
        Fill(AspectCombo,
            new Option("适应 · 保留黑边", "fit"), new Option("填充 · 裁切铺满", "fill"),
            new Option("强制 16:9", "16:9"), new Option("强制 4:3", "4:3"), new Option("原始比例", "original"));
        Fill(SubtitleSizeCombo,
            new Option("小 32", "32"), new Option("标准 44", "44"),
            new Option("大 56", "56"), new Option("特大 68", "68"));
        Fill(SubtitleScaleCombo,
            new Option("0.8×", "0.8"), new Option("1.0×", "1"),
            new Option("1.2×", "1.2"), new Option("1.5×", "1.5"));
        Fill(DanmakuSizeCombo,
            new Option("小 30", "30"), new Option("标准 42", "42"),
            new Option("大 54", "54"), new Option("特大 66", "66"));
        Fill(DanmakuSecondsCombo,
            new Option("快 6s", "6"), new Option("标准 10s", "10"),
            new Option("慢 14s", "14"), new Option("很慢 18s", "18"));
        Fill(SearchSitesCombo,
            new Option("4 站", "4"), new Option("8 站", "8"),
            new Option("24 站", "24"), new Option("全部", "64"));
        Fill(SearchColumnsCombo,
            new Option("3 列", "3"), new Option("4 列", "4"),
            new Option("5 列", "5"), new Option("6 列", "6"));
        Fill(HistoryLimitCombo,
            new Option("50 条", "50"), new Option("100 条", "100"),
            new Option("200 条", "200"), new Option("500 条", "500"));
    }

    private void LoadValues()
    {
        var prefs = AppPrefs.Current;
        Select(StartPageCombo, prefs.StartPage);
        Select(DecoderCombo, prefs.DecoderMode);
        Select(SpeedCombo, prefs.DefaultSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Select(AspectCombo, prefs.VideoAspect);
        Select(SubtitleSizeCombo, prefs.SubtitleFontSize.ToString());
        Select(SubtitleScaleCombo, prefs.SubtitleScale.ToString(System.Globalization.CultureInfo.InvariantCulture)
            .Replace("1", "1"));
        Select(DanmakuSizeCombo, prefs.DanmakuFontSize.ToString());
        Select(DanmakuSecondsCombo, prefs.DanmakuSeconds.ToString("0"));
        Select(SearchSitesCombo, prefs.SearchMaxSites.ToString());
        Select(SearchColumnsCombo, prefs.SearchColumns.ToString());
        Select(HistoryLimitCombo, prefs.HistoryLimit.ToString());

        StartupCheckToggle.IsOn = prefs.CheckSourceOnStartup;
        AutoNextToggle.IsOn = prefs.AutoNext;
        AutoSwitchToggle.IsOn = prefs.AutoSwitchLine;
        AutoCrossToggle.IsOn = prefs.AutoCrossSourceRecover;
        ResumeToggle.IsOn = prefs.ResumePlayback;
        SearchAllToggle.IsOn = prefs.SearchAllByDefault;
        DanmakuToggle.IsOn = prefs.DanmakuEnabled;
        DanmakuApiBox.Text = prefs.DanmakuApi;
        DanmakuBlockBox.Text = prefs.DanmakuBlockWords;
        DanmakuOpacitySlider.Value = prefs.DanmakuOpacity;
        ApplyThemeVisual(prefs.Theme);
    }

    private void ApplyThemeVisual(string theme)
    {
        var paper = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PaperBrush"];
        var muted = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MutedBrush"];
        ThemeTheaterText.Foreground = theme == "theater" ? paper : muted;
        ThemeBlackText.Foreground = theme == "black" ? paper : muted;
        ThemeWarmText.Foreground = theme == "warm" ? paper : muted;
    }

    private void Persist(string what)
    {
        if (_loading)
        {
            return;
        }
        AppPrefs.Save();
        SavedLabel.Text = $"已保存 · {what} · {DateTime.Now:HH:mm:ss}";
    }

    // ── 外观 ─────────────────────────────────────────────────────

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string theme)
        {
            return;
        }
        ThemeService.Apply(theme);
        AppPrefs.Current.Theme = theme;
        ApplyThemeVisual(theme);
        Persist("主题");
    }

    private void StartPage_Changed(object sender, SelectionChangedEventArgs e)
    {
        AppPrefs.Current.StartPage = SelectedValue(StartPageCombo, "home");
        Persist("启动默认页");
    }

    private void StartupCheck_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.CheckSourceOnStartup = StartupCheckToggle.IsOn;
        Persist("启动检查片源");
    }

    // ── 播放 ─────────────────────────────────────────────────────

    private void Decoder_Changed(object sender, SelectionChangedEventArgs e)
    {
        AppPrefs.Current.DecoderMode = SelectedValue(DecoderCombo, "auto-safe");
        Persist("解码方式");
    }

    private void Speed_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (double.TryParse(SelectedValue(SpeedCombo, "1"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var speed))
        {
            AppPrefs.Current.DefaultSpeed = speed;
            Persist("默认倍速");
        }
    }

    private void Aspect_Changed(object sender, SelectionChangedEventArgs e)
    {
        AppPrefs.Current.VideoAspect = SelectedValue(AspectCombo, "fit");
        Persist("默认画面比例");
    }

    private void AutoNext_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.AutoNext = AutoNextToggle.IsOn;
        Persist("自动连播");
    }

    private void AutoSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.AutoSwitchLine = AutoSwitchToggle.IsOn;
        Persist("自动换线");
    }

    private void Resume_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.ResumePlayback = ResumeToggle.IsOn;
        Persist("记忆播放位置");
    }

    private void AutoCross_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.AutoCrossSourceRecover = AutoCrossToggle.IsOn;
        Persist("失效自动跨源找回");
    }

    private void SubtitleSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (int.TryParse(SelectedValue(SubtitleSizeCombo, "44"), out var size))
        {
            AppPrefs.Current.SubtitleFontSize = size;
            Persist("字幕字号");
        }
    }

    private void SubtitleScale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (double.TryParse(SelectedValue(SubtitleScaleCombo, "1"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var scale))
        {
            AppPrefs.Current.SubtitleScale = scale;
            Persist("字幕缩放");
        }
    }

    // ── 弹幕 ─────────────────────────────────────────────────────

    private void Danmaku_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.DanmakuEnabled = DanmakuToggle.IsOn;
        Persist("弹幕开关");
    }

    private void DanmakuApi_LostFocus(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.DanmakuApi = DanmakuApiBox.Text.Trim();
        Persist("弹幕接口");
    }

    private void DanmakuBlock_LostFocus(object sender, RoutedEventArgs e)
    {
        var text = DanmakuBlockBox.Text.Replace("\r\n", "\n").Trim();
        if (AppPrefs.Current.DanmakuBlockWords == text)
        {
            return;
        }
        AppPrefs.Current.DanmakuBlockWords = text;
        Persist("弹幕屏蔽词");
    }

    private void DanmakuSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (int.TryParse(SelectedValue(DanmakuSizeCombo, "42"), out var size))
        {
            AppPrefs.Current.DanmakuFontSize = size;
            Persist("弹幕字号");
        }
    }

    private void DanmakuOpacity_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        AppPrefs.Current.DanmakuOpacity = Math.Clamp(e.NewValue, 0.2, 1);
        AppPrefs.Save();
        SavedLabel.Text = $"已保存 · 弹幕透明度 {e.NewValue:0.00}";
    }

    private void DanmakuSeconds_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (double.TryParse(SelectedValue(DanmakuSecondsCombo, "10"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            AppPrefs.Current.DanmakuSeconds = seconds;
            Persist("弹幕滚动时长");
        }
    }

    // ── 搜索 / 片库 ──────────────────────────────────────────────

    private void SearchAll_Toggled(object sender, RoutedEventArgs e)
    {
        AppPrefs.Current.SearchAllByDefault = SearchAllToggle.IsOn;
        Persist("回车全站搜索");
    }

    private void SearchSites_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (int.TryParse(SelectedValue(SearchSitesCombo, "12"), out var sites))
        {
            AppPrefs.Current.SearchMaxSites = sites;
            Persist("聚合搜索站点数");
        }
    }

    private void SearchColumns_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (int.TryParse(SelectedValue(SearchColumnsCombo, "4"), out var columns))
        {
            AppPrefs.Current.SearchColumns = columns;
            Persist("搜索网格列数");
        }
    }

    private void HistoryLimit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (int.TryParse(SelectedValue(HistoryLimitCombo, "100"), out var limit))
        {
            AppPrefs.Current.HistoryLimit = limit;
            Persist("历史保留条数");
        }
    }

    // ── 直播 / 存储 ──────────────────────────────────────────────

    private void OpenLive_Click(object sender, RoutedEventArgs e)
        => App.MainWindow?.NavigateRoot("live");

    private void RefreshLiveText()
    {
        var prefs = AppPrefs.Current;
        LiveSourceText.Text = string.IsNullOrWhiteSpace(prefs.LiveApiUrl)
            ? "未配置（直播页会自动读订阅的 lives 段）"
            : prefs.LiveApiUrl;
        LiveEpgText.Text = string.IsNullOrWhiteSpace(prefs.LiveEpgUrl) ? "未配置" : prefs.LiveEpgUrl;
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SavedLabel.Text = "打不开目录：" + ex.Message;
        }
    }

    private void OpenPrefsFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(AppPrefs.FilePath))
            {
                AppPrefs.Save();
            }
            Process.Start(new ProcessStartInfo { FileName = AppPrefs.FilePath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SavedLabel.Text = "打不开配置：" + ex.Message;
        }
    }

    private void RefreshCacheSize()
    {
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            long total = 0;
            foreach (var dir in new[] { "posters", "danmaku", "subtitles", "sources" })
            {
                var path = Path.Combine(root, dir);
                if (!Directory.Exists(path))
                {
                    continue;
                }
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        total += new FileInfo(file).Length;
                    }
                    catch
                    {
                    }
                }
            }
            CacheSizeText.Text = total >= 1024 * 1024
                ? $"{total / 1024.0 / 1024:0.0} MB"
                : $"{Math.Max(1, total / 1024)} KB";
        }
        catch
        {
            CacheSizeText.Text = "—";
        }
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "清理缓存？",
            Content = "会删掉海报、弹幕、字幕与订阅快照缓存；订阅列表与播放历史保留。",
            PrimaryButtonText = "清理",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            foreach (var dir in new[] { "posters", "danmaku", "subtitles" })
            {
                var path = Path.Combine(root, dir);
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            RefreshCacheSize();
            SavedLabel.Text = "缓存已清理";
        }
        catch (Exception ex)
        {
            SavedLabel.Text = "清理失败：" + ex.Message;
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "恢复默认设置？",
            Content = "偏好会回到出厂值（运行方案回到轻量方案，已下载的运行时保留）；订阅、历史与收藏不受影响。",
            PrimaryButtonText = "恢复",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        var wasVirtualMachine = SpiderRuntimeMode.UsesVirtualMachine;
        AppPrefs.Replace(new PrefsData { SpiderRuntime = SpiderRuntimeMode.Lite });
        if (wasVirtualMachine)
        {
            try
            {
                await TvBoxRuntime.Instance.ApplyRuntimeModeAsync();
            }
            catch
            {
            }
        }
        ThemeService.Apply(AppPrefs.Current.Theme);
        _loading = true;
        LoadValues();
        _loading = false;
        RefreshLiveText();
        RefreshSourceText();
        RefreshRuntimeUi();
        SavedLabel.Text = "已恢复默认设置 · " + DateTime.Now.ToString("HH:mm:ss");
    }

    private async Task RefreshEnvironmentAsync()
    {
        VersionTitle.Text = $"猫爪影视 {AboutUpdateService.CurrentVersion}";
        try
        {
            var info = await AppServices.Core.CallAsync("app.info");
            var version = info.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var mpv = info.TryGetProperty("mpv", out var m) &&
                      m.ValueKind == System.Text.Json.JsonValueKind.True;
            CoreStateText.Text = string.IsNullOrWhiteSpace(version) ? "Rust · 已加载" : $"Rust · {version}";
            CoreStateText.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OkBrush"];
            MpvStateText.Text = mpv ? "libmpv · 已就绪" : "libmpv · 缺失";
            MpvStateText.Foreground = mpv
                ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["OkBrush"]
                : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BadBrush"];
        }
        catch (Exception ex)
        {
            CoreStateText.Text = "Rust · 不可用";
            CoreStateText.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BadBrush"];
            MpvStateText.Text = "libmpv · 未知";
            SavedLabel.Text = "核心不可用：" + ex.Message;
        }
    }

    // ── 运行方案（轻量 JVM / Android 虚拟机）─────────────────────

    private static Microsoft.UI.Xaml.Media.Brush ResourceBrush(string key)
        => (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[key];

    private void OnRuntimeChanged()
    {
        try
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (XamlRoot is not null)
                {
                    RefreshRuntimeUi();
                }
            });
        }
        catch
        {
        }
    }

    private async void RuntimeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string mode)
        {
            return;
        }
        if (mode != SpiderRuntimeMode.VirtualMachine)
        {
            mode = SpiderRuntimeMode.Lite;
        }
        var previous = SpiderRuntimeMode.Current;
        SpiderRuntimeMode.Set(mode);
        if (previous != mode)
        {
            try
            {
                await TvBoxRuntime.Instance.ApplyRuntimeModeAsync();
            }
            catch (Exception ex)
            {
                SavedLabel.Text = "切换运行方案失败：" + ex.Message;
                return;
            }
        }
        RefreshRuntimeUi();
        var suffix = mode == SpiderRuntimeMode.VirtualMachine && !QemuRuntimeService.IsInstalled
            ? "（运行时未下载）"
            : "";
        Persist("运行方案：" + SpiderRuntimeMode.DisplayName(mode) + suffix);
    }

    private void RefreshRuntimeUi()
    {
        var current = SpiderRuntimeMode.Current;
        var isVm = current == SpiderRuntimeMode.VirtualMachine;
        var paper = ResourceBrush("PaperBrush");
        var muted = ResourceBrush("MutedBrush");
        var ok = ResourceBrush("OkBrush");
        var bad = ResourceBrush("BadBrush");

        RuntimeLiteText.Foreground = isVm ? muted : paper;
        RuntimeVmText.Foreground = isVm ? paper : muted;

        RuntimeModeSummaryText.Text = isVm
            ? "虚拟机方案 · 推荐 · Android 13 ART 虚拟机，兼容加固源"
            : "轻量方案 · 桌面 JVM 直接解析，安装即用（兼容性有限）";
        RuntimeModeDetailText.Text = isVm
            ? "推荐理由：兼容性最好，能解析 ftyguard 加固源。\n代价：要额外下载约 350 MB 运行时；首次解析要等虚拟机启动（约 10~40 秒）；占用较多内存。"
            : "仅建议在明确不需要加固源时使用。\n优点：不占额外空间、启动快、占内存少。\n缺点：无法解析 ftyguard 加固源（真实代码在加密包 + ARM64 原生库中）。";

        var whpx = ArtAcceleratorProbe.IsWhpxAvailable();
        RuntimeWhpxHint.Visibility = isVm && !whpx ? Visibility.Visible : Visibility.Collapsed;
        if (RuntimeWhpxHint.Visibility == Visibility.Visible)
        {
            RuntimeWhpxHint.Text = "未检测到 Windows 虚拟机平台（WHPX）：虚拟机模式会改用 TCG 软件模拟，启动和解析明显更慢。";
        }

        var status = QemuRuntimeService.Status;
        var busy = status.IsBusy;
        var installedDir = QemuRuntimeService.ResolveRuntimeDir();
        var installed = installedDir is not null;

        VmProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            VmDownloadBar.IsIndeterminate = status.Stage == "downloading" && status.TotalBytes <= 0;
            if (!VmDownloadBar.IsIndeterminate)
            {
                VmDownloadBar.Value = status.Percent;
            }
            var source = string.IsNullOrWhiteSpace(status.Source) ? "" : " · " + status.Source;
            VmDownloadText.Text = status.Stage == "downloading"
                ? (status.TotalBytes > 0
                    ? $"{QemuRuntimeService.FormatBytes(status.BytesReceived)} / {QemuRuntimeService.FormatBytes(status.TotalBytes)} · {status.Percent:0}%{source}"
                    : (status.BytesReceived <= 0
                        ? (string.IsNullOrWhiteSpace(status.Message) ? "正在连接下载服务器…" : status.Message) + source
                        : $"已下载 {QemuRuntimeService.FormatBytes(status.BytesReceived)}…{source}"))
                : (status.TotalBytes > 0 ? $"正在解压… {status.Percent:0}%" : "正在解压…");
        }

        VmDownloadButton.Visibility = busy || installed ? Visibility.Collapsed : Visibility.Visible;
        VmCancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        VmLocalButton.Visibility = busy || installed ? Visibility.Collapsed : Visibility.Visible;
        VmRemoveButton.Visibility = !busy && QemuRuntimeService.IsInstalledInAppData
            ? Visibility.Visible
            : Visibility.Collapsed;
        VmDownloadButton.Content = status.Stage == "failed" ? "重试下载" : "下载运行时";

        if (busy)
        {
            VmRuntimeStateText.Text = status.Stage == "downloading" ? "下载中…" : "正在解压…";
            VmRuntimeStateText.Foreground = muted;
            return;
        }
        if (installed)
        {
            var where = string.Equals(installedDir, QemuRuntimeService.InstallDir, StringComparison.OrdinalIgnoreCase)
                ? "用户数据目录"
                : "程序安装目录";
            VmRuntimeStateText.Text =
                $"已就绪 · 占用 {QemuRuntimeService.FormatBytes(QemuRuntimeService.InstalledSizeBytes)} · {where}";
            VmRuntimeStateText.Foreground = ok;
            return;
        }
        if (status.Stage == "failed")
        {
            VmRuntimeStateText.Text = "下载失败：" + status.Message;
            VmRuntimeStateText.Foreground = bad;
            return;
        }
        VmRuntimeStateText.Text = "未下载 · 解压后约 350 MB";
        VmRuntimeStateText.Foreground = muted;
    }

    private void VmDownload_Click(object sender, RoutedEventArgs e)
    {
        _ = QemuRuntimeService.StartDownloadAsync();
        RefreshRuntimeUi();
    }

    private void VmCancel_Click(object sender, RoutedEventArgs e)
    {
        QemuRuntimeService.CancelDownload();
        RefreshRuntimeUi();
    }

    private async void VmLocalInstall_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
            };
            picker.FileTypeFilter.Add(".zip");
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!));
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }
            await QemuRuntimeService.InstallFromZipAsync(file.Path);
        }
        catch
        {
            // 失败原因已经写进 QemuRuntimeService.Status，由 RefreshRuntimeUi 展示
        }
        RefreshRuntimeUi();
    }

    private async void VmRemove_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "删除虚拟机运行时？",
            Content = "会删除已下载的 QEMU / Android 虚拟机运行时；之后加固源需要在「运行方案」里重新下载约 350 MB。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        try
        {
            if (SpiderRuntimeMode.UsesVirtualMachine)
            {
                SpiderRuntimeMode.Set(SpiderRuntimeMode.Lite);
                await TvBoxRuntime.Instance.ApplyRuntimeModeAsync();
            }
            QemuRuntimeService.RemoveInstalled();
            RefreshRuntimeUi();
            SavedLabel.Text = "已删除虚拟机运行时 · " + DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception ex)
        {
            RefreshRuntimeUi();
            SavedLabel.Text = "删除失败：" + ex.Message;
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(AboutPage));
    }

    private void OpenSources_Click(object sender, RoutedEventArgs e)
    {
        Frame.Navigate(typeof(SourceConfigPage));
    }
}
