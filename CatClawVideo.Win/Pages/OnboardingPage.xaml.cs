using CatClawVideo.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CatClawVideo.Win.Pages;

/// <summary>
/// 首次启动向导：欢迎 → 填订阅地址 → 完成。
/// <para>触发条件见 <see cref="App"/> 启动逻辑：<c>!FirstRunDone</c> 且一条导入订阅都没有。
/// 目的是把「下载完不知道下一步干什么」变成三步填完就能看片。</para>
/// </summary>
public sealed partial class OnboardingPage : Page
{
    private int _step = 1;
    private int _importedSites;
    private string _importedName = "";

    public OnboardingPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            UrlBox.Focus(FocusState.Programmatic);
        };
    }

    private void SetStep(int step)
    {
        _step = step;
        Step1.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        if (step == 2)
        {
            UrlBox.Focus(FocusState.Programmatic);
        }
    }

    private void Start_Click(object sender, RoutedEventArgs e) => SetStep(2);

    private void Back_Click(object sender, RoutedEventArgs e) => SetStep(1);

    private void Again_Click(object sender, RoutedEventArgs e)
    {
        UrlBox.Text = "";
        NameBox.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
        ImportStatus.Text = "";
        SetStep(2);
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => App.MainWindow?.FinishOnboarding();

    private void Finish_Click(object sender, RoutedEventArgs e) => App.MainWindow?.FinishOnboarding();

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
                ? "已经写入本机快照。进入片库就能看到这个源的内容；想换源随时去「片源」页。"
                : $"已导入，其中部分站点是加固包：{guarded}";
            SetStep(3);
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

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
