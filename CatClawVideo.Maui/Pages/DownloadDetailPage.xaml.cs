using CatClawVideo.Core.Services;
using CatClawVideo.Maui.Services;

namespace CatClawVideo.Maui.Pages;

/// <summary>
/// 任务详情页（照搬 Motrix 任务详情）：基本信息 / 进度 / Tracker / 文件。
/// <para>内置 BT 引擎已移除（2026-09-16）：磁力任务改由迅雷引擎承载，
/// 宿主拿不到分片地图与逐条 peer 明细，故这些区块展示任务级进度并说明原因。</para>
/// </summary>
[QueryProperty(nameof(TaskId), "id")]
public partial class DownloadDetailPage : ContentPage
{
    private readonly DownloadManager _manager;
    private IDispatcherTimer? _timer;

    /// <summary>任务 ID（Shell 路由参数）</summary>
    public string? TaskId { get; set; }

    public DownloadDetailPage(DownloadManager manager)
    {
        InitializeComponent();
#if ANDROID
        // Edge-to-Edge：推入式页面必须自己补顶部安全区，否则顶栏压状态栏（原因见 SafeAreaHelper.ApplyPageTopInset）
        SafeAreaHelper.ApplyPageTopInset(this);
#endif
        _manager = manager;
#if WINDOWS
        Padding = new Thickness(0, 48, 0, 0);
#else
        // 2026-10-03：Android 端迅雷是原生库（jniLibs/libxl_thunder_sdk.so），引擎与宿主同进程，
        // 不存在「QEMU 内的独立下载器」，文案按平台切换（Windows 侧保留原描述）。
        MagnetHintLabel.Text =
            "磁力任务由迅雷引擎解析与下载；HTTP 任务为直连下载。"
            + "逐条 peer 明细（地址/客户端/单连接速率）由引擎侧统计，此页展示任务级进度与速率。";
#endif
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _timer?.Stop();
        _timer = null;
    }

    private void OnBackTapped(object? sender, EventArgs e) => Shell.Current.GoToAsync("..");

    // ─────────── Tab 切换 ───────────
    private void OnTabTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not VerticalStackLayout tab) return;
        int index = tab == Tab0 ? 0 : tab == Tab1 ? 1 : tab == Tab2 ? 2 : tab == Tab3 ? 3 : 4;
        var panels = new[] { Panel0, Panel1, Panel2, Panel3, Panel4 };
        var labels = new[] { Tab0, Tab1, Tab2, Tab3, Tab4 }
            .Select(t => (Label)t.Children[0]).ToArray();
        var lines = new[] { TabLine0, TabLine1, TabLine2, TabLine3, TabLine4 };
        var primary = (Color)Application.Current!.Resources["PrimaryColor"];
        for (int i = 0; i < panels.Length; i++)
        {
            panels[i].IsVisible = i == index;
            labels[i].TextColor = i == index ? primary : (Color)Application.Current!.Resources["TextHintColor"];
            lines[i].Color = i == index ? primary : Colors.Transparent;
        }
    }

    // ─────────── 数据刷新 ───────────
    private void Refresh()
    {
        try
        {
            var task = _manager.Tasks.FirstOrDefault(t => t.Id == TaskId);
            if (task == null)
            {
                HintLabel.Text = "任务不存在或已被删除";
                _timer?.Stop();
                return;
            }

            InfoName.Text = task.DisplayName;
            InfoPath.Text = task.LocalPath;
            InfoState.Text = task.Status switch
            {
                DownloadStatus.Downloading => "ACTIVE",
                DownloadStatus.Queued => "QUEUED",
                DownloadStatus.Paused => "PAUSED",
                DownloadStatus.Completed => "COMPLETE",
                DownloadStatus.Failed => "ERROR",
                _ => "STOPPED",
            };

            // 所有任务（HTTP 直链 / 磁力）都走这条基础展示路径。
            // 磁力现在由迅雷引擎（QEMU 内的独立下载器）承载，宿主拿不到分片图与 peer 明细，
            // 因此这里展示任务级进度/速度；引擎侧的下载与导出进度由任务卡片自身上报。
            InfoHash.Text = task.IsMagnet ? "（磁力任务：迅雷引擎）" : "（HTTP 直链任务）";
            InfoPieceSize.Text = InfoPieceCount.Text = "-";
            InfoTotal.Text = DownloadTaskItem.FormatBytes(task.TotalBytes);
            PieceMap.Pieces = null;
            ProgressBarView.Progress = task.Progress;
            ProgressText.Text = $"{task.Progress * 100:F2}%";
            ProgressBytes.Text = $"{DownloadTaskItem.FormatBytes(task.DownloadedBytes)} / {DownloadTaskItem.FormatBytes(task.TotalBytes)}";
            StatSeeds.Text = StatConnections.Text = StatUploaded.Text = StatRatio.Text = "-";
            StatDown.Text = string.IsNullOrWhiteSpace(task.SpeedText) ? "-" : task.SpeedText;
            StatUp.Text = "-";
            TrackerHeader.Text = task.IsMagnet
                ? "磁力任务由迅雷引擎解析与下载，宿主不持有 tracker 列表"
                : "HTTP 直链任务无 tracker";
            ConnSummary.Text = task.IsMagnet
#if ANDROID
                // Android 端迅雷是原生库（jniLibs/libxl_thunder_sdk.so），引擎与宿主同进程，
                // 不存在 QEMU 内嵌引擎那套「明细在引擎侧」的割裂。
                ? "磁力下载由迅雷引擎承载：连接/种子明细由引擎侧统计，此处仅展示任务级进度"
#else
                ? "磁力下载由迅雷引擎（QEMU 内）承载：连接/种子明细在引擎侧，宿主仅上报任务级进度"
#endif
                : "HTTP 直链任务无连接明细";
            TrackerListHost.Children.Clear();
        }
        catch { }
    }


}
