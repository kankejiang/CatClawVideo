namespace CatClawVideo.Win.Services;

/// <summary>
/// 片源 spider 运行方案：统一使用 Tinydroid（单进程 Android 11 兼容层，arm64-v8a）。
/// 旧的「轻量方案 / 虚拟机方案」已移除；旧 prefs 里的 lite / vm 自动迁移到 tinydroid。
/// </summary>
public static class SpiderRuntimeMode
{
    public const string Tinydroid = "tinydroid";

    public static string Current => Tinydroid;

    public static bool UsesArtBridge => true;

    public static bool UsesTinydroid => true;

    public static string DisplayName(string mode) => "Tinydroid 方案";

    /// <summary>运行时是否已安装。</summary>
    public static bool IsRuntimeInstalled(string mode) => TinydroidRuntimeService.IsInstalled;

    public static void Set(string mode)
    {
        AppPrefs.Current.SpiderRuntime = Tinydroid;
        AppPrefs.Save();
    }
}
