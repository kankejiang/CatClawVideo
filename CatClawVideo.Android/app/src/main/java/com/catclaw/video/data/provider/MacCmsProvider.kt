package com.catclaw.video.data.provider

import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodDetail
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.net.Http
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.net.URLEncoder

/**
 * MacCMS JSON 资源站适配器（苹果 CMS V10 标准 json 接口），移植自
 * `MacCmsJsonProvider`。
 *
 * <p>协议：分类 `ac=list` / 列表·详情·搜索 `ac=videolist`
 * （`t=`分类、`ids=`指定、`wd=`关键词、`pg=`页）。</p>
 *
 * <p>播放地址：`vod_play_from` 与 `vod_play_url` 按 `$$$` 对齐拆线路，
 * 线路内「集名$直链」以 `#` 分隔。</p>
 *
 * <p>原版实测踩过的两个坑，这里都保留：</p>
 * <ul>
 *   <li>取 `vod_score` 不能用「强转数字」——元素非数字时**抛异常**而不是返回默认值，
 *       外层 catch 会把整页归零。实测有站点返回 `vod_score = "0.0"`（字符串）。</li>
 *   <li>取字符串要宽松：字符串直接用、数字转文本、其他类型给空串。
 *       直接 `getAsString()` 遇到对象/数组会抛。</li>
 * </ul>
 */
class MacCmsProvider {

    /** 带浏览器 UA + 20s 超时（量子源偶发慢响应，15s 会误超时）。 */
    private val ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/124.0"

    fun canHandle(site: VodSite): Boolean =
        // type=4 里有一类其实是标准 MacCMS（订阅作者误标成 T4）。
        // 按 api 判断而不是按 type 放行：真正的 type=4 直播/赛程接口（pkty.php）
        // 不是 MacCMS，不能让它进这条路。
        site.type == 0 || site.type == 1 ||
            site.api.contains("api.php/provide/vod", ignoreCase = true)

    /**
     * 拼接口地址。
     *
     * <p>部分源会把探测参数直接写进 api（本订阅的 `...provide/vod/?ac=list`）。
     * 再拼 `ac=videolist` 会出现两个同名参数：PHP 取最后一个，但缓存层/个别站点取第一个，
     * 表现就是「分类能出、点进去永远空列表」。这里先剥掉宿主自己会写的参数，再统一拼。</p>
     */
    internal fun buildUrl(api: String, query: String): String {
        val hash = api.indexOf('#')
        val raw = if (hash >= 0) api.substring(0, hash) else api
        val q = raw.indexOf('?')
        val path = (if (q >= 0) raw.substring(0, q) else raw).trimEnd('/')
        val existing = if (q >= 0) raw.substring(q + 1) else ""
        val drop = setOf("ac", "pg", "wd", "ids", "t")
        val kept = existing.split('&').filter { part ->
            val key = part.substringBefore('=').trim()
            key.isNotEmpty() && key !in drop
        }
        val merged = (kept + query).joinToString("&")
        return "$path?$merged"
    }

    private fun getJson(site: VodSite, query: String): String {
        val r = Http.getText(buildUrl(site.api, query), ua = ua)
        if (!r.ok) {
            providerLog("[http] ${site.name} 返回 HTTP ${r.code} ${r.error ?: ""}")
            return ""
        }
        return r.body
    }

    // ── 分类 ────────────────────────────────────────────────────

    fun getCategories(site: VodSite): List<VodCategory> {
        val raw = getJson(site, "ac=list")
        if (raw.isBlank()) return emptyList()
        if (MacCmsXml.looksLikeXml(raw)) {
            // 分类重复会让首页分类 LazyRow 的 key 冲突直接崩进程，解析层统一去重
            return runCatching { MacCmsXml.parseCategories(raw) }
                .getOrDefault(emptyList())
                .distinctBy { it.id }
        }
        return try {
            val root = JsonParser.parseString(raw).asJsonObject
            val cats = root.get("class") ?: return emptyList()
            if (!cats.isJsonArray) return emptyList()
            cats.asJsonArray.mapNotNull { el ->
                if (!el.isJsonObject) return@mapNotNull null
                val o = el.asJsonObject
                // type_id 可能是数字
                val id = o.raw("type_id")
                val name = o.looseStr("type_name")
                if (id.isNotEmpty() && name.isNotEmpty()) VodCategory(id, name) else null
            }.distinctBy { it.id }
        } catch (e: Throwable) {
            providerLog("[categories] ${site.name} 解析失败：${e.message}")
            emptyList()
        }
    }

    // ── 列表 ────────────────────────────────────────────────────

    fun getItems(
        site: VodSite,
        category: VodCategory,
        page: Int = 1,
        filter: Map<String, String> = emptyMap(),
    ): List<VodItem> {
        val query = buildString {
            append("ac=videolist")
            if (category.id.isNotEmpty()) {
                append("&t=").append(enc(category.id))
            }
            append("&pg=").append(page)
            // MacCMS 的筛选就是普通查询参数（area/year/lang/vodclass…）
            if (filter.isNotEmpty()) {
                filter.forEach { (k, v) ->
                    if (k.isNotEmpty() && v.isNotEmpty()) {
                        append('&').append(enc(k)).append('=').append(enc(v))
                    }
                }
                // TVBox 同时再传一个 f=<筛选JSON>，不少 CMS 变体只认这个
                val json = filter.entries.joinToString(",", "{", "}") { (k, v) ->
                    "\"${k.replace("\"", "\\\"")}\":\"${v.replace("\"", "\\\"")}\""
                }
                append("&f=").append(enc(json))
            }
        }
        return fetchItems(site, query)
    }

    fun search(site: VodSite, keyword: String): List<VodItem> {
        if (keyword.isBlank()) return emptyList()
        return fetchItems(site, "ac=videolist&wd=" + enc(keyword.trim()))
    }

    private fun fetchItems(site: VodSite, query: String): List<VodItem> {
        val raw = getJson(site, query)
        if (raw.isBlank()) return emptyList()
        if (MacCmsXml.looksLikeXml(raw)) {
            // XML 分支（老苹果CMS）解析异常同样不能打崩首页
            return runCatching { MacCmsXml.parseItems(raw, site.key) }
                .onFailure { providerLog("[items] ${site.name} XML 解析失败：${it.message}") }
                .getOrDefault(emptyList())
        }
        return try {
            val root = JsonParser.parseString(raw).asJsonObject
            val list = root.get("list")
            if (list == null || !list.isJsonArray) {
                providerLog("[items] 响应无 list 字段，前120字: ${raw.take(120)}")
                return emptyList()
            }
            val items = list.asJsonArray.mapNotNull { el ->
                if (!el.isJsonObject) return@mapNotNull null
                val o = el.asJsonObject
                val id = o.raw("vod_id")
                if (id.isEmpty() || id == "null") return@mapNotNull null
                VodItem(
                    id = id,
                    sourceKey = site.key,
                    title = o.looseStr("vod_name"),
                    cover = o.looseStr("vod_pic").ifEmpty { null },
                    category = o.looseStr("type_name").ifEmpty { null },
                    year = o.looseStr("vod_year").ifEmpty { null },
                    area = o.looseStr("vod_area").ifEmpty { null },
                    remarks = o.looseStr("vod_remarks").ifEmpty { null },
                    score = o.looseDouble("vod_score"),
                    siteName = site.name,
                )
            }
            providerLog("[items] ${site.name} 解析到 ${items.size} 条")
            // 去重：重复 vod_id 会让 UI 的 Lazy 列表 key 冲突直接崩进程
            items.distinctBy { it.id }
        } catch (e: Throwable) {
            providerLog("[items] ${site.name} 解析失败：${e.message}")
            emptyList()
        }
    }

    // ── 详情 / 线路 ─────────────────────────────────────────────

    fun getDetail(site: VodSite, item: VodItem): VodDetail {
        val first = fetchDetailOnce(site, item)
        if (first.sources.isNotEmpty()) return first
        // MacCMS 站点偶发超时/返回空体；详情是播放唯一入口，补一次重试
        providerLog("[detail] ${site.name} 首次为空（id=${item.id}），重试一次")
        val retry = fetchDetailOnce(site, item)
        return if (retry.sources.isNotEmpty() || retry.content != null) retry else first
    }

    private fun fetchDetailOnce(site: VodSite, item: VodItem): VodDetail {
        val raw = getJson(site, "ac=videolist&ids=" + enc(item.id))
        if (raw.isBlank()) return VodDetail()
        if (MacCmsXml.looksLikeXml(raw)) {
            val credits = MacCmsXml.parseCredits(raw)
            return VodDetail(
                sources = MacCmsXml.parsePlaySources(raw),
                content = MacCmsXml.parseIntro(raw),
                director = credits.director,
                writers = credits.writers,
                actors = credits.actors,
            )
        }
        return try {
            val root = JsonParser.parseString(raw).asJsonObject
            val list = root.get("list")
            if (list == null || !list.isJsonArray || list.asJsonArray.size() == 0) return VodDetail()
            val it = list.asJsonArray[0]
            if (!it.isJsonObject) return VodDetail()
            val o = it.asJsonObject
            val from = o.looseStr("vod_play_from")
            val playUrl = o.looseStr("vod_play_url")

            val names = from.split("$$$").map { it.trim() }
            val blocks = playUrl.split("$$$").map { it.trim() }

            val out = mutableListOf<VodPlaySource>()
            var i = 0
            while (i < blocks.size && i < names.size) {
                val eps = mutableListOf<VodEpisode>()
                blocks[i].split('#').map { it.trim() }.filter { it.isNotEmpty() }.forEach { ep ->
                    val sep = ep.indexOf('$')
                    if (sep > 0) {
                        eps.add(
                            VodEpisode(
                                name = ep.substring(0, sep).trim(),
                                url = ep.substring(sep + 1).trim(),
                                flag = names[i],
                            )
                        )
                    }
                }
                if (eps.isNotEmpty()) out.add(VodPlaySource(names[i], eps))
                i++
            }
            val intro = SpiderJsonParser.htmlToText(o.looseStr("vod_content"))
                .ifEmpty { SpiderJsonParser.htmlToText(o.looseStr("vod_blurb")) }
                .ifEmpty { null }
            VodDetail(
                sources = out,
                content = intro,
                director = o.looseStr("vod_director").trim().ifEmpty { null },
                writers = o.looseStr("vod_writer").trim().ifEmpty { null },
                actors = com.catclaw.video.data.model.parsePeople(o.looseStr("vod_actor")),
            )
        } catch (e: Throwable) {
            providerLog("[detail] ${site.name} 解析失败：${e.message}")
            VodDetail()
        }
    }

    fun getPlaySources(site: VodSite, item: VodItem): List<VodPlaySource> =
        getDetail(site, item).sources

    // ── 播放地址 ────────────────────────────────────────────────

    /**
     * MacCMS 直链源的集地址即播放地址（m3u8/mp4 或 302 跳转直链）。
     * 磁力/电驴给出明确原因而不是把协议串喂给播放器
     * （否则播放器只会报一句无信息量的 `Source error`）。
     */
    fun resolvePlayUrl(site: VodSite, episode: VodEpisode): PlayRequest {
        val url = episode.url
        require(!url.startsWith("ed2k://", ignoreCase = true)) {
            "该集为电驴(ed2k)下载链接，暂不支持在线播放；可复制链接到下载工具"
        }
        if (url.startsWith("magnet:", ignoreCase = true)) {
            // VodRepository 会先用 ThunderBridge 解析磁力；走到这里说明是直接调用解析器
            throw UnsupportedOperationException(
                "磁力播放需要迅雷引擎解析，请从详情页选择该线路播放"
            )
        }
        return PlayRequest(
            title = episode.name,
            url = url,
            referer = site.api.takeIf { it.isNotEmpty() },
            userAgent = ua,
            flag = episode.flag,
        )
    }

    private fun enc(s: String): String = URLEncoder.encode(s, "UTF-8")

    companion object {
        /** 诊断日志：主链路也曾因静默 catch 掩盖真 bug，这里保留出口。 */
        var logger: ((String) -> Unit)? = null
        private fun providerLog(msg: String) = logger?.invoke(msg)
    }
}

// ── JSON 宽松取值工具（对应原版 Str / GetDouble 的语义） ──────────

/** 宽松取字符串：字符串直接用、数字/布尔转文本、对象数组给空串。 */
internal fun JsonObject.looseStr(name: String): String {
    val v: JsonElement = get(name) ?: return ""
    if (v.isJsonNull) return ""
    return when {
        v.isJsonPrimitive -> v.asJsonPrimitive.asString
        else -> ""
    }
}

/** 取原始文本（不需要引号，用于 id 这类可能为数字的字段）。 */
internal fun JsonObject.raw(name: String): String {
    val v: JsonElement = get(name) ?: return ""
    if (v.isJsonNull) return ""
    return v.toString().trim('"')
}

/**
 * 宽松取 double。
 * 原版注释：`TryGetDouble` 在元素非 Number 时**抛异常**而非返回 false，
 * 外层 catch 会让整页归零 —— 所以这里必须吞掉异常给默认值。
 */
internal fun JsonObject.looseDouble(name: String): Double {
    val v: JsonElement = get(name) ?: return 0.0
    if (v.isJsonNull) return 0.0
    return try {
        if (v.isJsonPrimitive) v.asJsonPrimitive.asString.toDoubleOrNull() ?: 0.0 else 0.0
    } catch (_: Throwable) {
        0.0
    }
}
