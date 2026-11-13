package com.catclaw.video.data.provider

import com.catclaw.video.data.net.Http

/**
 * 网页型播放地址嗅探（移植自 `TvBoxParseEngine` / `WebProbeResolver` 的核心思路）。
 *
 * <p>痛点：MacCMS / spider 给出的 `vod_play_url` 里有相当比例**不是视频流而是网页**。
 * 实测本届目的两条线路：</p>
 * <pre>
 *   liangzi : https://v.lzcdn27.com/share/aff0a…  → 200 text/html（播放页）
 *   lzm3u8  : https://v.lfthirtytwo.com/…/index.m3u8 → 200 application/vnd.apple.mpegurl
 * </pre>
 * <p>直接把 HTML 交给 ExoPlayer 就是 `ERROR_CODE_PARSING_CONTAINER_UNSUPPORTED`。
 * 原版的处理是：先判「这个地址是不是明显的网页」，是就去页面里找真直链。</p>
 *
 * <p>本实现做**静态嗅探**（不跑 WebView）：请求页面，从 HTML/内联脚本里正则找
 * m3u8/mp4 直链。原版的原话是「非通用形态直链（如 /api/video?id=xxx 这类不带扩展名的
 * 地址）能否被嗅到的关键」——这里把这套正则搬过来。</p>
 */
object PlayUrlSniffer {

    /** 明显的网页形态：返回 true 表示大概率不是视频流，需要嗅探。 */
    fun looksLikeWebPage(url: String): Boolean {
        val lower = url.lowercase()
        // 有明确媒体后缀 → 不是网页
        if (lower.contains(".m3u8") || lower.contains(".mp4") || lower.contains(".flv") ||
            lower.contains(".mkv") || lower.contains(".ts") || lower.contains(".mpd")
        ) {
            return false
        }
        // /share/ /play/ .html /play/ 这类是典型播放页形态
        return lower.contains("/share/") || lower.contains("/play/") ||
            lower.contains(".html") || lower.contains(".htm") ||
            lower.contains("do=play") || lower.endsWith("/")
    }

    /**
     * 请求网页并从响应里提取真实直链。
     *
     * @return 提取到的直链；找不到返回 null
     */
    fun sniff(url: String): String? {
        val resp = Http.getText(url, ua = BROWSER_UA, referer = url)
        if (!resp.ok || resp.body.isEmpty()) return null
        return extractFromText(resp.body, baseUrl = resp.finalUrl)
    }

    /**
     * 从页面文本里找视频直链。
     *
     * <p>覆盖原版记录的几种形态：</p>
     * <ul>
     *   <li>绝对地址：`https://…/index.m3u8?sign=…`</li>
     *   <li>相对直链：`const url = "/xxx/index.m3u8?sign=…"`（引号内含 .m3u8/.mp4）</li>
     *   <li>JSON 里嵌的 `"url":"…m3u8"`</li>
     * </ul>
     */
    fun extractFromText(text: String, baseUrl: String? = null): String? {
        // 排除明显不是播放地址的（如站点首页/广告图），只要 .m3u8 / .mp4
        val patterns = listOf(
            // 绝对 m3u8/mp4（含 query）
            Regex("""https?://[^\s"'<>\\]+?\.(?:m3u8|mp4)(?:\?[^\s"'<>\\]*)?""", RegexOption.IGNORE_CASE),
            // 引号内的相对路径直链（原版明确点名的「非通用形态直链」）
            Regex("""["'](/[^\s"'<>\\]+?\.(?:m3u8|mp4)(?:\?[^\s"'<>\\]*)?)["']""", RegexOption.IGNORE_CASE),
        )
        for (re in patterns) {
            val m = re.find(text) ?: continue
            var candidate = m.groupValues[1].ifEmpty { m.value }
            candidate = candidate.replace("\\/", "/")   // 处理 JSON 转义
            if (candidate.startsWith("http")) return candidate
            if (candidate.startsWith("/") && !baseUrl.isNullOrBlank()) {
                return try {
                    java.net.URI(baseUrl).resolve(candidate).toString()
                } catch (_: Throwable) {
                    candidate
                }
            }
        }
        return null
    }

    /** 浏览器 UA：不少站点的播放页按 UA 返回不同结构。 */
    private const val BROWSER_UA =
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36"

    var logger: ((String) -> Unit)? = null
    private fun log(msg: String) = logger?.invoke(msg)
}
