using CatClawVideo.Core.Interfaces;
using CatClawVideo.Maui.Services;
using CatClawVideo.Maui.ViewModels;
using Microsoft.Maui.Controls.Shapes;

namespace CatClawVideo.Maui.Pages;

/// <summary>
/// 设置页：左导航 + 内容区（横屏通用，遥控器优先）。
///
/// <para>布局与焦点导航均在代码后置构建，原因见 <see cref="FocusableRow"/>：
/// 需要统一的显式焦点态与键盘/遥控路由，用 XAML 表达反而更绕。</para>
///
/// <para>按键语义（<see cref="RemoteKey"/>）：↑↓ 栏内移动；←→ 调值或切换栏；
/// OK 激活；Back 由内容区 → 左导航 → 交还主壳层（退出设置）。</para>
/// </summary>
public partial class SettingsPage : ContentView, ITabView, IRemoteKeyHandler
{
    private readonly SettingsViewModel _vm;
    private readonly IThemeService _theme;
    private readonly CatClawVideo.Data.VideoDatabase _db;

    // ─────────── 焦点分层 ───────────
    private const int LayerTopNav = 0;
    private const int LayerRail = 1;
    private const int LayerContent = 2;
    private int _layer = LayerRail;

    /// <summary>当前选中的分类索引（与侧栏高亮一致）。</summary>
    private int _sectionIndex = -1;

    /// <summary>左导航项（与 <see cref="Sections"/> 一一对应）。</summary>
    private readonly List<FocusableRow> _nav = new();

    /// <summary>当前分类下的可聚焦内容行。</summary>
    private List<FocusableRow> _content = new();

    private static readonly (string Key, string Title, string Glyph)[] AllSections =
    [
        ("source", "内容源", "🧩"),
        ("play",   "播放",   "▶"),
        ("diag",   "诊断日志", "📄"),
        ("about",  "关于",   "ℹ"),
    ];

    /// <summary>当前露出的分区：未开开发者模式时藏掉「诊断日志」（对位 TVBox 连按 4 次 0 才显出调试开关）。</summary>
    private static (string Key, string Title, string Glyph)[] Sections = AllSections;

    private static bool DevMode
    {
        get { try { return Preferences.Default.Get("dev_mode", false); } catch { return false; } }
        set { try { Preferences.Default.Set("dev_mode", value); } catch { } }
    }

    private static void RefreshSections() =>
        Sections = DevMode ? AllSections : [.. AllSections.Where(x => x.Key != "diag")];

    // ─────────── 控件引用 ───────────
    private Border? _rail;
    private Grid? _main;
    private Label? _crumb;
    private Label? _pageTitle;
    private Border? _groupHost;
    private ScrollView? _contentScroll;
    private VerticalStackLayout? _contentStack;
    private StepControl? _cacheStep;
    private TogglePill? _swLog;
    private FocusableRow? _focused;
    private int _serverRowIndex = -1;

    public SettingsPage(SettingsViewModel vm, IThemeService theme, CatClawVideo.Data.VideoDatabase db)
    {
        InitializeComponent();          // 必须：创建 XAML 中的 Root 容器
        _vm = vm;
        _theme = theme;
        _db = db;
        BindingContext = _vm;

        BuildLayout();
        _theme.Applied += RefreshThemeColors;
    }

    // ═══════════════════════ 布局 ═══════════════════════

    private void BuildLayout()
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(216)),
                new ColumnDefinition(GridLength.Star),
            },
        };

        // ── 左导航 ──
        RefreshSections();
        var railStack = new VerticalStackLayout { Spacing = 4 };
        railStack.Add(new Label
        {
            Text = "设 置",
            FontSize = 12,
            FontFamily = "OpenSansSemibold",
            TextColor = ThemeColor("TextHintColor", Color.FromArgb("#868CAE")),
            Margin = new Thickness(12, 4, 12, 14),
        });
        for (int i = 0; i < Sections.Length; i++)
        {
            var s = Sections[i];
            // RailOnly：侧栏只用「图标 + 标题」，用完整 6 列会把标题宽度挤没（中文竖排）
            var row = new FocusableRow { Glyph = s.Glyph, Title = s.Title, RailOnly = true };
            int idx = i;
            row.Activated += (_, _) => { SelectSection(idx); FocusRows(); };
            _nav.Add(row);
            railStack.Add(row);
        }

        _rail = new Border
        {
            StrokeThickness = 0,
            Padding = new Thickness(12, 20, 12, 20),
            VerticalOptions = LayoutOptions.Fill,
            BackgroundColor = ThemeColor("TabBarBackgroundColor", Color.FromArgb("#CC1A1838")),
            Content = railStack,
        };
        grid.Add(_rail, 0, 0);

        // ── 内容区 ──
        _crumb = new Label
        {
            FontSize = 11.5,
            FontFamily = "OpenSansSemibold",
            TextColor = ThemeColor("TextHintColor", Color.FromArgb("#868CAE")),
        };
        _pageTitle = new Label
        {
            FontSize = 20,
            FontFamily = "OpenSansSemibold",
            Margin = new Thickness(0, 3, 0, 16),
            TextColor = ThemeColor("TextPrimaryColor", Colors.White),
        };

        _contentStack = new VerticalStackLayout { Spacing = 0 };
        _groupHost = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 14 },
            Stroke = ThemeBrush("DividerColor", Colors.Transparent),
            BackgroundColor = ThemeColor("CardBackgroundColor", Color.FromArgb("#332F5A")),
            Content = _contentStack,
        };

        // 内容区必须是 Auto,Auto,* 三行：中间那行放 ScrollView，只有 Grid 的 * 行
        // 才会把 ScrollView 约束到「剩余高度」—— 放进 VerticalStackLayout 的话，
        // 栈布局按无限高度测量子元素，ScrollView 会报告内容的完整高度、永远不滚动。
        _contentScroll = new ScrollView
        {
            Content = _groupHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
        };

        _main = new Grid
        {
            Padding = new Thickness(30, 22, 30, 22),
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),   // 面包屑
                new RowDefinition(GridLength.Auto),   // 页标题
                new RowDefinition(GridLength.Star),   // 设置行（可滚动）
            },
        };
        _main.Add(_crumb, 0, 0);
        _main.Add(_pageTitle, 0, 1);
        _main.Add(_contentScroll, 0, 2);

        grid.Add(_main, 1, 0);   // 第 1 列 = 内容区（第 0 列是左导航）

        Root.Add(grid);
    }

    /// <summary>
    /// 自适应：按**宽高两个维度**收紧（原先只看宽度，高度不足时底部设置行被切掉且无法滚动）。
    ///
    /// <para>手机横屏（1440×3200 @ 560dpi → 逻辑 914×411dp）就是典型：宽度 914dp 判为
    /// compact，但 411dp 的高度减去顶栏（约 56dp）与标题区后，只剩不到 300dp，
    /// 放不下「缓存 / 小窗 / 比例 / 倍速 / 焦点样式」五行 —— 之前没有滚动容器，
    /// 底部的行就直接被裁掉了（2026-09-19 用户反馈「没有自适应手机布局」）。</para>
    ///
    /// <para>竖屏手机（411×914dp）走同一套：宽度窄 → 侧栏收窄，高度够就不额外收紧。</para>
    /// </summary>
    private void UpdateResponsive()
    {
        try
        {
            var w = Width > 0 ? Width : (Window?.Width ?? 0);
            var h = Height > 0 ? Height : (Window?.Height ?? 0);

            bool narrow = w > 0 && w < 960;          // 横向空间紧张
            bool shortH = h > 0 && h < 560;          // 纵向空间紧张（手机横屏）

            if (_rail is not null) _rail.WidthRequest = narrow ? 158 : 216;

            if (_main is not null)
            {
                _main.Padding = narrow || shortH
                    ? new Thickness(16, 10, 16, 10)
                    : new Thickness(30, 22, 30, 22);
            }

            if (_pageTitle is not null)
            {
                _pageTitle.FontSize = shortH ? 15 : narrow ? 16 : 20;
                _pageTitle.Margin = shortH ? new Thickness(0, 2, 0, 8) : new Thickness(0, 3, 0, 16);
            }
            if (_crumb is not null)
            {
                _crumb.FontSize = narrow ? 10.5 : 11.5;
                // 矮屏（手机横屏）藏掉面包屑：侧栏已经高亮当前分类了，这里的分类名是冗余的，
                // 而它占掉的那一行高度在 411dp 屏上很宝贵（每行设置约 60dp）
                _crumb.IsVisible = !shortH;
            }

            double density = shortH ? 0.86 : narrow ? 0.92 : 1.0;

            foreach (var n in _nav) n.ApplyDensity(density);
            foreach (var r in _content) r.ApplyDensity(density);

            // 尺寸变了，焦点行可能已被挤出可视区：重新滚一次
            EnsureFocusVisible();
        }
        catch { }
    }

    /// <summary>
    /// 把当前焦点行滚进可视区（矮屏下焦点会走到屏幕外）。
    ///
    /// <para>必须**延后一帧**再滚：内容刚重建 / 尺寸刚变化时，焦点行的边界还没测量出来
    /// （宽高为 0），此时 <c>ScrollToAsync</c> 会算出一个错误的偏移，把内容整体推上去 ——
    /// 表现为首行被页标题压住一半（2026-09-19 实测）。</para>
    /// </summary>
    private void EnsureFocusVisible()
    {
        try
        {
            if (_contentScroll is null || _focused is null) return;
            if (_layer != LayerContent) return;   // 侧栏行不在这个 ScrollView 里

            var target = _focused;
            Dispatcher.Dispatch(() =>
            {
                try
                {
                    if (target.Width <= 0) return;   // 还没测量完，等下一次
                    _ = _contentScroll.ScrollToAsync(target, ScrollToPosition.MakeVisible, animated: false);
                }
                catch { }
            });
        }
        catch { }
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateResponsive();
    }

    // ═══════════════════════ 分类内容 ═══════════════════════

    private void SelectSection(int index)
    {
        if (index < 0 || index >= Sections.Length) return;

        _content.Clear();
        _contentStack!.Clear();
        _cacheStep = null;
        _swLog = null;
        _serverRowIndex = -1;

        for (int i = 0; i < Sections.Length; i++)
            _nav[i].IsActive = i == index;

        _sectionIndex = index;
        BuildContent(Sections[index].Key);
        _crumb!.Text = Sections[index].Title;
        _pageTitle!.Text = Sections[index].Title;

        // 重建出来的行是默认密度：矮屏 / 窄屏要立刻按当前尺寸再收紧一次，
        // 否则切分类后字号会跳回原大小（2026-09-19 加滚动时一并补上）
        UpdateResponsive();
    }

    private void BuildContent(string key)
    {
        switch (key)
        {
            case "source": BuildSourceSection(); break;
            case "play": BuildPlaySection(); break;
            case "diag": BuildDiagnosticSection(); break;
            case "about": BuildAboutSection(); break;
        }
    }

    // ─────────── 内容源 ───────────

    private void BuildSourceSection()
    {
        int rows = 0;

        // 单一入口：添加订阅（粘贴地址 / 导入文件）与站点管理都在源配置页完成，不再拆成两行
        var sub = AddRow("🧩", "订阅源管理", "添加订阅（粘贴地址 / 导入本地源文件）并管理站点", ref rows);
        sub.ValueText = "进入";
        sub.ShowArrow = true;
        sub.Activated += async (_, _) => await GoAsync("sourceconfig");
        // 站点 Cookie（2026-11-11）：壳里的站点（Libvio 等）靠 android.webkit.CookieManager
        // 读登录态。轻量 ARM 层现在有 CookieManager 桩 + 桥的 cookie 通道，
        // 这里负责让用户把浏览器里那份 Cookie 填进来。
        var cookieRow = AddRow("🍪", "站点 Cookie",
            "某些站点（如 libvio）要求浏览器验证；把浏览器里该站点的 Cookie 粘进来",
            ref rows);
        cookieRow.ValueText = "设置";
        cookieRow.Activated += async (_, _) =>
        {
            var page = HostPage();
            if (page is null) return;
            var host = await page.DisplayPromptAsync("站点 Cookie（1/2）", "站点域名，例如 libvio.host",
                "下一步", "取消", placeholder: "libvio.host");
            if (string.IsNullOrWhiteSpace(host)) return;
            var value = await page.DisplayPromptAsync("站点 Cookie（2/2）",
                $"粘贴 {host.Trim()} 的 Cookie（形如 name=value; name2=value2）", "保存", "取消");
            if (string.IsNullOrWhiteSpace(value)) return;
            try
            {
                CatClawVideo.Core.Providers.SpiderCookies.Set(host.Trim(), value.Trim());
                await page.DisplayAlertAsync("站点 Cookie", $"已保存 {host.Trim()}（{value.Trim().Length} 字符）\n\n重启轻量 ARM 层后生效。", "好");
            }
            catch (Exception ex)
            {
                await page.DisplayAlertAsync("站点 Cookie", "保存失败：" + ex.Message, "好");
            }
        };

#if WINDOWS
        // Android 虚拟机（模拟器）—— **仅 Windows 有意义**：Windows 端 jar/网盘源靠随包模拟器
        // （本机数据目录那份运行环境）；安卓端是进程内 DexClassLoader 直接跑 jar 源，
        // 既没有模拟器也不需要下载运行环境，所以这两行在安卓端**不显示**（2026-10-17 用户要求）。
        // 以前只有「启动时自动拉起」一条路 —— 想自己开（省得等冷启）自己关（释放内存）都没有入口。
        _vmRow = AddRow("🤖", "Android 虚拟机",
            "jar 爬虫源与网盘源要靠它；启动约 30~60 秒，关闭即刻释放 3~4GB 内存", ref rows);
        RefreshVmStatus();
        _vmRow.Activated += async (_, _) => await OnVmRowAsync();

        // 模拟器常驻（2026-10-18 用户要求）：退出应用时不关模拟器 → 下次启动直接复用，
        // 省掉每次约 1 分钟的冷启动（开发/测试必备）。代价：常驻约 2.5GB 内存。
        _vmKeepAliveRow = AddRow("🔌", "模拟器常驻",
            "退出应用时不关闭虚拟机，下次启动直接复用（省掉每次 ~1 分钟冷启动；常驻约 2.5GB 内存）",
            ref rows, Services.EmulatorPrefs.Label(Services.EmulatorPrefs.KeepAlive));
        _vmKeepAliveRow.Activated += async (_, _) =>
        {
            var host = HostPage();
            var (ok, val) = await PickPrefAsync("模拟器常驻",
                "常驻：退出不关，下次秒起（吃 2.5GB 内存）；随应用关闭：退出即释放",
                Services.EmulatorPrefs.KeepAlive, Services.EmulatorPrefs.Next, Services.EmulatorPrefs.Label);
            if (!ok) return;
            Services.EmulatorPrefs.KeepAlive = val;
            if (_vmKeepAliveRow is not null) _vmKeepAliveRow.ValueText = Services.EmulatorPrefs.Label(val);
            if (host is not null)
                await host.DisplayAlertAsync("模拟器常驻", val
                    ? "已开启：退出猫爪影视时**不会关闭**虚拟机，下次启动直接复用（秒起）。\n\n" +
                      "想立刻释放内存：设置 → Android 虚拟机 → 关闭虚拟机。"
                    : "已关闭：退出应用时会关闭虚拟机并释放内存（下次启动需冷启动，约 1 分钟）。", "好");
        };

        // 轻量 ARM 层（QEMU 软模拟，2026-11-13）：本机 JRE 跑爬虫壳 + qemu-system-aarch64
        // mini guest（TCG），不启动 Android 模拟器、也不需要 WSL。
        // 随包运行时齐备时默认开启；用户仍可在这里切回模拟器。
        _armLayerRow = AddRow("🪶", "轻量 ARM 层（QEMU 软模拟）",
            "用本机 JRE + QEMU 软件模拟跑爬虫壳，不启动 Android 模拟器（随包运行时齐备时默认开）",
            ref rows, CatClawVideo.Core.Providers.LocalArmBridge.Enabled ? "已开启" : "已关闭");
        _armLayerRow.Activated += async (_, _) =>
        {
            // 以「当前生效状态」取反：默认开（偏好键不存在）时第一次点击应关闭。
            var on = !CatClawVideo.Core.Providers.LocalArmBridge.Enabled;
            Preferences.Default.Set("use_local_arm_bridge", on);
            CatClawVideo.Core.Providers.LocalArmBridge.ForceEnabled = on;
            if (!on) CatClawVideo.Core.Providers.SpiderBridgeClient.ResetLocalBackend();
            if (_armLayerRow is not null) _armLayerRow.ValueText = on ? "已开启" : "已关闭";
            var page = HostPage();
            if (page is not null)
                await page.DisplayAlertAsync("轻量 ARM 层", on
                    ? "已开启：下次启动会优先用本机 JRE + QEMU 软件模拟跑爬虫（不再拉起 Android 模拟器，也不需要 WSL）。\n\n首页、详情、播放都走本机；个别站点若本身已失效，表现与模拟器方案一致。"
                    : "已关闭：回到 Android 模拟器方案（功能完整）。", "好");
        };

        // 显示模拟器画面：默认关（后台跑，没人要看）。打开后启动模拟器会弹出它自己的
        // Android 窗口，可以直接在里面操作 —— 排查 jar 源 / 试用站点时有用（2026-10-15 用户要求）。
        _vmWindowRow = AddRow("🖥️", "显示模拟器画面",
            "打开后启动虚拟机时会弹出 Android 窗口（改完需重启虚拟机生效；不弹窗=后台跑，省资源）",
            ref rows, ShowVmWindowText());
        _vmWindowRow.Activated += async (_, _) =>
        {
            var on = !CatClawVideo.Core.Providers.SpiderBridgeClient.ShowEmulatorWindow;
            CatClawVideo.Core.Providers.SpiderBridgeClient.ShowEmulatorWindow = on;
            Preferences.Default.Set("emu_show_window", on);
            if (_vmWindowRow is not null) _vmWindowRow.ValueText = ShowVmWindowText();
            var page = HostPage();
            if (page is not null)
                await page.DisplayAlertAsync("显示模拟器画面", on
                    ? "已开启。下次启动虚拟机（设置 → Android 虚拟机 → 启动，或直接在自检里装好）时会**弹出 Android 窗口**。\n\n" +
                      "如果虚拟机正在跑，先在上一行「关闭虚拟机」再启动一次才会生效。"
                    : "已关闭。下次启动虚拟机将回到后台运行（不弹窗）。", "好");
        };
#endif

        // 直播源设置（TVBox「配置直播源」同款能力）：地址 / 本地文件 / 历史 + EPG·UA·超时。
        // 订阅自带的直播源自动导入，但可在这里手动配置覆盖（手填 > 源内 > 默认）。
        var live = AddRow("📺", "直播源设置", "配置直播源地址 / 本地文件，含 EPG · UA · 超时", ref rows);
        live.ValueText = "进入";
        live.ShowArrow = true;
        live.Activated += async (_, _) => await GoAsync("livesource");

        // 主页推荐内容（对位 TVBox HawkConfig.HOME_REC 三选一）：首页「主页」tab 显示哪一行
        var recRow = AddRow("🏠", "主页推荐内容", "首页「主页」tab 显示哪一行（TVBox 首页同款设置）", ref rows,
            Services.HomeRecPrefs.Label(Services.HomeRecPrefs.Load()));
        recRow.ShowArrow = true;
        recRow.Activated += async (_, _) =>
        {
            var page = HostPage();
            if (page is null) return;
            var names = new[]
            {
                Services.HomeRecPrefs.Label(Services.HomeRecPrefs.SiteRecommend),
                Services.HomeRecPrefs.Label(Services.HomeRecPrefs.DoubanHot),
                Services.HomeRecPrefs.Label(Services.HomeRecPrefs.History),
            };
            var pick = await page.DisplayActionSheetAsync("主页显示哪种推荐？", "取消", null, names);
            if (string.IsNullOrEmpty(pick) || pick == "取消") return;
            var v = pick == names[1] ? Services.HomeRecPrefs.DoubanHot
                  : pick == names[2] ? Services.HomeRecPrefs.History
                  : Services.HomeRecPrefs.SiteRecommend;
            Services.HomeRecPrefs.Save(v);
            recRow.ValueText = Services.HomeRecPrefs.Label(v);
            DiagLog.Write($"[设置] 主页推荐内容 → {pick}");
        };

        var bgRow = AddRow("▶", "后台继续播放", "切到后台或锁屏时声音不断（通知栏可控制）；分片仍走原链路", ref rows);
        var bgSwitch = new TogglePill { IsOn = Services.BgPlayPrefs.IsOn };
        bgSwitch.Toggled += (_, on) =>
        {
            Services.BgPlayPrefs.IsOn = on;
            _ = AskNotificationPermissionAsync();
            bgRow.ValueText = on ? "已开启" : "";
        };
        bgRow.Trailing = bgSwitch;
        bgRow.Activated += (_, _) => bgSwitch.Toggle();

        var dohRow = AddRow("🌐", "加密 DNS（DoH）", "解析被污染时用；流媒体分片不走它，避免拖慢起播", ref rows,
            Services.DohPrefs.Label(Services.DohPrefs.Load()));
        dohRow.Activated += async (_, _) =>
        {
            // 档位改成「点开选」（2026-10-18 用户反馈：整个设置页点一下轮一档不合理）；
            // 选完再问服务商，两步都是有意识的动作，取消也不会误改设置。
            var (ok, next) = await PickPrefAsync("加密 DNS（DoH）",
                "解析被污染时用；流媒体分片不走它，避免拖慢起播",
                Services.DohPrefs.Load(), Services.DohPrefs.Next, Services.DohPrefs.Label);
            if (!ok) return;
            Services.DohPrefs.Save(next);
            Core.Services.Doh.Selector = next;          // 立刻生效（解析器每次查询现读）
            dohRow.ValueText = Services.DohPrefs.Label(next);
            if (Core.Services.Doh.Selected is { } ep && Core.Services.Doh.Endpoints.Count > 1)
            {
                var names = Core.Services.Doh.Endpoints.Select(x => x.Name).ToArray();
                var host = HostPage();
                var pick = host is null ? null : await host.DisplayActionSheetAsync("选哪个 DoH 服务商", "取消", null, names);
                var idx = Array.IndexOf(names, pick);
                if (idx >= 0)
                {
                    Services.DohPrefs.Save(idx + 1);
                    Core.Services.Doh.Selector = idx + 1;
                    dohRow.ValueText = Services.DohPrefs.Label(idx + 1);
                }
            }
        };

        var rcRow = AddRow("⇄", "局域网遥控", "同一网络里用浏览器推片进来（带 token；不开文件浏览 / 上传 / 改配置）",
            ref rows, RemoteControlSummary());
        rcRow.ShowArrow = true;
        rcRow.Activated += async (_, _) => await ShowRemoteControlAsync();

        // 配置包（对位 TVBox BackupDialog 的 bak_*.json）：换机迁移用。放在源分区，
        // 因为它带走的第一等重要东西就是订阅列表。
        var expRow = AddRow("⇧", "导出配置包", "订阅 + 设置 + 直播/搜索源偏好打成一个 json（刻意不含站点账号口令）", ref rows);
        expRow.ShowArrow = true;
        expRow.Activated += async (_, _) => await ExportBundleAsync();

        var impRow = AddRow("⇩", "导入配置包", "合并式：只补没有的订阅、按名覆盖设置项，不清空现有数据", ref rows);
        impRow.ShowArrow = true;
        impRow.Activated += async (_, _) => await ImportBundleAsync();

        // 订阅壁纸（对位 TVBox 设置页「下载壁纸 / 还原」）：地址由订阅的 wallpaper 字段给
        var wpRow = AddRow("🖼", "设为桌面壁纸", "取订阅里的 wallpaper；会说明这张来自哪个订阅", ref rows);
        wpRow.ShowArrow = true;
        wpRow.Activated += async (_, _) => await ApplyWallpaperAsync();

        var wpBack = AddRow("↩", "还原桌面壁纸", "清回系统默认壁纸", ref rows);
        wpBack.ShowArrow = true;
        wpBack.Activated += async (_, _) => await RestoreWallpaperAsync();

        var status = AddRow("◎", "站点状态", "", ref rows);
        _serverRowIndex = rows - 1;
        RefreshSiteStatus();
    }

    // ─────────── Android 虚拟机（模拟器）───────────

    private FocusableRow? _vmRow;
    private FocusableRow? _armLayerRow;
    private FocusableRow? _vmWindowRow;
    private FocusableRow? _vmKeepAliveRow;
    private bool _vmBusy;

    /// <summary>「显示模拟器画面」当前值文案。</summary>
    private static string ShowVmWindowText() =>
        CatClawVideo.Core.Providers.SpiderBridgeClient.ShowEmulatorWindow ? "开（弹窗）" : "关（后台）";

    private void RefreshVmStatus()
    {
        if (_vmRow is null) return;
        try { _vmRow.ValueText = VmStatusText(); }
        catch { _vmRow.ValueText = "状态未知"; }
    }

    /// <summary>
    /// 这一行的状态文案：**先看运行环境装没装**（没装的话模拟器根本无从启动，状态只会是"未运行"），
    /// 装了再看桥在不在跑。
    /// </summary>
    private static string VmStatusText()
    {
        if (!Services.RuntimeProvisioner.IsProvisioned)
        {
            var got = Math.Max(Services.RuntimeProvisioner.ResumedBytes, Services.RuntimeProvisioner.CachedZipBytes);
            if (got >= Services.RuntimeProvisioner.AssetBytes) return "安装包已就绪 · 待安装";
            if (got > 0)
                return $"下载未完成（{got / 1024 / 1024} / {Services.RuntimeProvisioner.AssetBytes / 1024 / 1024} MB）";
            return "未安装（jar / 网盘源不可用）· 点此安装";
        }
        return CatClawVideo.Core.Providers.SpiderBridgeClient.StatusText();
    }

    /// <summary>安装/启动/关闭期间的即时文案（进度百分比直接写在这一行上）。</summary>
    private IProgress<double> VmProgress(string prefix) =>
        new Progress<double>(p => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_vmRow is not null) _vmRow.ValueText = $"{prefix} {p * 100:0}%";
        }));

    /// <summary>「Android 虚拟机」行：打开（拉起模拟器 + 等桥就绪）/ 关闭（回收模拟器与内存）。</summary>
    private async Task OnVmRowAsync()
    {
        if (_vmBusy) return;                       // 启动/关闭期间连按不叠加
        var page = HostPage();
        if (page is null) return;

        const string install = "安装运行环境（下载约 938MB）";
        const string installLocal = "用本地安装包安装";
        const string open = "启动虚拟机（约 30~60 秒）";
        var openWithWindow = CatClawVideo.Core.Providers.SpiderBridgeClient.ShowEmulatorWindow
            ? "启动虚拟机（会弹出 Android 窗口）"
            : "启动虚拟机（后台运行）";
        const string close = "关闭虚拟机（释放 3~4GB 内存）";
        const string peek = "看一眼模拟器画面（截图）";
        const string openDir = "打开运行环境目录";
        const string recheck = "重新检测";

        var installed = Services.RuntimeProvisioner.IsProvisioned;
        var running = CatClawVideo.Core.Providers.SpiderBridgeClient.EmulatorRunning;

        // 装了没装决定能干什么：没装先给"安装"（这是启动模拟器的前提），装了才给启动/关闭
        var actions = new List<string>();
        if (!installed) { actions.Add(install); actions.Add(installLocal); }
        else if (running) { actions.Add(close); actions.Add(peek); }
        else actions.Add(openWithWindow);
        actions.Add(openDir);
        actions.Add(recheck);

        var title = installed
            ? (running ? "Android 虚拟机 · 运行中" : "Android 虚拟机 · 已安装未运行")
            : "Android 虚拟机 · 运行环境未安装";
        var pick = await page.DisplayActionSheetAsync(title, "取消", null, actions.ToArray());
        if (string.IsNullOrEmpty(pick) || pick == "取消") return;

        if (pick == peek) { await PeekVmAsync(page); return; }
        if (pick == openDir) { OpenVmDir(); return; }
        if (pick == recheck) { RefreshVmStatus(); await page.DisplayAlertAsync("Android 虚拟机", VmStatusText(), "好"); return; }

        if (pick == install || pick == installLocal)
        {
            await InstallVmAsync(page, local: pick == installLocal);
            return;
        }

        if (pick == openWithWindow || pick == open)
        {
            _vmBusy = true;
            try
            {
                if (_vmRow is not null) _vmRow.ValueText = "启动中…（首次冷启约 1 分钟）";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
                var ok = await Task.Run(() =>
                    CatClawVideo.Core.Providers.SpiderBridgeClient.EnsureReadyAsync(cts.Token)).ConfigureAwait(true);
                RefreshVmStatus();
                await page.DisplayAlertAsync("Android 虚拟机", ok
                    ? $"已就绪（{CatClawVideo.Core.Providers.SpiderBridgeClient.Serial ?? "已连接"}）——" +
                      "jar 爬虫源与网盘源现在可用。"
                    : "3 分钟内没连上。日志（设置 → 查看 / 导出日志）里搜 [bridge] 能看到卡在哪一步。",
                    "好");
            }
            catch (OperationCanceledException)
            {
                await page.DisplayAlertAsync("Android 虚拟机",
                    "等待超时（3 分钟）。模拟器可能还在冷启，回首页稍等会自己接上。", "好");
            }
            catch (Exception ex)
            {
                DiagLog.Write("[设置] 打开虚拟机失败：" + ex);
                await page.DisplayAlertAsync("Android 虚拟机", "启动失败：" + ex.Message, "好");
            }
            finally { _vmBusy = false; RefreshVmStatus(); }
            return;
        }

        // ── 关闭 ──
        if (!CatClawVideo.Core.Providers.SpiderBridgeClient.EmulatorRunning)
        {
            await page.DisplayAlertAsync("Android 虚拟机", "当前没有由本程序启动的虚拟机。", "好");
            RefreshVmStatus();
            return;
        }
        if (!await page.DisplayAlertAsync("关闭 Android 虚拟机",
                "关闭后 jar 爬虫源与网盘源立刻不可用，下次打开要重新冷启（约 30~60 秒）。确定关闭吗？",
                "关闭", "取消"))
            return;

        _vmBusy = true;
        if (_vmRow is not null) _vmRow.ValueText = "正在关闭…";
        try { await Task.Run(CatClawVideo.Core.Providers.SpiderBridgeClient.ShutdownEmulator).ConfigureAwait(true); }
        catch (Exception ex) { DiagLog.Write("[设置] 关闭虚拟机失败：" + ex); }
        finally { _vmBusy = false; RefreshVmStatus(); }
    }

    /// <summary>
    /// 安装运行环境（= 下载官方包并解压，或选本地的包）。装完**顺手把桥拉起来**，
    /// 不用回首页、也不用重启程序。
    /// </summary>
    private async Task InstallVmAsync(Page page, bool local)
    {
        _vmBusy = true;
        try
        {
            if (local)
            {
                var picked = await FilePicker.Default.PickAsync(new PickOptions
                {
                    PickerTitle = "选择 Android 运行环境安装包（catclaw-android-runtime-win64.zip）",
                });
                if (picked is null) return;
                var zip = picked.FullPath;
                if (string.IsNullOrEmpty(zip) || !File.Exists(zip))
                {
                    await page.DisplayAlertAsync("Android 虚拟机", "这个文件拿不到本机路径，请换一个位置再选。", "好");
                    return;
                }
                if (!await page.DisplayAlertAsync("安装 Android 运行环境",
                        $"将解压：{System.IO.Path.GetFileName(zip)}\n\n会先清掉已有的运行环境（不影响 AVD 数据、订阅与设置）。开始吗？",
                        "开始安装", "取消"))
                    return;
                if (_vmRow is not null) _vmRow.ValueText = "安装中…";
                await Task.Run(() => Services.RuntimeProvisioner.InstallFromZipAsync(
                    zip, VmProgress("安装中"), stage => DiagLog.Write("[设置] " + stage),
                    CancellationToken.None)).ConfigureAwait(true);
            }
            else
            {
                if (!await page.DisplayAlertAsync("安装 Android 运行环境",
                        "· 下载约 938MB（断点续传，走镜像加速）\n" +
                        "· 解压后约 2.6GB，落在 %LOCALAPPDATA%\\CatClawVideo\\AndroidSdk\n" +
                        "  （安装版固定放这里 —— 以后覆盖安装/升级都不会重下；绿色版才放程序同目录）\n" +
                        "· 装好后会自动启动模拟器（首次冷启约 1 分钟）\n\n现在开始吗？",
                        "开始下载", "以后再说"))
                    return;
                if (_vmRow is not null) _vmRow.ValueText = "下载中…";
                await Task.Run(() => Services.RuntimeProvisioner.ProvisionAsync(
                    VmProgress("下载中"), stage => DiagLog.Write("[设置] " + stage),
                    CancellationToken.None)).ConfigureAwait(true);
            }

            RefreshVmStatus();
            await page.DisplayAlertAsync("Android 虚拟机", "运行环境已就绪，正在启动模拟器…", "好");
            if (_vmRow is not null) _vmRow.ValueText = "启动中…（首次冷启约 1 分钟）";
            await Services.RuntimeBootstrapper.RunAsync().ConfigureAwait(true);   // 起模拟器 + 装桥
            RefreshVmStatus();
            await page.DisplayAlertAsync("Android 虚拟机",
                CatClawVideo.Core.Providers.SpiderBridgeClient.EmulatorRunning
                    ? $"已就绪（{CatClawVideo.Core.Providers.SpiderBridgeClient.Serial ?? "已连接"}）—— jar 爬虫源与网盘源可用。"
                    : "运行环境装好了，但模拟器这次没连上。日志里搜 [bridge] 能看到卡在哪一步。",
                "好");
        }
        catch (Exception ex)
        {
            DiagLog.Write("[设置] 安装运行环境失败：" + ex);
            await page.DisplayAlertAsync("Android 虚拟机", "安装失败：" + ex.Message, "好");
        }
        finally { _vmBusy = false; RefreshVmStatus(); }
    }

    /// <summary>
    /// 「临时看一眼模拟器状态」：adb 截一张当前画面 → 存到本机截图目录 → 用系统看图打开。
    /// <para>不需要模拟器带窗口、也不用重启它（无窗口后台跑着照样能截）；多点几次就是连拍。</para>
    /// </summary>
    private async Task PeekVmAsync(Page page)
    {
        try
        {
            _vmBusy = true;
            if (_vmRow is not null) _vmRow.ValueText = "正在截图…";
            var dir = CatClawVideo.Core.AppPaths.LocalSub("screenshots");
            var path = System.IO.Path.Combine(dir, $"emu-{DateTime.Now:HHmmss}.png");
            var got = await CatClawVideo.Core.Providers.SpiderBridgeClient
                .CaptureScreenshotAsync(path).ConfigureAwait(true);

            if (got is null)
            {
                await page.DisplayAlertAsync("模拟器画面",
                    CatClawVideo.Core.Providers.SpiderBridgeClient.Serial is { Length: > 0 }
                        ? "截图失败（模拟器可能正忙或还没启动完）。稍后再试一次。"
                        : "模拟器没在运行或桥没连上 —— 先在上一行「启动虚拟机」起来再看。", "好");
                return;
            }

            try
            {
#if WINDOWS
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(got)
                { UseShellExecute = true });
#else
                await Launcher.OpenAsync(new Uri(got));
#endif
            }
            catch (Exception ex) { DiagLog.Write("[设置] 打开截图失败：" + ex.Message); }

            await page.DisplayAlertAsync("模拟器画面",
                "已截一张当前画面，用系统看图打开了。\n\n" +
                "· 想再看一眼：再点一次（每次一张新的）\n" +
                "· 截图存在：" + System.IO.Path.GetDirectoryName(got) + "\n" +
                "· 想在窗口里直接操作模拟器：把上面那行「显示模拟器画面」打开，再重启一次虚拟机", "好");
        }
        catch (Exception ex)
        {
            DiagLog.Write("[设置] 看模拟器画面失败：" + ex);
            await page.DisplayAlertAsync("模拟器画面", "截图失败：" + ex.Message, "好");
        }
        finally { _vmBusy = false; RefreshVmStatus(); }
    }

    /// <summary>打开运行环境目录（zip 缓存与解压目标都在这儿，手动放包也方便）。</summary>
    private void OpenVmDir()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(Services.RuntimeProvisioner.ZipPath)!;
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir)
            { UseShellExecute = true });
        }
        catch (Exception ex) { DiagLog.Write("[设置] 打开运行环境目录失败：" + ex.Message); }
    }

    private void RefreshSiteStatus()
    {
        try
        {
            if (_serverRowIndex < 0 || _serverRowIndex >= _content.Count) return;
            int total = Core.Models.SiteRegistry.Sites.Count;
            int playable = Core.Models.SiteRegistry.Playable.Count();
            _content[_serverRowIndex].Subtitle = $"共 {total} 个站点，其中可播 {playable} 个";
        }
        catch { }
    }

    // ─────────── 播放 ───────────

    private void BuildPlaySection()
    {
        int rows = 0;

        var cache = AddRow("◍", "磁力缓存上限", "边下边播的落盘数据；超限自动清最旧", ref rows);
        _cacheStep = new StepControl();
        _cacheStep.SetText(ReadCacheGb(), "GB");
        _cacheStep.Decrease += (_, _) => ShiftCache(-1);
        _cacheStep.Increase += (_, _) => ShiftCache(+1);
        cache.Trailing = _cacheStep;
        // 遥控器：焦点在整行上，← → 直接调值
        cache.DecreaseCommand = new Command(() => ShiftCache(-1));
        cache.IncreaseCommand = new Command(() => ShiftCache(+1));

        AddRow("▭", "小窗尺寸（21:9 手机横屏）", "", ref rows, "58% 宽 · 可展开全宽");

        // ↓ 下面三行原本是「只有文案、没有命令」的装饰行（parity 盘点里的自家收尾项），
        //   现在接成真开关：点一下轮一档，值存 Preferences，播放页起播时读。
        var aspectRow = AddRow("▣", "默认画面比例", "变形拉伸只在片源比例与屏幕差太多时用", ref rows,
            Services.AspectPrefs.Label(Services.AspectPrefs.Load()));
        aspectRow.Activated += async (_, _) =>
        {
            var (ok, val) = await PickPrefAsync("默认画面比例", "变形拉伸只在片源比例与屏幕差太多时用",
                Services.AspectPrefs.Load(), Services.AspectPrefs.Next, Services.AspectPrefs.Label);
            if (!ok) return;
            Services.AspectPrefs.Save(val);
            aspectRow.ValueText = Services.AspectPrefs.Label(val);
        };

        var speedRow = AddRow("⏩", "默认倍速", "每次起播的初始倍速，播放中仍可临时调", ref rows,
            Services.SpeedPrefs.Label(Services.SpeedPrefs.Load()));
        speedRow.Activated += async (_, _) =>
        {
            var (ok, val) = await PickPrefAsync("默认倍速", "每次起播的初始倍速，播放中仍可临时调",
                Services.SpeedPrefs.Load(), Services.SpeedPrefs.Next, Services.SpeedPrefs.Label);
            if (!ok) return;
            Services.SpeedPrefs.Save(val);
            speedRow.ValueText = Services.SpeedPrefs.Label(val);
        };

        var decRow = AddRow("⚙", "解码模式", "花屏/绿屏/无声时换一档试试（对位 TVBox 的硬解/软解切换）", ref rows,
            Services.DecoderModePrefs.Label(Services.DecoderModePrefs.Load()));
        decRow.Activated += async (_, _) =>
        {
            var (ok, val) = await PickPrefAsync("解码模式", "花屏/绿屏/无声时换一档试试",
                Services.DecoderModePrefs.Load(), Services.DecoderModePrefs.Next, Services.DecoderModePrefs.Label);
            if (!ok) return;
            Services.DecoderModePrefs.Save(val);
            decRow.ValueText = Services.DecoderModePrefs.Label(val);
        };

#if WINDOWS
        // 播放内核（Windows 独有）：默认 mpv —— 插帧/超分这些 mpv 独有能力只有走它才生效。
        // 留这个开关是为了出问题能一键退回最稳的 MF（FFmpegInteropX/MediaFoundation）。
        var kernelRow = AddRow("▶", "播放内核（Windows）",
            "默认 mpv（插帧/HDR 都在这条链上）；个别流放不动就切「MF 兼容」",
            ref rows, Services.PlayerBackendPrefs.Label(Services.PlayerBackendPrefs.PreferMpv()));
        kernelRow.Activated += async (_, _) =>
        {
            var cur = Services.PlayerBackendPrefs.PreferMpv();
            var (ok, val) = await PickPrefAsync("播放内核",
                "mpv：插帧/超分只在它这条链上；MF 兼容：个别流 mpv 放不动时用",
                cur, Services.PlayerBackendPrefs.Next, Services.PlayerBackendPrefs.Label);
            if (!ok) return;
            Services.PlayerBackendPrefs.Save(val);
            kernelRow.ValueText = Services.PlayerBackendPrefs.Label(val);
            var host = HostPage();
            if (host is not null)
                await host.DisplayAlertAsync("播放内核", Services.PlayerBackendPrefs.Hint(val), "好");
        };
        // 插帧 / 超分辨率 / 相关强度：2026-10-19 用户决定整线移除（实测无法稳定达标，反而拖慢播放）
        // 相关行已删除，偏好类保留为恒关的惰性桩，后端因此永远不会启用它们。
#endif

        var histRow = AddRow("🕮", "历史条数上限", "超过就按「最早看过」删；同一部剧本来就合并成一条", ref rows,
            Services.HistoryCap.Label(Services.HistoryCap.Load()));
        histRow.Activated += async (_, _) =>
        {
            var (ok, val) = await PickPrefAsync("历史条数上限", "超过就按「最早看过」删；同一部剧本来就合并成一条",
                Services.HistoryCap.Load(), Services.HistoryCap.Next, Services.HistoryCap.Label);
            if (!ok) return;
            Services.HistoryCap.Save(val);
            histRow.ValueText = Services.HistoryCap.Label(val);
        };

        AddRow("◉", "电视遥控焦点样式", "", ref rows, "白色描边 + 放大");

        // m3u8 去广告：移植 TVBox 的 M3u8.purify，默认关（与 TVBox HawkConfig.M3U8_PURIFY 一致）。
        // 放在播放区而不是源区，是因为它改变的是「拿到播放列表之后怎么处理」。
        var purifyRow = AddRow("✂", "m3u8 去广告", "清洗点播列表：删广告段与少数派路径；疑似误删会整体回退原文", ref rows);
        var purifySwitch = new TogglePill { IsOn = CatClawVideo.Core.Services.M3u8Purifier.Enabled };
        purifySwitch.Toggled += (_, on) =>
        {
            CatClawVideo.Core.Services.M3u8Purifier.Enabled = on;
            try { Preferences.Default.Set("m3u8_purify", on); } catch { }
        };
        purifyRow.Trailing = purifySwitch;
        purifyRow.Activated += (_, _) => purifySwitch.Toggle();
    }

    private static long ReadCacheGb()
    {
        try
        {
            return (long)Preferences.Default.Get("stream_cache_gb",
                (int)CatClaw.Qemu.StreamCachePrefs.DefaultGb);
        }
        catch { return CatClaw.Qemu.StreamCachePrefs.DefaultGb; }
    }

    private void ShiftCache(int dir)
    {
        try
        {
            var opts = CatClaw.Qemu.StreamCachePrefs.OptionsGb;
            int idx = Array.IndexOf(opts, ReadCacheGb());
            if (idx < 0) idx = Array.IndexOf(opts, CatClaw.Qemu.StreamCachePrefs.DefaultGb);

            idx = Math.Clamp(idx + dir, 0, opts.Length - 1);
            var gb = opts[idx];

            Preferences.Default.Set("stream_cache_gb", (int)gb);
            CatClaw.Qemu.StreamCachePrefs.SetGb(gb);
            _cacheStep?.SetText(gb, "GB");
            DiagLog.Write($"[缓存] 上限改为 {gb}GB");
        }
        catch { }
    }

    // ─────────── 局域网遥控 ───────────

    /// <summary>本机能拿到的局域网 IPv4 地址（遥控要用它，回环地址没意义所以排除）。</summary>
    static string FirstLanAddress()
    {
        try
        {
            foreach (var a in System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName()))
            {
                if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                if (System.Net.IPAddress.IsLoopback(a)) continue;
                if (a.ToString().StartsWith("169.254.", StringComparison.Ordinal)) continue;   // APIPA：没网时也有地址
                return a.ToString();
            }
        }
        catch { }
        return "127.0.0.1";
    }

    static string RemoteControlSummary()
    {
        var port = Core.Services.SpiderProxyServer.ActivePort;
        return port == 0 ? "代理未启动" : "端口 " + port;
    }

    private async Task ShowRemoteControlAsync()
    {
        var port = Core.Services.SpiderProxyServer.ActivePort;
        var token = Core.Services.RemoteControlHub.Token;
        if (port == 0)
        {
            if (HostPage() is { } p0)
                await p0.DisplayAlertAsync("局域网遥控", "本机代理还没起来（遥控与它同端口），稍后再试。", "好");
            return;
        }
        var ip = FirstLanAddress();
        var text = "遥控网页：http://" + ip + ":" + port + "/rc/?token=" + token
            + Environment.NewLine + Environment.NewLine
            + "探测：http://" + ip + ":" + port + "/rc/ping"
            + Environment.NewLine + Environment.NewLine
            + "推一条待播：http://" + ip + ":" + port + "/rc/push?token=" + token
            + "&url=<播放地址>&name=<片名>"
            + Environment.NewLine + Environment.NewLine
            + "当前播放：http://" + ip + ":" + port + "/rc/media?token=" + token
            + Environment.NewLine + Environment.NewLine
            + "口令：" + token
            + Environment.NewLine + "（TVBox 的遥控是全程无鉴权的，这里除 ping 外都要带口令）";
        if (HostPage() is not { } page) return;
        var copy = await page.DisplayAlertAsync("局域网遥控", text, "复制网页地址", "关闭");
        if (copy)
        {
            try { await Clipboard.Default.SetTextAsync("http://" + ip + ":" + port + "/rc/?token=" + token); } catch { }
        }
    }

    /// <summary>Android 13+ 通知权限：没给的话前台服务照样跑，但通知栏没有控制条 —— 用户体验差一档。</summary>
    private static async Task AskNotificationPermissionAsync()
    {
#if ANDROID
        try
        {
            var status = await Microsoft.Maui.ApplicationModel.Permissions
                .CheckStatusAsync<Microsoft.Maui.ApplicationModel.Permissions.PostNotifications>();
            if (status != Microsoft.Maui.ApplicationModel.PermissionStatus.Denied) return;
            await Microsoft.Maui.ApplicationModel.Permissions
                .RequestAsync<Microsoft.Maui.ApplicationModel.Permissions.PostNotifications>();
        }
        catch (Exception ex) { BtFileLog.Write($"[后台播放] 通知权限请求异常：{ex.Message}"); }
#endif
    }

    // ─────────── 订阅壁纸（对位 TVBox「下载壁纸 / 还原」）───────────

    private static readonly HttpClient WallpaperHttp = new() { Timeout = TimeSpan.FromSeconds(25) };

    // SettingsPage 是 ContentView，DisplayAlert* 不在它身上 → 沿父链找宿主页（见 HostPage()）
    private Task ShowWallpaperAsync(string message) =>
        HostPage() is { } page ? page.DisplayAlertAsync("订阅壁纸", message, "好") : Task.CompletedTask;

    private async Task ApplyWallpaperAsync()
    {
        if (!CatClawVideo.Maui.Services.WallpaperService.Supported)
        {
            await ShowWallpaperAsync("当前平台没有系统壁纸接口，设不了桌面壁纸。");
            return;
        }
        var found = CatClawVideo.Core.Providers.TvBoxConfigStore.AnyWallpaper();
        if (found is null)
        {
            await ShowWallpaperAsync("已加载的订阅里没有 wallpaper 字段。\n这个地址由订阅自身提供，换一条带该字段的订阅再试。");
            return;
        }
        // 多订阅并存时壁纸不唯一，所以必须把来源订阅一起报出来
        var msg = await CatClawVideo.Maui.Services.WallpaperService.ApplyAsync(found.Value.Url, WallpaperHttp);
        await ShowWallpaperAsync($"来源「{found.Value.Key}」\n{msg}");
    }

    private Task RestoreWallpaperAsync() =>
        ShowWallpaperAsync(CatClawVideo.Maui.Services.WallpaperService.Restore());

    // ─────────── 配置包导出 / 导入 ───────────

    private async Task ExportBundleAsync()
    {
        var page = HostPage();
        try
        {
            var json = await Services.SettingsBackup.ExportAsync(_db);
            var path = Core.AppPaths.Sub("backups", Services.SettingsBackup.FileName);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, json);
            try
            {
                await Microsoft.Maui.ApplicationModel.DataTransfer.Share.RequestAsync(
                    new Microsoft.Maui.ApplicationModel.DataTransfer.ShareFileRequest
                    {
                        Title = "配置包",
                        File = new Microsoft.Maui.ApplicationModel.DataTransfer.ShareFile(path),
                    });
                return;
            }
            catch
            {
                // 桌面端没有可用的分享通道 —— 不报错，退回到「告诉你文件在哪」
            }
            if (page is not null)
                await page.DisplayAlertAsync("配置包已生成", path, "好");
        }
        catch (Exception ex)
        {
            if (page is not null) await page.DisplayAlertAsync("导出失败", ex.Message, "好");
        }
    }

    private async Task ImportBundleAsync()
    {
        var page = HostPage();
        try
        {
            var picked = await Microsoft.Maui.Storage.FilePicker.PickAsync(
                new Microsoft.Maui.Storage.PickOptions
                {
                    PickerTitle = "选择配置包 json",
                    FileTypes = new Microsoft.Maui.Storage.FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                    {
                        [DevicePlatform.WinUI] = new[] { ".json" },
                        [DevicePlatform.Android] = new[] { "*/*" },
                    }),
                });
            if (picked is null) return;
            string text;
            await using (var stream = await picked.OpenReadAsync())
            using (var reader = new System.IO.StreamReader(stream))
                text = await reader.ReadToEndAsync();

            if (page is null) return;
            if (!await page.DisplayAlertAsync("导入配置包",
                    "合并式导入：新增缺失的订阅、按名覆盖同名设置项，不会清空现有数据。继续？", "导入", "取消"))
                return;

            var r = await Services.SettingsBackup.ImportAsync(_db, text);
            await page.DisplayAlertAsync("导入完成",
                r.Summary + System.Environment.NewLine + "新订阅要重新进入「源配置」页才会拉取站点。", "好");
        }
        catch (Exception ex)
        {
            if (page is not null) await page.DisplayAlertAsync("导入失败", ex.Message, "好");
        }
    }

    // ─────────── 诊断日志 ───────────

    private void BuildDiagnosticSection()
    {
        int rows = 0;

        // 开关行：OK 直接切换（不跳页），与「查看日志」拆成两行，避免一次按键两种含义
        var row = AddRow("📄", "记录 Debug 级日志", "开启后出问题时导出交开发者排查", ref rows);
        _swLog = new TogglePill { IsOn = Services.DiagnosticLog.Instance?.IsEnabled ?? false };
        _swLog.Toggled += OnDiagnosticLogToggled;
        row.Trailing = _swLog;
        row.Activated += (_, _) => _swLog.Toggle();

        var view = AddRow("🔍", "查看 / 导出日志", "筛选、导出诊断包", ref rows);
        view.ShowArrow = true;
        view.Activated += async (_, _) => await GoAsync("diagnosticlog");
    }

    private void OnDiagnosticLogToggled(object? sender, bool on)
    {
        try
        {
            if (Services.DiagnosticLog.Instance is not { } log) return;
            log.IsEnabled = on;
            if (on) log.Flush();
        }
        catch { }
    }

    // ─────────── 关于 ───────────

    private static DateTime _aboutTapAt;
    private static int _aboutTaps;

    /// <summary>本页是 ContentView（tab 内容），弹窗得找承载它的 Page。</summary>
    /// <summary>
    /// 统一的选择弹窗（设置项一律「点开选」，不再「点一下轮一档」）。
    /// <para>为什么能通用：本仓库每个设置项都是一个 Prefs 类，遵守同一套约定 ——
    /// Load/Save/Label/Next，其中 Next 是纯函数。于是拿 Next 从当前值转一圈就能得到
    /// 完整档位表（回到起点即闭合），不需要给每个类再加一个 Options()。</para>
    /// <para>返回选中值；取消返回 default。</para>
    /// </summary>
    private async Task<(bool Ok, T Value)> PickPrefAsync<T>(
        string title, string? note, T current, Func<T, T> next, Func<T, string> label)
    {
        var host = HostPage();
        if (host is null) return (false, current);

        var values = new List<T>();
        var cur = current;
        for (var i = 0; i < 12; i++)                       // 上限 12 档，防 Next 实现异常时死循环
        {
            if (i > 0 && EqualityComparer<T>.Default.Equals(cur, current)) break;
            values.Add(cur);
            cur = next(cur);
        }
        if (values.Count <= 1) return (false, current);     // 只有一档，不必弹

        var labels = values.Select(label).ToList();
        var currentIndex = values.FindIndex(v => EqualityComparer<T>.Default.Equals(v, current));
        for (var i = 0; i < labels.Count; i++)
            labels[i] = i == currentIndex ? labels[i] + "  ✓（当前）" : labels[i];

        var pick = await host.DisplayActionSheetAsync(
            string.IsNullOrEmpty(note) ? title : title + "\n" + note, "取消", null, labels.ToArray());
        if (string.IsNullOrEmpty(pick) || pick == "取消") return (false, current);

        var idx = labels.IndexOf(pick);
        return idx < 0 ? (false, current) : (true, values[idx]);
    }

    ContentPage? HostPage()
    {
        for (VisualElement? v = this; v is not null; v = v.Parent as VisualElement)
            if (v is ContentPage page) return page;
        return null;
    }

    private void BuildAboutSection()
    {
        int rows = 0;

        var row = AddRow("ℹ", "猫爪影视", "开源协议 · 免责声明 · 检查更新", ref rows);
        try { row.ValueText = $"v{AppInfo.Current?.VersionString ?? "0.0.0"}"; } catch { }
        row.ShowArrow = true;
        row.Activated += async (_, _) =>
        {
            // 连点 4 次「关于」（相邻两次间隔 ≤2s）= 开 / 关开发者模式。
            // TVBox 用的是遥控器连按 4 次「0」，触屏没有 0 键可连按，版本号行是最接近的落点。
            var now = DateTime.UtcNow;
            _aboutTaps = (now - _aboutTapAt).TotalSeconds <= 2 ? _aboutTaps + 1 : 1;
            _aboutTapAt = now;
            if (_aboutTaps < 4)
            {
                await GoAsync("about");
                return;
            }
            _aboutTaps = 0;
            DevMode = !DevMode;
            RefreshSections();
            if (HostPage() is { } host)
                await host.DisplayAlertAsync("开发者模式",
                    DevMode ? "已开启。「诊断日志」分区会在下次进入设置页时出现。"
                            : "已关闭。「诊断日志」分区会在下次进入设置页时隐藏。",
                    "好");
        };
    }

    // ═══════════════════════ 行工厂 ═══════════════════════

    /// <summary>新增一行；行之间自动补分隔线。<paramref name="rows"/> 为本分类内的行序号。</summary>
    private FocusableRow AddRow(string glyph, string title, string subtitle,
        ref int rows, string? value = null)
    {
        if (rows > 0)
        {
            _contentStack!.Add(new BoxView
            {
                HeightRequest = 1,
                Color = ThemeColor("DividerColor", Colors.Transparent),
            });
        }

        var row = new FocusableRow { Glyph = glyph, Title = title, Subtitle = subtitle };
        if (!string.IsNullOrEmpty(value)) row.ValueText = value;

        _contentStack!.Add(row);
        _content.Add(row);
        rows++;
        return row;
    }

    private static async Task GoAsync(string route)
    {
        try { await Shell.Current.GoToAsync(route); }
        catch (Exception ex)
        {
            Services.BtFileLog.Write($"[settings] 导航 {route} 失败: {ex}");
            throw;   // 保留崩溃信号，别静默吞掉（点不开连原因都查不到）
        }
    }

    // ═══════════════════════ 焦点 ═══════════════════════

    private void SetFocus(FocusableRow? row)
    {
        if (ReferenceEquals(_focused, row)) return;
        _focused?.SetHighlighted(false);
        _focused = row;
        row?.SetHighlighted(true);

        // 焦点可能落在屏幕外（矮屏横屏，如手机），必须跟着滚 —— 否则用户看不见焦点在哪
        EnsureFocusVisible();
    }

    private int RailIndex() => _focused is null ? -1 : _nav.IndexOf(_focused);

    private int ContentIndex() => _focused is null ? -1 : _content.IndexOf(_focused);

    private void FocusRail()
    {
        _layer = LayerRail;
        if (_nav.Count == 0) return;
        // 从内容区返回时高亮当前分类，而不是最后一个落点
        int i = RailIndex() >= 0 ? RailIndex() : Math.Max(0, _sectionIndex);
        SetFocus(_nav[Math.Clamp(i, 0, _nav.Count - 1)]);
    }

    /// <summary>
    /// 焦点进入内容区的第一行。
    ///
    /// <para><b>命名注意</b>：不能叫 <c>FocusContent</c> —— 本类实现的
    /// <see cref="IRemoteKeyHandler.FocusContent"/> 是公共无参方法，而带默认参数的
    /// <c>FocusContent(int index = 0)</c> 在重载决议中会输给它（无可选参数的优先），
    /// 导致类内所有 <c>FocusContent()</c> 调用实际都退回侧栏。</para>
    /// </summary>
    private void FocusRows(int index = 0)
    {
        if (_content.Count == 0) { FocusRail(); return; }
        _layer = LayerContent;
        SetFocus(_content[Math.Clamp(index, 0, _content.Count - 1)]);
    }

    /// <summary>把侧栏焦点同步到已选分类（从内容区返回时用）。</summary>
    private void SyncRailHighlight()
    {
        int i = Math.Clamp(_sectionIndex < 0 ? 0 : _sectionIndex, 0, _nav.Count - 1);
        SetFocus(_nav[i]);
        _layer = LayerRail;
    }

    // ═══════════════════════ IRemoteKeyHandler ═══════════════════════

    public void FocusContent() => FocusRail();

    /// <summary>
    /// 顶栏抢走焦点：清掉侧栏/内容区的高亮，并把当前层标记为「顶栏」。
    ///
    /// <para>不清理就会出现「顶栏 tab 与侧栏项同时亮」两个焦点
    /// （2026-09-19 用户截图）；标记层为顶栏后，本页的方向键会直接交还外层，
    /// 由顶栏接管，不会出现两边抢键。</para>
    /// </summary>
    public void BlurContent()
    {
        _layer = LayerTopNav;
        SetFocus(null);
    }

    public bool Handle(RemoteKey key)
    {
        switch (key)
        {
            case RemoteKey.Up:
            case RemoteKey.Down:
            case RemoteKey.Left:
            case RemoteKey.Right:
                return TryMove(key);

            case RemoteKey.Enter:
                if (_layer == LayerTopNav) return false;
                if (_layer == LayerRail)
                {
                    EnterContent(RailIndex());
                    return true;
                }
                _focused?.Activate();
                return true;

            case RemoteKey.Back:
                if (_layer == LayerContent) { FocusRail(); return true; }
                if (_layer == LayerRail) { _layer = LayerTopNav; return false; }   // 交还主壳层退出设置
                return false;
        }
        return false;
    }

    /// <summary>
    /// 方向键移动。<c>false</c> = 本层无处可去，交由外层接手
    /// （这正是「内容区 → 侧栏 → 顶部 tab」走出路径的实现方式）。
    /// </summary>
    /// <summary>进入指定分类的内容区（分类未变则不重建，避免无谓的 UI 重建）。</summary>
    private void EnterContent(int sectionIndex)
    {
        int idx = Math.Max(0, sectionIndex);
        if (idx != _sectionIndex) SelectSection(idx);
        FocusRows();
    }

    private bool TryMove(RemoteKey dir)
    {
        if (_layer == LayerTopNav) return false;

        if (_layer == LayerRail)
        {
            int cur = RailIndex();
            switch (dir)
            {
                case RemoteKey.Up:
                    if (cur <= 0) return false;                 // 已在侧栏顶部 → 交还顶栏
                    SetFocus(_nav[cur - 1]);
                    return true;

                case RemoteKey.Down:
                    if (cur < 0) { SetFocus(_nav[0]); return true; }
                    if (cur >= _nav.Count - 1) return true;      // 已在底部，吃掉
                    SetFocus(_nav[cur + 1]);                     // 栏内换分类（不跳进内容区）
                    return true;

                case RemoteKey.Left:
                    return false;                               // 交回顶栏

                case RemoteKey.Right:
                    EnterContent(cur);
                    return true;
            }
            return false;
        }

        // 内容区
        int i = ContentIndex();
        switch (dir)
        {
            case RemoteKey.Up:
                if (i <= 0) { FocusRail(); return true; }        // 首行再上 → 回侧栏
                SetFocus(_content[i - 1]);
                return true;

            case RemoteKey.Down:
                if (i < 0 || i >= _content.Count - 1) return true;   // 已到底，吃掉
                SetFocus(_content[i + 1]);
                return true;

            case RemoteKey.Left:
                if (_focused?.Decrease() == true) return true;   // ← 调值（步进器行）
                FocusRail();                                     // 普通行 → 回侧栏
                return true;

            case RemoteKey.Right:
                _focused?.Increase();                            // 无可调值则原地不动
                return true;
        }
        return false;
    }

    // ═══════════════════════ 生命周期 ═══════════════════════

    public Task OnTabShownAsync()
    {
        // 主题锁定蓝色 + 深色（外观 UI 已移除，进入设置页即纠正历史存储值）
        _vm.SelectedTheme = Core.Interfaces.AppTheme.Blue;
        _vm.SelectedDarkMode = DarkModeSetting.Dark;

        SelectSection(0);
        _layer = LayerRail;
        FocusRail();
        RemoteKeyRouter.Push(this);
        return Task.CompletedTask;
    }

    // ═══════════════════════ 主题 ═══════════════════════

    private bool _refreshing;

    private void RefreshThemeColors()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            if (_rail is not null)
                _rail.BackgroundColor = ThemeColor("TabBarBackgroundColor", Color.FromArgb("#CC1A1838"));
            if (_groupHost is not null)
            {
                _groupHost.BackgroundColor = ThemeColor("CardBackgroundColor", Color.FromArgb("#332F5A"));
                _groupHost.Stroke = ThemeBrush("DividerColor", Colors.Transparent);
            }
            if (_crumb is not null) _crumb.TextColor = ThemeColor("TextHintColor", Color.FromArgb("#868CAE"));
            if (_pageTitle is not null) _pageTitle.TextColor = ThemeColor("TextPrimaryColor", Colors.White);

            foreach (var n in _nav) n.RefreshThemeColors();
            foreach (var r in _content) r.RefreshThemeColors();
            _swLog?.RefreshThemeColors();
        }
        catch { }
        finally { _refreshing = false; }
    }

    private static Color ThemeColor(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Color c)
                return c;
        }
        catch { }
        return fallback;
    }

    private static Brush ThemeBrush(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var v) == true)
            {
                if (v is Brush b) return b;
                if (v is Color c) return new SolidColorBrush(c);
            }
        }
        catch { }
        return new SolidColorBrush(fallback);
    }
}

/// <summary>
/// 行内步进器（◀ 值 ▶）。遥控器把焦点放在整行上，用 ← → 直接调值：
/// 比「进入 → 弹选择器 → 确认」少两次按键，是电视端的关键交互差异。
/// </summary>
public sealed class StepControl : ContentView
{
    private readonly Label _value;
    private readonly Border _box;

    /// <summary>点 ◀ / 按 ←。</summary>
    public event EventHandler? Decrease;

    /// <summary>点 ▶ / 按 →。</summary>
    public event EventHandler? Increase;

    public StepControl()
    {
        _value = new Label
        {
            FontSize = 13.5,
            FontFamily = "OpenSansSemibold",
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalOptions = LayoutOptions.Center,
            MinimumWidthRequest = 70,
            TextColor = Res("TextPrimaryColor", Colors.White),
        };

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(32)),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(32)),
            },
        };
        grid.Add(Glyph("◀", () => Decrease?.Invoke(this, EventArgs.Empty)), 0, 0);
        grid.Add(_value, 1, 0);
        grid.Add(Glyph("▶", () => Increase?.Invoke(this, EventArgs.Empty)), 2, 0);

        _box = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 9 },
            Stroke = new SolidColorBrush(Res("DividerColor", Colors.Transparent)),
            BackgroundColor = Res("ChipInactiveColor", Colors.Transparent),
            HeightRequest = 34,
            Content = grid,
        };
        Content = _box;
    }

    /// <summary>设置显示文本（值 + 单位）。</summary>
    public void SetText(long value, string unit) => _value.Text = $"{value} {unit}";

    /// <summary>主题切换后刷新配色。</summary>
    public void RefreshThemeColors()
    {
        _value.TextColor = Res("TextPrimaryColor", Colors.White);
        _box.Stroke = new SolidColorBrush(Res("DividerColor", Colors.Transparent));
        _box.BackgroundColor = Res("ChipInactiveColor", Colors.Transparent);
    }

    private static Label Glyph(string text, Action onTap)
    {
        var label = new Label
        {
            Text = text,
            FontSize = 12,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            TextColor = Res("TextHintColor", Colors.Gray),
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => onTap();
        label.GestureRecognizers.Add(tap);
        return label;
    }

    private static Color Res(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Color c)
                return c;
        }
        catch { }
        return fallback;
    }
}

/// <summary>
/// 自绘开关（胶囊 + 圆点）。
///
/// <para>为什么不用原生 <c>Switch</c>：它在 Android 上是可聚焦控件，
/// 会抢走遥控器方向键，破坏我们「显式路由 + 显式焦点态」的统一导航；
/// 自绘后既不影响按键路由，外观也能与设置页其余部分保持一致。</para>
/// </summary>
public sealed class TogglePill : ContentView
{
    private readonly Border _track;
    private readonly BoxView _knob;
    private bool _on;

    public event EventHandler<bool>? Toggled;

    public bool IsOn
    {
        get => _on;
        set { _on = value; Render(); }
    }

    public TogglePill()
    {
        _knob = new BoxView
        {
            WidthRequest = 18,
            HeightRequest = 18,
            CornerRadius = 9,
            Color = Colors.White,
            VerticalOptions = LayoutOptions.Center,
        };
        _track = new Border
        {
            WidthRequest = 44,
            HeightRequest = 24,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(3),
            Content = new Grid { Children = { _knob } },
        };
        Content = _track;

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => Toggle();
        _track.GestureRecognizers.Add(tap);

        Render();
    }

    /// <summary>切换并通知（OK 键与点击都走这里）。</summary>
    public void Toggle()
    {
        IsOn = !_on;
        Toggled?.Invoke(this, _on);
    }

    /// <summary>主题切换后刷新配色。</summary>
    public void RefreshThemeColors() => Render();

    private void Render()
    {
        _track.BackgroundColor = _on
            ? Res("PrimaryColor", Color.FromArgb("#9B7ED8"))
            : Res("ChipInactiveColor", Colors.Transparent);
        _knob.HorizontalOptions = _on ? LayoutOptions.End : LayoutOptions.Start;
    }

    private static Color Res(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Color c)
                return c;
        }
        catch { }
        return fallback;
    }
}
