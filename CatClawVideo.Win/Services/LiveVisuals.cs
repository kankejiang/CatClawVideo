using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CatClawVideo.Win.Services;

/// <summary>频道徽标拆解：上标（CCTV / CGTN / CH…）+ 主字（1 / 湖南 / NEWS）+ 主题色下标。</summary>
public sealed record LiveEmblemSpec(string Top, string Main, int ToneIndex);

/// <summary>
/// 直播页 / 直播播放页共用的频道视觉逻辑（对齐 Android <c>LiveVisuals.kt</c>）：
/// 文字台标不依赖外链图片，频道主色按频道名稳定映射。
/// </summary>
public static class LiveVisuals
{
    // 深夜放映厅配色下的频道色：A = 主色（亮），B = 深色底。
    private static readonly (uint A, uint B)[] Tones =
    {
        (0xB54A36, 0x3A1712), // 0 CCTV 红
        (0xC08A2E, 0x3B2B13), // 1 琥珀
        (0xB4602C, 0x3A1E12), // 2 橙
        (0x3E7C74, 0x14302C), // 3 青
        (0x4E6B7A, 0x16262E), // 4 灰蓝
        (0x9E4A62, 0x33141E), // 5 玫红
        (0x6C4F8E, 0x241A30), // 6 紫
        (0x4E7350, 0x182818), // 7 绿
        (0x805A38, 0x2A1C10), // 8 棕
    };

    public const int ToneCctvRed = 0;
    public const int ToneAmber = 1;
    public const int ToneOrange = 2;
    public const int ToneTeal = 3;
    public const int ToneSlate = 4;
    public const int ToneRose = 5;
    public const int ToneViolet = 6;
    public const int ToneGreen = 7;
    public const int ToneBrown = 8;

    public static (Color A, Color B) ToneAt(int index)
    {
        var t = Tones[Math.Clamp(index, 0, Tones.Length - 1)];
        return (FromHex(t.A), FromHex(t.B));
    }

    private static Color FromHex(uint rgb) => ColorHelper.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>徽标底色（取主题色的深色 B，保证徽标上的纸色字可读）。</summary>
    public static SolidColorBrush EmblemBackground(string name, string group)
    {
        var spec = Emblem(name, group);
        var (_, b) = ToneAt(spec.ToneIndex);
        return new SolidColorBrush(b);
    }

    /// <summary>舞台 ident 的渐变背景：主色 A → 深色 B。</summary>
    public static LinearGradientBrush StageGradient(string name, string group)
    {
        var spec = Emblem(name, group);
        var (a, b) = ToneAt(spec.ToneIndex);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.08, 0),
            EndPoint = new Windows.Foundation.Point(0.95, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0xE8, a.R, a.G, a.B), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = b, Offset = 0.62 });
        brush.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(0xFF, 0x14, 0x11, 0x0E), Offset = 1 });
        return brush;
    }

    /// <summary>频道名 → 徽标文字 + 主题色（移植 Android liveEmblemSpec）。</summary>
    public static LiveEmblemSpec Emblem(string name, string group)
    {
        var raw = (name ?? "").Trim();
        if (raw.Length == 0)
        {
            raw = "频道";
        }
        var compact = raw.Replace(" ", "").Replace("　", "");
        var upper = compact.ToUpperInvariant();

        if (upper.StartsWith("CGTN", StringComparison.Ordinal))
        {
            var rest = compact[4..].Trim('-', '_', ' ');
            var main = rest.Length == 0 ? "NEWS" : (HasWide(rest) ? rest[..Math.Min(3, rest.Length)] : "NEWS");
            var tone = rest.Contains("纪录") || rest.Contains("纪实") ? ToneSlate : ToneTeal;
            return new LiveEmblemSpec("CGTN", main, tone);
        }

        if (upper.StartsWith("CCTV", StringComparison.Ordinal))
        {
            var m = Regex.Match(compact, @"^CCTV[\s\-_]*(\d+\+?|K)?");
            var num = m.Success ? m.Groups[1].Value : "";
            var tone = num == "2" ? ToneAmber
                : num.StartsWith("5", StringComparison.Ordinal) ? ToneOrange
                : num == "6" ? ToneCctvRed
                : num == "14" ? ToneRose
                : ToneCctvRed;
            return new LiveEmblemSpec("CCTV", num.Length == 0 ? "综合" : num, tone);
        }

        if (compact.StartsWith("央视", StringComparison.Ordinal))
        {
            var rest = compact[2..].Trim('-', '_', ' ');
            var tone = rest.Contains("财经") ? ToneAmber
                : rest.Contains("体育") ? ToneOrange
                : rest.Contains("少儿") ? ToneRose
                : rest.Contains("纪录") || rest.Contains("纪实") ? ToneSlate
                : ToneCctvRed;
            var main = rest.Length == 0 ? "综合" : rest[..Math.Min(3, rest.Length)];
            return new LiveEmblemSpec("CCTV", main, tone);
        }

        if (upper.StartsWith("CETV", StringComparison.Ordinal))
        {
            var m = Regex.Match(compact, @"^CETV[\s\-_]*(\d+)?");
            var num = m.Success ? m.Groups[1].Value : "";
            return new LiveEmblemSpec("CETV", num.Length == 0 ? "教育" : num, ToneTeal);
        }

        if (raw.StartsWith("频道", StringComparison.Ordinal))
        {
            var n = raw[2..].Trim('-', '_', ' ');
            return new LiveEmblemSpec("CH", n.Length == 0 ? "TV" : n[..Math.Min(3, n.Length)], ToneTeal);
        }

        // 卫视 / 地方台：去后缀取台名；3 字以内保留（黑龙江 / 内蒙古），更长的取前 2 字
        var baseName = raw;
        foreach (var sep in new[] { ' ', '　', '（', '(' })
        {
            var i = baseName.IndexOf(sep);
            if (i > 0)
            {
                baseName = baseName[..i];
            }
        }
        baseName = baseName.Trim();
        foreach (var suffix in new[] { "高清", "HD", "hd", "卫视", "电视台", "频道", "台" })
        {
            if (baseName.EndsWith(suffix, StringComparison.Ordinal) && baseName.Length > suffix.Length)
            {
                baseName = baseName[..^suffix.Length];
                break;
            }
        }
        baseName = baseName.Trim('-', '_', ' ');
        if (baseName.Length == 0)
        {
            baseName = raw[..Math.Min(2, raw.Length)];
        }
        if (baseName.Length > 3)
        {
            baseName = baseName[..2];
        }
        return new LiveEmblemSpec("", baseName, SatelliteTone(raw, group));
    }

    private static bool HasWide(string s)
    {
        foreach (var ch in s)
        {
            if (ch > 127)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>地方台 / 卫视：用频道名 + 分组做稳定哈希选色（不用 string.GetHashCode，跨进程会变）。</summary>
    public static int SatelliteTone(string name, string group)
    {
        var hash = 0;
        foreach (var ch in (name ?? "") + "|" + (group ?? ""))
        {
            hash = (hash * 31 + ch) & 0x7FFFFFFF;
        }
        // 避开 0（CCTV 红），给地方台用 1..8
        return 1 + hash % 8;
    }

    /// <summary>频道序号（1 起）格式化：01 / 02 …</summary>
    public static string ChannelNo(int zeroBasedIndex) => (zeroBasedIndex + 1).ToString("00");

    /// <summary>徽标上标是否要显示（空字符串不占行）。</summary>
    public static bool HasTop(string top) => !string.IsNullOrEmpty(top);
}
