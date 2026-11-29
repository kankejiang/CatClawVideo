using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 夸克分享页的登录态解析：分享 token → 转存到自己的网盘 → 用
/// file/v2/play 取 HLS 直链。与手机端 TVBox 的 Quark 线路同一条链路，
/// 不依赖 jar 里的 Guard 加密 pref。
/// </summary>
public static class QuarkShareResolver
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/139.0.0.0 Safari/537.36";
    private const string Referer = "https://pan.quark.cn/";
    private static readonly Regex ShareIdPattern = new(@"pan\.quark\.cn/s/([0-9a-zA-Z]+)", RegexOptions.IgnoreCase);
    private static readonly ConcurrentDictionary<string, SaveState> Saved = new(StringComparer.Ordinal);

    public sealed record SaveState(string FolderFid, List<QuarkFile> Files);

    public sealed record QuarkFile(string Fid, string Name, bool IsDir, long Size);

    public static async Task<PlayInfoDto?> ResolveAsync(string shareUrl, int episodeIndex)
    {
        var account = QuarkLoginService.Load();
        if (account is null || string.IsNullOrWhiteSpace(account.Cookie))
        {
            return null;
        }

        var match = ShareIdPattern.Match(shareUrl ?? "");
        if (!match.Success)
        {
            return null;
        }
        var pwdId = match.Groups[1].Value;

        var jar = new CookieContainer();
        SeedCookies(jar, account.Cookie);
        using var handler = new HttpClientHandler
        {
            CookieContainer = jar,
            UseCookies = true,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(35) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Referer", Referer);

        try
        {
            var state = Saved.GetOrAdd(pwdId, _ => new SaveState("", new List<QuarkFile>()));
            if (state.Files.Count == 0)
            {
                state = await BuildStateAsync(http, pwdId);
                Saved[pwdId] = state;
            }

            var file = PickEpisode(state.Files, episodeIndex);
            if (file is null || file.IsDir)
            {
                return new PlayInfoDto { Title = "夸克网盘", Note = "分享里没有可播放的视频文件" };
            }

            var play = await PlayAsync(http, file.Fid);
            if (string.IsNullOrWhiteSpace(play))
            {
                return new PlayInfoDto { Title = file.Name, Note = "夸克没有返回播放地址" };
            }

            // 2026-11-29 实测：file/v2/play 返回的 m3u8 直接用旧 Cookie 拉会吃 CDN 的
            // 412（X-Auth-Msg: 005，auth_key 校验失败）。必须先用当前登录态随便打一次
            // drive-pc 接口，让服务端把新的 __puus 写回 Cookie 容器，再拿这套 Cookie
            // 去拉播放列表和分片——否则播放器只会黑屏。
            await RefreshCdnAuthAsync(http).ConfigureAwait(false);

            var cookie = BuildCookieHeader(jar);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Cookie"] = cookie,
                ["Referer"] = Referer,
                ["User-Agent"] = UserAgent,
            };
            return new PlayInfoDto
            {
                Title = string.IsNullOrWhiteSpace(file.Name) ? "夸克网盘" : file.Name,
                Url = play,
                Headers = headers,
                Referer = Referer,
                UserAgent = UserAgent,
            };
        }
        catch (Exception ex)
        {
            return new PlayInfoDto
            {
                Title = "夸克网盘",
                Note = "夸克网盘解析失败：" + ex.Message,
            };
        }
    }

    /// <summary>
    /// 饭太硬这类壳站点的「网盘线路」不是 URL，而是一段 JSON：分享 id + stoken + 文件 fid
    /// （夸克/优汐同一套 sharepage 协议）。这里跳过 jar 的 Cloud.playerContent（它在桌面
    /// 端没有登录态，会挂满 28 秒再超时），直接用宿主侧夸克登录态转存 + 取播放地址。
    /// </summary>
    public static async Task<PlayInfoDto?> ResolveKvAsync(string kvJson, int episodeIndex)
    {
        if (!TryParseKv(kvJson, out var pwdId, out var stoken, out var fid, out var fidToken))
        {
            return null;
        }
        var account = QuarkLoginService.Load();
        if (account is null || string.IsNullOrWhiteSpace(account.Cookie))
        {
            return null;
        }

        var jar = new CookieContainer();
        SeedCookies(jar, account.Cookie);
        using var handler = new HttpClientHandler
        {
            CookieContainer = jar,
            UseCookies = true,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Referer", Referer);

        try
        {
            await RefreshCdnAuthAsync(http).ConfigureAwait(false);

            var save = await SaveAsync(http, pwdId, stoken, fid, fidToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(save.TopFid) && !string.IsNullOrWhiteSpace(save.TaskId))
            {
                save = await WaitForTaskAsync(http, save.TaskId).ConfigureAwait(false);
            }

            // 转存后要播的是「自己网盘里那个文件」的 fid；个别分享直接给 first_video。
            var playFid = string.IsNullOrWhiteSpace(save.TopFid) ? save.FirstVideoFid : save.TopFid;
            if (string.IsNullOrWhiteSpace(playFid))
            {
                return new PlayInfoDto { Title = "夸克网盘", Note = "分享转存后没有拿到文件" };
            }

            var play = await PlayAsync(http, playFid).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(play))
            {
                return new PlayInfoDto { Title = "夸克网盘", Note = "夸克没有返回播放地址" };
            }

            await RefreshCdnAuthAsync(http).ConfigureAwait(false);

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Cookie"] = BuildCookieHeader(jar),
                ["Referer"] = Referer,
                ["User-Agent"] = UserAgent,
            };
            var account = QuarkLoginService.Load();
            return new PlayInfoDto
            {
                Title = string.IsNullOrWhiteSpace(save.FirstVideoName) ? "夸克网盘" : save.FirstVideoName,
                Url = play,
                Headers = headers,
                Referer = Referer,
                UserAgent = UserAgent,
                // 播放用的是本机扫码登录的那个账号，必须让用户看得见，别让人怀疑串了别人的 token。
                Note = string.IsNullOrWhiteSpace(account?.DisplayName)
                    ? "夸克网盘 · 本机登录态"
                    : $"夸克网盘 · {account.DisplayName} 的账号",
            };
        }
        catch (Exception ex)
        {
            return new PlayInfoDto
            {
                Title = "夸克网盘",
                Note = "网盘线路解析失败：" + ex.Message,
            };
        }
    }

    /// <summary>kv 里是不是夸克/优汐那套 sharepage 参数（嘟嘟是百度盘，字段完全不同）。</summary>
    public static bool TryParseKv(string kvJson, out string pwdId, out string stoken, out string fid, out string fidToken)
    {
        pwdId = stoken = fid = fidToken = "";
        var text = (kvJson ?? "").Trim();
        if (!text.StartsWith("{", StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            pwdId = GetString(root, "sId");
            stoken = GetString(root, "sToken");
            fid = GetString(root, "fid");
            fidToken = GetString(root, "share_fid_token");
            return !string.IsNullOrWhiteSpace(pwdId)
                   && !string.IsNullOrWhiteSpace(stoken)
                   && !string.IsNullOrWhiteSpace(fid);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// quark CDN 的 m3u8 带 auth_key + 设备指纹，换 Cookie 后必须先让服务端刷新一次
    /// __puus；这一步失败不影响后续（旧 Cookie 可能仍然有效）。
    /// </summary>
    private static async Task RefreshCdnAuthAsync(HttpClient http)
    {
        try
        {
            using var response = await http.GetAsync("https://drive-pc.quark.cn/1/clouddrive/config?pr=ucpro&fr=pc")
                .ConfigureAwait(false);
            await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static async Task<SaveState> BuildStateAsync(HttpClient http, string pwdId)
    {
        var stoken = await ShareTokenAsync(http, pwdId);
        if (string.IsNullOrWhiteSpace(stoken))
        {
            throw new InvalidOperationException("分享 token 获取失败");
        }
        var top = await ShareTopAsync(http, pwdId, stoken);
        if (top is null)
        {
            throw new InvalidOperationException("分享目录为空");
        }

        var topValue = top.Value;
        var save = await SaveAsync(http, pwdId, stoken, topValue.Fid, topValue.ShareToken);
        if (string.IsNullOrWhiteSpace(save.TopFid) && !string.IsNullOrWhiteSpace(save.TaskId))
        {
            // 新版夸克对大分享会返回 task_id，task_resp 为空；必须轮询
            // /1/clouddrive/task 直到 status=2，才能拿到 save_as_top_fids。
            save = await WaitForTaskAsync(http, save.TaskId);
        }
        var savedFolder = save.TopFid;
        var files = new List<QuarkFile>();
        var listed = await ListFilesAsync(http, savedFolder);
        if (listed.Count == 0)
        {
            // 转存任务落盘偶尔比接口返回晚一拍。
            await Task.Delay(800);
            listed = await ListFilesAsync(http, savedFolder);
        }
        if (listed.Count > 0)
        {
            files.AddRange(listed);
        }
        else if (!string.IsNullOrWhiteSpace(save.FirstVideoFid))
        {
            var name = save.FirstVideoName;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = await FileNameAsync(http, save.FirstVideoFid);
            }
            files.Add(new QuarkFile(save.FirstVideoFid, name, false, 0));
        }

        if (files.Count == 0)
        {
            throw new InvalidOperationException("转存后没有找到视频文件");
        }
        return new SaveState(savedFolder, files);
    }

    private static async Task<string> ShareTokenAsync(HttpClient http, string pwdId)
    {
        var body = JsonSerializer.Serialize(new
        {
            pwd_id = pwdId,
            passcode = "",
            support_visit_limit_private_share = true,
        });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var url = "https://drive-pc.quark.cn/1/clouddrive/share/sharepage/token?pr=ucpro&fr=pc";
        using var response = await http.PostAsync(url, content);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("data").GetProperty("stoken").GetString() ?? "";
    }

    private static async Task<(string Fid, string ShareToken, string Name)?> ShareTopAsync(
        HttpClient http, string pwdId, string stoken)
    {
        var url = "https://drive-pc.quark.cn/1/clouddrive/share/sharepage/detail" +
                  "?pr=ucpro&fr=pc&uc_param_str=&ver=2" +
                  "&pwd_id=" + Uri.EscapeDataString(pwdId) +
                  "&stoken=" + Uri.EscapeDataString(stoken) +
                  "&pdir_fid=0&force=0&_page=1&_size=50&_fetch_total=1";
        using var response = await http.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        var list = doc.RootElement.GetProperty("data").GetProperty("list");
        if (list.GetArrayLength() == 0)
        {
            return null;
        }
        var item = list[0];
        return (
            GetString(item, "fid"),
            GetString(item, "share_fid_token"),
            GetString(item, "file_name"));
    }

    private sealed record SaveInfo(
        string TopFid,
        string FirstVideoFid,
        string FirstVideoName,
        string TaskId);

    private static async Task<SaveInfo> SaveAsync(
        HttpClient http, string pwdId, string stoken, string fid, string fidToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            pwd_id = pwdId,
            stoken,
            fid_list = new[] { fid },
            fid_token_list = new[] { fidToken },
            to_pdir_fid = "0",
        });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var url = "https://drive-pc.quark.cn/1/clouddrive/share/sharepage/save?pr=ucpro&fr=pc";
        using var response = await http.PostAsync(url, content);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        var data = doc.RootElement.GetProperty("data");
        var taskId = GetString(data, "task_id");

        // 旧版/小分享会同步返回 task_resp.data.save_as；新版大分享只返回 task_id。
        JsonElement? saveAs = null;
        if (data.TryGetProperty("task_resp", out var taskResp) &&
            taskResp.ValueKind == JsonValueKind.Object &&
            taskResp.TryGetProperty("data", out var taskData) &&
            taskData.ValueKind == JsonValueKind.Object &&
            taskData.TryGetProperty("save_as", out var sa) &&
            sa.ValueKind == JsonValueKind.Object)
        {
            saveAs = sa;
        }

        if (saveAs is not null)
        {
            return ParseSaveAs(saveAs.Value, taskId);
        }
        return new SaveInfo("", "", "", taskId);
    }

    private static SaveInfo ParseSaveAs(JsonElement saveAs, string taskId)
    {
        var topFid = "";
        if (saveAs.TryGetProperty("save_as_top_fids", out var tops) &&
            tops.ValueKind == JsonValueKind.Array &&
            tops.GetArrayLength() > 0)
        {
            topFid = tops[0].GetString() ?? "";
        }

        var firstFid = "";
        var firstName = "";
        if (saveAs.TryGetProperty("first_video", out var first) && first.ValueKind == JsonValueKind.Object)
        {
            firstFid = GetString(first, "fid");
            firstName = GetString(first, "file_name");
        }
        return new SaveInfo(topFid, firstFid, firstName, taskId);
    }

    private static async Task<SaveInfo> WaitForTaskAsync(HttpClient http, string taskId)
    {
        for (var retry = 0; retry < 50; retry++)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var url = "https://drive-pc.quark.cn/1/clouddrive/task" +
                      "?pr=ucpro&fr=pc&uc_param_str=&task_id=" + Uri.EscapeDataString(taskId) +
                      "&retry_index=" + retry + "&__dt=21192&__t=" + now;
            using var response = await http.GetAsync(url);
            var text = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("夸克任务响应缺少 data");
            }

            var status = data.TryGetProperty("status", out var st) && st.TryGetInt32(out var n) ? n : 0;
            if (status == 2)
            {
                if (data.TryGetProperty("save_as", out var saveAs) && saveAs.ValueKind == JsonValueKind.Object)
                {
                    return ParseSaveAs(saveAs, taskId);
                }
                throw new InvalidOperationException("夸克转存完成但没有 save_as");
            }
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        throw new TimeoutException("夸克转存任务超时");
    }

    private static async Task<List<QuarkFile>> ListFilesAsync(HttpClient http, string folderFid)
    {        var result = new List<QuarkFile>();
        if (string.IsNullOrWhiteSpace(folderFid))
        {
            return result;
        }
        var url = "https://drive-pc.quark.cn/1/clouddrive/file/sort" +
                  "?pr=ucpro&fr=pc&uc_param_str=&pdir_fid=" + Uri.EscapeDataString(folderFid) +
                  "&_page=1&_size=100&_fetch_total=1";
        using var response = await http.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        var list = doc.RootElement.GetProperty("data").GetProperty("list");
        foreach (var item in list.EnumerateArray())
        {
            var name = GetString(item, "file_name");
            var isDir = item.TryGetProperty("dir", out var d) && d.ValueKind == JsonValueKind.True;
            var size = item.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            result.Add(new QuarkFile(GetString(item, "fid"), name, isDir, size));
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static async Task<string> FileNameAsync(HttpClient http, string fid)
    {
        var url = "https://drive-pc.quark.cn/1/clouddrive/file/info" +
                  "?pr=ucpro&fr=pc&uc_param_str=&fid=" + Uri.EscapeDataString(fid);
        using var response = await http.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        return GetString(doc.RootElement.GetProperty("data"), "file_name");
    }

    private static QuarkFile? PickEpisode(List<QuarkFile> files, int episodeIndex)
    {
        var playable = files.Where(f => !f.IsDir && IsVideo(f.Name)).ToList();
        if (playable.Count == 0)
        {
            playable = files.Where(f => !f.IsDir).ToList();
        }
        if (playable.Count == 0)
        {
            return null;
        }
        return playable[Math.Clamp(episodeIndex, 0, playable.Count - 1)];
    }

    private static bool IsVideo(string name)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".mp4" or ".mkv" or ".ts" or ".m3u8" or ".mov" or ".avi" or ".flv" or ".wmv";
    }

    private static async Task<string> PlayAsync(HttpClient http, string fid)
    {
        var body = JsonSerializer.Serialize(new
        {
            fid,
            resolutions = "normal,low,high,super,2k,4k",
            supports = "fmp4,m3u8",
        });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var url = "https://drive-pc.quark.cn/1/clouddrive/file/v2/play?pr=ucpro&fr=pc";
        using var response = await http.PostAsync(url, content);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        var videos = doc.RootElement.GetProperty("data").GetProperty("video_list");
        foreach (var item in videos.EnumerateArray())
        {
            var info = item.GetProperty("video_info");
            var u = GetString(info, "url");
            if (!string.IsNullOrWhiteSpace(u))
            {
                return u;
            }
        }
        return "";
    }

    private static void SeedCookies(CookieContainer jar, string header)
    {
        foreach (var part in header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = part.IndexOf('=');
            if (at <= 0)
            {
                continue;
            }
            var name = part[..at].Trim();
            var value = part[(at + 1)..].Trim();
            try
            {
                jar.Add(new Cookie(name, value, "/", ".quark.cn"));
            }
            catch
            {
                // 非法 Cookie 跳过
            }
        }
    }

    private static string BuildCookieHeader(CookieContainer jar)
    {
        var pairs = new List<(string Name, string Value, int DomainLength)>();
        foreach (var uri in new[]
        {
            new Uri("https://pan.quark.cn/"),
            new Uri("https://drive-pc.quark.cn/"),
            new Uri("https://video-play-h-zb.drive.quark.cn/"),
        })
        {
            foreach (Cookie c in jar.GetCookies(uri))
            {
                if (pairs.Any(p => p.Name == c.Name))
                {
                    continue;
                }
                pairs.Add((c.Name, c.Value, c.Domain.Length));
            }
        }
        return string.Join("; ", pairs
            .OrderByDescending(p => p.DomainLength)
            .Select(p => p.Name + "=" + p.Value));
    }

    private static string GetString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
        {
            return "";
        }
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
    }
}
