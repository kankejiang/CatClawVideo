using System.Text.Json.Nodes;

namespace CatClawVideo.Win.Services;

/// <summary>
/// Wogg/FishCloud 这类 Cloud 系爬虫的 ext 支持直接传网盘 Cookie：
/// Cloud.init 会读 ext 里的 quark 字段并交给 Quark。桌面端扫码登录后
/// 把明文 Cookie 注入 ext，绕过 Android Guard 的加密 pref。
/// </summary>
public static class CloudCookieInjector
{
    public static TvBoxSiteConfig WithQuark(TvBoxSiteConfig site)
    {
        var cls = site.ClassName;
        var cloudFamily =
            string.Equals(cls, "Wogg", StringComparison.OrdinalIgnoreCase) ||
            cls.StartsWith("FishCloud", StringComparison.OrdinalIgnoreCase) ||
            cls.StartsWith("FishDrive", StringComparison.OrdinalIgnoreCase) ||
            // 2026-11-29：ftyguard 壳把类名包成 *Guard（WoGGGuard / MyDriveGuard …），
            // 里面还是原来那套 Cloud.init —— 不注入 quark cookie 时 detailContent 直接返回空，
            // 表现就是「有片名、没有线路、不能播放」。
            (cls.EndsWith("Guard", StringComparison.OrdinalIgnoreCase) &&
             (cls.Contains("WoGG", StringComparison.OrdinalIgnoreCase) ||
              cls.Contains("Wogg", StringComparison.OrdinalIgnoreCase) ||
              cls.Contains("FishCloud", StringComparison.OrdinalIgnoreCase) ||
              cls.Contains("FishDrive", StringComparison.OrdinalIgnoreCase) ||
              cls.Contains("MyDrive", StringComparison.OrdinalIgnoreCase)));
        if (!cloudFamily)
        {
            return site;
        }
        var account = QuarkLoginService.Load();
        if (account is null || string.IsNullOrWhiteSpace(account.Cookie))
        {
            return site;
        }

        JsonObject ext;
        try
        {
            // ext 是加密串/普通字符串的站点（如 alllive 的 "uqGL1fp..."）绝不能替换成对象，
            // 否则整站参数被毁；只有空 ext 或 JSON 对象才注入。
            if (string.IsNullOrWhiteSpace(site.ExtJson))
            {
                ext = new JsonObject();
            }
            else
            {
                var node = JsonNode.Parse(site.ExtJson);
                if (node is not JsonObject obj)
                {
                    return site;
                }
                ext = obj;
            }
        }
        catch
        {
            return site;
        }
        ext["quark"] = account.Cookie;
        return new TvBoxSiteConfig
        {
            Key = site.Key,
            Name = site.Name,
            Api = site.Api,
            Type = site.Type,
            ExtJson = ext.ToJsonString(),
            Jar = site.Jar,
        };
    }
}
