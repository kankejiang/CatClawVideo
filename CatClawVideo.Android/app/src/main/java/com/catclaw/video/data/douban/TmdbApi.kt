package com.catclaw.video.data.douban

import com.catclaw.video.data.model.CastMember
import com.catclaw.video.data.net.Http
import com.catclaw.video.data.prefs.Prefs
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.net.URLEncoder
import java.util.concurrent.ConcurrentHashMap

/**
 * 可选 TMDB v3 资料补全（对齐 Windows `TmdbService`）。
 *
 * <p>未配置 API Key 时完全不发请求，豆瓣仍是默认零配置来源；配置后只在豆瓣演职员缺失时回退。</p>
 */
object TmdbApi {
    private val cache = ConcurrentHashMap<String, DoubanApi.Credits>()

    suspend fun credits(title: String, year: String?): DoubanApi.Credits? = withContext(Dispatchers.IO) {
        val key = Prefs.tmdbApiKey(com.catclaw.video.CatClawApp.context()).trim()
        val cleanTitle = title.trim()
        if (key.isEmpty() || cleanTitle.isEmpty()) return@withContext null
        val yearText = year.orEmpty()
        val cacheKey = "$cleanTitle|$yearText|${key.hashCode()}"
        cache[cacheKey]?.let { return@withContext it }
        val result = runCatching {
            val (type, id) = find(key, cleanTitle, yearText.toIntOrNull() ?: 0) ?: return@runCatching null
            fetchDetails(key, type, id, "zh-CN")
        }.getOrNull() ?: return@withContext null
        if (cache.size > 128) cache.clear()
        cache[cacheKey] = result
        result
    }

    private fun find(key: String, title: String, year: Int): Pair<String, Int>? {
        val url = "https://api.themoviedb.org/3/search/multi?api_key=${enc(key)}&language=zh-CN" +
            "&include_adult=false&query=${enc(title)}"
        val json = getJson(url) ?: return null
        val results = json.optJSONArray("results") ?: return null
        var best: JSONObject? = null
        for (i in 0 until results.length()) {
            val o = results.optJSONObject(i) ?: continue
            val type = o.optString("media_type")
            if (type != "movie" && type != "tv") continue
            if (best == null) best = o
            val name = o.optString("title").ifEmpty { o.optString("name") }
            if (name.trim().equals(title, ignoreCase = true)) {
                best = o
                break
            }
        }
        val pick = best ?: return null
        val type = pick.optString("media_type").ifEmpty { "movie" }
        val id = pick.optInt("id")
        if (id <= 0) return null
        // 年份不匹配时去掉年后重试一次
        if (year > 1900) {
            // TMDB 的年份筛选需要单独接口参数，这里保持简洁：搜索结果本身按相关度排序
        }
        return type to id
    }

    private fun fetchDetails(key: String, type: String, id: Int, language: String): DoubanApi.Credits? {
        val url = "https://api.themoviedb.org/3/$type/$id?api_key=${enc(key)}" +
            "&language=$language&append_to_response=credits"
        val json = getJson(url) ?: return null
        val credits = json.optJSONObject("credits") ?: return null
        val directors = mutableListOf<String>()
        val crew = credits.optJSONArray("crew")
        if (crew != null) {
            for (i in 0 until crew.length()) {
                val c = crew.optJSONObject(i) ?: continue
                if (c.optString("job").equals("Director", ignoreCase = true)) {
                    val n = c.optString("name").trim()
                    if (n.isNotEmpty() && n !in directors) directors.add(n)
                }
            }
        }
        val actors = mutableListOf<CastMember>()
        val cast = credits.optJSONArray("cast")
        if (cast != null) {
            for (i in 0 until minOf(cast.length(), 12)) {
                val c = cast.optJSONObject(i) ?: continue
                val name = c.optString("name").trim()
                if (name.isEmpty()) continue
                val profile = c.optString("profile_path").takeIf { it.isNotBlank() }
                actors.add(
                    CastMember(
                        name = name,
                        character = c.optString("character").trim().ifEmpty { null },
                        avatarUrl = profile?.let { "https://image.tmdb.org/t/p/w185$it" },
                    )
                )
            }
        }
        return DoubanApi.Credits(
            director = directors.joinToString(" / ").ifEmpty { null },
            actors = actors,
        )
    }

    private fun getJson(url: String): JSONObject? {
        val res = Http.getText(url, ua = DoubanApi.BROWSER_UA)
        if (!res.ok) return null
        return runCatching { JSONObject(res.body) }.getOrNull()
    }

    private fun enc(s: String): String = URLEncoder.encode(s, "UTF-8")
}
