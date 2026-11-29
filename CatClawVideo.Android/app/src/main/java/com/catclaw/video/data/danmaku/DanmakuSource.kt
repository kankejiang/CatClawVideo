package com.catclaw.video.data.danmaku

import com.catclaw.video.data.net.Http
import java.io.StringReader
import javax.xml.parsers.DocumentBuilderFactory
import org.w3c.dom.Element
import org.xml.sax.InputSource

/**
 * 弹幕数据（移植自 TVBox `DanmakuApi` + `DanmuHelper` 的核心链路）。
 *
 * <p>TVBox 的弹幕是**两级**的：</p>
 * <ol>
 *   <li><b>搜索接口</b>：订阅顶层 `danmaku` 字段，形如
 *       `http://host/danmu?name={name}&episode={episode}`。
 *       把片名/集名填进占位符发请求，响应里带一个弹幕文件/接口地址。</li>
 *   <li><b>取弹幕内容</b>：拿到上一步的 URL 再请求，得到 bilibili 风格 XML
 *       （`<d p="时间,模式,字号,颜色,...">文本</d>`）或弹弹play JSON
 *       （`comments[].p/m`，与 XML 同构）。</li>
 * </ol>
 *
 * <p><b>为什么用 DOM 而不是 XmlPullParser</b>：XmlPullParser 是 Android API，
 * 在纯 JVM 单测环境里是被 stub 掉的（`Method newInstance not mocked`），
 * 导致解析逻辑完全无法单元测试。这些弹幕文件最多几 MB，DOM 完全够用，
 * 换来的是解析逻辑能被回归测试覆盖。</p>
 */
object DanmakuSource {

    /** 一条弹幕。 */
    data class Cue(
        /** 出现时间（秒，已含偏移） */
        val timeSec: Float,
        /** 模式：1/2/3 滚动，4 底部，5 顶部 */
        val mode: Int,
        /** 字号（bilibili 的 18/25/36） */
        val fontSize: Int,
        /** 颜色（0xRRGGBB） */
        val color: Int,
        val text: String,
    )

    var logger: ((String) -> Unit)? = null
    private fun log(msg: String) = logger?.invoke(msg)

    /**
     * 按订阅的 `danmaku` 模板 + 片名/集名拉弹幕。
     *
     * @param template 订阅顶层 `danmaku`（含 `{name}` / `{episode}` 占位符）
     * @return 弹幕列表（按时间升序）；失败返回空
     */
    fun load(template: String, name: String, episode: String): List<Cue> {
        if (template.isBlank()) return emptyList()

        val searchUrl = template
            .replace("{name}", enc(name))
            .replace("{episode}", enc(episode))
            .replace("{title}", enc(name))

        val resp = Http.getText(searchUrl, ua = Http.TVBOX_UA)
        if (!resp.ok || resp.body.isBlank()) {
            log("[danmaku] 搜索接口无响应：$searchUrl")
            return emptyList()
        }

        val body = resp.body.trim()

        // A：直接就是弹幕 XML
        if (body.startsWith("<")) return parseXml(body)
        // B：直接就是弹弹play JSON
        if (body.startsWith("{") && body.contains("\"comments\"")) return parseDandanplayJson(body)
        // C：响应里含一个 URL，需要再取一次
        val innerUrl = extractUrl(body)
        if (innerUrl == null) {
            log("[danmaku] 搜索响应里找不到弹幕地址：${body.take(120)}")
            return emptyList()
        }
        val content = Http.getText(innerUrl, ua = Http.TVBOX_UA)
        if (!content.ok || content.body.isBlank()) {
            log("[danmaku] 弹幕内容拉取失败：$innerUrl")
            return emptyList()
        }
        val text = content.body.trim()
        return when {
            text.startsWith("<") -> parseXml(text)
            text.startsWith("{") -> parseDandanplayJson(text)
            else -> emptyList()
        }
    }

    /** 解析任意弹幕内容：bilibili XML 或弹弹play JSON。 */
    fun parseAny(text: String): List<Cue> {
        val body = text.trim()
        return when {
            body.startsWith("<") -> parseXml(body)
            body.startsWith("{") -> parseDandanplayJson(body)
            else -> emptyList()
        }
    }

    /** 从响应里提取第一个 http(s) 地址（纯文本、JSON 的 url 字段都能命中）。 */
    private fun extractUrl(body: String): String? =
        Regex("""https?://[^\s"'<>\\]+""").find(body)?.value

    /**
     * 解析 bilibili 风格 XML。
     *
     * <p>格式：`<d p="时间,模式,字号,颜色,时间戳,池,用户,行号">文本</d>`，
     * 只取前四段。原文常含裸 `&` 等非法实体，先修再解析。</p>
     */
    fun parseXml(xml: String): List<Cue> {
        val fixed = sanitizeXml(xml)
        val out = mutableListOf<Cue>()
        try {
            val factory = DocumentBuilderFactory.newInstance().apply {
                // 安全：禁 DTD / 外部实体（弹幕是网络来的 XML）
                isNamespaceAware = false
                try { setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) } catch (_: Throwable) {}
                try { setFeature("http://xml.org/sax/features/external-general-entities", false) } catch (_: Throwable) {}
                try { setFeature("http://xml.org/sax/features/external-parameter-entities", false) } catch (_: Throwable) {}
                isExpandEntityReferences = false
            }
            val doc = factory.newDocumentBuilder().parse(InputSource(StringReader(fixed)))
            val nodes = doc.getElementsByTagName("d")
            for (i in 0 until nodes.length) {
                val el = nodes.item(i) as? Element ?: continue
                val p = el.getAttribute("p")
                val text = el.textContent ?: ""
                if (p.isNullOrBlank() || text.isBlank()) continue
                parseCue(p, text)?.let { out.add(it) }
            }
        } catch (t: Throwable) {
            log("[danmaku] XML 解析失败：${t.javaClass.simpleName}: ${t.message}")
            return emptyList()
        }
        // ★ 必须排序：渲染层按时间升序投喂（MAUI 版这里漏了排序，乱序源会丢弹幕）
        return out.sortedBy { it.timeSec }
    }

    /** 解析弹弹play JSON（`comments[].p` 与 `m`，p 的格式和 bilibili XML 同构）。 */
    fun parseDandanplayJson(json: String): List<Cue> {
        val out = mutableListOf<Cue>()
        try {
            val root = com.google.gson.JsonParser.parseString(json)
            if (!root.isJsonObject) return emptyList()
            val obj = root.asJsonObject
            // 弹弹play 用 comments；部分镜像 / 自建接口放在 data 里
            val comments = obj.get("comments")
                ?: obj.get("data")?.takeIf { it.isJsonArray }
                ?: return emptyList()
            if (!comments.isJsonArray) return emptyList()
            for (el in comments.asJsonArray) {
                if (!el.isJsonObject) continue
                val o = el.asJsonObject
                val p = o.get("p")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
                val m = o.get("m")?.takeIf { it.isJsonPrimitive }?.asString ?: continue
                if (m.isBlank()) continue
                parseCue(p, m)?.let { out.add(it) }
            }
        } catch (t: Throwable) {
            log("[danmaku] 弹弹play JSON 解析失败：${t.message}")
            return emptyList()
        }
        return out.sortedBy { it.timeSec }
    }

    /** `p` = "时间,模式,字号,颜色,..." 只取前四段。 */
    private fun parseCue(p: String, text: String): Cue? {
        val parts = p.split(',')
        if (parts.isEmpty()) return null
        val time = parts[0].trim().toFloatOrNull() ?: return null
        val mode = parts.getOrNull(1)?.trim()?.toIntOrNull() ?: 1
        val fontSize = parts.getOrNull(2)?.trim()?.toIntOrNull() ?: 25
        val color = parts.getOrNull(3)?.trim()?.toLongOrNull()?.toInt() ?: 0xFFFFFF
        return Cue(time, mode, fontSize, color, text.trim())
    }

    /** 修 XML：裸 `&` → `&amp;`（原始弹幕里很常见，直接解析会抛）。 */
    fun sanitizeXml(xml: String): String {
        val sb = StringBuilder(xml.length + 64)
        var i = 0
        while (i < xml.length) {
            val c = xml[i]
            if (c == '&') {
                val rest = xml.substring(i, minOf(i + 12, xml.length))
                val isEntity = rest.matches(Regex("^&(amp|lt|gt|quot|apos|#\\d+|#x[0-9a-fA-F]+);.*"))
                if (isEntity) sb.append(c) else sb.append("&amp;")
            } else {
                sb.append(c)
            }
            i++
        }
        return sb.toString()
    }

    private fun enc(s: String): String = try {
        java.net.URLEncoder.encode(s, "UTF-8")
    } catch (_: Throwable) {
        s
    }
}
