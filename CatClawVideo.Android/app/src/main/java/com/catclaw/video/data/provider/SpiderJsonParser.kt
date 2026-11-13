package com.catclaw.video.data.provider

import com.catclaw.video.data.model.PlayRequest
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodFilterGroup
import com.catclaw.video.data.model.VodFilterValue
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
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
        val arr = root.get("class") ?: return emptyList()
        if (!arr.isJsonArray) return emptyList()

        // filters 是「按分类 id 索引」的对象
        val filtersByType = mutableMapOf<String, List<VodFilterGroup>>()
        root.get("filters")?.takeIf { it.isJsonObject }?.asJsonObject?.entrySet()?.forEach { (tid, v) ->
            parseFilterGroups(v, tid)?.let { filtersByType[tid] = it }
        }

        return arr.asJsonArray.mapNotNull { el ->
            if (!el.isJsonObject) return@mapNotNull null
            val o = el.asJsonObject
            val id = o.raw("type_id")
            val name = o.looseStr("type_name")
            if (id.isEmpty() || name.isEmpty()) return@mapNotNull null
            VodCategory(id, name, filtersByType[id] ?: emptyList())
        }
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
        )
    }

    fun parsePlaySources(json: String): List<VodPlaySource> {
        val root = parseObj(json) ?: return emptyList()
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

        val url = root.looseStr("url")
        val msg = root.looseStr("msg").ifEmpty { root.looseStr("errMsg") }
        if (url.isEmpty()) {
            throw IllegalStateException(msg.ifEmpty { "爬虫未返回播放地址（url 为空）" })
        }

        val headers = readHeaders(root.get("header"))
        val ua = headers.entries.firstOrNull { it.key.equals("User-Agent", true) }?.value
        val referer = headers.entries.firstOrNull { it.key.equals("Referer", true) }?.value

        val parse = root.get("parse")?.let { if (it.isJsonPrimitive) it.asInt else 0 } ?: 0

        return PlayRequest(
            title = fallbackTitle,
            url = url,
            message = msg,
            referer = referer,
            userAgent = ua,
            headers = headers,
            // parse=1 表示需要网页嗅探（本版本暂未接嗅探链，交给播放器直连试）
            needsSniff = parse == 1,
        )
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
