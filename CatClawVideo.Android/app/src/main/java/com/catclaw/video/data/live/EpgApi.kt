package com.catclaw.video.data.live

import android.util.Xml
import java.io.ByteArrayInputStream
import java.io.StringReader
import java.net.URLEncoder
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.TimeUnit
import java.util.zip.GZIPInputStream
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject
import org.xmlpull.v1.XmlPullParser

/** 一条节目单记录。 */
data class EpgItem(
    val title: String,
    val startMs: Long,
    val endMs: Long,
) {
    fun isLive(nowMs: Long = System.currentTimeMillis()): Boolean =
        nowMs in startMs until endMs

    fun progress(nowMs: Long = System.currentTimeMillis()): Float {
        if (endMs <= startMs) return 0f
        return ((nowMs - startMs).toFloat() / (endMs - startMs)).coerceIn(0f, 1f)
    }
}

/**
 * EPG 节目单。
 *
 * <p>移植 TVBox 的做法：订阅里的 `epg` 是可带 `{name}` / `{date}` 占位符的模板，
 * 默认走 51zmt 的 DIYP 接口；也兼容直接给一个 XMLTV 地址（含 .gz）。
 * 单频道按需请求，不做全量预下载，避免一进直播页就拉几百个频道。</p>
 */
object EpgApi {

    const val DEFAULT_TEMPLATE = "http://epg.51zmt.top:8000/api/diyp/?ch={name}&date={date}"

    private const val UA = "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 Chrome/124.0"

    private val client: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(15, TimeUnit.SECONDS)
            .followRedirects(true)
            .build()
    }

    /** 模板 + 频道 + 日期 -> 节目单；只缓存最近的几十条，防止内存无限增长。 */
    private val cache = LinkedHashMap<String, List<EpgItem>>()
    private const val CACHE_LIMIT = 60

    suspend fun load(
        template: String,
        channelName: String,
        dayMs: Long = System.currentTimeMillis(),
    ): List<EpgItem> = withContext(Dispatchers.IO) {
        val tpl = template.ifBlank { DEFAULT_TEMPLATE }
        val day = dayKey(dayMs)
        val key = "$tpl|$channelName|$day"
        synchronized(cache) { cache[key] }?.let { return@withContext it }

        val result = runCatching { fetchAndParse(tpl, channelName, dayMs) }
            .getOrDefault(emptyList())
        if (result.isNotEmpty()) {
            synchronized(cache) {
                cache[key] = result
                if (cache.size > CACHE_LIMIT) {
                    val first = cache.keys.firstOrNull()
                    if (first != null) cache.remove(first)
                }
            }
        }
        result
    }

    private fun fetchAndParse(template: String, channelName: String, dayMs: Long): List<EpgItem> {
        val url = buildUrl(template, channelName, dayMs)
        val request = Request.Builder().url(url).header("User-Agent", UA).build()
        client.newCall(request).execute().use { response ->
            if (!response.isSuccessful) return emptyList()
            val bytes = response.body?.bytes() ?: return emptyList()
            val text = decode(bytes)
            if (text.isBlank()) return emptyList()
            val trimmed = text.trim()
            return when {
                trimmed.startsWith("{") || trimmed.startsWith("[") -> parseJson(trimmed, dayMs)
                trimmed.startsWith("<?xml") || trimmed.contains("<tv") ||
                    trimmed.contains("<programme") -> parseXmltv(trimmed, channelName, dayMs)
                else -> emptyList()
            }
        }
    }

    private fun buildUrl(template: String, channelName: String, dayMs: Long): String {
        val day = dayKey(dayMs)
        val encoded = URLEncoder.encode(channelName, "UTF-8").replace("+", "%20")
        if (template.contains("{name}") || template.contains("{date}")) {
            return template.replace("{name}", encoded).replace("{date}", day)
        }
        val lower = template.lowercase(Locale.ROOT).substringBefore('?')
        if (lower.endsWith(".xml") || lower.endsWith(".xml.gz")) return template
        val sep = if (template.contains("?")) "&" else "?"
        return "$template$sep" + "ch=" + encoded + "&date=" + day
    }

    private fun dayKey(ms: Long): String =
        SimpleDateFormat("yyyy-MM-dd", Locale.US)
            .apply { timeZone = gmt8() }
            .format(Date(ms))

    private fun decode(bytes: ByteArray): String {
        val stream = if (bytes.size > 2 &&
            bytes[0] == 0x1f.toByte() && bytes[1] == 0x8b.toByte()
        ) {
            GZIPInputStream(ByteArrayInputStream(bytes))
        } else {
            ByteArrayInputStream(bytes)
        }
        return stream.bufferedReader(Charsets.UTF_8).use { it.readText() }
    }

    // ── JSON（DIYP / 51zmt） ────────────────────────────────────

    private fun parseJson(text: String, dayMs: Long): List<EpgItem> {
        val root = runCatching { JSONObject(text) }.getOrNull()
            ?: runCatching { JSONObject().put("list", JSONArray(text)) }.getOrNull()
            ?: return emptyList()
        val array = findArray(root) ?: return emptyList()
        val out = mutableListOf<EpgItem>()
        for (i in 0 until array.length()) {
            val item = array.optJSONObject(i) ?: continue
            val title = cleanTitle(
                item.optString("title").ifBlank { item.optString("name") }
            )
            if (title.isEmpty() || isPlaceholder(title)) continue
            val startText = item.optString("start")
                .ifBlank { item.optString("start_time") }
                .ifBlank { item.optString("starttime") }
            val endText = item.optString("end")
                .ifBlank { item.optString("end_time") }
                .ifBlank { item.optString("endtime") }
            var start = parseTime(startText, dayMs) ?: continue
            var end = parseTime(endText, dayMs) ?: continue
            if (end <= start) end += TimeUnit.DAYS.toMillis(1)
            out.add(EpgItem(title, start, end))
        }
        return out.sortedBy { it.startMs }
    }

    private fun findArray(root: JSONObject): JSONArray? {
        root.optJSONArray("epg_data")?.let { return it }
        root.optJSONArray("data")?.let { return it }
        root.optJSONArray("list")?.let { return it }
        root.optJSONObject("data")?.let { data ->
            data.optJSONArray("epg_data")?.let { return it }
            data.optJSONArray("list")?.let { return it }
        }
        return null
    }

    /** 51zmt 会在标题后加「--免费使用」，对齐 TVBox `cleanEpgTitle` 去掉。 */
    private fun cleanTitle(raw: String): String =
        raw.replace(" --免费使用", "").replace("--免费使用", "").trim()

    /** 占位节目（「精彩节目-暂未提供…」）不算节目单，对齐 TVBox `isUnavailableEpgText`。 */
    private fun isPlaceholder(title: String): Boolean =
        title.contains("未提供") || title.contains("暂无")

    // ── XMLTV ──────────────────────────────────────────────────

    private data class RawProgram(
        val channelId: String,
        val title: String,
        val startMs: Long,
        val endMs: Long,
    )

    private fun parseXmltv(text: String, channelName: String, dayMs: Long): List<EpgItem> {
        val parser = Xml.newPullParser()
        parser.setFeature(XmlPullParser.FEATURE_PROCESS_NAMESPACES, false)
        parser.setInput(StringReader(text))

        val namesById = mutableMapOf<String, MutableSet<String>>()
        val raw = mutableListOf<RawProgram>()

        var channelId: String? = null
        var inProgramme = false
        var progChannel: String? = null
        var progStart = 0L
        var progStop = 0L
        var progTitle: String? = null

        var event = parser.eventType
        while (event != XmlPullParser.END_DOCUMENT) {
            if (event == XmlPullParser.START_TAG) {
                when (parser.name.lowercase(Locale.ROOT)) {
                    "channel" -> channelId = parser.getAttributeValue(null, "id")
                    "display-name" -> {
                        val id = channelId
                        val name = runCatching { parser.nextText() }.getOrNull()?.trim()
                        if (!id.isNullOrEmpty() && !name.isNullOrEmpty()) {
                            namesById.getOrPut(id) { mutableSetOf() }.add(name)
                        }
                    }
                    "programme" -> {
                        inProgramme = true
                        progChannel = parser.getAttributeValue(null, "channel")
                        progStart = parseTime(parser.getAttributeValue(null, "start"), dayMs) ?: 0L
                        progStop = parseTime(parser.getAttributeValue(null, "stop"), dayMs) ?: 0L
                        progTitle = null
                    }
                    "title" -> if (inProgramme) {
                        progTitle = runCatching { parser.nextText() }.getOrNull()?.trim()
                    }
                }
            } else if (event == XmlPullParser.END_TAG &&
                parser.name.equals("programme", ignoreCase = true)
            ) {
                val title = progTitle
                val id = progChannel
                if (!title.isNullOrEmpty() && !id.isNullOrEmpty() && progStart > 0) {
                    val stop = if (progStop > progStart) progStop else progStart + 30 * 60_000L
                    raw.add(RawProgram(id, title, progStart, stop))
                }
                inProgramme = false
            }
            event = parser.next()
        }

        if (raw.isEmpty()) return emptyList()

        val target = normalize(channelName)
        val matchedIds = namesById.filter { (id, displayNames) ->
            normalize(id) == target ||
                displayNames.any { normalize(it) == target }
        }.keys.toMutableSet()

        if (matchedIds.isEmpty()) {
            matchedIds += namesById.filter { (id, displayNames) ->
                val ids = normalize(id)
                ids.contains(target) || target.contains(ids) ||
                    displayNames.any {
                        val n = normalize(it)
                        n.contains(target) || target.contains(n)
                    }
            }.keys
        }
        // 只有一个频道的 XMLTV（单频道导出）时直接用
        if (matchedIds.isEmpty() && namesById.size == 1) matchedIds += namesById.keys

        // 节目单里可能没写 channel 元素，退化为全量
        val filtered = if (matchedIds.isEmpty()) raw else raw.filter { it.channelId in matchedIds }
        return filtered
            .map { EpgItem(it.title, it.startMs, it.endMs) }
            .sortedBy { it.startMs }
    }

    /** 频道名归一化：去空格/连字符，去掉清晰度后缀，再做大写比较。 */
    private fun normalize(value: String): String {
        var s = value.trim().substringBefore(' ')
        s = s.replace(Regex("[\\s\\-_·]"), "")
        s = s.replace("高清", "", ignoreCase = true)
            .replace("超清", "", ignoreCase = true)
            .replace("标清", "", ignoreCase = true)
            .replace("HD", "", ignoreCase = true)
        return s.uppercase(Locale.ROOT)
    }

    private fun parseTime(text: String?, dayMs: Long): Long? {
        if (text.isNullOrBlank()) return null
        val value = text.trim()
        // XMLTV：20260101120000 +0800
        for (pattern in listOf("yyyyMMddHHmmss Z", "yyyyMMddHHmmss")) {
            runCatching {
                SimpleDateFormat(pattern, Locale.US).apply { timeZone = gmt8() }
                    .parse(value)?.time
            }.getOrNull()?.let { return it }
        }
        // JSON：yyyy-MM-dd HH:mm[:ss]
        for (pattern in listOf("yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm")) {
            runCatching {
                SimpleDateFormat(pattern, Locale.US).apply { timeZone = gmt8() }
                    .parse(value)?.time
            }.getOrNull()?.let { return it }
        }
        // JSON：只有时分，拼当天日期
        val day = dayKey(dayMs)
        for (pattern in listOf("HH:mm:ss", "HH:mm")) {
            runCatching {
                SimpleDateFormat("yyyy-MM-dd $pattern", Locale.US)
                    .apply { timeZone = gmt8() }
                    .parse("$day $value")?.time
            }.getOrNull()?.let { return it }
        }
        return null
    }

    private fun gmt8(): TimeZone = TimeZone.getTimeZone("GMT+8:00")
}
