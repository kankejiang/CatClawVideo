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
        QemuRuntimeService.Changed -= OnRuntimeChanged;
        QemuRuntimeService.Changed += OnRuntimeChanged;

        // 默认推荐虚拟机方案；用户明确保存过轻量方案才恢复轻量。
        // （轻量方案仍可用，但不再作为推荐项自动选中。）
        var saved = AppPrefs.Current.SpiderRuntime;
        SetRuntimeChoice(saved == SpiderRuntimeMode.Lite
            ? SpiderRuntimeMode.Lite
            : SpiderRuntimeMode.VirtualMachine);
        RefreshRuntimeUi();
        if (saved == SpiderRuntimeMode.VirtualMachine)
        {
            // 之前选过虚拟机方案且运行时已就绪（中途关闭过向导）：进来就预热。
            _ = TvBoxRuntime.Instance.PrewarmArtAsync();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _active = false;
        QemuRuntimeService.Changed -= OnRuntimeChanged;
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
        SpiderRuntimeMode.Set(SelectedRuntimeMode());
        if (SelectedRuntimeMode() == SpiderRuntimeMode.VirtualMachine)
        {
            // 运行时已就绪的话现在开始预热：下一步填完订阅/导入时虚拟机已经起来。
            _ = TvBoxRuntime.Instance.PrewarmArtAsync();
        }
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

    // ── 运行方案 ─────────────────────────────────────────────────

    private void RuntimeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null)
        {
            return;
        }
        // 选择即落盘：这样下载完成/关闭重开/后台预热都能马上按用户选的方案走。
        var mode = SelectedRuntimeMode();
        SpiderRuntimeMode.Set(mode);
        RefreshRuntimeUi();
        if (mode == SpiderRuntimeMode.VirtualMachine)
        {
            // 运行时若已经装好（之前下过），选虚拟机方案立刻后台预热，不等点下一步。
            _ = TvBoxRuntime.Instance.PrewarmArtAsync();
        }
    }

    private void SetRuntimeChoice(string mode)
    {
        if (mode == SpiderRuntimeMode.VirtualMachine)
        {
            VmRadio.IsChecked = true;
        }
        else
        {
            LiteRadio.IsChecked = true;
        }
    }

    private string SelectedRuntimeMode()
        => VmRadio.IsChecked == true ? SpiderRuntimeMode.VirtualMachine : SpiderRuntimeMode.Lite;

    private static Brush ResourceBrush(string key)
        => (Brush)Application.Current.Resources[key];

    private void RefreshRuntimeUi()
    {
        var vmSelected = VmRadio.IsChecked == true;
        VmDownloadBox.Visibility = vmSelected ? Visibility.Visible : Visibility.Collapsed;

        var status = QemuRuntimeService.Status;
        var busy = status.IsBusy;
        var installed = QemuRuntimeService.ResolveRuntimeDir() is not null;
        var muted = ResourceBrush("MutedBrush");
        var ok = ResourceBrush("OkBrush");
        var bad = ResourceBrush("BadBrush");

        VmDownloadBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            VmDownloadBar.IsIndeterminate = status.Stage == "downloading" && status.TotalBytes <= 0;
            if (!VmDownloadBar.IsIndeterminate)
            {
                VmDownloadBar.Value = status.Percent;
            }
        }

        VmDownloadButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        VmCancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        VmLocalButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        VmDownloadButton.Content = status.Stage == "failed" ? "重试下载" : "下载运行时";

        VmWhpxHint.Visibility = !installed && !ArtAcceleratorProbe.IsWhpxAvailable()
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (VmWhpxHint.Visibility == Visibility.Visible)
        {
            VmWhpxHint.Text = "未检测到 Windows 虚拟机平台（WHPX）：虚拟机方案会改用 TCG 软件模拟，首次启动可能要几十秒。";
        }

        VmDownloadText.Foreground = muted;
        if (busy)
        {
            VmRuntimeStateText.Foreground = muted;
            VmRuntimeStateText.Text = status.Stage == "downloading" ? "下载中…" : "正在解压…";
            if (status.Stage == "downloading")
            {
                var source = string.IsNullOrWhiteSpace(status.Source) ? "" : " · " + status.Source;
                if (status.TotalBytes > 0)
                {
                    VmDownloadText.Text =
                        $"{QemuRuntimeService.FormatBytes(status.BytesReceived)} / {QemuRuntimeService.FormatBytes(status.TotalBytes)} · {status.Percent:0}%{source}";
                }
                else if (status.BytesReceived <= 0)
                {
                    VmDownloadText.Text = (string.IsNullOrWhiteSpace(status.Message) ? "正在连接下载服务器…" : status.Message) + source;
                }
                else
                {
                    VmDownloadText.Text = $"已下载 {QemuRuntimeService.FormatBytes(status.BytesReceived)}…{source}";
                }
            }
            else
            {
                VmDownloadText.Text = status.TotalBytes > 0
                    ? $"正在解压… {status.Percent:0}%"
                    : "正在解压…";
            }
            return;
        }

        if (installed)
        {
            VmRuntimeStateText.Text =
                $"已就绪 · 占用 {QemuRuntimeService.FormatBytes(QemuRuntimeService.InstalledSizeBytes)}";
            VmRuntimeStateText.Foreground = ok;
            VmDownloadText.Text = "运行时已下载。选虚拟机方案后，遇到加固源时会自动启动它。";
            VmDownloadButton.Visibility = Visibility.Collapsed;
            VmLocalButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (status.Stage == "failed")
        {
            VmRuntimeStateText.Text = "下载失败：" + status.Message;
            VmRuntimeStateText.Foreground = bad;
            VmDownloadText.Text = "可以重试下载，或从本地压缩包安装；也可以先返回选轻量方案跳过。";
            return;
        }

        VmRuntimeStateText.Text = "未下载 · 解压后约 350 MB";
        VmRuntimeStateText.Foreground = muted;
        VmDownloadText.Text = "可以现在下载，也可以先点「下一步」跳过——之后在「设置 → 运行方案」里还能下载。下载会同时连接多个 GitHub 镜像，慢源自动断开，最快完成的镜像会被采用。";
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

    private async void VmLocal_Click(object sender, RoutedEventArgs e)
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
            await QemuRuntimeService.InstallFromZipAsync(file.Path);
        }
        catch
        {
            // 失败原因已经写进 QemuRuntimeService.Status，由 RefreshRuntimeUi 展示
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

    /// <summary>完成页提示：选了虚拟机方案但还没下载运行时，提醒之后去哪里补下载。</summary>
    private void RefreshRuntimeNotice()
    {
        if (SpiderRuntimeMode.Current == SpiderRuntimeMode.VirtualMachine && !QemuRuntimeService.IsInstalled)
        {
            RuntimeNotice.Text = "你选择了虚拟机方案，但虚拟机运行时还没下载：之后在「设置 → 运行方案」里下载约 350 MB 的运行时，加固源才能解析。";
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
