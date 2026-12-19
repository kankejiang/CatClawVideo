package com.catclaw.video.data.push

import android.util.Base64
import com.google.gson.JsonArray
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import fi.iki.elonen.NanoHTTPD
import kotlinx.coroutines.runBlocking
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.URLDecoder

/** 多仓订阅的一条可选线路（只暴露序号与名称给网页，不泄露真实源地址）。 */
data class PushLineOption(val index: Int, val name: String)

/** 网页推送订阅的结果；由 AppContainer 完成实际加载，推送服务只负责转换成 JSON。 */
sealed interface SubscriptionPushResult {
    data class Loaded(
        val subscriptionName: String,
        val lineIndex: Int,
        val total: Int,
        val playable: Int,
        val activeSite: String?,
        val previewSites: List<String>,
    ) : SubscriptionPushResult

    data class ChooseLine(val lines: List<PushLineOption>) : SubscriptionPushResult

    data class Failed(val message: String) : SubscriptionPushResult
}

/**
 * 局域网站点推送 + 遥控服务（对齐 TVBox `PushActivity` / `RemoteServer`）。
 *
 * <p>电视端常驻一个 HTTP 服务，手机扫码后打开站点推送网页：</p>
 * <ul>
 *   <li>粘贴订阅源地址，直接推送到电视并加载（支持多仓线路选择）；</li>
 *   <li>推送视频直链 / 网页播放页，或片名让电视立即搜索；</li>
 *   <li>远程切换直播源、弹幕接口；</li>
 *   <li>查看当前播放进度与已载入的站点状态（`/media`、`/api/status`）。</li>
 * </ul>
 *
 * <p>兼容 TVBox RemoteServer 的接口形态：`GET /push/<编码地址>`、
 * `GET/POST /action?do=push|search|api|liveApi|danmuApi`。网页额外使用
 * `/api/subscription` 取得可等待的 JSON 结果与多仓选线信息；页面与接口只在内网可达，
 * 不做鉴权（与 TVBox 行为一致）。</p>
 */
object PushServer {

    /** 业务回调；由 AppContainer 实现，服务常驻时回调会随 Activity 重建替换。 */
    interface Listener {
        fun onPush(url: String, title: String)
        fun onSearch(keyword: String)

        /** TVBox 旧版 `/action?do=api` 远程换源（事件式，立即返回）。 */
        fun onConfig(url: String)
        fun onLiveApi(url: String)
        fun onDanmuApi(url: String)

        /** 当前播放信息 JSON；未在播放返回 "{}"。 */
        fun mediaJson(): String

        /** 站点推送网页 HTML；读不到资源时返回 null。 */
        fun pageHtml(): String? = null

        /** 站点推送网页静态资源（`push.css` / `push.js`）。 */
        fun webAsset(name: String): String? = null

        /** 电视当前订阅 / 站点状态 JSON；端口、能力字段由服务合并。 */
        fun statusJson(): String = "{}"

        /**
         * 网页提交订阅时调用：`lineIndex == null` 先探测多仓；多仓返回 [SubscriptionPushResult.ChooseLine]，
         * 选定线路后再次调用并实际加载。可能做网络请求，服务在 HTTP 工作线程里阻塞等待结果。
         */
        suspend fun pushSubscription(
            rawUrl: String,
            displayName: String,
            lineIndex: Int?,
        ): SubscriptionPushResult = SubscriptionPushResult.Failed("当前设备不支持网页推送订阅")
    }

    // 避开本地代理占用的 9978..9999（爬虫 /proxy 回调固定走那一段）
    private const val BASE_PORT = 19978
    private const val MAX_PORT = 19999

    @Volatile
    private var server: Handler? = null

    @Volatile
    private var currentPort: Int = 0

    val isRunning: Boolean get() = server != null

    /** 形如 http://192.168.1.10:19978/push；未启动时返回空串。 */
    val address: String
        get() {
            if (currentPort == 0) return ""
            return "http://${localIpv4() ?: "127.0.0.1"}:$currentPort/push"
        }

    @Synchronized
    fun start(listener: Listener): String? {
        // 服务常驻，Activity 重建后这里要换成新容器的回调
        server?.let {
            it.listener = listener
            return address
        }
        for (port in BASE_PORT..MAX_PORT) {
            val candidate = Handler(port, listener)
            try {
                candidate.start(NanoHTTPD.SOCKET_READ_TIMEOUT, true)
                server = candidate
                currentPort = port
                return address
            } catch (_: Throwable) {
                runCatching { candidate.stop() }
            }
        }
        return null
    }

    @Synchronized
    fun stop() {
        runCatching { server?.stop() }
        server = null
        currentPort = 0
    }

    private class Handler(
        port: Int,
        @Volatile var listener: Listener,
    ) : NanoHTTPD(port) {

        override fun serve(session: IHTTPSession): Response {
            val path = session.uri.trimEnd('/').ifEmpty { "/" }
            val params = readParams(session)

            return try {
                route(path, params)
            } catch (t: Throwable) {
                text(Response.Status.INTERNAL_ERROR, "服务内部错误：${t.message ?: "未知错误"}")
            }
        }

        private fun route(path: String, params: Map<String, String>): Response {
            // TVBox 同款：/push/<URL 编码或 b64: 前缀的地址>
            if (path.startsWith("/push/")) {
                var url = path.substring(6)
                url = if (url.startsWith("b64:")) {
                    runCatching {
                        String(
                            Base64.decode(
                                url.substring(4),
                                Base64.URL_SAFE or Base64.NO_WRAP or Base64.DEFAULT,
                            ),
                            Charsets.UTF_8,
                        )
                    }.getOrDefault("")
                } else {
                    runCatching { URLDecoder.decode(url, "UTF-8") }.getOrDefault(url)
                }
                if (url.isBlank()) {
                    return text(Response.Status.BAD_REQUEST, "缺少 url 参数")
                }
                listener.onPush(url, params["title"].orEmpty().trim())
                return text(Response.Status.OK, "ok")
            }

            return when (path) {
                "/", "/index.html", "/push", "/push.html", "/source", "/subscription" -> html()
                "/assets/push.css", "/push.css" -> asset("push.css", "text/css; charset=utf-8")
                "/assets/push.js", "/push.js" -> asset("push.js", "application/javascript; charset=utf-8")
                "/favicon.ico", "/favicon.svg" -> noContent()
                "/api/push" -> {
                    val url = params["url"].orEmpty().trim()
                    if (url.isEmpty()) {
                        text(Response.Status.BAD_REQUEST, "缺少 url 参数")
                    } else {
                        listener.onPush(url, params["title"].orEmpty().trim())
                        text(Response.Status.OK, "已推送到电视")
                    }
                }
                "/api/search" -> {
                    val keyword = (params["title"] ?: params["keyword"]).orEmpty().trim()
                    if (keyword.isEmpty()) {
                        text(Response.Status.BAD_REQUEST, "缺少 title 参数")
                    } else {
                        listener.onSearch(keyword)
                        text(Response.Status.OK, "已在电视上搜索「$keyword」")
                    }
                }
                "/api/subscription" -> pushSubscription(params)
                "/action" -> handleAction(params)
                "/media" -> json(
                    Response.Status.OK,
                    listener.mediaJson().takeIf { it.isNotBlank() } ?: "{}",
                )
                "/api/status" -> status()
                else -> text(Response.Status.NOT_FOUND, "Not Found")
            }
        }

        private fun pushSubscription(params: Map<String, String>): Response {
            val url = PushWebRules.normalizeHttpUrl(params["url"].orEmpty())
                ?: return jsonError(
                    Response.Status.BAD_REQUEST,
                    "invalid_url",
                    "请输入有效的 http(s) 订阅地址",
                )
            val rawLine = params["line"]
            val line = if (rawLine.isNullOrBlank()) {
                null
            } else {
                PushWebRules.parseLineIndex(rawLine) ?: return jsonError(
                    Response.Status.BAD_REQUEST,
                    "invalid_line",
                    "线路参数无效，请重新选择线路",
                )
            }
            val displayName = params["name"].orEmpty().trim().take(60)
            val outcome = runBlocking { listener.pushSubscription(url, displayName, line) }
            return when (outcome) {
                is SubscriptionPushResult.Loaded -> json(Response.Status.OK, loadedJson(outcome).toString())
                is SubscriptionPushResult.ChooseLine -> json(Response.Status.OK, chooseLineJson(outcome).toString())
                is SubscriptionPushResult.Failed -> jsonError(
                    Response.Status.BAD_REQUEST,
                    "load_failed",
                    outcome.message.ifBlank { "订阅加载失败，请检查地址后重试" },
                )
            }
        }

        private fun loadedJson(result: SubscriptionPushResult.Loaded): JsonObject =
            JsonObject().apply {
                addProperty("ok", true)
                addProperty("code", "loaded")
                addProperty("message", "已推送到电视")
                add("subscription", JsonObject().apply {
                    addProperty("name", result.subscriptionName)
                    addProperty("lineIndex", result.lineIndex)
                    addProperty("line", result.lineIndex + 1)
                })
                add("stats", JsonObject().apply {
                    addProperty("total", result.total)
                    addProperty("playable", result.playable)
                })
                addProperty("activeSite", result.activeSite.orEmpty())
                add("sites", JsonArray().apply {
                    result.previewSites.forEach { add(it) }
                })
            }

        private fun chooseLineJson(result: SubscriptionPushResult.ChooseLine): JsonObject =
            JsonObject().apply {
                addProperty("ok", false)
                addProperty("code", "choose_line")
                addProperty("message", "这是多仓订阅，请选择一条线路")
                add("lines", JsonArray().apply {
                    result.lines.forEach { option ->
                        add(JsonObject().apply {
                            addProperty("index", option.index)
                            addProperty("name", option.name)
                        })
                    }
                })
            }

        private fun jsonError(status: Response.Status, code: String, message: String): Response {
            val body = JsonObject().apply {
                addProperty("ok", false)
                addProperty("code", code)
                addProperty("message", message)
            }.toString()
            return json(status, body)
        }

        /** 对齐 TVBox InputRequestProcess：do=search|api|liveApi|danmuApi|push|refresh。 */
        private fun handleAction(params: Map<String, String>): Response {
            when (params["do"].orEmpty()) {
                "search" -> listener.onSearch((params["word"] ?: params["title"]).orEmpty().trim())
                "api" -> listener.onConfig(params["url"].orEmpty().trim())
                // 新版 TVBox 的 do=setting 用 text 字段传配置地址
                "setting" -> listener.onConfig((params["url"] ?: params["text"]).orEmpty().trim())
                "liveApi" -> listener.onLiveApi(params["url"].orEmpty().trim())
                "danmuApi" -> listener.onDanmuApi(params["url"].orEmpty().trim())
                "push" -> params["url"].orEmpty().trim()
                    .takeIf { it.isNotEmpty() }
                    ?.let { listener.onPush(it, params["title"].orEmpty().trim()) }
                "refresh" -> if (params["type"] == "danmaku") {
                    listener.onDanmuApi(params["path"].orEmpty().trim())
                }
            }
            return text(Response.Status.OK, "ok")
        }

        private fun status(): Response {
            val obj = runCatching {
                JsonParser.parseString(listener.statusJson()).asJsonObject
            }.getOrNull() ?: JsonObject()
            obj.addProperty("app", "CatClawVideo")
            obj.addProperty("running", true)
            obj.addProperty("push", true)
            obj.addProperty("search", true)
            obj.addProperty("action", true)
            obj.addProperty("media", true)
            obj.addProperty("subscriptionPush", true)
            return json(Response.Status.OK, obj.toString())
        }

        private fun readParams(session: IHTTPSession): Map<String, String> {
            if (session.method == Method.POST) {
                runCatching { session.parseBody(HashMap()) }
            }
            return session.parameters.mapValues { it.value.firstOrNull().orEmpty() }
        }

        private fun html(): Response {
            val page = listener.pageHtml()
                ?: return text(Response.Status.SERVICE_UNAVAILABLE, "站点推送页面资源缺失")
            return newFixedLengthResponse(
                Response.Status.OK,
                "text/html; charset=utf-8",
                page,
            ).apply {
                addHeader("Cache-Control", "no-store")
                addHeader("X-Content-Type-Options", "nosniff")
                addHeader("Referrer-Policy", "no-referrer")
                addHeader("X-Frame-Options", "DENY")
                addHeader(
                    "Content-Security-Policy",
                    "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
                        "img-src 'self' data:; connect-src 'self'; base-uri 'none'; " +
                        "form-action 'self'; frame-ancestors 'none'",
                )
            }
        }

        private fun asset(name: String, mime: String): Response {
            val body = listener.webAsset(name)
                ?: return text(Response.Status.NOT_FOUND, "资源不存在：$name")
            return newFixedLengthResponse(Response.Status.OK, mime, body).apply {
                addHeader("Cache-Control", "no-cache")
                addHeader("X-Content-Type-Options", "nosniff")
            }
        }

        private fun noContent(): Response =
            newFixedLengthResponse(Response.Status.NO_CONTENT, "image/x-icon", "")

        private fun text(status: Response.Status, message: String): Response =
            newFixedLengthResponse(status, "text/plain; charset=utf-8", message).apply {
                addHeader("Cache-Control", "no-store")
                addHeader("X-Content-Type-Options", "nosniff")
            }

        private fun json(status: Response.Status, body: String): Response =
            newFixedLengthResponse(status, "application/json; charset=utf-8", body).apply {
                addHeader("Cache-Control", "no-store")
                addHeader("X-Content-Type-Options", "nosniff")
            }
    }

    private fun localIpv4(): String? = runCatching {
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { runCatching { it.isUp }.getOrDefault(true) }
            .flatMap { nic ->
                nic.inetAddresses.toList()
                    .filterIsInstance<Inet4Address>()
                    .map { address -> nic.name to address }
            }
            .filter { (_, address) -> !address.isLoopbackAddress && address.isSiteLocalAddress }
            .minByOrNull { (name, _) -> PushWebRules.lanInterfacePriority(name) }
            ?.second
            ?.hostAddress
    }.getOrNull()
}
