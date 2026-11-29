using System.Collections.Concurrent;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 当前片库。真实片源加载成功时替换演示目录；页面只用 Film，不区分数据来自哪里。
/// </summary>
public static class CatalogStore
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Film> Map = new(StringComparer.Ordinal);
    private static IReadOnlyList<Film> _films = Array.Empty<Film>();
    private static IReadOnlyList<CategoryDto> _categories = Array.Empty<CategoryDto>();
    private static string _activeCategoryId = "";
    private static string _siteKey = "";
    private static string _siteName = "";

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
            }
        }
        return null;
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
            _films = list;
            _categories = categories ?? Array.Empty<CategoryDto>();
            _activeCategoryId = activeCategoryId;
            _siteKey = siteKey;
            _siteName = siteName;
            Map.Clear();
            foreach (var film in list)
            {
                Map[film.Id] = film;
            }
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
        }
    }
}
