package com.catclaw.video.data.douban

import android.util.Log
import com.catclaw.video.data.net.Http
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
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

    @Volatile
    private var hotDay: String = ""

    @Volatile
    private var hotCache: List<HotVideo> = emptyList()

    @Volatile
    private var wordDay: String = ""

    @Volatile
    private var wordCache: List<String> = emptyList()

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
