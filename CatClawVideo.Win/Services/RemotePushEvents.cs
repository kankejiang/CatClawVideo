using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>当前播放媒体快照：播放页写入，手机遥控页每 3 秒读取。</summary>
public static class RemoteMediaState
{
    private static readonly object Gate = new();
    private static string _title = "";
    private static string _episodeName = "";
    private static string _url = "";
    private static double _position;
    private static double _duration;
    private static bool _playing;
    private static bool _live;

    public static void SetMedia(string title, string episodeName, string url, bool live)
    {
        lock (Gate)
        {
            _title = title ?? "";
            _episodeName = episodeName ?? "";
            _url = url ?? "";
            _position = 0;
            _duration = 0;
            _live = live;
            _playing = true;
        }
    }

    public static void Update(double position, double duration, bool playing)
    {
        lock (Gate)
        {
            _position = position;
            _duration = duration;
            _playing = playing;
        }
    }

    public static void Clear(string url)
    {
        lock (Gate)
        {
            if (!string.IsNullOrEmpty(url) && !string.Equals(_url, url, StringComparison.Ordinal))
            {
                return;
            }
            _title = "";
            _episodeName = "";
            _url = "";
            _position = 0;
            _duration = 0;
            _playing = false;
            _live = false;
        }
    }

    public static string ToJson()
    {
        lock (Gate)
        {
            if (string.IsNullOrEmpty(_url) && string.IsNullOrEmpty(_title))
            {
                return "null";
            }
            return new JsonObject
            {
                ["title"] = _title,
                ["episodeName"] = _episodeName,
                ["url"] = _url,
                ["position"] = _position,
                ["duration"] = _duration,
                ["playing"] = _playing,
                ["live"] = _live,
            }.ToJsonString(new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
    }
}

/// <summary>把 Windows 主窗口接到手机遥控 / 推送服务上。</summary>
public sealed class WindowsRemotePushEvents : IRemotePushEvents
{
    public string DeviceName => $"猫爪影视 · {Environment.MachineName}";

    public string StatusJson()
    {
        try
        {
            var current = TvBoxConfigService.CurrentImportPath;
            var count = TvBoxConfigService.LoadImports().Count;
            return new JsonObject
            {
                ["activeSite"] = TvBoxConfigService.ActiveSourceLabel,
                ["hasSource"] = !string.IsNullOrWhiteSpace(current),
                ["imports"] = count,
            }.ToJsonString();
        }
        catch
        {
            return "{}";
        }
    }

    public string MediaJson() => RemoteMediaState.ToJson();

    public void PushUrl(string url, string title)
    {
        var dispatcher = App.MainWindow?.DispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }
        dispatcher.TryEnqueue(() =>
        {
            if (DirectPlayback.PlayUrl(url, string.IsNullOrWhiteSpace(title) ? null : title.Trim()))
            {
                App.MainWindow?.ShowStatus("手机推送 · 开始播放");
            }
            else
            {
                App.MainWindow?.ShowStatus("手机推送的地址无法播放");
            }
        });
    }

    public void Search(string keyword)
    {
        keyword = (keyword ?? "").Trim();
        if (keyword.Length == 0)
        {
            return;
        }
        App.MainWindow?.DispatcherQueue.TryEnqueue(() => App.MainWindow?.OpenSearch(keyword));
    }

    public async Task<RemoteSubscriptionResult> PushSubscriptionAsync(string url, string name)
    {
        try
        {
            var doc = await TvBoxConfigService.LoadFromUrlAsync(url, string.IsNullOrWhiteSpace(name) ? null : name,
                activate: true).ConfigureAwait(false);
            if (doc.Sites.Count == 0)
            {
                return new RemoteSubscriptionResult(false, "load_failed", "订阅里没有站点");
            }
            var merged = await TvBoxConfigService.LoadAsync().ConfigureAwait(false);
            var key = merged.Sites.FirstOrDefault()?.Key ?? doc.Sites[0].Key;
            TvBoxConfigService.SelectedKey = key;
            var result = await RealCatalogService.LoadHomeAsync(key).ConfigureAwait(false);
            var dispatcher = App.MainWindow?.DispatcherQueue;
            if (dispatcher is not null)
            {
                dispatcher.TryEnqueue(() =>
                {
                    CatalogStore.Replace(result.Films, result.Categories, result.ActiveCategoryId,
                        result.SiteKey, result.SiteName);
                    App.MainWindow?.ShowHomeAfterExternalReplace();
                    App.MainWindow?.ShowStatus("手机推送 · 已切换订阅源");
                });
            }
            return new RemoteSubscriptionResult(true, "loaded", "已推送到电脑",
                result.Films.Count, result.Films.Count, result.SiteName);
        }
        catch (Exception ex)
        {
            return new RemoteSubscriptionResult(false, "load_failed", ex.Message);
        }
    }
}
