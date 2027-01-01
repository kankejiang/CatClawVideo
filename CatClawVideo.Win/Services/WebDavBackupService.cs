using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace CatClawVideo.Win.Services;

/// <summary>
/// WebDAV 配置备份 / 恢复：把本地 ConfigBackupService 导出的 zip 上传到 WebDAV，
/// 或从 WebDAV 下载最近的备份并恢复。适合坚果云 / Nextcloud / Alist 等支持标准 WebDAV 的服务。
/// </summary>
public static class WebDavBackupService
{
    private const string RemoteFileName = "catclaw-backup.zip";
    private static readonly HttpClient Http = new(Ipv4FirstHttp.CreateHandler())
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    public static string BaseUrl => (AppPrefs.Current.WebDavUrl ?? "").Trim();
    public static string UserName => (AppPrefs.Current.WebDavUser ?? "").Trim();
    public static string Password => AppPrefs.Current.WebDavPassword ?? "";
    public static bool IsConfigured => BaseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                       BaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string TargetUrl()
    {
        var baseUrl = BaseUrl.TrimEnd('/');
        if (baseUrl.EndsWith("/" + RemoteFileName, StringComparison.OrdinalIgnoreCase))
        {
            return baseUrl;
        }
        return baseUrl + "/" + RemoteFileName;
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(UserName) || !string.IsNullOrEmpty(Password))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{UserName}:{Password}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        request.Headers.TryAddWithoutValidation("User-Agent", "CatClawVideo/1.0");
        return request;
    }

    /// <summary>测试 WebDAV 地址与账号是否可用（PROPFIND Depth: 0）。</summary>
    public static async Task<string> TestAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("请先填写 http(s) 开头的 WebDAV 地址");
        }
        var baseUrl = BaseUrl.TrimEnd('/') + "/";
        using var request = NewRequest(new HttpMethod("PROPFIND"), baseUrl);
        request.Headers.TryAddWithoutValidation("Depth", "0");
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        if ((int)response.StatusCode is 207 or 200 or 301 or 302)
        {
            return "连接成功，WebDAV 账号可用";
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException("账号或密码不正确（HTTP 401）");
        }
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("WebDAV 地址不存在（HTTP 404），请检查路径");
        }
        throw new InvalidOperationException($"WebDAV 返回 HTTP {(int)response.StatusCode}");
    }

    /// <summary>导出本地配置并上传到 WebDAV，返回一句结果描述。</summary>
    public static async Task<string> UploadAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("请先填写 WebDAV 地址");
        }
        var zipPath = await ConfigBackupService.ExportAsync(ct).ConfigureAwait(false);
        var bytes = await File.ReadAllBytesAsync(zipPath, ct).ConfigureAwait(false);
        var target = TargetUrl();
        var response = await PutAsync(target, bytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            response.Dispose();
            await EnsureCollectionAsync(ct).ConfigureAwait(false);
            response = await PutAsync(target, bytes, ct).ConfigureAwait(false);
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new InvalidOperationException("WebDAV 账号或密码不正确（HTTP 401）");
            }
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw new InvalidOperationException($"上传失败：HTTP {(int)response.StatusCode} {Shorten(body)}");
            }
        }
        return $"已上传备份到 WebDAV（{bytes.Length / 1024.0:0.0} KB）";
    }

    /// <summary>从 WebDAV 下载备份并恢复到本地，返回恢复结果。</summary>
    public static async Task<string> DownloadAndRestoreAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("请先填写 WebDAV 地址");
        }
        using var request = NewRequest(HttpMethod.Get, TargetUrl());
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException("WebDAV 账号或密码不正确（HTTP 401）");
        }
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("WebDAV 上没有找到 catclaw-backup.zip，请先上传一次备份");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"下载失败：HTTP {(int)response.StatusCode}");
        }
        var dir = Path.Combine(ConfigBackupService.Root, "backups");
        Directory.CreateDirectory(dir);
        var local = Path.Combine(dir, $"webdav-restore-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var file = File.Create(local))
        {
            await stream.CopyToAsync(file, ct).ConfigureAwait(false);
        }
        var result = await ConfigBackupService.RestoreFromAsync(local, ct).ConfigureAwait(false);
        return "已从 WebDAV 恢复：" + result;
    }

    private static Task<HttpResponseMessage> PutAsync(string url, byte[] bytes, CancellationToken ct)
    {
        var request = NewRequest(HttpMethod.Put, url);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        request.Content = content;
        return Http.SendAsync(request, ct);
    }

    private static async Task EnsureCollectionAsync(CancellationToken ct)
    {
        var baseUrl = BaseUrl.TrimEnd('/');
        // 只尝试创建最后一层目录；已有目录返回 405 也算成功
        using var request = NewRequest(new HttpMethod("MKCOL"), baseUrl + "/");
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        // 405 = 已存在；201/200 = 创建成功；其它交给后续 PUT 报错
    }

    private static string Shorten(string text) => text.Length > 120 ? text[..120] : text;
}
