package com.catclaw.video.data.danmaku

import android.content.Context
import android.util.Log
import com.catclaw.video.data.net.Http
import com.catclaw.video.data.prefs.Prefs
import com.github.catvod.crawler.js.Trans
import java.net.URLEncoder
import org.json.JSONArray
import org.json.JSONObject

/**
 * 弹幕搜索接口（移植自 TVBox `DanmakuApi`）。
 *
 * <p>TVBox 的弹幕来源优先级：自定义接口 > 订阅顶层 `danmaku` > 内置弹弹play 镜像。
 * 内置接口是两段式：先按「片名 + 集数」搜到 episodeId，再取该集的评论 JSON
 * （`comments[].p/m`，和 bilibili XML 同构，交给 [DanmakuSource] 解析）。</p>
 *
 * <p>自定义接口支持 TVBox 的两种约定：</p>
 * <ul>
 *   <li>URL 含 `{name}` / `{episode}` 占位符：GET 替换后请求；</li>
 *   <li>URL 以 `/danmaku` 结尾：POST 表单 `name` / `episode`。</li>
 * </ul>
 * 响应可以是弹幕内容本身（XML / 弹弹play JSON），也可以是 `{ "url": "..." }`
 * 或 URL 列表，拿到后再取一次内容。
 */
object DanmakuApi {

    /** TVBox 内置的弹弹play 镜像。 */
    const val BUILTIN_API = "https://logvardanmu.konfan.cn/87654321"

    private const val TAG = "DanmakuApi"
    private const val MAX_RESULTS = 80

    data class Result(
        val name: String,
        val url: String,
        val builtIn: Boolean = false,
    )

    /** 当前生效的接口地址（空 = 不可用）。 */
    fun effectiveApi(context: Context, configTemplate: String?): String {
        if (Prefs.danmakuUseDefault(context)) return BUILTIN_API
        val custom = Prefs.danmakuApi(context).trim()
        if (custom.isNotEmpty()) return custom
        val config = configTemplate?.trim().orEmpty()
        // 订阅里的 danmaku 常指向 TVBox 自带的本机代理（127.0.0.1:5266），
        // 没有移植那套 server 时直接走内置接口，避免每次白等超时。
        if (config.isNotEmpty()) {
            return if (isLocalAddress(config)) BUILTIN_API else config
        }
        return BUILTIN_API
    }

    fun canSearch(context: Context, configTemplate: String?): Boolean =
        Prefs.danmaku(context) && effectiveApi(context, configTemplate).isNotBlank()

    /** 自动匹配并返回弹幕内容（XML 或弹弹play JSON）；失败返回 null。 */
    fun search(
        context: Context,
        name: String,
        episode: String,
        configTemplate: String?,
    ): String? {
        val api = effectiveApi(context, configTemplate)
        if (api.isBlank()) return null
        return try {
            val content = trySearch(api, name, episode)
            if (content == null && api.trimEnd('/') != BUILTIN_API.trimEnd('/')) {
                trySearch(BUILTIN_API, name, episode)
            } else {
                content
            }
        } catch (t: Throwable) {
            Log.w(TAG, "search failed: ${t.message}")
            null
        }
    }

    private fun trySearch(api: String, name: String, episode: String): String? =
        if (isBuiltInStyle(api)) builtinSearch(normalizeBase(api), name, episode)
        else customSearch(api, name, episode)

    /** 弹幕搜索结果列表（给「搜索弹幕」弹窗用）。 */
    fun searchList(
        context: Context,
        name: String,
        episode: String,
        configTemplate: String?,
    ): List<Result> {
        val api = effectiveApi(context, configTemplate)
        if (api.isBlank()) return emptyList()
        return try {
            val results = trySearchList(api, name, episode)
            if (results.isEmpty() && api.trimEnd('/') != BUILTIN_API.trimEnd('/')) {
                trySearchList(BUILTIN_API, name, episode)
            } else {
                results
            }
        } catch (t: Throwable) {
            Log.w(TAG, "searchList failed: ${t.message}")
            emptyList()
        }
    }

    private fun trySearchList(api: String, name: String, episode: String): List<Result> =
        if (isBuiltInStyle(api)) builtinSearchList(normalizeBase(api), name)
        else customSearchList(api, name, episode)

    /** 加载某条搜索结果对应的弹幕内容。 */
    fun load(result: Result): String? {
        val url = result.url.trim()
        if (url.isEmpty()) return null
        if (url.startsWith("<")) return url
        if (url.startsWith("{") && isCommentJson(url)) return url
        return fetchContent(url)
    }

    // ── 内置接口（弹弹play 风格） ──────────────────────────────

    private fun builtinSearch(baseUrl: String, name: String, episode: String): String? {
        val simpleName = Trans.t2s(name)
        val simpleEpisode = Trans.t2s(episode)
        val number = extractEpisodeNumber(simpleEpisode)

        val queries = buildList {
            if (number > 0) add(number.toString())
            add("")
        }
        for (query in queries) {
            val url = "$baseUrl/api/v2/search/episodes?anime=${enc(simpleName)}" +
                if (query.isNotEmpty()) "&episode=${enc(query)}" else ""
            val body = get(url) ?: continue
            val match = findEpisode(body, simpleEpisode, allowMovieFallback = false)
            if (match != null) return comment(baseUrl, match.id)
            if (isMovieSearchResult(body)) return null
        }

        // 按番剧名兜底
        val animeBody = get("$baseUrl/api/v2/search/anime?keyword=${enc(simpleName)}") ?: return null
        val animeId = findAnimeId(animeBody) ?: return null
        val bangumi = get("$baseUrl/api/v2/bangumi/$animeId") ?: return null
        val match = findEpisode(bangumi, simpleEpisode, allowMovieFallback = true) ?: return null
        return comment(baseUrl, match.id)
    }

    private fun builtinSearchList(baseUrl: String, name: String): List<Result> {
        val simpleName = Trans.t2s(name)
        val body = get("$baseUrl/api/v2/search/episodes?anime=${enc(simpleName)}") ?: return emptyList()
        val root = runCatching { JSONObject(body) }.getOrNull() ?: return emptyList()
        val out = LinkedHashMap<String, Result>()

        fun append(array: JSONArray?, animeName: String) {
            if (array == null) return
            for (i in 0 until array.length()) {
                val item = array.optJSONObject(i) ?: continue
                val id = firstString(item, "episodeId", "id")
                if (id.isEmpty()) continue
                val epTitle = firstString(item, "episodeTitle", "title", "name")
                val display = listOf(animeName, epTitle).filter { it.isNotBlank() }.joinToString(" ")
                val url = "$baseUrl/api/v2/comment/$id?format=json"
                out[url] = Result(display.ifBlank { id }, url, builtIn = true)
                if (out.size >= MAX_RESULTS) return
            }
        }

        append(root.optJSONArray("episodes"), firstString(root, "animeTitle", "title", "name"))
        val bangumi = root.optJSONObject("bangumi")
        if (bangumi != null) {
            append(bangumi.optJSONArray("episodes"), firstString(bangumi, "animeTitle", "title", "name"))
        }
        for (key in listOf("animes", "anime", "data")) {
            val array = root.optJSONArray(key) ?: continue
            for (i in 0 until array.length()) {
                val anime = array.optJSONObject(i) ?: continue
                val animeName = firstString(anime, "animeTitle", "title", "name")
                append(anime.optJSONArray("episodes"), animeName)
                anime.optJSONObject("bangumi")?.let {
                    append(it.optJSONArray("episodes"), animeName)
                }
                if (out.size >= MAX_RESULTS) break
            }
        }
        return out.values.toList()
    }

    private fun comment(baseUrl: String, episodeId: String): String? {
        val body = get("$baseUrl/api/v2/comment/${episodeId}?format=json") ?: return null
        return body.takeIf { isCommentJson(it) }
    }

    private fun findAnimeId(body: String): String? {
        val root = runCatching { JSONObject(body) }.getOrNull() ?: return null
        val array = root.optJSONArray("animes")
            ?: root.optJSONArray("anime")
            ?: root.optJSONArray("data")
            ?: return null
        val first = array.optJSONObject(0) ?: return null
        return firstString(first, "animeId", "id").ifBlank { null }
    }

    private data class EpisodeMatch(val id: String, val title: String, val number: Int)

    private data class EpisodeList(val items: JSONArray, val movie: Boolean)

    /** 在搜索/番剧响应里找与 [episode] 匹配的集；找不到返回 null。 */
    private fun findEpisode(body: String, episode: String, allowMovieFallback: Boolean): EpisodeMatch? {
        val root = runCatching { JSONObject(body) }.getOrNull() ?: return null
        val lists = mutableListOf<EpisodeList>()
        root.optJSONArray("episodes")?.let { lists.add(EpisodeList(it, isMovieType(root))) }
        root.optJSONObject("bangumi")?.let { bangumi ->
            bangumi.optJSONArray("episodes")?.let {
                lists.add(EpisodeList(it, isMovieType(bangumi)))
            }
        }
        for (key in listOf("animes", "anime", "data")) {
            val array = root.optJSONArray(key) ?: continue
            for (i in 0 until array.length()) {
                val anime = array.optJSONObject(i) ?: continue
                anime.optJSONArray("episodes")?.let {
                    lists.add(EpisodeList(it, isMovieType(anime)))
                }
                anime.optJSONObject("bangumi")?.optJSONArray("episodes")?.let {
                    lists.add(EpisodeList(it, isMovieType(anime)))
                }
            }
        }
        if (lists.isEmpty()) return null

        val targetNumber = extractEpisodeNumber(episode)
        var first: EpisodeMatch? = null
        var firstMovie: EpisodeMatch? = null
        var firstMandarinMovie: EpisodeMatch? = null
        var firstCantoneseMovie: EpisodeMatch? = null
        for (list in lists) {
            for (i in 0 until list.items.length()) {
                val item = list.items.optJSONObject(i) ?: continue
                val id = firstString(item, "episodeId", "id")
                if (id.isEmpty()) continue
                val title = firstString(item, "episodeTitle", "title", "name")
                val number = parseEpisodeNumber(firstString(item, "episodeNumber", "number", "sort"))
                val match = EpisodeMatch(id, title, number)
                if (first == null && !list.movie) first = match
                if (list.movie) {
                    if (firstMovie == null) firstMovie = match
                    if (title.contains("国语") || title.contains("普通话")) {
                        if (firstMandarinMovie == null) firstMandarinMovie = match
                    }
                    if (title.contains("粤语") && firstCantoneseMovie == null) {
                        firstCantoneseMovie = match
                    }
                }
                if (episode.isNotEmpty() && title.contains(episode)) return match
                if (targetNumber > 0 && number == targetNumber) return match
                if (targetNumber > 0 && extractNumber(title) == targetNumber) return match
            }
        }
        if (episode.isEmpty()) return first ?: firstMovie
        if (allowMovieFallback && firstMovie != null) {
            return if (episode.contains("粤语")) {
                firstCantoneseMovie ?: firstMovie
            } else {
                firstMandarinMovie ?: firstMovie
            }
        }
        return null
    }

    private fun isMovieSearchResult(body: String): Boolean = try {
        val root = JSONObject(body)
        val array = root.optJSONArray("animes")
            ?: root.optJSONArray("anime")
            ?: root.optJSONArray("data")
        var movie = false
        if (array != null) {
            for (i in 0 until array.length()) {
                val anime = array.optJSONObject(i) ?: continue
                if (isMovieType(anime) && anime.optJSONArray("episodes") != null) {
                    movie = true
                    break
                }
            }
        }
        movie
    } catch (_: Throwable) {
        false
    }

    private fun isMovieType(obj: JSONObject): Boolean {
        if (obj.optString("type") == "电影") return true
        if (obj.optString("typeDescription") == "电影") return true
        obj.optJSONObject("bangumi")?.let { if (it.optString("type") == "电影") return true }
        for (key in listOf("animes", "anime", "data")) {
            val array = obj.optJSONArray(key) ?: continue
            for (i in 0 until array.length()) {
                if (array.optJSONObject(i)?.optString("type") == "电影") return true
            }
        }
        return false
    }

    // ── 自定义接口 ────────────────────────────────────────────

    private fun customSearch(api: String, name: String, episode: String): String? {
        val text = requestCustom(api, name, episode) ?: return null
        if (isContent(text)) return text
        val url = parseUrl(text) ?: return null
        return fetchContent(url)
    }

    private fun customSearchList(api: String, name: String, episode: String): List<Result> {
        val text = requestCustom(api, name, episode) ?: return emptyList()
        if (isContent(text)) {
            return listOf(Result("当前接口返回的弹幕", text))
        }
        return parseResultList(text)
    }

    private fun requestCustom(api: String, name: String, episode: String): String? {
        val simpleName = Trans.t2s(name)
        val simpleEpisode = Trans.t2s(episode)
        val response = if (hasPlaceholder(api)) {
            Http.getText(
                api.replace("{name}", enc(simpleName))
                    .replace("{episode}", enc(simpleEpisode)),
                ua = Http.TVBOX_UA,
            )
        } else {
            Http.postForm(
                api,
                mapOf("name" to simpleName, "episode" to simpleEpisode),
                ua = Http.TVBOX_UA,
            )
        }
        if (!response.ok || response.body.isBlank()) return null
        return response.body.trim()
    }

    private fun parseResultList(text: String): List<Result> {
        val out = mutableListOf<Result>()
        when {
            text.startsWith("[") -> {
                val array = runCatching { JSONArray(text) }.getOrNull() ?: return emptyList()
                for (i in 0 until array.length()) {
                    val item = array.optJSONObject(i) ?: continue
                    val url = item.optString("url").trim()
                    if (url.isEmpty()) continue
                    out.add(Result(firstString(item, "name", "title", "episode", "vod_name").ifBlank { "弹幕 ${out.size + 1}" }, url))
                }
            }
            text.startsWith("{") -> {
                val obj = runCatching { JSONObject(text) }.getOrNull() ?: return emptyList()
                val items = obj.optJSONArray("data")
                    ?: obj.optJSONArray("list")
                    ?: obj.optJSONArray("results")
                if (items != null) {
                    for (i in 0 until items.length()) {
                        val item = items.optJSONObject(i) ?: continue
                        val url = item.optString("url").trim()
                        if (url.isEmpty()) continue
                        out.add(Result(firstString(item, "name", "title", "episode", "vod_name").ifBlank { "弹幕 ${out.size + 1}" }, url))
                    }
                } else {
                    val url = obj.optString("url").trim()
                    if (url.isNotEmpty()) {
                        out.add(Result(firstString(obj, "name", "title").ifBlank { "弹幕" }, url))
                    }
                }
            }
        }
        return out.take(MAX_RESULTS)
    }

    // ── 通用 ──────────────────────────────────────────────────

    private fun fetchContent(url: String): String? {
        val text = get(url) ?: return null
        if (isContent(text)) return text
        val inner = parseUrl(text) ?: return null
        if (inner == url) return null
        val content = get(inner) ?: return null
        return content.takeIf { isContent(it) }
    }

    private fun get(url: String): String? {
        val resp = Http.getText(url, ua = Http.TVBOX_UA)
        if (!resp.ok || resp.body.isBlank()) return null
        return resp.body.trim()
    }

    private fun isContent(text: String): Boolean {
        val t = text.trim()
        if (t.startsWith("<")) return true
        return t.startsWith("{") && isCommentJson(t)
    }

    private fun isCommentJson(text: String): Boolean =
        text.startsWith("{") && (text.contains("\"comments\"") || text.contains("\"data\""))

    private fun parseUrl(body: String): String? {
        val text = body.trim()
        if (text.startsWith("http") || text.startsWith("file")) return text
        if (text.startsWith("[")) {
            val array = runCatching { JSONArray(text) }.getOrNull() ?: return null
            for (i in 0 until array.length()) {
                val obj = array.optJSONObject(i) ?: continue
                val url = obj.optString("url").trim()
                if (url.isNotEmpty()) return url
            }
            return null
        }
        if (text.startsWith("{")) {
            val obj = runCatching { JSONObject(text) }.getOrNull() ?: return null
            return obj.optString("url").trim().ifBlank { null }
        }
        return null
    }

    private fun isBuiltInStyle(api: String): Boolean {
        val url = api.trim().trimEnd('/')
        if (url == BUILTIN_API.trimEnd('/')) return true
        return !hasPlaceholder(url) && !url.endsWith("/danmaku")
    }

    private fun isLocalAddress(api: String): Boolean {
        val url = api.lowercase()
        return url.contains("127.0.0.1") || url.contains("localhost") || url.contains("[::1]")
    }

    private fun normalizeBase(api: String): String {
        var url = api.trim().trimEnd('/')
        if (url.endsWith("/87654321")) url = url.removeSuffix("/87654321")
        return url
    }

    private fun hasPlaceholder(api: String): Boolean =
        api.contains("{name}") || api.contains("{episode}")

    private fun firstString(obj: JSONObject, vararg keys: String): String {
        for (key in keys) {
            val value = obj.optString(key)
            if (value.isNotEmpty()) return value
        }
        return ""
    }

    private fun parseEpisodeNumber(value: String): Int = try {
        if (value.isEmpty()) -1 else value.toFloat().toInt()
    } catch (_: Throwable) {
        extractNumber(value)
    }

    /** 从「第12集」「S01E12」「EP12」里取集数；直接拼接数字会把 S01E01 变成 101。 */
    private fun extractEpisodeNumber(text: String): Int {
        if (text.isEmpty()) return -1
        Regex("""S\d{1,2}E(\d{1,3})""", RegexOption.IGNORE_CASE).find(text)?.let {
            return it.groupValues[1].toIntOrNull() ?: -1
        }
        Regex("""第\s*(\d+)\s*[集话期]""").find(text)?.let {
            return it.groupValues[1].toIntOrNull() ?: -1
        }
        Regex("""[Ee][Pp]?\s*(\d{1,4})""").find(text)?.let {
            return it.groupValues[1].toIntOrNull() ?: -1
        }
        return extractNumber(text)
    }

    private fun extractNumber(text: String): Int {
        if (text.isEmpty()) return -1
        val digits = StringBuilder()
        for (ch in text) if (ch.isDigit()) digits.append(ch)
        if (digits.isEmpty()) return -1
        return digits.toString().toIntOrNull() ?: -1
    }

    private fun enc(text: String): String = try {
        URLEncoder.encode(text, "UTF-8")
    } catch (_: Throwable) {
        text
    }
}
