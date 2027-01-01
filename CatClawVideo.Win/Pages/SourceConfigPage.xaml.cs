using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Collections.ObjectModel;
using System.IO;

namespace CatClawVideo.Win.Pages;

public sealed partial class SourceConfigPage : Page
{
    private readonly ObservableCollection<SourceConfigRow> _sources = new();
    private readonly ObservableCollection<PythonSourceRow> _pythonRows = new();
    private List<SiteChoice> _allSites = new();
    private SiteChoice? _selectedSite;
    private bool _siteFiltering;
    private bool _siteBusy;
    private SourceConfigRow? _pendingDelete;
    private PythonSourceRow? _pendingPythonDelete;
    private SourceConfigRow? _pendingRename;
    private SourceConfigRow? _activeSourceRow;
    private string _selectedType = "auto";
    private readonly ObservableCollection<LiveSourceRow> _liveRows = new();
    /// <summary>当前页签：vod（点播源）/ live（直播源），对齐 Android 的 SourceKindTab。</summary>
    private string _sourceKind = "vod";

    public SourceConfigPage()
    {
        InitializeComponent();
        // 不再内置任何片源：片源页只显示用户自己接入的订阅。
        // （之前硬塞过一条内置源，删了换 tab 又长回来，纯属噪音。）
        SourceRepeater.ItemsSource = _sources;
        PythonRepeater.ItemsSource = _pythonRows;
        LiveRepeater.ItemsSource = _liveRows;
        Loaded += SourceConfigPage_Loaded;
    }

    private void SourceConfigPage_Loaded(object sender, RoutedEventArgs e)
    {
        TvBoxConfigService.EnsurePythonImportsMigrated();
        RestoreImportedSources();
        RefreshPythonUi();
        RefreshUi();
        SetTypeActive(TypeAuto, true);
        RefreshLiveUi();
        SetSourceKind("vod");
    }

    /// <summary>片源页已收进「设置」：点返回时回到设置页；没有上一页时也回设置。</summary>
    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft });
        }
        else
        {
            App.MainWindow?.NavigateRoot("settings");
        }
    }

    /// <summary>
    /// 把上次导入过的订阅补进源列表。之前这些行只在内存里，应用一重启就消失，
    /// 用户看到的就是「导入过却什么都没留下」。
    /// </summary>
    private void RestoreImportedSources()
    {
        TvBoxConfigService.EnsurePythonImportsMigrated();
        foreach (var item in TvBoxConfigService.LoadImports())
        {
            if (item.Url.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                // 单站 Python 导入已迁出订阅列表；遗漏时也不让它混进普通订阅表
                continue;
            }
            if (_sources.Any(x => string.Equals(x.Address, item.Url, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (!File.Exists(item.CachePath))
            {
                // 不要静默丢掉：用户会以为「保存成功、重启就没了」。保留行并明确提示重新导入。
                _sources.Add(SourceConfigRow.Create(item.Name, "AUTO", "tvbox · 快照丢失", item.Url,
                        false, item.SiteCount, countUnit: "个站点", canSwitchSite: false, cachePath: "")
                    .WithStatus("快照丢失 · 请重新导入", false,
                        count: item.SiteCount, countUnit: "个站点"));
                continue;
            }
            var row = SourceConfigRow.Create(item.Name, "AUTO", "tvbox · 已导入", item.Url,
                true, item.SiteCount, countUnit: "个站点", canSwitchSite: true, cachePath: item.CachePath);
            _sources.Add(row.WithStatus($"已导入 · {item.SiteCount} 个站点", true,
                count: item.SiteCount, countUnit: "个站点", canSwitchSite: true,
                kind: TvBoxConfigService.SnapshotNeedsArt(item.CachePath)
                    ? "tvbox · ftyguard 加固（需 Tinydroid 运行时）"
                    : "tvbox · 已导入"));
        }
    }

    private void RefreshUi()
    {
        // 「使用中」按当前活动快照实时算：默认源没有快照路径，导入源靠 CachePath 对上号。
        var activePath = TvBoxConfigService.CurrentImportPath;
        if (string.IsNullOrWhiteSpace(activePath))
        {
            // 首页启动恢复还没完成时，CurrentImportPath 还是空的；读 active-source.txt
            // 保证重启后打开设置页第一眼就能看到哪个源在“使用中”。
            activePath = TvBoxConfigService.SavedImportPath;
        }
        for (var i = 0; i < _sources.Count; i++)
        {
            var row = _sources[i];
            // 快照路径为空的行（还没导入/快照丢失）不能算“使用中”；
            // 否则关闭当前源后，快照丢失的残留行会自己亮成开启状态。
            var active = !string.IsNullOrWhiteSpace(row.CachePath) &&
                         string.Equals(row.CachePath, activePath, StringComparison.OrdinalIgnoreCase);
            if (row.IsActive != active)
            {
                _sources[i] = row.WithStatus(row.StatusLabel, row.IsHealthy, isActive: active,
                    pending: row.IsPending);
            }
        }

        var real = CatalogStore.Films.FirstOrDefault(x => x.IsReal);
        // 只刷新「当前正在用」的源状态。之前取第一条可切换源，会把别的源的
        // “启用失败”覆盖成当前站点名，看起来像开关状态和状态文案对不上。
        var switchable = _sources.FirstOrDefault(x => x.IsActive && x.CanSwitchSite && !x.IsPending &&
                                                      !string.IsNullOrWhiteSpace(x.CachePath));
        if (real is not null && switchable is not null)
        {
            var expected = real.SourceName;
            if (switchable.StatusLabel != expected)
            {
                var index = _sources.IndexOf(switchable);
                if (index >= 0)
                {
                    _sources[index] = switchable.WithStatus(expected, true,
                        pending: switchable.IsPending);
                }
            }
        }

        var bad = _sources.Count(x => !x.IsHealthy);
        var pythonEnabled = _pythonRows.Count(x => x.Enabled);
        SourceCountText.Text = _sources.Count == 0
            ? (pythonEnabled > 0 ? $"0 个订阅 · {pythonEnabled} 个 Python 源已启用" : "0 个片源")
            : $"{_sources.Count} 个片源 · {bad} 个异常 · {pythonEnabled} 个 Python 源已启用";
        SourceTable.Visibility = _sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SourceEmpty.Visibility = _sources.Count == 0 && pythonEnabled == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        var total = CatalogStore.Films.Count > 0
            ? CatalogStore.Films.Count
            : _sources.Where(x => x.CountUnit != "站").Sum(x => x.Count);
        var stations = _sources.Where(x => x.CountUnit == "站").Sum(x => x.Count);
        RuntimeIndexText.Text = $"{total} 部 · {stations} 站点";
        SourceRepeater.ItemsSource = null;
        SourceRepeater.ItemsSource = _sources;
    }

    /// <summary>刷新独立的 Python 脚本源列表（可同时启用多个，与订阅分开管理）。</summary>
    private void RefreshPythonUi()
    {
        _pythonRows.Clear();
        foreach (var record in TvBoxConfigService.LoadPythonSources())
        {
            _pythonRows.Add(PythonSourceRow.Create(record));
        }
        var total = _pythonRows.Count;
        var enabled = _pythonRows.Count(x => x.Enabled);
        PythonCountText.Text = total == 0
            ? "独立列表 · 不占用订阅位，可同时启用多个"
            : $"共 {total} 个 · 已启用 {enabled} 个，可同时启用并在站点列表自由切换";
        PythonTable.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        PythonEmpty.Visibility = total > 0 ? Visibility.Collapsed : Visibility.Visible;
        PythonRepeater.ItemsSource = null;
        PythonRepeater.ItemsSource = _pythonRows;
    }

    private async void PythonToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button ||
            button.CommandParameter is not PythonSourceRow row)
        {
            return;
        }
        var next = !row.Enabled;
        if (!TvBoxConfigService.SetPythonSourceEnabled(row.Id, next))
        {
            return;
        }
        RefreshPythonUi();
        RefreshUi();
        if (!next && string.Equals(TvBoxConfigService.SelectedKey, row.SiteKey,
                StringComparison.OrdinalIgnoreCase))
        {
            // 停用的是当前正在看的站点：自动换到剩余可用节点，别让首页挂在已停用的站点上
            await ReloadCatalogAfterPythonDisabledAsync();
        }
        App.MainWindow?.ShowStatus(next
            ? $"已启用 Python 源：{row.Name}，可在首页「切换站点」自由切换"
            : $"已停用 Python 源：{row.Name}");
    }

    private void PythonDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not PythonSourceRow row)
        {
            return;
        }
        _pendingPythonDelete = row;
        _pendingDelete = null;
        DeleteMessageText.Text = $"确定移除 Python 脚本源「{row.Name}」？只清理应用内保存的脚本副本，不影响订阅和其它脚本。";
        DeleteModal.Visibility = Visibility.Visible;
    }

    private async Task ReloadCatalogAfterPythonDisabledAsync()
    {
        TvBoxRuntime.Instance.CancelActiveJvmWork("停用 Python 脚本源");
        try
        {
            if (!TvBoxConfigService.HasUsableSource())
            {
                CatalogStore.Reset();
                RefreshUi();
                return;
            }
            var merged = await TvBoxConfigService.LoadAsync();
            var target = merged.Sites.FirstOrDefault();
            if (target is null)
            {
                CatalogStore.Reset();
                RefreshUi();
                return;
            }
            var result = await RealCatalogService.LoadHomeAsync(target.Key);
            CatalogStore.Replace(result.Films, result.Categories, result.ActiveCategoryId,
                result.SiteKey, result.SiteName);
        }
        catch
        {
            CatalogStore.Reset();
        }
        RefreshUi();
    }

    private void OpenAdd_Click(object sender, RoutedEventArgs e)
    {
        SourceNameBox.Text = "";
        SourceAddressBox.Text = "";
        SourceError.Visibility = Visibility.Collapsed;
        _selectedType = "auto";
        SetTypeActive(TypeAuto, true);
        SetTypeActive(TypeCatclaw, false);
        SetTypeActive(TypeMaccms, false);
        SetTypeActive(TypeTvbox, false);
        SourceModal.Visibility = Visibility.Visible;
        SourceAddressBox.Focus(FocusState.Programmatic);
    }

    private async void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!));
            foreach (var ext in new[]
                     {
                         ".json", ".txt", ".py", ".js", ".jar", ".zip",
                         ".m3u", ".m3u8", ".xml", ".conf", ".cfg", ".ini",
                     })
            {
                picker.FileTypeFilter.Add(ext);
            }
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                SourceAddressBox.Text = file.Path;
                if (SourceNameBox.Text.Trim().Length == 0)
                {
                    SourceNameBox.Text = Path.GetFileNameWithoutExtension(file.Name);
                }
            }
        }
        catch (Exception ex)
        {
            SourceError.Text = "打开文件选择器失败：" + ex.Message;
            SourceError.Visibility = Visibility.Visible;
        }
    }

    private void CloseAdd_Click(object sender, RoutedEventArgs e)
    {
        SourceModal.Visibility = Visibility.Collapsed;
    }

    private async void SwitchSite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not SourceConfigRow row || !row.CanSwitchSite)
        {
            return;
        }

        _selectedSite = null;
        _activeSourceRow = row;
        _siteBusy = true;
        SiteSearchBox.Text = "";
        SiteStatusText.Text = "正在读取站点列表…";
        SiteList.ItemsSource = null;
        SiteList.IsEnabled = false;
        UpdateSwitchSiteButtonState();
        SiteModal.Visibility = Visibility.Visible;

        try
        {
            // 每条源读自己的快照：导入的订阅不能借默认配置来列站点
            // （之前切「饭太硬」弹出来的是 104 个木偶站，就是因为这里用了默认配置）。
            var config = string.IsNullOrWhiteSpace(row.CachePath)
                ? await TvBoxConfigService.LoadAsync()
                : await TvBoxConfigService.LoadFromCacheAsync(row.CachePath);
            var currentKey = TvBoxConfigService.SelectedKey;
            var choices = config.Sites
                .Select(site => new SiteChoice
                {
                    Key = site.Key,
                    DisplayName = string.IsNullOrWhiteSpace(site.CleanName) ? site.Key : site.CleanName,
                    Subtitle = $"{site.Key} · {site.ClassName}",
                    IsCurrent = string.Equals(site.Key, currentKey, StringComparison.OrdinalIgnoreCase),
                })
                .ToList();
            // 已启用的 Python 脚本同样并入可切换站点：选站时不需要先找对应订阅
            var seenKeys = new HashSet<string>(choices.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var py in TvBoxConfigService.EnabledPythonSiteConfigs())
            {
                if (!seenKeys.Add(py.Key)) continue;
                choices.Add(new SiteChoice
                {
                    Key = py.Key,
                    DisplayName = string.IsNullOrWhiteSpace(py.CleanName) ? py.Key : py.CleanName,
                    Subtitle = $"{py.Key} · Python 脚本",
                    IsCurrent = string.Equals(py.Key, currentKey, StringComparison.OrdinalIgnoreCase),
                });
            }
            _allSites = choices
                .OrderByDescending(x => x.IsCurrent)
                .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var current = _allSites.FirstOrDefault(x => x.IsCurrent);
            SiteCurrentText.Text = current is null
                ? $"当前未启用这条订阅 · 共 {_allSites.Count} 个站点"
                : $"当前站点：{current.DisplayName} · 共 {_allSites.Count} 个";
            SiteList.IsEnabled = true;
            ApplySiteFilter("");
        }
        catch (Exception ex)
        {
            SiteStatusText.Text = $"读取站点列表失败：{Short(ex.Message)}";
            SiteList.IsEnabled = true;
        }
        finally
        {
            _siteBusy = false;
            UpdateSwitchSiteButtonState();
        }
    }

    private void CloseSite_Click(object sender, RoutedEventArgs e)
    {
        _siteBusy = false;
        SiteModal.Visibility = Visibility.Collapsed;
        SiteProgress.IsActive = false;
        SiteLoadingBar.Visibility = Visibility.Collapsed;
        SiteList.IsEnabled = true;
        SiteSearchBox.IsEnabled = true;
        _selectedSite = null;
    }

    private void UpdateSwitchSiteButtonState()
    {
        SiteProgress.IsActive = _siteBusy;
        SiteLoadingBar.Visibility = _siteBusy ? Visibility.Visible : Visibility.Collapsed;
        SwitchSiteButton.IsEnabled = !_siteBusy && _selectedSite is not null && !_selectedSite.IsCurrent;
    }

    private void SiteSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_siteFiltering)
        {
            ApplySiteFilter(SiteSearchBox.Text);
        }
    }

    private void ApplySiteFilter(string query)
    {
        if (_allSites.Count == 0)
        {
            return;
        }

        _siteFiltering = true;
        try
        {
            var text = query.Trim();
            var filtered = _allSites
                .Where(x => text.Length == 0 ||
                            x.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                            x.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
                .ToList();

            SiteList.ItemsSource = filtered;
            var initial = filtered.FirstOrDefault(x => x.IsCurrent) ?? filtered.FirstOrDefault();
            SiteList.SelectedItem = initial;
            if (initial is not null)
            {
                SiteList.ScrollIntoView(initial);
            }
            _selectedSite = initial;
            UpdateSwitchSiteButtonState();
            SiteStatusText.Text = filtered.Count == 0
                ? "没有匹配的站点，换个关键词试试。"
                : initial is null
                    ? "请选择一个站点。"
                    : initial.IsCurrent
                        ? "当前已是该站点；选择其它站点后切换。"
                        : $"将切换到 {initial.DisplayName}。";
        }
        finally
        {
            _siteFiltering = false;
        }
    }

    private void SiteList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_siteFiltering)
        {
            return;
        }
        _selectedSite = SiteList.SelectedItem as SiteChoice;
        if (_selectedSite is null)
        {
            UpdateSwitchSiteButtonState();
            SiteStatusText.Text = "请选择一个站点。";
            return;
        }
        UpdateSwitchSiteButtonState();
        SiteStatusText.Text = _selectedSite.IsCurrent
            ? "当前已是该站点；选择其它站点后切换。"
            : $"将切换到 {_selectedSite.DisplayName}。";
    }

    private async void SwitchAndLoad_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSite is null || _selectedSite.IsCurrent)
        {
            return;
        }

        var choice = _selectedSite;
        if (_siteBusy)
        {
            return;
        }
        var previousConfig = TvBoxConfigService.CurrentImportPath;
        _siteBusy = true;
        SiteList.IsEnabled = false;
        SiteSearchBox.IsEnabled = false;
        UpdateSwitchSiteButtonState();
        SiteStatusText.Text = $"正在加载 {choice.DisplayName}…";
        TvBoxRuntime.Instance.CancelActiveJvmWork("切换站点");

        try
        {
            // 真正切源：这时候才把这份订阅设成当前片源（只打开面板看一眼不算）。
            if (_activeSourceRow is { CachePath.Length: > 0 })
            {
                await TvBoxConfigService.LoadFromCacheAsync(_activeSourceRow.CachePath, activate: true);
            }

            var result = await RealCatalogService.LoadHomeAsync(choice.Key);
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);

            var row = _activeSourceRow ?? _sources.FirstOrDefault(x => x.CanSwitchSite);
            if (row is not null)
            {
                var index = _sources.IndexOf(row);
                if (index >= 0)
                {
                    _sources[index] = row.WithStatus(result.SiteName, true);
                }
            }

            RefreshUi();
            SiteModal.Visibility = Visibility.Collapsed;
            App.MainWindow?.NavigateRoot("home");
        }
        catch (Exception ex)
        {
            SiteStatusText.Text = $"切换失败：{Short(ex.Message)}";
            // 切换失败就把当前片源还原，别把首页钉在一个装不起来的源上。
            try
            {
                if (!string.IsNullOrWhiteSpace(previousConfig) && File.Exists(previousConfig))
                {
                    await TvBoxConfigService.LoadFromCacheAsync(previousConfig, activate: true);
                }
                else
                {
                    await TvBoxConfigService.LoadAsync(refresh: true);
                }
            }
            catch
            {
            }
        }
        finally
        {
            _siteBusy = false;
            SiteList.IsEnabled = true;
            SiteSearchBox.IsEnabled = true;
            UpdateSwitchSiteButtonState();
        }
    }

    private void Type_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string type)
        {
            return;
        }
        _selectedType = type;
        SetTypeActive(TypeAuto, type == "auto");
        SetTypeActive(TypeCatclaw, type == "catclaw");
        SetTypeActive(TypeMaccms, type == "maccms");
        SetTypeActive(TypeTvbox, type == "tvbox");
    }

    private void SetTypeActive(Button button, bool active)
    {
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var selectedText = (Brush)Application.Current.Resources["SelectedTextBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.Background = active ? selected : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? selectedText : muted;
    }

    // ── 点播源 / 直播源分区 ──────────────────────────────────────

    /// <summary>切换点播源 / 直播源页签。</summary>
    private void SourceKind_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string kind)
        {
            return;
        }
        SetSourceKind(kind);
    }

    private void SetSourceKind(string kind)
    {
        _sourceKind = string.Equals(kind, "live", StringComparison.OrdinalIgnoreCase) ? "live" : "vod";
        var live = _sourceKind == "live";
        VodPanel.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        LivePanel.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        SetTypeActive(TabVod, !live);
        SetTypeActive(TabLive, live);
    }

    /// <summary>按偏好重建直播源列表（活动源 = AppPrefs.LiveApiUrl）。</summary>
    private void RefreshLiveUi()
    {
        var prefs = AppPrefs.Current;
        prefs.SyncLiveUrls();
        var active = (prefs.LiveApiUrl ?? "").Trim();
        _liveRows.Clear();
        foreach (var url in prefs.LiveApiUrls)
        {
            _liveRows.Add(LiveSourceRow.Create(url, string.Equals(url, active, StringComparison.OrdinalIgnoreCase)));
        }
        TabLive.Content = _liveRows.Count > 0 ? $"直播源 {_liveRows.Count}" : "直播源";
        LiveCountText.Text = _liveRows.Count > 0
            ? $"已保存 {_liveRows.Count} 条 · 点「使用」切换"
            : "还没有保存的直播源";
        LiveTable.Visibility = _liveRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LiveEmpty.Visibility = _liveRows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddLive_Click(object sender, RoutedEventArgs e) => AddLiveSource();

    private void LiveUrlBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            AddLiveSource();
        }
    }

    private void AddLiveSource()
    {
        var raw = LiveUrlBox.Text?.Trim() ?? "";
        if (raw.Length == 0)
        {
            ShowLiveError("请输入直播源地址");
            return;
        }
        // 允许 http(s) 与本地文件路径（TXT/M3U 频道表）
        var ok = raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                 || File.Exists(raw);
        if (!ok)
        {
            ShowLiveError("请输入 http(s) 开头的地址，或一个已存在的本地文件路径");
            return;
        }
        var prefs = AppPrefs.Current;
        if (!prefs.LiveApiUrls.Any(x => string.Equals(x, raw, StringComparison.OrdinalIgnoreCase)))
        {
            prefs.LiveApiUrls.Insert(0, raw);
        }
        prefs.LiveApiUrl = raw;
        AppPrefs.Save();
        LiveUrlBox.Text = "";
        LiveError.Visibility = Visibility.Collapsed;
        RefreshLiveUi();
    }

    private void UseLive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not LiveSourceRow row)
        {
            return;
        }
        AppPrefs.Current.LiveApiUrl = row.Address;
        AppPrefs.Save();
        RefreshLiveUi();
    }

    private void DeleteLive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not LiveSourceRow row)
        {
            return;
        }
        var prefs = AppPrefs.Current;
        prefs.LiveApiUrls.RemoveAll(x => string.Equals(x, row.Address, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(prefs.LiveApiUrl, row.Address, StringComparison.OrdinalIgnoreCase))
        {
            prefs.LiveApiUrl = prefs.LiveApiUrls.FirstOrDefault() ?? "";
        }
        AppPrefs.Save();
        RefreshLiveUi();
    }

    private void ShowLiveError(string message)
    {
        LiveError.Text = message;
        LiveError.Foreground = (Brush)Application.Current.Resources["BadBrush"];
        LiveError.Visibility = Visibility.Visible;
    }

    private async void AddSource_Click(object sender, RoutedEventArgs e)
    {
        var address = SourceAddressBox.Text.Trim();
        if (address.Length == 0)
        {
            SourceError.Visibility = Visibility.Visible;
            return;
        }
        var localPath = TvBoxConfigService.TryNormalizeLocalSourcePath(address);
        if (localPath is null &&
            !address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            SourceError.Text = "地址要以 http(s):// 开头，或选择一个存在的本地文件";
            SourceError.Visibility = Visibility.Visible;
            return;
        }
        if (localPath is not null)
        {
            address = localPath;
        }
        SourceError.Visibility = Visibility.Collapsed;
        if (_sources.Any(x => string.Equals(x.Address, address, StringComparison.OrdinalIgnoreCase)))
        {
            SourceError.Text = "这个地址已经在片源列表里了，直接点它右边的检测/切换站点";
            SourceError.Visibility = Visibility.Visible;
            return;
        }
        var name = SourceNameBox.Text.Trim();
        if (name.Length == 0)
        {
            name = TvBoxConfigService.SuggestName(address);
            SourceNameBox.Text = name;
        }
        var mark = _selectedType switch
        {
            "catclaw" => "CAT",
            "maccms" => "MAC",
            "tvbox" => "TVX",
            _ => "AUTO",
        };
        var kind = _selectedType switch
        {
            "catclaw" => "catclaw v1 · 待检测",
            "maccms" => "maccms v10 · 待检测",
            "tvbox" => "tvbox · 待检测",
            _ => "auto · 待识别",
        };

        var row = SourceConfigRow.Create(name, mark, kind, address, true, 0, pending: true);
        _sources.Add(row);
        SourceModal.Visibility = Visibility.Collapsed;
        RefreshUi();

        // 接入即导入：之前「接入片源」只往列表里加一行待检测，用户还要再点一次小图标，
        // 看起来就像「导入失败 / 0 部」。这里直接把订阅拉下来解析并落盘。
        // RefreshUi 会用 WithStatus 换掉行对象，所以这里不能拿旧引用找下标，
        // 否则 IndexOf 返回 -1、导入直接静默跳过，界面永远停在「待检测 / 0 部」。
        var index = -1;
        for (var i = 0; i < _sources.Count; i++)
        {
            if (string.Equals(_sources[i].Address, address, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
        {
            return;
        }
        row = _sources[index];
        _sources[index] = row.WithStatus("导入中", true, pending: true);
        RefreshUi();
        try
        {
            var config = await TvBoxConfigService.LoadFromUrlAsync(address, name);
            if (config.Sites.Count == 1 && PythonSpiderRuntime.IsPythonSite(config.Sites[0]) &&
                TvBoxConfigService.TryMigrateImportedPythonSource(address))
            {
                // 独立 Python 脚本走单独列表，不再作为一条订阅留在片源表里
                var pendingRow = _sources.FirstOrDefault(x =>
                    string.Equals(x.Address, address, StringComparison.OrdinalIgnoreCase));
                if (pendingRow is not null)
                {
                    _sources.Remove(pendingRow);
                }
                RefreshPythonUi();
                RefreshUi();
                App.MainWindow?.ShowStatus($"已添加并启用 Python 脚本源：{name}，可在站点列表自由切换");
                return;
            }
            var usability = TvBoxConfigService.GuardBlockedReason(config);
            var label = $"已导入 · {config.Sites.Count} 个站点";
            var saved = TvBoxConfigService.LoadImports()
                .FirstOrDefault(x => string.Equals(x.Url, address, StringComparison.OrdinalIgnoreCase));
            _sources[index] = row.WithStatus(label, true,
                count: config.Sites.Count, countUnit: "个站点", canSwitchSite: true,
                cachePath: saved?.CachePath ?? "",
                kind: usability is not null
                    ? "tvbox · ftyguard 加固（需 Tinydroid 运行时）"
                    : config.Sites.Any(PythonSpiderRuntime.IsPythonSite)
                        ? "python · 已导入"
                        : "tvbox · 已导入");
        }
        catch (Exception ex)
        {
            TvBoxConfigService.LogImportFailure(address, ex);
            _sources[index] = row.WithStatus($"失败：{Short(ex.Message)}", false);
        }
        RefreshUi();
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not SourceConfigRow row)
        {
            return;
        }
        var index = _sources.IndexOf(row);
        if (index < 0)
        {
            return;
        }
        _sources[index] = row.WithStatus("检测中", true, pending: true);
        RefreshUi();
        try
        {
            // 订阅可能是「封面图 + 图片尾部 base64 配置」，不能只按纯 JSON 判断，必须走 decoder。
            var config = await TvBoxConfigService.LoadFromUrlAsync(row.Address, row.Name);
            if (config.Sites.Count == 1 && PythonSpiderRuntime.IsPythonSite(config.Sites[0]) &&
                TvBoxConfigService.TryMigrateImportedPythonSource(row.Address))
            {
                _sources.Remove(row);
                RefreshPythonUi();
                RefreshUi();
                App.MainWindow?.ShowStatus($"已添加并启用 Python 脚本源：{row.Name}");
                return;
            }
            var saved = TvBoxConfigService.LoadImports()
                .FirstOrDefault(x => string.Equals(x.Url, row.Address, StringComparison.OrdinalIgnoreCase));
            var usability = TvBoxConfigService.GuardBlockedReason(config);
            _sources[index] = row.WithStatus(
                $"已导入 · {config.Sites.Count} 个站点", true,
                count: config.Sites.Count, countUnit: "个站点", canSwitchSite: true,
                cachePath: saved?.CachePath ?? "",
                kind: usability is null ? "tvbox · 已导入" : "tvbox · ftyguard 加固（需 Tinydroid 运行时）");
        }
        catch (Exception ex)
        {
            TvBoxConfigService.LogImportFailure(row.Address, ex);
            _sources[index] = row.WithStatus($"失败：{Short(ex.Message)}", false);
        }
        RefreshUi();
    }

    private static string Short(string message) => message.Length > 28 ? message[..28] + "…" : message;

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not SourceConfigRow row)
        {
            return;
        }
        _pendingRename = row;
        RenameBox.Text = row.Name;
        RenameError.Visibility = Visibility.Collapsed;
        RenameModal.Visibility = Visibility.Visible;
        RenameBox.Focus(FocusState.Programmatic);
        RenameBox.SelectAll();
    }

    private void CloseRename_Click(object sender, RoutedEventArgs e)
    {
        RenameModal.Visibility = Visibility.Collapsed;
        _pendingRename = null;
    }

    private void ConfirmRename_Click(object sender, RoutedEventArgs e)
    {
        var pending = _pendingRename;
        if (pending is null)
        {
            return;
        }
        var name = RenameBox.Text.Trim();
        if (name.Length == 0)
        {
            RenameError.Text = "请输入订阅名称";
            RenameError.Visibility = Visibility.Visible;
            return;
        }
        if (name.Length > 60)
        {
            name = name[..60];
        }
        var target = _sources.FirstOrDefault(x =>
            string.Equals(x.Address, pending.Address, StringComparison.OrdinalIgnoreCase));
        if (target is null || !TvBoxConfigService.RenameImported(target.Address, name))
        {
            RenameError.Text = "保存失败，请重试";
            RenameError.Visibility = Visibility.Visible;
            return;
        }
        var index = _sources.IndexOf(target);
        if (index >= 0)
        {
            _sources[index] = target.WithStatus(target.StatusLabel, target.IsHealthy, name: name,
                pending: target.IsPending);
        }
        _pendingRename = null;
        RenameModal.Visibility = Visibility.Collapsed;
        RefreshUi();
        App.MainWindow?.ShowStatus("订阅名称已更新");
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not SourceConfigRow row)
        {
            return;
        }
        _pendingDelete = row;
        DeleteMessageText.Text = $"确定移除「{row.Name}」？本地观看记录不会受影响，之后可以重新接入。";
        DeleteModal.Visibility = Visibility.Visible;
    }

    private void CloseDelete_Click(object sender, RoutedEventArgs e)
    {
        DeleteModal.Visibility = Visibility.Collapsed;
        _pendingDelete = null;
        _pendingPythonDelete = null;
    }

    private void ConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingPythonDelete is not null)
        {
            var py = _pendingPythonDelete;
            _pendingPythonDelete = null;
            var wasCurrent = string.Equals(TvBoxConfigService.SelectedKey, py.SiteKey,
                StringComparison.OrdinalIgnoreCase);
            TvBoxConfigService.RemovePythonSource(py.Id);
            DeleteModal.Visibility = Visibility.Collapsed;
            RefreshPythonUi();
            RefreshUi();
            if (wasCurrent)
            {
                _ = ReloadCatalogAfterPythonDisabledAsync();
            }
            App.MainWindow?.ShowStatus($"已移除 Python 源：{py.Name}");
            return;
        }
        if (_pendingDelete is not null)
        {
            // 行对象会在每次刷新状态时被换成一个新副本，这里不能只按引用删，
            // 否则 ObservableCollection.Remove 静默失败——用户看到的就是「点了移除没反应」。
            var target = _sources.FirstOrDefault(x => ReferenceEquals(x, _pendingDelete))
                         ?? _sources.FirstOrDefault(x => string.Equals(x.Address, _pendingDelete.Address,
                             StringComparison.OrdinalIgnoreCase));
            var activePath = TvBoxConfigService.CurrentImportPath;
            if (string.IsNullOrWhiteSpace(activePath))
            {
                activePath = TvBoxConfigService.SavedImportPath;
            }
            var wasActive = _pendingDelete.CachePath.Length > 0 &&
                            string.Equals(_pendingDelete.CachePath, activePath,
                                StringComparison.OrdinalIgnoreCase);
            if (target is not null)
            {
                _sources.Remove(target);
            }
            // 导入过的订阅连着它的快照一起摘掉，否则重启又会自己长回来
            if (!string.IsNullOrWhiteSpace(_pendingDelete.CachePath))
            {
                TvBoxConfigService.RemoveImported(_pendingDelete.Address);
                try
                {
                    File.Delete(_pendingDelete.CachePath);
                }
                catch
                {
                }
            }
            // 删掉的是当前正在用的源：换到剩下任意一条能用的源，别让首页还挂在已删除的快照上。
            if (wasActive)
            {
                _ = FallbackAfterDeleteAsync();
            }
        }
        _pendingDelete = null;
        DeleteModal.Visibility = Visibility.Collapsed;
        RefreshUi();
    }

    private async Task FallbackAfterDeleteAsync()
    {
        var next = _sources.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.CachePath));
        if (next is not null)
        {
            await ActivateRowAsync(next, navigate: false);
            return;
        }
        // 没有可回退的源了：必须清掉当前活动源，否则首页还挂着已删除的快照。
        TvBoxConfigService.DeactivateCurrentSource();
        CatalogStore.Reset();
        RefreshUi();
    }

    /// <summary>
    /// 每行一个「启用」：不用再进「切换站点」面板点两步，直接把这份订阅设成当前片源。
    /// 启用成功后跳回片库，首页就是这条源的内容。
    /// </summary>
    private async void Activate_Click(object sender, RoutedEventArgs e)
    {
        // ToggleButton 不是 Button，必须按 ButtonBase 取 CommandParameter，
        // 否则胶囊开关点了只会自己翻一下、什么都不发生。
        if (sender is not Microsoft.UI.Xaml.Controls.Primitives.ButtonBase button ||
            button.CommandParameter is not SourceConfigRow row)
        {
            return;
        }
        if (row.IsPending || _sources.Any(x => x.IsPending))
        {
            return;
        }
        // 开关已经是「开」的那一行：再次点击表示关闭当前片源。
        if (row.IsActive)
        {
            DeactivateRow(row);
            return;
        }
        await ActivateRowAsync(row, navigate: true);
    }

    /// <summary>
    /// 关闭当前片源。之前这里只 RefreshUi，用户点开关只会看到它弹回去，像按钮坏了一样。
    /// </summary>
    private void DeactivateRow(SourceConfigRow row)
    {
        if (row.IsPending)
        {
            return;
        }
        var index = _sources.IndexOf(row);
        if (index < 0)
        {
            return;
        }
        TvBoxConfigService.DeactivateCurrentSource();
        CatalogStore.Reset();
        _sources[index] = row.WithStatus("已停用", true, isActive: false);
        RefreshUi();
        App.MainWindow?.ShowStatus("已关闭当前片源");
    }

    private async Task ActivateRowAsync(SourceConfigRow row, bool navigate)
    {
        var index = _sources.IndexOf(row);
        if (index < 0)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(row.CachePath) || !File.Exists(row.CachePath))
        {
            _sources[index] = row.WithStatus("快照丢失 · 请重新导入", false, isActive: false);
            RefreshUi();
            return;
        }
        // 激活失败要把原来能用的源恢复回来，否则当前片源会停在一个已经坏掉的快照上。
        var previousPath = TvBoxConfigService.CurrentImportPath;
        if (string.IsNullOrWhiteSpace(previousPath))
        {
            previousPath = TvBoxConfigService.SavedImportPath;
        }
        _sources[index] = row.WithStatus("启用中…", true, pending: true);
        RefreshUi();
        TvBoxRuntime.Instance.CancelActiveJvmWork("启用片源");
        try
        {
            RealHomeResult result;
            if (string.IsNullOrWhiteSpace(row.CachePath))
            {
                await TvBoxConfigService.LoadAsync(refresh: true);
                result = await RealCatalogService.LoadHomeAsync(null);
            }
            else
            {
                var doc = await TvBoxConfigService.LoadFromCacheAsync(row.CachePath, activate: true);
                // 必须在含已启用 Python 脚本站点的合并配置里找当前选中项，
                // 否则当前正好是 Python 站点时会被误判成不存在而重置成第一个订阅站点。
                var merged = await TvBoxConfigService.LoadAsync();
                var key = merged.Sites.Any(x => string.Equals(x.Key, TvBoxConfigService.SelectedKey,
                              StringComparison.OrdinalIgnoreCase))
                    ? TvBoxConfigService.SelectedKey
                    : merged.Sites.FirstOrDefault()?.Key ?? doc.Sites[0].Key;
                TvBoxConfigService.SelectedKey = key;
                result = await RealCatalogService.LoadHomeAsync(key);
            }
            CatalogStore.Replace(result.Films, result.Categories, result.ActiveCategoryId,
                result.SiteKey, result.SiteName);
            _sources[index] = row.WithStatus(result.SiteName, true);
            RefreshUi();
            if (navigate)
            {
                App.MainWindow?.NavigateRoot("home");
            }
        }
        catch (Exception ex)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(previousPath) && File.Exists(previousPath))
                {
                    await TvBoxConfigService.LoadFromCacheAsync(previousPath, activate: true);
                }
                else
                {
                    TvBoxConfigService.DeactivateCurrentSource();
                    CatalogStore.Reset();
                }
            }
            catch
            {
                TvBoxConfigService.DeactivateCurrentSource();
                CatalogStore.Reset();
            }
            _sources[index] = row.WithStatus($"启用失败：{Short(ex.Message)}", false, isActive: false);
            RefreshUi();
        }
    }

    private async void RecheckAll_Click(object sender, RoutedEventArgs e)
    {
        SourceCountText.Text = "检测中…";
        await Task.Delay(600);
        RefreshUi();
    }
}

public sealed class SourceConfigRow
{
    private SourceConfigRow()
    {
    }

    public string Name { get; private set; } = "";
    public string Mark { get; private set; } = "";
    public string KindText { get; private set; } = "";
    public string Address { get; private set; } = "";
    /// <summary>这条源自己的订阅快照（导入后落盘）；空串表示没有导入过。</summary>
    public string CachePath { get; private set; } = "";
    public bool IsHealthy { get; private set; }
    /// <summary>这份订阅是不是当前正在用的片源（对比当前活动快照路径）。</summary>
    public bool IsActive { get; private set; }
    /// <summary>正在启用 / 检测 / 导入（行内显示等待转圈）。</summary>
    public bool IsPending { get; private set; }
    public string ActivateLabel => IsPending ? "启用中…" : IsActive ? "使用中" : "启用";
    public Brush ActivateBrush => IsPending || IsActive
        ? (Brush)Application.Current.Resources["AccentBrush"]
        : (Brush)Application.Current.Resources["MutedBrush"];
    public Visibility PendingVisibility => IsPending ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SwitchVisibility => IsPending ? Visibility.Collapsed : Visibility.Visible;
    public bool CanActivate => !IsPending;
    public Brush ToggleTrackBrush => IsActive
        ? (Brush)Application.Current.Resources["AccentBrush"]
        : (Brush)Application.Current.Resources["Surface2Brush"];
    public Brush ToggleThumbBrush => IsActive
        ? (Brush)Application.Current.Resources["DarkInkBrush"]
        : (Brush)Application.Current.Resources["MutedBrush"];
    public Thickness ToggleThumbMargin => IsActive
        ? new Thickness(20, 0, 0, 0)
        : new Thickness(4, 0, 0, 0);
    public int Count { get; private set; }
    public string CountUnit { get; private set; } = "部";
    public bool CanSwitchSite { get; private set; }
    public Visibility SiteSwitchVisibility => CanSwitchSite ? Visibility.Visible : Visibility.Collapsed;
    public string StatusLabel { get; private set; } = "";
    public Brush StatusBrush { get; private set; } = null!;
    public string CountText => $"{Count} {CountUnit}";

    public static SourceConfigRow Create(string name, string mark, string kind, string address,
        bool healthy, int count, bool pending = false, string countUnit = "部", bool canSwitchSite = false,
        string cachePath = "", bool isActive = false)
    {
        var row = new SourceConfigRow
        {
            Name = name,
            Mark = mark,
            KindText = kind,
            Address = address,
            Count = count,
            CountUnit = countUnit,
            CanSwitchSite = canSwitchSite,
            CachePath = cachePath,
            IsActive = isActive,
        };
        row.SetStatus(pending ? "待检测" : healthy ? "已连接" : "连接失败", healthy, pending);
        return row;
    }

    public SourceConfigRow WithStatus(string label, bool healthy, bool pending = false,
        int? count = null, string? countUnit = null, bool? canSwitchSite = null, string? cachePath = null,
        string? kind = null, bool? isActive = null, string? name = null)
    {
        var copy = new SourceConfigRow
        {
            Name = name ?? Name,
            Mark = Mark,
            KindText = kind ?? KindText,
            Address = Address,
            Count = count ?? Count,
            CountUnit = countUnit ?? CountUnit,
            CanSwitchSite = canSwitchSite ?? CanSwitchSite,
            CachePath = cachePath ?? CachePath,
            IsActive = isActive ?? IsActive,
            IsPending = IsPending,
        };
        copy.SetStatus(label, healthy, pending);
        return copy;
    }

    private void SetStatus(string label, bool healthy, bool pending)
    {
        StatusLabel = label;
        IsHealthy = healthy;
        IsPending = pending;
        StatusBrush = pending
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : healthy
                ? (Brush)Application.Current.Resources["OkBrush"]
                : (Brush)Application.Current.Resources["BadBrush"];
    }
}

/// <summary>直播源列表的一行（对齐 Android 的直播源条目：地址 + 是否使用中）。</summary>
/// <summary>源配置页「Python 脚本源」独立列表的一行。</summary>
public sealed class PythonSourceRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ScriptPath { get; init; } = "";
    public string SiteKey { get; init; } = "";
    public bool Enabled { get; init; }
    public string PathText => ScriptPath;
    public string ToggleLabel => Enabled ? "已启用" : "启用";
    public Brush ToggleBrush => Enabled
        ? (Brush)Application.Current.Resources["AccentBrush"]
        : (Brush)Application.Current.Resources["MutedBrush"];

    public static PythonSourceRow Create(TvBoxConfigService.PythonSourceRecord record) => new()
    {
        Id = record.Id,
        Name = record.Name,
        ScriptPath = record.ScriptPath,
        SiteKey = "local_py_" + record.Id,
        Enabled = record.Enabled,
    };
}

public sealed class LiveSourceRow
{
    private LiveSourceRow()
    {
    }

    public string Address { get; private set; } = "";
    /// <summary>主标题：主机名或文件名（本地 TXT/M3U 用文件名）。</summary>
    public string Host { get; private set; } = "";
    public bool IsActive { get; private set; }
    public string StatusLabel => IsActive ? "使用中" : "";
    public Brush StatusBrush => IsActive
        ? (Brush)Application.Current.Resources["OkBrush"]
        : (Brush)Application.Current.Resources["MutedBrush"];
    /// <summary>活动行不需要「使用」按钮，避免点了没反应。</summary>
    public string ActionLabel => IsActive ? "已使用" : "使用";

    public static LiveSourceRow Create(string address, bool active)
    {
        var label = address;
        try
        {
            if (address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                label = new Uri(address).Host;
            }
            else
            {
                label = System.IO.Path.GetFileName(address);
            }
        }
        catch
        {
            // 解析失败就用原地址当标题，不让一条坏地址把整页搞崩
        }
        return new LiveSourceRow
        {
            Address = address,
            Host = string.IsNullOrWhiteSpace(label) ? address : label,
            IsActive = active,
        };
    }
}

public sealed class SiteChoice
{
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public bool IsCurrent { get; init; }
    public string CurrentLabel => IsCurrent ? "当前" : "";
    public string Label => IsCurrent ? $"{DisplayName}  · 当前" : DisplayName;
}
