using CatClawVideo.Win.Services;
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
        // CatClawVideo.exe --selftest：只跑纯逻辑自检，不开窗口，用退出码表示成败。
        // 给「改了解析器/ASS/备份之后要一条命令回归」用，不进发布流程。
        var commandLine = Environment.GetCommandLineArgs();
        if (commandLine.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            // 必须丢到线程池跑：自检里调用的异步服务会捕获 UI 同步上下文，
            // 在 UI 线程上 .GetResult() 会自己锁死自己（实测直接挂住不返回）。
            var failed = Task.Run(() => SelfTest.Run()).GetAwaiter().GetResult();
            try
            {
                Console.Out.Write(File.ReadAllText(SelfTest.ReportPath));
            }
            catch
            {
            }
            Environment.Exit(failed == 0 ? 0 : 1);
            return;
        }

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
