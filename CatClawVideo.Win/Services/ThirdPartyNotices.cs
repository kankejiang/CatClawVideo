namespace CatClawVideo.Win.Services;

public sealed record ThirdPartyComponent(
    string Name,
    string Version,
    string License,
    string Url,
    string Usage);

/// <summary>
/// 关于页「开源许可」清单（与 Android 版同一组主要开源组件）。
/// 完整第三方声明（含打包的受限二进制组件）见仓库 THIRD-PARTY-NOTICES.md。
/// </summary>
public static class ThirdPartyNotices
{
    public static IReadOnlyList<ThirdPartyComponent> Components { get; } = new[]
    {
        new ThirdPartyComponent("WinUI 3 / Windows App SDK", "2.7.0", "MIT",
            "https://github.com/microsoft/WindowsAppSDK", "Windows 原生界面与自包含运行时"),
        new ThirdPartyComponent("libmpv / mpv", "随发行包", "GPL-2.0-or-later",
            "https://github.com/mpv-player/mpv", "本地视频、直播与音乐播放内核"),
        new ThirdPartyComponent("FFmpeg", "随 mpv 分发", "LGPL / GPL",
            "https://ffmpeg.org/", "音视频解码与封装"),
        new ThirdPartyComponent("Tinydroid", "0.11.5", "免费个人使用许可",
            "https://github.com/zhinea/tinydroid", "Android 11 兼容运行时（片源解析）"),
        new ThirdPartyComponent("OkHttp / Okio", "Android 端", "Apache-2.0",
            "https://github.com/square/okhttp", "Android 订阅、更新与爬虫网络请求"),
        new ThirdPartyComponent("Media3 / ExoPlayer", "Android 端", "Apache-2.0",
            "https://github.com/androidx/media", "Android 播放器"),
        new ThirdPartyComponent("QRCoder", "1.7.0", "MIT",
            "https://github.com/codebude/QRCoder", "Windows 扫码登录二维码"),
    };

    public const string ModificationNote =
        "以上组件按各自许可证随应用分发；除项目自有代码外，影视未修改其上游源码。" +
        "部分闭源或受限原生库（如 libp2p、迅雷 SDK）不属于开源组件，另见完整声明。";

    public const string NoticeLocation =
        "完整第三方声明见仓库根目录 THIRD-PARTY-NOTICES.md。";
}
