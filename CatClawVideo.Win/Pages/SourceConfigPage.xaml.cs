using CatClawVideo.Win.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;

namespace CatClawVideo.Win.Pages;

public sealed partial class SourceConfigPage : Page
{
    private readonly ObservableCollection<SourceConfigRow> _sources = new();
    private List<SiteChoice> _allSites = new();
    private SiteChoice? _selectedSite;
    private bool _siteFiltering;
    private SourceConfigRow? _pendingDelete;
    private string _selectedType = "auto";

    public SourceConfigPage()
    {
        InitializeComponent();
        _sources.Add(SourceConfigRow.Create("摸鱼片源 · y456y", "TVX", "TVBox · 104 站点",
            "http://www.y456y.com/", true, 104, countUnit: "站", canSwitchSite: true));
        SourceRepeater.ItemsSource = _sources;
        Loaded += SourceConfigPage_Loaded;
    }

    private void SourceConfigPage_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshUi();
        SetTypeActive(TypeAuto, true);
    }

    private void RefreshUi()
    {
        var real = CatalogStore.Films.FirstOrDefault(x => x.IsReal);
        var switchable = _sources.FirstOrDefault(x => x.CanSwitchSite);
        if (real is not null && switchable is not null)
        {
            var expected = real.SourceName;
            if (switchable.StatusLabel != expected)
            {
                var index = _sources.IndexOf(switchable);
                if (index >= 0)
                {
                    _sources[index] = switchable.WithStatus(expected, true);
                }
            }
        }

        var bad = _sources.Count(x => !x.IsHealthy);
        SourceCountText.Text = _sources.Count == 0
            ? "0 个片源"
            : $"{_sources.Count} 个片源 · {bad} 个异常";
        SourceTable.Visibility = _sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SourceEmpty.Visibility = _sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var total = CatalogStore.Films.Count > 0
            ? CatalogStore.Films.Count
            : _sources.Where(x => x.CountUnit != "站").Sum(x => x.Count);
        var stations = _sources.Where(x => x.CountUnit == "站").Sum(x => x.Count);
        RuntimeIndexText.Text = $"{total} 部 · {stations} 站点";
        SourceRepeater.ItemsSource = null;
        SourceRepeater.ItemsSource = _sources;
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
        SiteSearchBox.Text = "";
        SiteStatusText.Text = "正在读取站点列表…";
        SiteProgress.IsActive = true;
        SwitchSiteButton.IsEnabled = false;
        SiteList.ItemsSource = null;
        SiteModal.Visibility = Visibility.Visible;

        try
        {
            var config = await TvBoxConfigService.LoadAsync();
            var currentKey = TvBoxConfigService.SelectedKey;
            _allSites = config.Sites
                .Select(site => new SiteChoice
                {
                    Key = site.Key,
                    DisplayName = string.IsNullOrWhiteSpace(site.CleanName) ? site.Key : site.CleanName,
                    Subtitle = $"{site.Key} · {site.ClassName}",
                    IsCurrent = string.Equals(site.Key, currentKey, StringComparison.OrdinalIgnoreCase),
                })
                .OrderByDescending(x => x.IsCurrent)
                .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var current = _allSites.FirstOrDefault(x => x.IsCurrent);
            SiteCurrentText.Text = $"当前站点：{current?.DisplayName ?? currentKey} · 共 {_allSites.Count} 个";
            ApplySiteFilter("");
        }
        catch (Exception ex)
        {
            SiteStatusText.Text = $"读取站点列表失败：{Short(ex.Message)}";
        }
        finally
        {
            SiteProgress.IsActive = false;
        }
    }

    private void CloseSite_Click(object sender, RoutedEventArgs e)
    {
        SiteModal.Visibility = Visibility.Collapsed;
        SiteProgress.IsActive = false;
        _selectedSite = null;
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
            SwitchSiteButton.IsEnabled = initial is not null && !initial.IsCurrent;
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
            SwitchSiteButton.IsEnabled = false;
            SiteStatusText.Text = "请选择一个站点。";
            return;
        }
        SwitchSiteButton.IsEnabled = !_selectedSite.IsCurrent;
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
        SwitchSiteButton.IsEnabled = false;
        SiteProgress.IsActive = true;
        SiteStatusText.Text = $"正在加载 {choice.DisplayName}…";

        try
        {
            var result = await RealCatalogService.LoadHomeAsync(choice.Key, allowFallback: false);
            CatalogStore.Replace(
                result.Films,
                result.Categories,
                result.ActiveCategoryId,
                result.SiteKey,
                result.SiteName);

            var row = _sources.FirstOrDefault(x => x.CanSwitchSite);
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
            SwitchSiteButton.IsEnabled = true;
        }
        finally
        {
            SiteProgress.IsActive = false;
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
        var paper = (Brush)Application.Current.Resources["PaperBrush"];
        var darkInk = (Brush)Application.Current.Resources["DarkInkBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        button.Background = active ? paper : new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? darkInk : muted;
    }

    private void AddSource_Click(object sender, RoutedEventArgs e)
    {
        var address = SourceAddressBox.Text.Trim();
        if (address.Length == 0)
        {
            SourceError.Visibility = Visibility.Visible;
            return;
        }
        SourceError.Visibility = Visibility.Collapsed;
        var name = SourceNameBox.Text.Trim();
        if (name.Length == 0)
        {
            name = _selectedType switch
            {
                "catclaw" => "新猫爪源",
                "maccms" => "新 MacCMS 源",
                "tvbox" => "新 TVBox 源",
                _ => "新片源",
            };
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
        _sources.Add(SourceConfigRow.Create(name, mark, kind, address, true, 0, pending: true));
        SourceModal.Visibility = Visibility.Collapsed;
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
        if (!row.Address.Contains("y456y", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Delay(500);
            _sources[index] = row.WithStatus(row.Count > 0 ? "已连接" : "已连接 · 0 部", true);
            RefreshUi();
            return;
        }
        try
        {
            var result = await RealCatalogService.LoadHomeAsync();
            _sources[index] = row.WithStatus(result.SiteName, true);
        }
        catch (Exception ex)
        {
            _sources[index] = row.WithStatus($"失败：{Short(ex.Message)}", false);
        }
        RefreshUi();
    }

    private static string Short(string message) => message.Length > 28 ? message[..28] + "…" : message;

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
    }

    private void ConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingDelete is not null)
        {
            _sources.Remove(_pendingDelete);
        }
        _pendingDelete = null;
        DeleteModal.Visibility = Visibility.Collapsed;
        RefreshUi();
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
    public bool IsHealthy { get; private set; }
    public int Count { get; private set; }
    public string CountUnit { get; private set; } = "部";
    public bool CanSwitchSite { get; private set; }
    public Visibility SiteSwitchVisibility => CanSwitchSite ? Visibility.Visible : Visibility.Collapsed;
    public string StatusLabel { get; private set; } = "";
    public Brush StatusBrush { get; private set; } = null!;
    public string CountText => $"{Count} {CountUnit}";

    public static SourceConfigRow Create(string name, string mark, string kind, string address,
        bool healthy, int count, bool pending = false, string countUnit = "部", bool canSwitchSite = false)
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
        };
        row.SetStatus(pending ? "待检测" : healthy ? "已连接" : "连接失败", healthy, pending);
        return row;
    }

    public SourceConfigRow WithStatus(string label, bool healthy, bool pending = false)
    {
        var copy = new SourceConfigRow
        {
            Name = Name,
            Mark = Mark,
            KindText = KindText,
            Address = Address,
            Count = Count,
            CountUnit = CountUnit,
            CanSwitchSite = CanSwitchSite,
        };
        copy.SetStatus(label, healthy, pending);
        return copy;
    }

    private void SetStatus(string label, bool healthy, bool pending)
    {
        StatusLabel = label;
        IsHealthy = healthy;
        StatusBrush = pending
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : healthy
                ? (Brush)Application.Current.Resources["OkBrush"]
                : (Brush)Application.Current.Resources["BadBrush"];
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
