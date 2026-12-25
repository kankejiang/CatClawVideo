package com.catclaw.video.data.provider

import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.parsePeople
import java.io.StringReader
import javax.xml.parsers.DocumentBuilderFactory
import org.w3c.dom.Element
import org.w3c.dom.NodeList
import org.xml.sax.InputSource

/**
 * 苹果 CMS 的 **XML** 接口解析（TVBox 里 `type == 0` 那一支），移植自 `MacCmsXml`。
 *
 * <p>原文档形状：`<rss><class><ty id="1">电影</ty></class>`
 * `<list page=… ><video id= name= pic= year= area= note=>`
 * `<dl><dd flag="qq">第1集$url#第2集$url</dd></dl></video></list></rss>`</p>
 *
 * <p>字段全在**属性**上，剧集在 `dd` 的**文本**里。</p>
 *
 * <p><b>两个实现要点</b>：</p>
 * <ul>
 *   <li><b>安全</b>：这是网络来的 XML，必须禁 DTD / 禁外部实体，否则一个带外部实体的
 *       响应就能让进程去读本地文件（XXE）。</li>
 *   <li><b>用 DOM 而非 XmlPullParser</b>：后者是 Android API，纯 JVM 单测里被 stub
 *       （`not mocked`），解析逻辑会完全不可测。MacCMS XML 响应通常几十 KB，DOM 够用。</li>
 * </ul>
 */
object MacCmsXml {

    data class Credits(val director: String?, val writers: String?, val actors: List<String>)

    /** 响应体是不是 XML（JSON 永远不以 `<` 开头，够用来分流）。 */
    fun looksLikeXml(raw: String?): Boolean {
        if (raw.isNullOrBlank()) return false
        var i = 0
        while (i < raw.length && raw[i].isWhitespace()) i++
        if (i < raw.length && raw[i] == '\uFEFF') i++
        return i < raw.length && raw[i] == '<'
    }

    /** 解析文档；非法/超限 XML 返回 null（调用方按「无数据」处理，不抛）。 */
    private fun parse(raw: String): org.w3c.dom.Document? {
        return try {
            val factory = DocumentBuilderFactory.newInstance().apply {
                isNamespaceAware = false
                try { setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) } catch (_: Throwable) {}
                try { setFeature("http://xml.org/sax/features/external-general-entities", false) } catch (_: Throwable) {}
                try { setFeature("http://xml.org/sax/features/external-parameter-entities", false) } catch (_: Throwable) {}
                isExpandEntityReferences = false
            }
            val builder = factory.newDocumentBuilder()
            // 禁外部实体解析（双保险）
            builder.setEntityResolver { _, _ -> InputSource(StringReader("")) }
            builder.parse(InputSource(StringReader(raw)))
        } catch (_: Throwable) {
            null
        }
    }

    /** `ac=list` 的 `class/ty` → 分类。 */
    fun parseCategories(raw: String): List<VodCategory> {
        val out = mutableListOf<VodCategory>()
        val doc = parse(raw) ?: return out
        val nodes = doc.getElementsByTagName("ty")
        for (i in 0 until nodes.length) {
            val el = nodes.item(i) as? Element ?: continue
            val id = el.getAttribute("id")?.trim().orEmpty()
            val name = (el.textContent ?: "").trim()
            if (id.isNotEmpty() && name.isNotEmpty()) out.add(VodCategory(id, name))
        }
        return out
    }

    /** `list/video` → 影片条目（字段在属性上）。重复 id 去重，避免 UI 列表 key 冲突。 */
    fun parseItems(raw: String, sourceKey: String): List<VodItem> {
        val out = mutableListOf<VodItem>()
        val doc = parse(raw) ?: return out
        val nodes = doc.getElementsByTagName("video")
        val seen = HashSet<String>()
        for (i in 0 until nodes.length) {
            val el = nodes.item(i) as? Element ?: continue
            val id = el.getAttribute("id")?.trim().orEmpty()
            if (id.isEmpty() || !seen.add(id)) continue
            fun a(name: String) = el.getAttribute(name)?.trim().orEmpty()
            out.add(
                VodItem(
                    id = id,
                    sourceKey = sourceKey,
                    title = a("name"),
                    cover = a("pic").ifEmpty { null },
                    category = a("type").ifEmpty { null },
                    year = a("year").ifEmpty { null },
                    area = a("area").ifEmpty { null },
                    remarks = a("note").ifEmpty { null },
                    score = a("score").toDoubleOrNull() ?: 0.0,
                )
            )
        }
        return out
    }

    /**
     * `<video><des>剧情简介</des></video>` → 纯文本简介。
     * 详情响应里 `des` 通常只有一个；取不到返回 null（列表响应一般没有它）。
     */
    fun parseIntro(raw: String): String? {
        val doc = parse(raw) ?: return null
        val nodes = doc.getElementsByTagName("des")
        if (nodes.length == 0) return null
        val el = nodes.item(0) as? Element ?: return null
        return SpiderJsonParser.htmlToText(el.textContent ?: "").ifEmpty { null }
    }

    /**
     * 演职员：MacCMS XML 详情把 `director` / `actor` 放在 `<video>` 属性上
     * （部分实现写成 `vod_director` / `vod_actor`）。
     */
    fun parseCredits(raw: String): Credits {
        val doc = parse(raw) ?: return Credits(null, null, emptyList())
        val video = doc.getElementsByTagName("video").item(0) as? Element
            ?: return Credits(null, null, emptyList())
        fun value(vararg names: String): String =
            names.firstNotNullOfOrNull { name ->
                video.getAttribute(name)?.trim()?.takeIf { it.isNotEmpty() }
            }.orEmpty()
        return Credits(
            director = value("vod_director", "director").ifEmpty { null },
            writers = value("vod_writer", "writer").ifEmpty { null },
            actors = parsePeople(value("vod_actor", "actor")),
        )
    }

    /**
     * `video/dl/dd` → 线路与剧集。`dd@flag` 是线路名，文本按 `#` 分集、
     * 每集再按第一个 `$` 分成「集名 / 地址」（与 JSON 路的 `vod_play_url` 同构）。
     */
    fun parsePlaySources(raw: String): List<VodPlaySource> {
        val out = mutableListOf<VodPlaySource>()
        val doc = parse(raw) ?: return out
        val ddNodes = doc.getElementsByTagName("dd")
        for (i in 0 until ddNodes.length) {
            val el = ddNodes.item(i) as? Element ?: continue
            val flag = el.getAttribute("flag")?.trim().orEmpty()
            val text = el.textContent ?: ""
            val eps = mutableListOf<VodEpisode>()
            text.split('#').map { it.trim() }.filter { it.isNotEmpty() }.forEach { ep ->
                val sep = ep.indexOf('$')
                if (sep > 0) {
                    eps.add(
                        VodEpisode(
                            name = ep.substring(0, sep).trim(),
                            url = ep.substring(sep + 1).trim(),
                            flag = flag.ifEmpty { null },
                        )
                    )
                }
            }
            if (eps.isNotEmpty()) out.add(VodPlaySource(flag.ifEmpty { "默认线路" }, eps))
        }
        return out
    }
}
