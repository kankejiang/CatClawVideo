using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 首次启动向导：欢迎 → 选择运行方案 → 填订阅地址 → 完成。
/// <para>运行方案（轻量 JVM / Android 虚拟机）在这里让用户自己选，并说明优缺点；
/// 虚拟机运行时（约 350 MB）可选下载，不下载也能继续（之后在设置里下载）。</para>
/// <para>触发条件见 <see cref="MainWindow"/> 启动逻辑：<c>!FirstRunDone</c> 且一条导入订阅都没有。
/// 目的是把「下载完不知道下一步干什么」变成几步点完就能看片。</para>
/// </summary>
public sealed partial class OnboardingPage : Page
{
    private int _step = 1;
    private int _importedSites;
    private string _importedName = "";
    private bool _active;

    public OnboardingPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _active = true;
        TinydroidRuntimeService.Changed -= OnRuntimeChanged;
        TinydroidRuntimeService.Changed += OnRuntimeChanged;
        RefreshRuntimeUi();
        // 运行时若已就绪（中途关闭过向导 / 之前下载过）：进来就预热。
        _ = TvBoxRuntime.Instance.PrewarmArtAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _active = false;
        TinydroidRuntimeService.Changed -= OnRuntimeChanged;
    }

    private void OnRuntimeChanged()
    {
        try
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_active)
                {
                    RefreshRuntimeUi();
                }
            });
        }
        catch
        {
        }
    }

    private void SetStep(int step)
    {
        _step = step;
        StepWelcome.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        StepRuntime.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        StepUrl.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        StepDone.Visibility = step == 4 ? Visibility.Visible : Visibility.Collapsed;
        StepNumber.Text = step switch
        {
            1 => "01",
            2 => "02",
            3 => "03",
            _ => "04",
        };
        if (step == 2)
        {
            RefreshRuntimeUi();
        }
        if (step == 3)
        {
            UrlBox.Focus(FocusState.Programmatic);
        }
    }

    private void Start_Click(object sender, RoutedEventArgs e) => SetStep(2);

    private void RuntimeNext_Click(object sender, RoutedEventArgs e)
    {
        SpiderRuntimeMode.Set(SpiderRuntimeMode.Tinydroid);
        // 运行时已就绪的话现在开始预热：下一步填完订阅/导入时运行时已经起来。
        _ = TvBoxRuntime.Instance.PrewarmArtAsync();
        SetStep(3);
    }

    private void RuntimeBack_Click(object sender, RoutedEventArgs e) => SetStep(1);

    private void Back_Click(object sender, RoutedEventArgs e) => SetStep(2);

    private void Again_Click(object sender, RoutedEventArgs e)
    {
        UrlBox.Text = "";
        NameBox.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
        ImportStatus.Text = "";
        SetStep(3);
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => App.MainWindow?.FinishOnboarding();

    private void Finish_Click(object sender, RoutedEventArgs e) => App.MainWindow?.FinishOnboarding();

    // ── 运行方案（Tinydroid）──────────────────────────────────────

    private static Brush ResourceBrush(string key)
        => (Brush)Application.Current.Resources[key];

    private void RefreshRuntimeUi()
    {
        var muted = ResourceBrush("MutedBrush");
        var ok = ResourceBrush("OkBrush");
        var bad = ResourceBrush("BadBrush");
        RefreshTinyRuntimeUi(muted, ok, bad);
    }

    private void RefreshTinyRuntimeUi(Brush muted, Brush ok, Brush bad)
    {
        var status = TinydroidRuntimeService.Status;
        var busy = status.IsBusy;
        var installed = TinydroidRuntimeService.ResolveRuntimeDir() is not null;
        var bundled = TinydroidRuntimeService.HasBundledZip;

        TinyDownloadBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            TinyDownloadBar.IsIndeterminate = status.Stage == "downloading" && status.TotalBytes <= 0;
            if (!TinyDownloadBar.IsIndeterminate)
            {
                TinyDownloadBar.Value = status.Percent;
            }
        }

        TinyDownloadButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        TinyCancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TinyLocalButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        TinyDownloadButton.Content = status.Stage == "failed"
            ? (bundled ? "重试解压" : "重试下载")
            : (bundled ? "解压内置运行时" : "下载运行时");

        TinyDownloadText.Foreground = muted;
        if (busy)
        {
            TinyRuntimeStateText.Foreground = muted;
            TinyRuntimeStateText.Text = status.Stage == "downloading" ? "下载中…" : "正在解压…";
            if (status.Stage == "downloading")
            {
                var source = string.IsNullOrWhiteSpace(status.Source) ? "" : " · " + status.Source;
                if (status.TotalBytes > 0)
                {
                    TinyDownloadText.Text =
                        $"{TinydroidRuntimeService.FormatBytes(status.BytesReceived)} / {TinydroidRuntimeService.FormatBytes(status.TotalBytes)} · {status.Percent:0}%{source}";
                }
                else if (status.BytesReceived <= 0)
                {
                    TinyDownloadText.Text = (string.IsNullOrWhiteSpace(status.Message) ? "正在连接下载服务器…" : status.Message) + source;
                }
                else
                {
                    TinyDownloadText.Text = $"已下载 {TinydroidRuntimeService.FormatBytes(status.BytesReceived)}…{source}";
                }
            }
            else
            {
                TinyDownloadText.Text = status.TotalBytes > 0
                    ? $"正在解压… {status.Percent:0}%"
                    : (string.IsNullOrWhiteSpace(status.Message) ? "正在解压…" : status.Message);
            }
            return;
        }

        if (installed)
        {
            TinyRuntimeStateText.Text =
                $"已就绪 · 占用 {TinydroidRuntimeService.FormatBytes(TinydroidRuntimeService.InstalledSizeBytes)}";
            TinyRuntimeStateText.Foreground = ok;
            TinyDownloadText.Text = "运行时已就绪。遇到加固源时会自动启动它。";
            TinyDownloadButton.Visibility = Visibility.Collapsed;
            TinyLocalButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (status.Stage == "failed")
        {
            TinyRuntimeStateText.Text = (bundled ? "解压失败：" : "下载失败：") + status.Message;
            TinyRuntimeStateText.Foreground = bad;
            TinyDownloadText.Text = bundled
                ? "可以点「重试解压」，或从本地压缩包安装；也可以先点「下一步」跳过。"
                : "可以重试下载，或从本地压缩包安装；也可以先点「下一步」跳过。";
            return;
        }

        TinyRuntimeStateText.Text = bundled ? "内置运行时待解压" : "未下载 · 约 50 MB";
        TinyRuntimeStateText.Foreground = muted;
        TinyDownloadText.Text = bundled
            ? "安装包已内置运行时，稍等片刻会自动解压完成；也可以先点「下一步」跳过。"
            : "可以现在下载，也可以先点「下一步」跳过——之后在「设置 → 运行方案」里还能下载。";
    }

    private void TinyDownload_Click(object sender, RoutedEventArgs e)
    {
        _ = TinydroidRuntimeService.StartDownloadAsync();
        RefreshRuntimeUi();
    }

    private void TinyCancel_Click(object sender, RoutedEventArgs e)
    {
        TinydroidRuntimeService.CancelDownload();
        RefreshRuntimeUi();
    }

    private async void TinyLocal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
            };
            picker.FileTypeFilter.Add(".zip");
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!));
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }
            await TinydroidRuntimeService.InstallFromZipAsync(file.Path);
        }
        catch
        {
            // 失败原因已经写进 TinydroidRuntimeService.Status，由 RefreshRuntimeUi 展示
        }
        RefreshRuntimeUi();
    }

    // ── 订阅导入 ─────────────────────────────────────────────────

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var address = UrlBox.Text.Trim();
        ErrorText.Visibility = Visibility.Collapsed;
        if (address.Length == 0)
        {
            ShowError("先粘一个订阅地址进来。");
            return;
        }
        if (!address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            ShowError("地址要以 http:// 或 https:// 开头。");
            return;
        }

        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            name = TvBoxConfigService.SuggestName(address);
        }

        ImportButton.IsEnabled = false;
        ImportRing.IsActive = true;
        ImportRing.Visibility = Visibility.Visible;
        ImportStatus.Text = "正在下载并解析…";
        try
        {
            var config = await TvBoxConfigService.LoadFromUrlAsync(address, name);
            _importedSites = config.Sites.Count;
            _importedName = name;
            if (_importedSites == 0)
            {
                ShowError("地址能打开，但里面没有识别到任何站点。确认这是订阅地址而不是普通网页。");
                return;
            }
            StatSites.Text = _importedSites.ToString();
            StatSource.Text = name;
            var guarded = TvBoxConfigService.GuardBlockedReason(config);
            DoneHint.Text = guarded is null
                ? "已经写入本机快照。进入首页就能看到这个源的内容；想换源随时去「设置 → 片源管理」。"
                : $"已导入，其中部分站点是加固包：{guarded}";
            RefreshRuntimeNotice();
            SetStep(4);
        }
        catch (Exception ex)
        {
            TvBoxConfigService.LogImportFailure(address, ex);
            ShowError("导入失败：" + ex.Message);
        }
        finally
        {
            ImportButton.IsEnabled = true;
            ImportRing.IsActive = false;
            ImportRing.Visibility = Visibility.Collapsed;
            ImportStatus.Text = "";
        }
    }

    /// <summary>完成页提示：Tinydroid 运行时还没下载时，提醒之后去哪里补下载。</summary>
    private void RefreshRuntimeNotice()
    {
        if (!TinydroidRuntimeService.IsInstalled)
        {
            RuntimeNotice.Text = TinydroidRuntimeService.HasBundledZip
                ? "Tinydroid 内置运行时正在解压，稍等片刻后加固源即可解析。"
                : "Tinydroid 运行时还没下载：之后在「设置 → 运行方案」里下载约 50 MB 的运行时，加固源才能解析。";
            RuntimeNotice.Visibility = Visibility.Visible;
        }
        else
        {
            RuntimeNotice.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
