package com.catclaw.video.data.provider

import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodDetail
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodFilterGroup
import com.catclaw.video.data.model.VodFilterValue
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.parsePeople
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser

/**
 * TVBox 协议 JSON 解析器（移植自 `SpiderJsonParser`）。
 *
 * <p>TVBox 的 spider 接口所有方法都返回**协议 JSON 字符串**，
 * 由这里翻译成统一领域模型。</p>
 *
 * <p>协议约定：</p>
 * <ul>
 *   <li>`homeContent` → `{"class":[{type_id,type_name}], "filters":{...}}</li>
 *   <li>`categoryContent` / `searchContent` → `{"list":[...], "page":1, "pagecount":99}`</li>
 *   <li>`detailContent` → `{"list":[{vod_play_from, vod_play_url,...}]}`，
 *       `vod_play_url` 格式与 MacCMS 一致：`线路1$集1#集2$$$线路2$...`</li>
 *   <li>`playerContent` → `{"parse":0/1, "url":"...", "header":{...}}`</li>
 * </ul>
 *
 * <p>解析器必须**极度宽容**：真实站点的返回经常缺字段、类型不一致
 * （数字给字符串、flag 给 false 等）。原版因此大量用「宽松取值」，这里保持一致。</p>
 */
object SpiderJsonParser {

    fun parseCategories(json: String): List<VodCategory> {
        val root = parseObj(json) ?: return emptyList()
        val arr = root.get("class")

        // filters 是「按分类 id 索引」的对象
        val filtersByType = mutableMapOf<String, List<VodFilterGroup>>()
        root.get("filters")?.takeIf { it.isJsonObject }?.asJsonObject?.entrySet()?.forEach { (tid, v) ->
            parseFilterGroups(v, tid)?.let { filtersByType[tid] = it }
        }

        val fromClass = if (arr != null && arr.isJsonArray) {
            arr.asJsonArray.mapNotNull { el ->
                if (!el.isJsonObject) return@mapNotNull null
                val o = el.asJsonObject
                val id = o.raw("type_id")
                val name = o.looseStr("type_name")
                if (id.isEmpty() || name.isEmpty()) return@mapNotNull null
                VodCategory(id, name, filtersByType[id] ?: emptyList())
            }
                // 同 type_id 重复会让首页分类 LazyRow 的 key 冲突崩进程
                .distinctBy { it.id }
        } else {
            emptyList()
        }
        if (fromClass.isNotEmpty()) return fromClass

        // ★ 兜底：部分站点（实测 FishCloud）返回 {"class":[], "filters":{"1":[...],"26":[]}}——
        //   分类表为空但 filters 里带着分类索引。TVBox 对这种情况会得到空分类，
        //   站点因此在 TVBox 里也「看不见分类」；这里从 filters 的**全部键**反推分类。
        //   注意必须用 keySet() 而不是「能解析出筛选器的分类」——否则
        //   {"1":[...], "26":[]} 这种混合形态会丢掉 26（实测 FishCloud 就是混合的）。
        if (fromClass.isEmpty()) {
            val filterKeys = root.get("filters")
                ?.takeIf { it.isJsonObject }
                ?.asJsonObject
                ?.keySet()
                ?.toList()
            if (!filterKeys.isNullOrEmpty()) {
                return filterKeys.map { id ->
                    VodCategory(id, "分类$id", filtersByType[id] ?: emptyList())
                }
            }
        }
        return fromClass
    }

    /** filters 有两种形态：TVBox 标准 `[{key,name,value:[{n,v}]}]`，或 `{key:[{n,v}]}`。 */
    private fun parseFilterGroups(el: JsonElement, tid: String): List<VodFilterGroup>? {
        if (!el.isJsonArray) return null
        val out = mutableListOf<VodFilterGroup>()
        for (g in el.asJsonArray) {
            if (!g.isJsonObject) continue
            val go = g.asJsonObject
            val key = go.looseStr("key")
            val name = go.looseStr("name")
            val values = mutableListOf<VodFilterValue>()
            val vEl = go.get("value")
            if (vEl != null && vEl.isJsonArray) {
                for (v in vEl.asJsonArray) {
                    if (!v.isJsonObject) continue
                    val vo = v.asJsonObject
                    val display = vo.looseStr("n").ifEmpty { vo.looseStr("name") }
                    val param = vo.looseStr("v").ifEmpty { vo.looseStr("value") }
                    if (display.isNotEmpty()) values.add(VodFilterValue(display, param))
                }
            }
            if (key.isNotEmpty() && values.isNotEmpty()) {
                out.add(VodFilterGroup(key, name.ifEmpty { key }, values))
            }
        }
        return out.ifEmpty { null }
    }

    fun parseItems(json: String, sourceKey: String, siteName: String? = null): List<VodItem> {
        val root = parseObj(json) ?: return emptyList()
        val list = root.get("list") ?: return emptyList()
        if (!list.isJsonArray) return emptyList()
        return list.asJsonArray.mapNotNull { el ->
            if (!el.isJsonObject) return@mapNotNull null
            parseItem(el.asJsonObject, sourceKey, siteName)
        }
            // ★ 站点偶发返回重复条目（同一 vod_id 出现两次）。UI 列表用
            //   "sourceKey#id" 当 Lazy 列表 key，重复 key 会让 Compose 直接抛
            //   IllegalArgumentException 崩进程（实测「爱刷」站点必现）。
            .distinctBy { it.id }
    }

    private fun parseItem(o: JsonObject, sourceKey: String, siteName: String?): VodItem? {
        val id = o.raw("vod_id").ifEmpty { return null }
        return VodItem(
            id = id,
            sourceKey = sourceKey,
            title = o.looseStr("vod_name"),
            cover = o.looseStr("vod_pic").ifEmpty { null },
            category = o.looseStr("type_name").ifEmpty { null },
            year = o.looseStr("vod_year").ifEmpty { null },
            area = o.looseStr("vod_area").ifEmpty { null },
            remarks = o.looseStr("vod_remarks").ifEmpty { null },
            score = o.looseDouble("vod_score"),
            siteName = siteName,
            // map 形态的字段（红牛等）会给出 action / tag
            action = o.looseStr("action"),
            tag = o.looseStr("vod_tag"),
            // 列表接口偶尔也带简介（多数站点留空），有就直接用，省一次详情请求
            content = htmlToText(o.looseStr("vod_content")).ifEmpty { null },
        )
    }

    fun parsePlaySources(json: String): List<VodPlaySource> = parseDetail(json).sources

    /**
     * `detailContent` → 线路 + 简介。
     *
     * <p>简介字段名各站不一：标准是 `vod_content`，部分用 `vod_blurb`（一句话简介）；
     * 两者都可能是 HTML 片段，统一交给 [htmlToText] 清洗。</p>
     */
    fun parseDetail(json: String): VodDetail {
        val root = parseObj(json) ?: return VodDetail()
        val first = firstDetailObject(root)
        return VodDetail(
            sources = sourcesFrom(root),
            content = contentFrom(root),
            director = first?.looseStr("vod_director")?.trim()?.ifEmpty { null },
            writers = first?.looseStr("vod_writer")?.trim()?.ifEmpty { null },
            actors = parsePeople(first?.looseStr("vod_actor")),
        )
    }

    private fun firstDetailObject(root: JsonObject): JsonObject? {
        val list = root.get("list") ?: return null
        if (!list.isJsonArray || list.asJsonArray.size() == 0) return null
        return list.asJsonArray[0]?.takeIf { it.isJsonObject }?.asJsonObject
    }

    private fun contentFrom(root: JsonObject): String? {
        val o = firstDetailObject(root) ?: return null
        return htmlToText(o.looseStr("vod_content"))
            .ifEmpty { htmlToText(o.looseStr("vod_blurb")) }
            .ifEmpty { null }
    }

    /**
     * `vod_content` 常是 `<p>` + `<br>` 的 HTML 片段：去标签、还原常见实体、折叠空白。
     * 纯文本站点上这个函数原样返回，不会破坏内容。
     */
    fun htmlToText(raw: String): String {
        if (raw.isBlank()) return ""
        return raw
            .replace(Regex("(?is)<(script|style)[^>]*>.*?</\\1>"), " ")
            .replace(Regex("(?i)<br\\s*/?>|</p>|</div>|</li>"), "\n")
            .replace(Regex("<[^>]+>"), "")
            .replace("&nbsp;", " ")
            .replace("&lt;", "<")
            .replace("&gt;", ">")
            .replace("&quot;", "\"")
            .replace("&#39;", "'")
            .replace("&apos;", "'")
            .replace("&amp;", "&")
            // &nbsp; / 全角空格在中文简介里常被当缩进用，统一成普通空格再折叠
            .replace(Regex("[\\u00A0\\u3000]"), " ")
            .replace(Regex("[ \\t\\u000B\\f\\r]+"), " ")
            .replace(Regex(" ?\\n ?"), "\n")
            .replace(Regex("\\n{3,}"), "\n\n")
            .trim()
    }

    private fun sourcesFrom(root: JsonObject): List<VodPlaySource> {
        val list = root.get("list") ?: return emptyList()
        if (!list.isJsonArray || list.asJsonArray.size() == 0) return emptyList()
        val it = list.asJsonArray[0]
        if (!it.isJsonObject) return emptyList()
        val o = it.asJsonObject

        val from = o.looseStr("vod_play_from")
        val playUrl = o.looseStr("vod_play_url")
        if (playUrl.isEmpty()) return emptyList()

        val names = from.split("$$$").map { it.trim() }
        val blocks = playUrl.split("$$$").map { it.trim() }

        val out = mutableListOf<VodPlaySource>()
        var i = 0
        while (i < blocks.size) {
            val lineName = names.getOrNull(i).orEmpty().ifEmpty { "线路${i + 1}" }
            val eps = mutableListOf<VodEpisode>()
            blocks[i].split('#').map { it.trim() }.filter { it.isNotEmpty() }.forEach { ep ->
                val sep = ep.indexOf('$')
                if (sep > 0) {
                    eps.add(
                        VodEpisode(
                            name = ep.substring(0, sep).trim(),
                            url = ep.substring(sep + 1).trim(),
                            flag = names.getOrNull(i),
                        )
                    )
                }
            }
            if (eps.isNotEmpty()) out.add(VodPlaySource(lineName, eps))
            i++
        }
        return out
    }

    /**
     * `playerContent` → 播放请求。
     *
     * <p>关键点（原版真机实测）：`header` 字段有两种形态——TVBox 主流是**对象**
     * `{"User-Agent":"…"}`，但 Wogg/玩偶4K 这类 jar 回的是**双重编码的字符串**
     * `"{\"Cookie\":\"…\"}"`。只认对象会让请求头全丢，表现为夸克直链 412。</p>
     *
     * <p>另外 `url` 为空时 `msg`/`errMsg` 才是真正的信息（如「夸克盘容量不足」），
     * 绝不能把剧集 id 当地址喂给播放器。</p>
     */
    fun parsePlayRequest(json: String, fallbackTitle: String): PlayRequest {
        val root = parseObj(json) ?: throw IllegalStateException("playerContent 返回的不是 JSON：${json.take(120)}")

        var url = root.looseStr("url")
        val playUrl = root.looseStr("playUrl")
        val msg = root.looseStr("msg").ifEmpty { root.looseStr("errMsg") }
        if (url.isEmpty()) {
            throw IllegalStateException(msg.ifEmpty { "爬虫未返回播放地址（url 为空）" })
        }

        // ── 返回值规范化（对齐 TVBox SourceViewModel.normalizePlayerResult） ──
        var parse = root.get("parse")?.let { if (it.isJsonPrimitive) it.asInt else 0 } ?: 0
        // ① url 可能是 JSON 数组（多地址）
        if (url.startsWith("[") && url.endsWith("]")) {
            url = normalizeUrlArray(url, root) ?: url
            parse = 0
        }
        // ② video:// 前缀 = 需嗅探；proxy:// 前缀 = 本地代理直取
        if (url.startsWith("video://", ignoreCase = true)) {
            url = url.substring(8)
            parse = 1
        } else if (url.startsWith("proxy://", ignoreCase = true)) {
            parse = 0
        } else if (playUrl.isEmpty() && !root.has("parse") && !root.has("jx") && looksLikeVideoUrl(url)) {
            // 明确是视频格式且爬虫没声明 parse → 直连
            parse = 0
        }

        val headers = readHeaders(root.get("header"))
        val ua = headers.entries.firstOrNull { it.key.equals("User-Agent", true) }?.value
        val referer = headers.entries.firstOrNull { it.key.equals("Referer", true) }?.value

        return PlayRequest(
            title = fallbackTitle,
            url = url,
            message = msg,
            referer = referer,
            userAgent = ua,
            headers = headers,
            needsSniff = parse == 1,
        )
    }

    /** url 数组形态：取第一个可用项，并处理其中的 proxy:// / video:// 前缀。 */
    private fun normalizeUrlArray(url: String, root: JsonObject): String? {
        return try {
            val arr = JsonParser.parseString(url).asJsonArray
            val urls = arr.mapNotNull { el ->
                if (!el.isJsonPrimitive) return@mapNotNull null
                var s = el.asString
                if (s.startsWith("video://", ignoreCase = true)) s = s.substring(8)
                s.takeIf { it.isNotBlank() }
            }
            urls.firstOrNull()
        } catch (_: Throwable) {
            null
        }
    }

    /** 粗判是否为直接可播的视频格式（对齐 DefaultConfig.isVideoFormat 的核心）。 */
    private fun looksLikeVideoUrl(url: String): Boolean {
        val u = url.lowercase()
        return u.contains(".m3u8") || u.contains(".mp4") || u.contains(".flv") ||
            u.contains(".mkv") || u.contains(".ts") || u.contains(".avi") ||
            u.contains(".mov") || u.contains(".m4v") || u.contains("/index.m3u8")
    }

    /** header 兼容对象与「双重编码字符串」两种形态。 */
    private fun readHeaders(el: JsonElement?): Map<String, String> {
        if (el == null || el.isJsonNull) return emptyMap()

        // 形态二：字符串（可能是 JSON 字符串，需要再解一次）
        if (el.isJsonPrimitive) {
            val raw = el.asString
            if (raw.isBlank()) return emptyMap()
            return runCatching {
                val inner = JsonParser.parseString(raw)
                if (inner.isJsonObject) flattenHeaders(inner.asJsonObject) else emptyMap()
            }.getOrDefault(emptyMap())
        }
        if (el.isJsonObject) return flattenHeaders(el.asJsonObject)
        return emptyMap()
    }

    private fun flattenHeaders(o: JsonObject): Map<String, String> {
        val out = mutableMapOf<String, String>()
        for ((k, v) in o.entrySet()) {
            if (v.isJsonNull) continue
            val text = if (v.isJsonPrimitive) v.asString else v.toString()
            if (k.isNotBlank() && text.isNotBlank()) out[k] = text
        }
        return out
    }

    private fun parseObj(json: String): JsonObject? {
        if (json.isBlank()) return null
        return try {
            val el = JsonParser.parseString(json)
            if (el.isJsonObject) el.asJsonObject else null
        } catch (_: Throwable) {
            null
        }
    }
}
