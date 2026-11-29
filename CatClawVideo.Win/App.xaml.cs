using Microsoft.UI.Xaml;

namespace CatClawVideo.Win;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Closed += (_, _) =>
        {
            try { CatClawVideo.Win.Services.TvBoxRuntime.Instance.Dispose(); } catch { }
        };
        // 原生设置项（FishConfig / FishDrive / Bili / 系统设置）的对话框事件从这里接管。
        CatClawVideo.Win.Services.SpiderUiHost.Initialize();
        MainWindow.Activate();
    }
}
