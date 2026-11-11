using System.Text.Json.Nodes;

namespace CatClawVideo.Core.Providers;

/// <summary>
/// 站点 Cookie 存储（JSON 文件：<c>{AppData}\CatClawVideo\spider-cookies.json</c>）：
/// <c>{"libvio.host":"cf_clearance=...; token=..."}</c>。
///
/// <para><b>为什么</b>（2026-11-11）：壳里的站点常用 {@code android.webkit.CookieManager}
/// 读登录态。桌面轻量层原先没有这个类，于是“需要浏览器验证”的站点永远拿不到详情；
/// 补上桩之后，还缺**真实 Cookie 值** —— 这个文件就是值的来源。</para>
///
/// <para>键是 host（可写 <c>"*"</c> 作为兜底，对所有站点生效），值原样交给站点的
/// <c>CookieManager</c>。文件不存在就当作没有，不影响任何流程。</para>
/// </summary>
public static class SpiderCookies
{
    /// <summary>Cookie 文件位置；<c>CATCLAW_COOKIE_FILE</c> 可覆盖（排障/测试用）。</summary>
    public static string FilePath =>
        Environment.GetEnvironmentVariable("CATCLAW_COOKIE_FILE") is { Length: > 0 } p
            ? p : AppPaths.Of("spider-cookies.json");

    /// <summary>读全部 Cookie；文件缺失/损坏返回空表。</summary>
    public static Dictionary<string, string> Load()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(FilePath)) return dict;
            var root = JsonNode.Parse(File.ReadAllText(FilePath))?.AsObject();
            if (root is null) return dict;
            foreach (var kv in root)
            {
                var v = kv.Value?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(v)) dict[kv.Key] = v!;
            }
        }
        catch { }
        return dict;
    }

    /// <summary>按 host 取 Cookie；没有返回 null。</summary>
    public static string? Get(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var all = Load();
        return all.TryGetValue(host.Trim(), out var v) ? v : (all.TryGetValue("*", out var any) ? any : null);
    }

    /// <summary>写入/更新一条（合并写回）。</summary>
    public static void Set(string host, string cookie)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("host 不能为空", nameof(host));
        var all = Load();
        all[host.Trim()] = cookie ?? "";
        var obj = new JsonObject();
        foreach (var kv in all) obj[kv.Key] = kv.Value;
        var json = obj.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(FilePath, json);
        }
        catch (UnauthorizedAccessException)
        {
            // 2026-11-11 实测：直接写这个路径会被拒（原因未明，PowerShell 同路径可写）。
            // 退一步先写临时文件再覆盖；仍失败就抛，让调用方决定（不静默吞掉）。
            var tmp = FilePath + ".new";
            File.WriteAllText(tmp, json);
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }
    }
}
