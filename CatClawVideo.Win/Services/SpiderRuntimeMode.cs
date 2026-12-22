namespace CatClawVideo.Win.Services;

/// <summary>
/// 片源 spider 的两种运行方案：
/// <list type="bullet">
/// <item><description><see cref="Lite"/>：轻量方案 —— 桌面 JVM + dex2jar 直接跑普通 jar 源，不需要虚拟机；</description></item>
/// <item><description><see cref="VirtualMachine"/>：虚拟机方案 —— QEMU 里的 Android 13 ART，能解壳 ftyguard 加固源，
/// 运行时（QemuGuest，约 350 MB）按需下载。</description></item>
/// </list>
/// </summary>
public static class SpiderRuntimeMode
{
    public const string Lite = "lite";

    public const string VirtualMachine = "vm";

    public static bool UsesVirtualMachine => Current == VirtualMachine;

    /// <summary>
    /// 当前生效方案：优先读取用户保存的选择；旧版本 prefs 没有这个字段时按机器上是否已有虚拟机运行时推断
    /// （有则保持原来的虚拟机方案，否则落到轻量方案）。
    /// </summary>
    public static string Current
    {
        get
        {
            var saved = AppPrefs.Current.SpiderRuntime;
            if (saved == Lite || saved == VirtualMachine)
            {
                return saved;
            }
            return QemuRuntimeService.ResolveRuntimeDir() is not null ? VirtualMachine : Lite;
        }
    }

    public static string DisplayName(string mode)
        => mode == VirtualMachine ? "虚拟机方案" : "轻量方案";

    /// <summary>给定方案与本机运行时是否就绪，是否应该提前在后台启动 ART 虚拟机（预热）。</summary>
    public static bool ShouldPrewarm(string mode, bool runtimeInstalled)
        => mode == VirtualMachine && runtimeInstalled;

    public static void Set(string mode)
    {
        AppPrefs.Current.SpiderRuntime = mode == VirtualMachine ? VirtualMachine : Lite;
        AppPrefs.Save();
    }
}
