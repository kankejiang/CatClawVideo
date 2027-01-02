using System.Collections.Concurrent;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 当前片库。真实片源加载成功时替换演示目录；页面只用 Film，不区分数据来自哪里。
/// </summary>
public static class CatalogStore
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Film> Map = new(StringComparer.Ordinal);
    /// <summary>
    /// 不在当前首页片库里、但用户点得进去的影片（聚合搜索结果 / 历史 / 收藏）。
    /// 首页片库被 Replace 时清空，避免跨站点切换后残留一堆旧对象。
    /// </summary>
    private static readonly Dictionary<string, Film> Extra = new(StringComparer.Ordinal);
    private static readonly Queue<string> ExtraOrder = new();
    private const int ExtraCapacity = 800;
    private static IReadOnlyList<Film> _films = Array.Empty<Film>();
    private static IReadOnlyList<CategoryDto> _categories = Array.Empty<CategoryDto>();
    private static string _activeCategoryId = "";
    private static string _siteKey = "";
    private static string _siteName = "";
    private static int _version;

    public static IReadOnlyList<Film> Films
    {
        get
        {
            lock (Gate)
            {
                return _films;
            }
        }
    }

    public static IReadOnlyList<CategoryDto> Categories
    {
        get
        {
            lock (Gate)
            {
                return _categories;
            }
        }
    }

    public static string ActiveCategoryId
    {
        get
        {
            lock (Gate)
            {
                return _activeCategoryId;
            }
        }
    }

    public static string SiteKey
    {
        get
        {
            lock (Gate)
            {
                return _siteKey;
            }
        }
    }

    public static string SiteName
    {
        get
        {
            lock (Gate)
            {
                return _siteName;
            }
        }
    }

    /// <summary>
    /// 片库替换代次。首页加载在开始时记下它，完成时若发现已被其它页面换源（Replace），
    /// 就丢弃这次旧结果，避免把刚换好的片库又覆盖回旧源。
    /// </summary>
    public static int Version
    {
        get
        {
            lock (Gate)
            {
                return _version;
            }
        }
    }

    public static IReadOnlyList<Film> Related(Film film, int take = 4)
    {
        var all = Films;
        var same = all.Where(x => x.Id != film.Id && x.Kind == film.Kind);
        var other = all.Where(x => x.Id != film.Id && x.Kind != film.Kind);
        return same.Concat(other).Take(take).ToList();
    }

    public static Film? Get(string? id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            lock (Gate)
            {
                if (Map.TryGetValue(id, out var found))
                {
                    return found;
                }
                if (Extra.TryGetValue(id, out var extra))
                {
                    return extra;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// 登记一部不在首页里的影片（聚合搜索/历史/收藏的结果）。
    /// 不传 id 也能进；详情页只按 id 找，所以 id 必须稳定。
    /// </summary>
    public static void Register(Film? film)
    {
        if (film is null || string.IsNullOrWhiteSpace(film.Id))
        {
            return;
        }
        lock (Gate)
        {
            if (Map.ContainsKey(film.Id))
            {
                return;
            }
            if (Extra.TryGetValue(film.Id, out _))
            {
                Extra[film.Id] = film;
                return;
            }
            // 满了只淘汰最旧登记的一条（LRU 语义），不再整表清空把最近搜索/历史都丢掉。
            while (Extra.Count >= ExtraCapacity && ExtraOrder.Count > 0)
            {
                var oldest = ExtraOrder.Dequeue();
                Extra.Remove(oldest);
            }
            Extra[film.Id] = film;
            ExtraOrder.Enqueue(film.Id);
        }
    }

    public static void Replace(
        IEnumerable<Film> films,
        IReadOnlyList<CategoryDto>? categories = null,
        string activeCategoryId = "",
        string siteKey = "",
        string siteName = "")
    {
        var list = films.Where(x => !string.IsNullOrWhiteSpace(x.Id)).ToList();
        lock (Gate)
        {
            _version++;
            _films = list;
            _categories = categories ?? Array.Empty<CategoryDto>();
            _activeCategoryId = activeCategoryId;
            _siteKey = siteKey;
            _siteName = siteName;
            Map.Clear();
            Extra.Clear();
            ExtraOrder.Clear();
            foreach (var film in list)
            {
                Map[film.Id] = film;
            }
        }
    }

    /// <summary>追加一页（滚动加载更多）：只补进 Map，不替换已有列表。</summary>
    public static void Append(IEnumerable<Film> films)
    {
        lock (Gate)
        {
            var list = _films.ToList();
            foreach (var film in films)
            {
                if (string.IsNullOrWhiteSpace(film.Id) || Map.ContainsKey(film.Id))
                {
                    continue;
                }
                list.Add(film);
                Map[film.Id] = film;
            }
            _films = list;
        }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            _films = Array.Empty<Film>();
            _categories = Array.Empty<CategoryDto>();
            _activeCategoryId = "";
            _siteKey = "";
            _siteName = "";
            Map.Clear();
            Extra.Clear();
            ExtraOrder.Clear();
        }
    }
}
