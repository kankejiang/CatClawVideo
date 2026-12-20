using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CatClawVideo.Win.Services;

public sealed class CrossSourceCandidate
{
    public required Film Film { get; init; }
    public int Score { get; init; }
    public bool Exact { get; init; }
}

public sealed class CrossSourcePlayback
{
    public int LineIndex { get; init; }
    public int EpisodeIndex { get; init; }
    public string LineName { get; init; } = "";
    public string EpisodeName { get; init; } = "";
}

/// <summary>
/// 跨源找回纯逻辑（与 Android CrossSourceRules 同规则）：标题规范化/候选打分/剧集匹配。
/// 不依赖 WinUI/文件/网络，方便单测与两端行为对齐。
/// </summary>
public static class CrossSourceRules
{
    private static readonly Regex SeasonSuffix = new(
        @"[\s._·-]*(?:第\s*[0-9零一二三四五六七八九十百两]+\s*季|season\s*\d+|s\d{1,2})\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CountSuffix = new(
        @"[\s._·-]*(?:全集|全\s*\d+\s*集|更新至?\s*\d+\s*集|tv\s*版)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Brackets = new(@"[\[【(（][^\]】)）]*[\]】)）]", RegexOptions.Compiled);
    private static readonly Regex TokenSplit = new(@"[\s·:：/\\|\-_,，。!?！？【】\[\]()（）]+", RegexOptions.Compiled);

    public static IReadOnlyList<string> TitleQueries(string rawTitle, int limit = 4)
    {
        var raw = Nfkc(rawTitle.Trim());
        if (raw.Length == 0) return Array.Empty<string>();
        var set = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        void Add(string? value)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0 || list.Count >= limit || !set.Add(text)) return;
            list.Add(text);
        }
        Add(raw);
        var cleaned = CleanDisplay(raw);
        Add(cleaned);
        var noCount = StripCountSuffix(cleaned).Trim();
        Add(noCount);
        var bas = StripSeason(noCount).Trim();
        Add(bas);
        if (list.Count < limit && bas.Length > 0)
        {
            foreach (var token in TokenSplit.Split(bas))
            {
                var t = token.Trim();
                if (t.Length >= 2 && t.Any(ch => char.IsLetterOrDigit(ch))) Add(t);
                if (list.Count >= limit) break;
            }
        }
        return list;
    }

    public static string CleanDisplay(string rawTitle)
    {
        var text = Nfkc(rawTitle);
        text = Brackets.Replace(text, " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Trim(' ', '-', '_', '.', '·', '|', '/', '\\', ':');
    }

    public static string StripSeason(string rawTitle) => SeasonSuffix.Replace(Nfkc(rawTitle).Trim(), "").Trim();

    public static string StripCountSuffix(string rawTitle) => CountSuffix.Replace(Nfkc(rawTitle).Trim(), "").Trim();

    public static string NormalizedTitle(string rawTitle) => KeepLettersAndDigits(CleanDisplay(rawTitle));

    public static string BaseTitle(string rawTitle) =>
        KeepLettersAndDigits(StripSeason(StripCountSuffix(StripSeason(CleanDisplay(rawTitle)))));

    public static bool IsExactTitle(string sourceTitle, string candidateTitle)
    {
        var a = NormalizedTitle(sourceTitle);
        var b = NormalizedTitle(candidateTitle);
        return a.Length > 0 && a == b;
    }

    public static CrossSourceCandidate? Candidate(string sourceTitle, int sourceYear, Film film)
    {
        var sourceKey = NormalizedTitle(sourceTitle);
        var candKey = NormalizedTitle(film.Title);
        if (sourceKey.Length == 0 || candKey.Length == 0) return null;
        var exact = IsExactTitle(sourceTitle, film.Title);
        var sourceBase = BaseTitle(sourceTitle);
        var candBase = BaseTitle(film.Title);
        int score;
        if (exact)
        {
            score = 100;
        }
        else if (sourceBase.Length > 0 && sourceBase == candBase)
        {
            score = 76;
        }
        else if (sourceBase.Length >= 2 && candBase.Length >= 2 &&
                 (sourceBase.Contains(candBase, StringComparison.Ordinal) ||
                  candBase.Contains(sourceBase, StringComparison.Ordinal)))
        {
            score = 58;
        }
        else
        {
            var sourceTokens = Tokens(sourceTitle);
            var candTokens = Tokens(film.Title);
            var shared = sourceTokens.Intersect(candTokens).Count();
            var total = Math.Max(1, sourceTokens.Count);
            if (shared == 0 || (shared == 1 && total > 2)) return null;
            score = 36 + shared * 20 / total;
        }
        if (sourceYear > 0 && film.Year > 0)
        {
            if (sourceYear == film.Year) score += 14;
            else score -= exact ? 10 : 22;
        }
        if (!exact && SeasonNumber(sourceTitle) >= 0 && SeasonNumber(film.Title) < 0)
        {
            score -= 10;
        }
        if (score < 30) return null;
        return new CrossSourceCandidate { Film = film, Score = Math.Max(0, score), Exact = exact };
    }

    public static List<CrossSourceCandidate> Rank(string sourceTitle, int sourceYear, IEnumerable<Film> films)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CrossSourceCandidate>();
        foreach (var film in films)
        {
            var id = $"{film.RealSiteKey}#{film.RealItemId}";
            if (!seen.Add(id)) continue;
            var candidate = Candidate(sourceTitle, sourceYear, film);
            if (candidate is not null) result.Add(candidate);
        }
        return result
            .OrderByDescending(x => x.Exact)
            .ThenByDescending(x => x.Score)
            .ThenBy(x => x.Film.SourceName, StringComparer.Ordinal)
            .ThenBy(x => x.Film.Title, StringComparer.Ordinal)
            .ToList();
    }

    public static CrossSourcePlayback? PickPlayback(
        IReadOnlyList<PlayLineDto> lines,
        string? oldLineName,
        string? oldEpisodeName,
        double oldPosition)
    {
        if (lines.Count == 0) return null;
        var wantedLine = NormalizedTitle(oldLineName ?? "");
        var wantedEpisode = NormalizedTitle(oldEpisodeName ?? "");
        var order = Enumerable.Range(0, lines.Count)
            .OrderByDescending(i => wantedLine.Length > 0 &&
                                    NormalizedTitle(lines[i].Name) == wantedLine)
            .ToList();
        if (wantedEpisode.Length > 0)
        {
            var foundLine = -1;
            var foundEpisode = -1;
            var best = 0;
            foreach (var li in order)
            {
                var line = lines[li];
                for (var ei = 0; ei < line.Episodes.Count; ei++)
                {
                    var score = EpisodeMatch(wantedEpisode, line.Episodes[ei].Name);
                    if (score > best)
                    {
                        best = score;
                        foundLine = li;
                        foundEpisode = ei;
                    }
                }
            }
            if (foundLine >= 0 && foundEpisode >= 0)
            {
                var line = lines[foundLine];
                return new CrossSourcePlayback
                {
                    LineIndex = foundLine,
                    EpisodeIndex = foundEpisode,
                    LineName = line.Name,
                    EpisodeName = line.Episodes[foundEpisode].Name,
                };
            }
        }
        var firstLineIndex = order[0];
        var firstLine = lines[firstLineIndex];
        if (firstLine.Episodes.Count == 0) return null;
        return new CrossSourcePlayback
        {
            LineIndex = firstLineIndex,
            EpisodeIndex = 0,
            LineName = firstLine.Name,
            EpisodeName = firstLine.Episodes[0].Name,
        };
    }

    internal static int EpisodeMatch(string wantedNorm, string candidateName)
    {
        var cand = NormalizedTitle(candidateName);
        if (wantedNorm.Length == 0 || cand.Length == 0) return 0;
        if (wantedNorm == cand) return 100;
        if (wantedNorm.Length >= 2 && cand.Length >= 2 &&
            (wantedNorm.Contains(cand, StringComparison.Ordinal) ||
             cand.Contains(wantedNorm, StringComparison.Ordinal)))
        {
            return 75;
        }
        var a = EpisodeNumber(wantedNorm);
        var b = EpisodeNumber(cand);
        if (a >= 0 && b >= 0 && a == b) return 65;
        return 0;
    }

    private static int EpisodeNumber(string norm)
    {
        var m = Regex.Match(norm, @"第?(\d+)");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var num)) return num;
        var cn = Regex.Match(norm, @"(?<![0-9])[零一二三四五六七八九十两]+(?=集|话)");
        if (cn.Success)
        {
            var value = ChineseNumber(cn.Value);
            if (value >= 0) return value;
        }
        return -1;
    }

    private static int SeasonNumber(string raw)
    {
        var m = Regex.Match(Nfkc(raw),
            @"(?:第\s*([0-9零一二三四五六七八九十两]+)\s*季|season\s*(\d+)|s(\d{1,2}))",
            RegexOptions.IgnoreCase);
        if (!m.Success) return -1;
        var value = m.Groups[1].Value;
        if (value.Length == 0) value = m.Groups[2].Value;
        if (value.Length == 0) value = m.Groups[3].Value;
        if (int.TryParse(value, out var num)) return num;
        return ChineseNumber(value);
    }

    private static int ChineseNumber(string s)
    {
        var digits = new Dictionary<char, int>
        {
            ['零'] = 0, ['一'] = 1, ['二'] = 2, ['两'] = 2, ['三'] = 3, ['四'] = 4,
            ['五'] = 5, ['六'] = 6, ['七'] = 7, ['八'] = 8, ['九'] = 9,
        };
        var total = 0;
        var current = 0;
        foreach (var ch in s)
        {
            if (ch == '十')
            {
                total += (current == 0 ? 1 : current) * 10;
                current = 0;
            }
            else if (digits.TryGetValue(ch, out var d))
            {
                current = d;
            }
            else
            {
                return -1;
            }
        }
        return total + current;
    }

    private static HashSet<string> Tokens(string raw)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in TokenSplit.Split(CleanDisplay(raw)))
        {
            var k = NormalizedTitle(StripSeason(t));
            if (k.Length >= 2) result.Add(k);
        }
        return result;
    }

    private static string KeepLettersAndDigits(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string Nfkc(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormKC);
        }
        catch
        {
            return text;
        }
    }
}
