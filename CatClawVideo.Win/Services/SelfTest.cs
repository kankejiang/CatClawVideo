using System.Text;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 无界面自检：<c>CatClawVideo.exe --selftest</c>。
/// <para>只覆盖「纯逻辑」的部分（解析器、ASS 生成、URL 判定、备份打包），
/// 这样改完这些模块可以一条命令回归；需要 UI / 网络 / ART 的部分不在这里假装通过。</para>
/// <para>结果写到 <c>%LOCALAPPDATA%\CatClawVideo\selftest.txt</c> 并以退出码表示成败。</para>
/// </summary>
public static class SelfTest
{
    private static readonly List<(string Name, bool Pass, string Detail)> Results = new();

    public static string ReportPath
    {
        get
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatClawVideo");
            Directory.CreateDirectory(root);
            return Path.Combine(root, "selftest.txt");
        }
    }

    /// <summary>跑全部检查，返回失败项数量。</summary>
    public static int Run()
    {
        Results.Clear();
        try
        {
            TestParseResolver();
            TestLiveParsers();
            TestEpgParser();
            TestDanmakuParsers();
            TestAssBuilder();
            TestBackupPackaging();
            TestPrefsClamp();
        }
        catch (Exception ex)
        {
            Results.Add(("自检异常", false, ex.ToString()));
        }

        var failed = Results.Count(r => !r.Pass);
        var sb = new StringBuilder();
        sb.AppendLine($"# CatClawVideo 自检 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"# {Results.Count - failed} 通过 / {Results.Count} 项，失败 {failed}");
        sb.AppendLine();
        foreach (var (name, pass, detail) in Results)
        {
            sb.AppendLine($"[{(pass ? "PASS" : "FAIL")}] {name}");
            if (!pass && detail.Length > 0)
            {
                sb.AppendLine("       " + detail.Replace("\n", "\n       "));
            }
        }
        File.WriteAllText(ReportPath, sb.ToString(), new UTF8Encoding(false));
        return failed;
    }

    private static void Check(string name, bool condition, string detail = "")
        => Results.Add((name, condition, condition ? "" : detail));

    // ── 解析规则判定 ─────────────────────────────────────────────

    private static void TestParseResolver()
    {
        Check("直链: m3u8 带 token",
            ParseResolver.LooksLikeDirectMedia("https://a.com/x/index.m3u8?token=abc"));
        Check("直链: mp4 大写后缀",
            ParseResolver.LooksLikeDirectMedia("https://a.com/x/MOVIE.MP4"));
        Check("直链: rtmp 协议",
            ParseResolver.LooksLikeDirectMedia("rtmp://live/live/stream"));
        Check("非直链: 网页",
            !ParseResolver.LooksLikeDirectMedia("https://v.qq.com/x/cover/abc.html"));

        Check("needsParse: parse=1 强制",
            ParseResolver.NeedsParse("https://a.com/play.m3u8", 1, false, out _));
        Check("needsParse: jx=1 强制",
            ParseResolver.NeedsParse("https://a.com/play.mp4", 0, true, out _));
        Check("needsParse: parse=0 直链不解析",
            !ParseResolver.NeedsParse("https://a.com/play.m3u8", 0, false, out _));
        Check("needsParse: video:// 走嗅探",
            ParseResolver.NeedsParse("video://https://a.com/page", 0, false, out _));
        Check("needsParse: 缺省网页地址要解析",
            ParseResolver.NeedsParse("https://a.com/h5/player?id=1", 0, false, out _));
    }

    // ── 直播源解析 ───────────────────────────────────────────────

    private static void TestLiveParsers()
    {
        const string txt = """
                           央视频道,#genre#
                           CCTV1,http://a/live/cctv1.m3u8
                           CCTV2,http://a/live/cctv2.m3u8#http://b/live/cctv2.m3u8
                           卫视频道,#genre#
                           湖南卫视,http://a/live/hunan.m3u8
                           这不是地址,随便写的一行
                           """;
        var txtGroups = LiveService.ParseTxt(txt);
        Check("TXT: 分组数=2", txtGroups.Count == 2, $"实际 {txtGroups.Count}: {string.Join(",", txtGroups.Select(g => g.Name))}");
        Check("TXT: 频道数=3", txtGroups.Sum(g => g.Channels.Count) == 3,
            $"实际 {txtGroups.Sum(g => g.Channels.Count)}");
        var cctv2 = txtGroups.SelectMany(g => g.Channels).FirstOrDefault(c => c.Name == "CCTV2");
        Check("TXT: 多线路合并", cctv2 is { Urls.Count: 2 }, $"实际 {cctv2?.Urls.Count ?? 0}");
        Check("TXT: 非地址行被丢弃",
            txtGroups.SelectMany(g => g.Channels).All(c => c.Name != "这不是地址"));

        const string m3u = """
                           #EXTM3U
                           #EXTINF:-1 tvg-id="cctv1" tvg-name="CCTV1" tvg-logo="http://logo/c1.png" group-title="央视",CCTV1
                           #EXTVLCOPT:http-user-agent=TestUA
                           http://a/live/cctv1.m3u8
                           #EXTINF:-1 group-title="卫视",湖南卫视
                           http://a/live/hunan.m3u8
                           #EXTINF:-1,无分组频道
                           http://a/live/other.m3u8
                           """;
        var m3uGroups = LiveService.ParseM3u(m3u);
        Check("M3U: 分组数=3（含未分组）", m3uGroups.Count == 3,
            $"实际 {m3uGroups.Count}: {string.Join(",", m3uGroups.Select(g => g.Name))}");
        var m3uCctv = m3uGroups.SelectMany(g => g.Channels).FirstOrDefault(c => c.Name == "CCTV1");
        Check("M3U: tvg-id/logo/UA 解析",
            m3uCctv is { EpgId: "cctv1", UserAgent: "TestUA" } && m3uCctv.Logo.EndsWith("c1.png"),
            $"实际 epg={m3uCctv?.EpgId} ua={m3uCctv?.UserAgent} logo={m3uCctv?.Logo}");
    }

    private static void TestEpgParser()
    {
        var path = Path.Combine(Path.GetTempPath(), $"catclaw-epg-{Guid.NewGuid():N}.xml");
        var start = DateTimeOffset.Now.AddHours(-1);
        var stop = DateTimeOffset.Now.AddHours(1);
        var xml = $"""
                   <?xml version="1.0" encoding="UTF-8"?>
                   <tv>
                     <channel id="cctv1"><display-name>CCTV1</display-name></channel>
                     <programme start="{start:yyyyMMddHHmmss} +0800" stop="{stop:yyyyMMddHHmmss} +0800" channel="cctv1">
                       <title>新闻联播</title>
                     </programme>
                     <programme start="{stop:yyyyMMddHHmmss} +0800" stop="{stop.AddHours(1):yyyyMMddHHmmss} +0800" channel="cctv1">
                       <title>焦点访谈</title>
                     </programme>
                   </tv>
                   """;
        try
        {
            File.WriteAllText(path, xml, new UTF8Encoding(false));
            var programs = LiveService.LoadEpgAsync(path, "CCTV1", "cctv1").GetAwaiter().GetResult();
            Check("EPG: 解析出 2 条节目", programs.Count == 2, $"实际 {programs.Count}");
            var now = DateTimeOffset.Now;
            var current = programs.FirstOrDefault(p => p.IsNow(now));
            Check("EPG: 当前节目命中", current is not null && LiveService.DisplayTitle(current) == "新闻联播",
                current is null ? "没有命中正在播出的节目" : LiveService.DisplayTitle(current));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    // ── 弹幕解析与 ASS ───────────────────────────────────────────

    private static void TestDanmakuParsers()
    {
        const string xml = """
                           <i>
                             <d p="1.5,1,25,16777215,0,0,abc,0">第一条弹幕</d>
                             <d p="2.0,5,25,16711680,0,0,abc,0">顶部弹幕 &amp; 转义</d>
                             <d p="3.0,4,25,255,0,0,abc,0">底部弹幕</d>
                           </i>
                           """;
        var xmlCues = DanmakuService.ParseAny(xml);
        Check("弹幕: XML 解出 3 条", xmlCues.Count == 3, $"实际 {xmlCues.Count}");

        const string json = """
                            {"count":2,"comments":[
                              {"cid":1,"p":"5.0,1,25,16777215,[2026-01-01]","m":"json 弹幕一"},
                              {"cid":2,"p":"6.0,1,25,16777215,[2026-01-01]","m":"json 弹幕二"}
                            ]}
                            """;
        var jsonCues = DanmakuService.ParseAny(json);
        Check("弹幕: 弹弹play JSON 解出 2 条", jsonCues.Count == 2, $"实际 {jsonCues.Count}");
        Check("弹幕: JSON 文本正确", jsonCues.Count == 2 && jsonCues[0].Text == "json 弹幕一",
            jsonCues.Count == 2 ? jsonCues[0].Text : "");
    }

    private static void TestAssBuilder()
    {
        var cues = DanmakuService.MakeCuesForTest(
            "1.0,1,25,16777215,0\ttest-one\n" +
            "2.0,5,25,16711680,0\ttest-two\n" +
            "3.0,4,25,255,0\ttest-three");
        Check("ASS: 构造出 3 条 cue", cues.Count == 3, $"实际 {cues.Count}");

        var prefs = new PrefsData { DanmakuFontSize = 42, DanmakuOpacity = 0.85, DanmakuSeconds = 10 };
        var ass = DanmakuService.BuildAss(cues, 120, prefs);
        var dialogue = ass.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));
        Check("ASS: 3 条 Dialogue", dialogue == 3, $"实际 {dialogue}");
        Check("ASS: 有 Script Info / V4+ Styles / Events",
            ass.Contains("[Script Info]") && ass.Contains("[V4+ Styles]") && ass.Contains("[Events]"));
        Check("ASS: 滚动用 \\move，顶部 \\an8，底部 \\an2",
            ass.Contains("\\move(") && ass.Contains("\\an8") && ass.Contains("\\an2"));
        Check("ASS: 时间格式 H:MM:SS.cc",
            System.Text.RegularExpressions.Regex.IsMatch(ass, @"Dialogue: 0,0:00:0\d\.\d\d,0:00:\d\d\.\d\d,"));

        var escaped = DanmakuService.BuildAss(
            DanmakuService.MakeCuesForTest("1.0,1,25,16777215,0\tbad{tag}\\slash"), 60, prefs);
        Check("ASS: 花括号与反斜杠被转义（不破坏覆盖标签）",
            escaped.Contains("bad（tag）/slash"), escaped.Split('\n').Last());
    }

    // ── 备份打包 ─────────────────────────────────────────────────

    private static void TestBackupPackaging()
    {
        var path = ConfigBackupService.ExportAsync().GetAwaiter().GetResult();
        try
        {
            Check("备份: 生成 zip", File.Exists(path) && new FileInfo(path).Length > 200,
                path);
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Check("备份: 含 manifest.json", names.Contains("manifest.json"), string.Join(",", names));
            Check("备份: 条目都在 root/ 下",
                names.Where(n => n != "manifest.json").All(n => n.StartsWith("root/")),
                string.Join(",", names));
            Check("备份: 至少含 prefs 或 history",
                names.Any(n => n.EndsWith("prefs.json") || n.EndsWith("history.json")),
                string.Join(",", names));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    // ── 偏好夹取 ─────────────────────────────────────────────────

    private static void TestPrefsClamp()
    {
        // 直接调 Clamp，不碰真实 prefs.json —— 自检不能改用户设置。
        var clamped = AppPrefs.Clamp(new PrefsData
        {
            Theme = "dark",
            DefaultSpeed = 99,
            HistoryLimit = -5,
            DanmakuOpacity = 9,
            SubtitleFontSize = 9999,
            SearchMaxSites = 0,
        });
        Check("偏好: 倍速被夹到 <=4", clamped.DefaultSpeed <= 4.0, $"{clamped.DefaultSpeed}");
        Check("偏好: 历史条数被夹到 >=10", clamped.HistoryLimit >= 10, $"{clamped.HistoryLimit}");
        Check("偏好: 弹幕透明度被夹到 <=1", clamped.DanmakuOpacity <= 1.0, $"{clamped.DanmakuOpacity}");
        Check("偏好: 字幕字号被夹到 <=120", clamped.SubtitleFontSize <= 120, $"{clamped.SubtitleFontSize}");
        Check("偏好: 搜索站点数被夹到 >=1", clamped.SearchMaxSites >= 1, $"{clamped.SearchMaxSites}");
        Check("偏好: 未知主题回落合法色板",
            clamped.Theme is "theater" or "black" or "warm", clamped.Theme);
    }
}
