package com.catclaw.video.data.provider

import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import org.xmlpull.v1.XmlPullParser
import org.xmlpull.v1.XmlPullParserFactory
import java.io.StringReader

/**
 * 苹果 CMS 的 **XML** 接口解析（TVBox 里 `type == 0` 那一支），移植自 `MacCmsXml`。
 *
 * <p>原文档形状：`<rss><class><ty id="1">电影</ty></class>`
 * `<list page=… ><video id= name= pic= year= area= note=>`
 * `<dl><dd flag="qq">第1集$url#第2集$url</dd></dl></video></list></rss>`</p>
 *
 * <p>字段全在**属性**上，剧集在 `dd` 的**文本**里。</p>
 *
 * <p><b>安全</b>：这是网络来的 XML，必须禁 DTD / 禁外部实体，
 * 否则一个带外部实体的响应就能让进程去读本地文件（XXE）。
 * Android 的 XmlPullParser 默认不处理 DTD，这里显式关掉相关特性。</p>
 */
object MacCmsXml {

    /** 响应体是不是 XML（JSON 永远不以 `<` 开头，够用来分流）。 */
    fun looksLikeXml(raw: String?): Boolean {
        if (raw.isNullOrBlank()) return false
        var i = 0
        while (i < raw.length && raw[i].isWhitespace()) i++
        if (i < raw.length && raw[i] == '\uFEFF') i++
        return i < raw.length && raw[i] == '<'
    }

    private fun newParser(): XmlPullParser {
        val factory = XmlPullParserFactory.newInstance()
        factory.isNamespaceAware = false
        // 禁 DTD 与外部实体（XXE 防护）
        factory.setFeature("http://xmlpull.org/v1/doc/features.html#process-docdecl", false)
        factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true)
        val parser = factory.newPullParser()
        return parser
    }

    /** `ac=list` 的 `class/ty` → 分类。 */
    fun parseCategories(raw: String): List<VodCategory> {
        val out = mutableListOf<VodCategory>()
        try {
            val parser = newParser()
            parser.setInput(StringReader(raw))
            var event = parser.eventType
            while (event != XmlPullParser.END_DOCUMENT) {
                if (event == XmlPullParser.START_TAG && parser.name == "ty") {
                    val id = parser.getAttributeValue(null, "id")?.trim() ?: ""
                    val name = readText(parser).trim()
                    if (id.isNotEmpty() && name.isNotEmpty()) out.add(VodCategory(id, name))
                }
                event = parser.next()
            }
        } catch (_: Throwable) {
            return emptyList()
        }
        return out
    }

    /** `list/video` → 影片条目（字段在属性上）。 */
    fun parseItems(raw: String, sourceKey: String): List<VodItem> {
        val out = mutableListOf<VodItem>()
        try {
            val parser = newParser()
            parser.setInput(StringReader(raw))
            var event = parser.eventType
            while (event != XmlPullParser.END_DOCUMENT) {
                if (event == XmlPullParser.START_TAG && parser.name == "video") {
                    val id = parser.getAttributeValue(null, "id")?.trim() ?: ""
                    if (id.isNotEmpty()) {
                        out.add(
                            VodItem(
                                id = id,
                                sourceKey = sourceKey,
                                title = attrs(parser, "name"),
                                cover = attrs(parser, "pic").ifEmpty { null },
                                category = attrs(parser, "type").ifEmpty { null },
                                year = attrs(parser, "year").ifEmpty { null },
                                area = attrs(parser, "area").ifEmpty { null },
                                remarks = attrs(parser, "note").ifEmpty { null },
                                score = attrs(parser, "score").toDoubleOrNull() ?: 0.0,
                            )
                        )
                    }
                }
                event = parser.next()
            }
        } catch (_: Throwable) {
            return emptyList()
        }
        return out
    }

    /**
     * `video/dl/dd` → 线路与剧集。`dd@flag` 是线路名，文本按 `#` 分集、
     * 每集再按第一个 `$` 分成「集名 / 地址」（与 JSON 路的 `vod_play_url` 同构）。
     */
    fun parsePlaySources(raw: String): List<VodPlaySource> {
        val out = mutableListOf<VodPlaySource>()
        try {
            val parser = newParser()
            parser.setInput(StringReader(raw))
            var event = parser.eventType
            while (event != XmlPullParser.END_DOCUMENT) {
                if (event == XmlPullParser.START_TAG && parser.name == "dd") {
                    val flag = parser.getAttributeValue(null, "flag")?.trim() ?: ""
                    val text = readText(parser)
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
                    if (eps.isNotEmpty()) {
                        out.add(VodPlaySource(flag.ifEmpty { "默认线路" }, eps))
                    }
                }
                event = parser.next()
            }
        } catch (_: Throwable) {
            return emptyList()
        }
        return out
    }

    private fun attrs(parser: XmlPullParser, name: String): String =
        parser.getAttributeValue(null, name)?.trim() ?: ""

    /** 读当前标签的完整文本（含嵌套文本节点），读完停在对应 END_TAG。 */
    private fun readText(parser: XmlPullParser): String {
        val sb = StringBuilder()
        val depth = parser.depth
        while (true) {
            val ev = parser.next()
            when (ev) {
                XmlPullParser.TEXT -> sb.append(parser.text)
                XmlPullParser.END_TAG -> if (parser.depth == depth) return sb.toString()
                XmlPullParser.END_DOCUMENT -> return sb.toString()
                else -> {}
            }
        }
    }
}
