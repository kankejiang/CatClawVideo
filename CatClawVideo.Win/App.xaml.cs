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
        MainWindow.Activate();
    }
}
