using System.Text;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 直播回看 / 时移地址构造（移植自旧核心 LiveCatchup / TVBox LivePlayActivity）。
/// 频道级 catchup 优先，没有则回退订阅级；都没有时对 /PLTV/ 移动 IPTV 流做 playseek 兜底。
/// </summary>
public static class LiveCatchup
{
    public sealed class Config
    {
        public string Type { get; set; } = "";
        public string Source { get; set; } = "";
        public string Regex { get; set; } = "";
        public string Replace { get; set; } = "";
        public bool HasSource => !string.IsNullOrEmpty(Source);

        public Config Clone() => new()
        {
            Type = Type,
            Source = Source,
            Regex = Regex,
            Replace = Replace,
        };
    }

    private static readonly Regex TokenPattern = new(@"(\$?\{[^}]*\})", RegexOptions.Compiled);
    private static readonly Regex TagPattern = new(@"\{([^}]*)\}", RegexOptions.Compiled);

    public static Config? Current(Config? channel, Config? subscription) =>
        channel is { HasSource: true } ? channel : subscription is { HasSource: true } ? subscription : null;

    public static bool CanCatchup(string url, Config? cfg)
    {
        if (string.IsNullOrEmpty(url)) return false;
        if (cfg is { HasSource: true })
        {
            if (string.IsNullOrEmpty(cfg.Regex)) return true;
            if (url.Contains(cfg.Regex, StringComparison.Ordinal)) return true;
            try { return Regex.IsMatch(url, cfg.Regex); }
            catch { return false; }
        }
        return url.Contains("/PLTV/", StringComparison.Ordinal);
    }

    public static string Build(string url, Config? cfg, DateTimeOffset start, DateTimeOffset end)
    {
        if (string.IsNullOrEmpty(url) || end <= start) return "";
        if (cfg is { HasSource: true })
        {
            var source = FormatSource(cfg.Source, start, end);
            if (string.IsNullOrEmpty(source)) return "";
            return string.Equals(cfg.Type, "default", StringComparison.OrdinalIgnoreCase)
                ? source
                : Append(url, cfg.Replace, source);
        }
        if (!url.Contains("/PLTV/", StringComparison.Ordinal)) return "";
        var playseek = "?playseek=" + FormatTime(start, "yyyyMMddHHmmss") + "-" + FormatTime(end, "yyyyMMddHHmmss");
        return Append(url, "/PLTV/,/TVOD/", playseek);
    }

    private static string Append(string url, string replace, string source)
    {
        var replay = url;
        var parts = (replace ?? "").Split(',', 2);
        if (parts.Length == 2 && parts[0].Length > 0)
        {
            try { replay = Regex.Replace(replay, parts[0], parts[1]); }
            catch { }
        }
        var q = replay.IndexOf('?');
        if (q >= 0 && q < replay.Length - 1)
        {
            source = source.Replace("?", "&", StringComparison.Ordinal);
        }
        return replay + source;
    }

    private static string FormatSource(string source, DateTimeOffset start, DateTimeOffset end)
    {
        return TokenPattern.Replace(source, m =>
        {
            var tag = TagPattern.Match(m.Value);
            if (!tag.Success) return "";
            return FormatToken(tag.Groups[1].Value, start, end);
        });
    }

    private static string FormatToken(string tag, DateTimeOffset start, DateTimeOffset end)
    {
        if (tag.StartsWith("utcend:", StringComparison.Ordinal)) return ToUnix(end).ToString();
        if (tag.StartsWith("utc:", StringComparison.Ordinal)) return ToUnix(start).ToString();
        var bracket = tag.IndexOf(')');
        if (bracket < 0) return "";
        if (tag.StartsWith("(b", StringComparison.Ordinal)) return FormatTime(start, tag[(bracket + 1)..]);
        if (tag.StartsWith("(e", StringComparison.Ordinal)) return FormatTime(end, tag[(bracket + 1)..]);
        return "";
    }

    private static long ToUnix(DateTimeOffset t) => t.ToUnixTimeSeconds();

    public static string FormatTime(DateTimeOffset t, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return "";
        if (pattern == "timestamp") return ToUnix(t).ToString();
        var sb = new StringBuilder(pattern.Length);
        for (var i = 0; i < pattern.Length;)
        {
            var c = pattern[i];
            if (!char.IsLetter(c))
            {
                sb.Append(c);
                i++;
                continue;
            }
            var run = 1;
            while (i + run < pattern.Length && pattern[i + run] == c) run++;
            if (!TryLetter(c, run, t, out var text)) return "";
            sb.Append(text);
            i += run;
        }
        return sb.ToString();
    }

    private static bool TryLetter(char c, int run, DateTimeOffset t, out string text)
    {
        text = "";
        switch (c)
        {
            case 'y': text = run >= 4 ? t.Year.ToString() : (t.Year % 100).ToString("D2"); break;
            case 'M': text = run >= 2 ? t.Month.ToString("D2") : t.Month.ToString(); break;
            case 'd': text = run >= 2 ? t.Day.ToString("D2") : t.Day.ToString(); break;
            case 'H': text = run >= 2 ? t.Hour.ToString("D2") : t.Hour.ToString(); break;
            case 'h': var h12 = t.Hour % 12 == 0 ? 12 : t.Hour % 12; text = run >= 2 ? h12.ToString("D2") : h12.ToString(); break;
            case 'm': text = run >= 2 ? t.Minute.ToString("D2") : t.Minute.ToString(); break;
            case 's': text = run >= 2 ? t.Second.ToString("D2") : t.Second.ToString(); break;
            default: return false;
        }
        return true;
    }
}
