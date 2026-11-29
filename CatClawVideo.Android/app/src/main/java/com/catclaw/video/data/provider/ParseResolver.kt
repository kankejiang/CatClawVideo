package com.catclaw.video.data.provider

import com.catclaw.video.data.model.ParseRule
import com.catclaw.video.data.net.Http
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/**
 * 订阅解析接口（移植 TVBox `SuperParse` + `JsonParallel` 的 JSON 解析部分）。
 *
 * <p>痛点：部分站点的播放地址是网页，且直链由服务端动态下发（页面里没有）。
 * TVBox 会在订阅 `parses` 里声明一组解析接口：把播放页地址拼到接口后面，
 * 接口返回 `{"url":"https://…m3u8"}`。原版并发请求所有接口，谁先成功用谁。</p>
 *
 * <p>本实现只做 type=1（JSON 接口）；type=0（WebView 嗅探）暂未接线。
 * `ext.flag` 决定规则适用线路，`ext.header` 是调用接口要带的请求头。</p>
 */
object ParseResolver {

    data class Parsed(
        val url: String,
        /** 解析接口返回的请求头（User-Agent / Referer / header 对象） */
        val headers: Map<String, String>,
        /** 命中的解析接口名，用于状态提示 */
        val from: String,
        /** `parse=1`：返回值还是网页，需要 WebView 再嗅探一层 */
        val needsWebView: Boolean = false,
    )

    private const val TIMEOUT_MS = 12_000L
    private const val MAX_PARALLEL = 6

    private const val BROWSER_UA =
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36"

    /**
     * 并发调用匹配线路的解析接口，返回第一个成功结果。
     *
     * @param pageUrl 原始网页播放页
     * @param flag 线路 flag（vod_play_from）；空则使用全部规则
     */
    suspend fun resolve(
        pageUrl: String,
        flag: String?,
        rules: List<ParseRule>,
    ): Parsed? {
        val selected = selectRules(rules, flag)
        if (pageUrl.isBlank() || selected.isEmpty()) return null

        return kotlinx.coroutines.coroutineScope {
            val channel = Channel<Parsed>(Channel.UNLIMITED)
            val tasks = selected.take(MAX_PARALLEL)
            val remaining = AtomicInteger(tasks.size)
            val jobs = tasks.map { rule ->
                launch(Dispatchers.IO) {
                    try {
                        query(rule, pageUrl)?.let { channel.send(it) }
                    } catch (_: Throwable) {
                        // 单个接口失败不影响其他接口
                    } finally {
                        if (remaining.decrementAndGet() == 0) channel.close()
                    }
                }
            }
            val result = withTimeoutOrNull(TIMEOUT_MS) { channel.receiveCatching().getOrNull() }
            jobs.forEach { it.cancel() }
            channel.close()
            result
        }
    }

    /** 按 flag 过滤 type=1 规则；订阅没有声明 flag 映射时全部参与。 */
    fun selectRules(rules: List<ParseRule>, flag: String?): List<ParseRule> {
        val jsonRules = rules.filter { it.type == 1 && it.url.startsWith("http", ignoreCase = true) }
        if (jsonRules.isEmpty()) return emptyList()
        val f = flag?.trim().orEmpty()
        val hasFlagMap = rules.any { it.flags.isNotEmpty() }
        if (hasFlagMap && f.isNotEmpty()) {
            val matched = jsonRules.filter { r -> r.flags.any { it.equals(f, ignoreCase = true) } }
            if (matched.isNotEmpty()) return matched
        }
        // 与原版一致：该线路没有专属解析时使用全部接口
        return jsonRules
    }

    private fun query(rule: ParseRule, pageUrl: String): Parsed? {
        val api = if (rule.url.contains("{url}")) {
            rule.url.replace("{url}", pageUrl)
        } else {
            rule.url + pageUrl
        }
        val resp = Http.getText(api, ua = BROWSER_UA, headers = rule.header)
        if (!resp.ok || resp.body.isBlank()) return null
        return parseResponse(pageUrl, resp.body, rule.name)
    }

    /** 解析接口响应：`data.url` 优先，其次顶层 `url`。 */
    internal fun parseResponse(pageUrl: String, body: String, from: String = ""): Parsed? {
        val root = runCatching { JsonParser.parseString(body) }.getOrNull() ?: return null
        if (!root.isJsonObject) return null
        val obj = root.asJsonObject

        var url = ""
        val data = obj.get("data")
        if (data != null && data.isJsonObject) {
            url = data.asJsonObject.str("url")
        }
        if (url.isBlank()) url = obj.str("url")
        url = url.trim()
        if (url.isEmpty()) return null
        if (url.startsWith("//")) url = "https:$url"
        if (!url.startsWith("http", ignoreCase = true)) return null
        if (url == pageUrl) return null
        // parse=1 表示返回的还是播放页，交给 WebView 继续嗅探
        val needsWebView = obj.intOrZero("parse") == 1

        val headers = mutableMapOf<String, String>()
        listOf("header", "headers").forEach { key ->
            val el = obj.get(key)
            if (el != null && el.isJsonObject) {
                el.asJsonObject.entrySet().forEach { (k, v) ->
                    if (v.isJsonPrimitive) headers[k] = v.asString
                }
            }
        }
        val ua = obj.str("user-agent").trim()
        if (ua.isNotEmpty() && headers.keys.none { it.equals("User-Agent", ignoreCase = true) }) {
            headers["User-Agent"] = ua
        }
        val referer = obj.str("referer").trim()
        if (referer.isNotEmpty() && headers.keys.none { it.equals("Referer", ignoreCase = true) }) {
            headers["Referer"] = referer
        }
        return Parsed(url, headers, from, needsWebView)
    }

    private fun JsonObject.str(key: String): String {
        val el = get(key) ?: return ""
        return if (el.isJsonPrimitive) el.asString else ""
    }

    private fun JsonObject.intOrZero(key: String): Int {
        val el = get(key) ?: return 0
        if (!el.isJsonPrimitive) return 0
        return runCatching { el.asInt }.getOrDefault(0)
    }
}
