package com.catclaw.video.data.subscription

/**
 * 订阅地址里的线路标记（TVBox 兼容写法 `url#line=N`，N 从 0 开始）。
 *
 * <p>多仓订阅（顶层只有 `urls`）需要先选一条线才能取到真配置。宿主如果把用户选中的
 * 线路记在别处，重启后就得重新选；TVBox 的做法是直接把它拼回订阅地址，这样
 * 「订阅地址」本身就是完整状态，DB 里不需要额外字段。</p>
 *
 * <p>解析必须容忍两种形态：带 `#line=` 与不带。`#` 之后是 fragment，
 * OkHttp 发请求时不会带上，所以把带标记的地址传给下载器也不会 404。</p>
 */
object SubscriptionRef {

    private val LINE_MARKER = Regex("#line=(\\d+)\\s*$", RegexOption.IGNORE_CASE)

    data class Parsed(val url: String, val lineIndex: Int)

    fun parse(raw: String): Parsed {
        val trimmed = raw.trim()
        val match = LINE_MARKER.find(trimmed) ?: return Parsed(trimmed, 0)
        val index = match.groupValues[1].toIntOrNull()?.coerceAtLeast(0) ?: 0
        return Parsed(trimmed.substring(0, match.range.first), index)
    }

    /** 线路 0 不写标记，保持地址干净（也避免和外部工具互相干扰）。 */
    fun withLine(url: String, lineIndex: Int): String {
        val base = parse(url).url
        return if (lineIndex <= 0) base else "$base#line=$lineIndex"
    }
}
