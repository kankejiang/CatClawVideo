package com.catclaw.video.data.provider

import android.content.Context
import com.catclaw.video.data.model.ParseRule
import com.catclaw.video.data.model.PlayRequest

/**
 * 网页播放地址 → 真直链的统一解析流程（对齐 TVBox 播放页的「解析」链路）。
 *
 * <p>顺序：</p>
 * <ol>
 *   <li>订阅 JSON 解析接口（type=1，并发，最快）；</li>
 *   <li>接口返回 `parse=1` 时，把返回的网页交给 WebView 再嗅探；</li>
 *   <li>页面源码静态嗅探（m3u8/mp4 正则）；</li>
 *   <li>订阅网页解析规则（type=0，隐藏 WebView + iframe）。</li>
 * </ol>
 */
object WebPlaybackResolver {

    suspend fun resolve(
        context: Context,
        reqIn: PlayRequest,
        rules: List<ParseRule>,
        onStatus: (String) -> Unit = {},
    ): PlayRequest {
        val pageUrl = reqIn.url

        if (rules.isNotEmpty()) {
            onStatus("正在调用解析接口…")
            val parsed = ParseResolver.resolve(pageUrl, reqIn.flag, rules)
            if (parsed != null) {
                if (!parsed.needsWebView) {
                    onStatus("解析成功（${parsed.from}）")
                    return reqIn.withParsed(parsed)
                }
                // 接口只给出播放页地址，继续交给 WebView
                onStatus("正在通过网页解析…")
                val fromWeb = WebViewSniffer.sniffUrl(context, parsed.url)
                if (fromWeb != null) {
                    onStatus("网页解析成功（${parsed.from}）")
                    return reqIn.withParsed(parsed, fromWeb)
                }
            }
        }

        onStatus("正在从播放页嗅探直链…")
        val sniffed = PlayUrlSniffer.sniff(pageUrl)
        if (sniffed != null) {
            onStatus("已嗅探到直链")
            return reqIn.copy(url = sniffed)
        }

        onStatus("正在通过网页解析…")
        val fromWeb = WebViewSniffer.sniff(context, pageUrl, rules)
        if (fromWeb != null) {
            onStatus("网页解析成功")
            return reqIn.copy(url = fromWeb)
        }

        onStatus("")
        throw IllegalStateException("该网页没有解析出视频直链（解析接口、页面嗅探与网页解析均失败）")
    }

    private fun PlayRequest.withParsed(
        parsed: ParseResolver.Parsed,
        url: String = parsed.url,
    ): PlayRequest = copy(
        url = url,
        headers = headers + parsed.headers,
        referer = referer
            ?: parsed.headers.entries.firstOrNull { it.key.equals("Referer", true) }?.value,
        userAgent = userAgent
            ?: parsed.headers.entries.firstOrNull { it.key.equals("User-Agent", true) }?.value,
    )
}
