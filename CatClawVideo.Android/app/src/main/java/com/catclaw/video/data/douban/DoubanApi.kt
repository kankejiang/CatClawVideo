package com.catclaw.video.data.douban

import android.util.Log
import com.catclaw.video.data.model.CastMember
import com.catclaw.video.data.net.Http
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.net.URLEncoder
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

/**
 * 豆瓣公开榜单（移植 TVBox `UserFragment#setDouBanData` / `SearchActivity` 热词）。
 *
 * <p>TVBox 用豆瓣「年度热门」补充首页没有推荐时的空档，并提供搜索热词。
 * 这里同样做了按天内存缓存，避免每次回到「我的」页都重新请求。</p>
 */
object DoubanApi {

    /** 浏览器 UA：豆瓣接口对 okhttp 默认 UA 会返回空/403。 */
    const val BROWSER_UA =
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36"

    private const val REFERER = "https://www.douban.com/"

    /** 年度热门（TVBox 同款接口）。 */
    private const val HOT_URL =
        "https://movie.douban.com/j/new_search_subjects?sort=U&range=0,10&tags=&playable=1&start=0&year_range=%d,%d"

    /** 热门搜索词（TVBox 同款接口）。 */
    private const val HOT_WORDS_URL =
        "https://movie.douban.com/j/search_subjects?type=tv&tag=%E7%83%AD%E9%97%A8&sort=recommend&page_limit=20&page_start=0"

    /** 网络失败时的兜底热词（照抄 TVBox）。 */
    val DEFAULT_HOT_WORDS = listOf(
        "家业", "主角", "低智商犯罪", "苏超", "书卷一梦",
        "美人余", "藏海传", "长安的荔枝", "庆余年", "凡人修仙传",
    )

    data class HotVideo(
        val title: String,
        val rate: String,
        val cover: String,
        val url: String,
    )

    data class Credits(
        val director: String?,
        val actors: List<CastMember>,
        val writers: String? = null,
    )

    data class CelebrityInfo(
        val name: String,
        val latinName: String?,
        val cover: String?,
        val info: List<Pair<String, String>>,
        val shortInfo: String?,
        val works: List<CelebrityWork> = emptyList(),
    )

    data class CelebrityWork(
        val title: String,
        val year: String?,
        val rating: String?,
        val role: String?,
        val subtype: String?,
    )

    @Volatile
    private var hotDay: String = ""

    @Volatile
    private var hotCache: List<HotVideo> = emptyList()

    @Volatile
    private var wordDay: String = ""

    @Volatile
    private var wordCache: List<String> = emptyList()

    private val creditsCache = ConcurrentHashMap<String, Credits>()
    private val celebrityCache = ConcurrentHashMap<String, CelebrityInfo>()

    /** 豆瓣年度热门；失败返回空列表（调用方据此隐藏整块区域）。 */
    suspend fun yearlyHot(force: Boolean = false): List<HotVideo> = withContext(Dispatchers.IO) {
        val day = today()
        if (!force && hotDay == day && hotCache.isNotEmpty()) return@withContext hotCache
        val year = day.substring(0, 4)
        val body = runCatching {
            Http.getText(
                String.format(Locale.US, HOT_URL, year.toIntOrNull() ?: 2026, year.toIntOrNull() ?: 2026),
                ua = BROWSER_UA,
                referer = REFERER,
            )
        }.getOrNull()
        if (body == null || !body.ok || body.body.isBlank()) {
            Log.w("DoubanApi", "年度热门请求失败：${body?.code ?: -1} ${body?.error.orEmpty()}")
            return@withContext hotCache
        }
        val list = parseHot(body.body)
        if (list.isNotEmpty()) {
            hotCache = list
            hotDay = day
        }
        list
    }

    /** 热门搜索词；失败时使用 TVBox 的内置列表。 */
    suspend fun hotWords(force: Boolean = false): List<String> = withContext(Dispatchers.IO) {
        val day = today()
        if (!force && wordDay == day && wordCache.isNotEmpty()) return@withContext wordCache
        val body = runCatching {
            Http.getText(HOT_WORDS_URL, ua = BROWSER_UA, referer = REFERER)
        }.getOrNull()
        val parsed = if (body != null && body.ok && body.body.isNotBlank()) {
            parseWords(body.body)
        } else {
            emptyList()
        }
        val list = parsed.ifEmpty { DEFAULT_HOT_WORDS }
        if (parsed.isNotEmpty()) {
            wordCache = list
            wordDay = day
        }
        list
    }

    /**
     * 职演员兜底：普通订阅大多没带 `vod_actor` / `vod_director`，详情页缺人时再用
     * 豆瓣公开接口补一次。先 `subject_suggest` 精确匹配片名+年份，再用移动端
     * `celebrities` 取演员头像、角色名和导演。任何一步失败都静默返回 null，不阻塞详情页。
     */
    suspend fun credits(title: String, year: String?): Credits? = withContext(Dispatchers.IO) {
        val clean = title.trim()
        if (clean.isEmpty()) return@withContext null
        val key = "$clean|${year.orEmpty()}"
        creditsCache[key]?.let { return@withContext it }
        val wantedYear = year?.trim()?.toIntOrNull()
        val normalizedTitle = normalizeTitle(clean)

        val suggest = runCatching {
            Http.getText(
                "https://movie.douban.com/j/subject_suggest?q=" +
                    URLEncoder.encode(clean, "UTF-8"),
                ua = BROWSER_UA,
                referer = REFERER,
            )
        }.getOrNull()
        if (suggest == null || !suggest.ok || suggest.body.isBlank()) return@withContext null
        val candidates = runCatching { org.json.JSONArray(suggest.body) }.getOrNull()
            ?: return@withContext null
        var subjectId: String? = null
        for (i in 0 until candidates.length()) {
            val obj = candidates.optJSONObject(i) ?: continue
            if (normalizeTitle(obj.optString("title")) != normalizedTitle) continue
            val candidateYear = obj.optString("year").toIntOrNull() ?: 0
            if (wantedYear != null && candidateYear > 0 && candidateYear != wantedYear) continue
            subjectId = obj.optString("id").takeIf { it.isNotBlank() }
            break
        }
        val id = subjectId ?: return@withContext null
        // celebrities 比 subject_abstract 多头像与角色；Referer 必须是该条目的豆瓣页
        val celebrities = runCatching {
            Http.getText(
                "https://m.douban.com/rexxar/api/v2/movie/$id/celebrities?start=0&count=100",
                ua = BROWSER_UA,
                referer = "https://movie.douban.com/subject/$id/",
            )
        }.getOrNull()
        var result: Credits? = null
        if (celebrities != null && celebrities.ok && celebrities.body.isNotBlank()) {
            val root = runCatching { JSONObject(celebrities.body) }.getOrNull()
            if (root != null) {
                val actorCast = parseCelebrities(root.optJSONArray("actors"))
                val directors = parseCelebrityNames(root.optJSONArray("directors"))
                if (actorCast.isNotEmpty() || directors.isNotEmpty()) {
                    result = Credits(
                        director = directors.joinToString(" / ").ifEmpty { null },
                        actors = actorCast,
                    )
                }
            }
        }
        // 旧接口兜底：只拿姓名也总比完全不显示强
        if (result == null) {
            val abstract = runCatching {
                Http.getText(
                    "https://movie.douban.com/j/subject_abstract?subject_id=$id",
                    ua = BROWSER_UA,
                    referer = REFERER,
                )
            }.getOrNull()
            if (abstract != null && abstract.ok && abstract.body.isNotBlank()) {
                val subject = runCatching {
                    JSONObject(abstract.body).optJSONObject("subject")
                }.getOrNull()
                if (subject != null) {
                    val actors = parseAbstractNames(subject.optJSONArray("actors"))
                        .map { CastMember(it) }
                    val directors = parseAbstractNames(subject.optJSONArray("directors"))
                    if (actors.isNotEmpty() || directors.isNotEmpty()) {
                        result = Credits(
                            director = directors.joinToString(" / ").ifEmpty { null },
                            actors = actors,
                        )
                    }
                }
            }
        }
        val finalResult = result ?: return@withContext null
        creditsCache[key] = finalResult
        finalResult
    }

    private fun parseCelebrities(array: org.json.JSONArray?): List<CastMember> {
        if (array == null) return emptyList()
        val out = ArrayList<CastMember>()
        val seen = HashSet<String>()
        for (i in 0 until array.length()) {
            val obj = array.optJSONObject(i) ?: continue
            val name = obj.optString("name").trim()
            if (name.isEmpty() || !seen.add(name)) continue
            val avatar = obj.optJSONObject("avatar")
            val avatarUrl = avatar?.optString("large")?.trim()?.takeIf { it.isNotEmpty() }
                ?: avatar?.optString("normal")?.trim()?.takeIf { it.isNotEmpty() }
            val character = obj.optString("character").trim().takeIf {
                it.isNotEmpty() && it != "演员"
            }
            out.add(
                CastMember(
                    name = name,
                    character = character,
                    avatarUrl = avatarUrl,
                    doubanId = obj.optString("id").trim().takeIf { it.isNotEmpty() },
                )
            )
        }
        return out
    }

    private fun parseCelebrityNames(array: org.json.JSONArray?): List<String> {
        if (array == null) return emptyList()
        return buildList {
            for (i in 0 until array.length()) {
                array.optJSONObject(i)?.optString("name")?.trim()
                    ?.takeIf { it.isNotEmpty() }?.let(::add)
            }
        }.distinct()
    }

    private fun parseAbstractNames(array: org.json.JSONArray?): List<String> {
        if (array == null) return emptyList()
        return buildList {
            for (i in 0 until array.length()) {
                array.optString(i).trim().takeIf { it.isNotEmpty() }?.let(::add)
            }
        }.distinct()
    }

    /** 演职员弹窗用：豆瓣影人详情 + 代表作品。 */
    suspend fun celebrity(id: String): CelebrityInfo? = withContext(Dispatchers.IO) {
        if (id.isBlank()) return@withContext null
        celebrityCache[id]?.let { return@withContext it }
        val referer = "https://movie.douban.com/celebrity/$id/"
        val profileBody = runCatching {
            Http.getText(
                "https://m.douban.com/rexxar/api/v2/celebrity/$id",
                ua = BROWSER_UA,
                referer = referer,
            )
        }.getOrNull()
        if (profileBody == null || !profileBody.ok || profileBody.body.isBlank()) {
            return@withContext null
        }
        val root = runCatching { JSONObject(profileBody.body) }.getOrNull()
            ?: return@withContext null
        val name = root.optString("title").trim()
        if (name.isEmpty()) return@withContext null
        val cover = root.optJSONObject("cover")?.optJSONObject("large")
            ?.optString("url")?.trim()?.takeIf { it.isNotEmpty() }
            ?: root.optJSONObject("cover_img")?.optString("url")?.trim()?.takeIf { it.isNotEmpty() }
        val extra = root.optJSONObject("extra")
        val info = buildList {
            val array = extra?.optJSONArray("info") ?: return@buildList
            for (i in 0 until array.length()) {
                val pair = array.optJSONArray(i) ?: continue
                if (pair.length() < 2) continue
                val key = pair.optString(0).trim()
                val value = pair.optString(1).trim()
                if (key.isNotEmpty() && value.isNotEmpty()) add(key to value)
            }
        }
        val shortInfo = extra?.optString("short_info")?.trim()?.takeIf { it.isNotEmpty() }
        val works = runCatching {
            fetchCelebrityWorks(id, referer)
        }.getOrDefault(emptyList())
        val result = CelebrityInfo(
            name = name,
            latinName = root.optString("latin_title").trim().takeIf { it.isNotEmpty() },
            cover = cover,
            info = info,
            shortInfo = shortInfo,
            works = works,
        )
        celebrityCache[id] = result
        result
    }

    private suspend fun fetchCelebrityWorks(id: String, referer: String): List<CelebrityWork> {
        val body = runCatching {
            Http.getText(
                "https://m.douban.com/rexxar/api/v2/celebrity/$id/works?start=0&count=12",
                ua = BROWSER_UA,
                referer = referer,
            )
        }.getOrNull()
        if (body == null || !body.ok || body.body.isBlank()) return emptyList()
        val root = runCatching { JSONObject(body.body) }.getOrNull() ?: return emptyList()
        val array = root.optJSONArray("works") ?: return emptyList()
        val out = ArrayList<CelebrityWork>()
        for (i in 0 until array.length()) {
            val item = array.optJSONObject(i) ?: continue
            val work = item.optJSONObject("work") ?: continue
            val title = work.optString("title").trim()
            if (title.isEmpty()) continue
            val role = item.optJSONArray("roles")?.optString(0)?.trim()
                ?.takeIf { it.isNotEmpty() }
            val rating = work.optJSONObject("rating")?.optDouble("value", 0.0)
                ?.takeIf { it > 0 }?.let { String.format(Locale.US, "%.1f", it) }
            out.add(
                CelebrityWork(
                    title = title,
                    year = work.optString("year").trim().takeIf { it.isNotEmpty() },
                    rating = rating,
                    role = role,
                    subtype = work.optString("subtype").trim().takeIf { it.isNotEmpty() },
                )
            )
        }
        return out
    }

    private fun normalizeTitle(raw: String): String =
        raw.replace("\u3000", "")
            .replace(Regex("\\s+"), "")
            .replace('（', '(')
            .replace('）', ')')
            .replace('：', ':')
            .trim()

    private fun parseHot(json: String): List<HotVideo> {
        return try {
            val array = JSONObject(json).optJSONArray("data") ?: return emptyList()
            val out = ArrayList<HotVideo>(array.length())
            for (i in 0 until array.length()) {
                val obj = array.optJSONObject(i) ?: continue
                val title = obj.optString("title").trim()
                if (title.isEmpty()) continue
                val cover = obj.optString("cover").trim()
                out.add(
                    HotVideo(
                        title = title,
                        rate = obj.optString("rate").trim(),
                        // 豆瓣图床无 Referer 会 418：沿用 TVBox 的 cover@Header=… 约定
                        cover = if (cover.isEmpty()) "" else
                            "$cover@Referer=$REFERER@User-Agent=$BROWSER_UA",
                        url = obj.optString("url").trim(),
                    )
                )
            }
            out
        } catch (t: Throwable) {
            Log.w("DoubanApi", "解析年度热门失败：${t.message}")
            emptyList()
        }
    }

    private fun parseWords(json: String): List<String> {
        return try {
            val array = JSONObject(json).optJSONArray("subjects") ?: return emptyList()
            val out = LinkedHashSet<String>()
            for (i in 0 until array.length()) {
                val title = array.optJSONObject(i)?.optString("title")?.trim().orEmpty()
                if (title.isNotEmpty()) out.add(title)
            }
            out.toList()
        } catch (t: Throwable) {
            Log.w("DoubanApi", "解析热词失败：${t.message}")
            emptyList()
        }
    }

    private fun today(): String =
        SimpleDateFormat("yyyyMMdd", Locale.US).format(Date())
}
