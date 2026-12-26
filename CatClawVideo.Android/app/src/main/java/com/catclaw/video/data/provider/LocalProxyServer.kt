package com.catclaw.video.data.provider

import android.util.Log
import com.catclaw.video.data.diagnostic.BootTrace
import java.io.BufferedInputStream
import java.io.ByteArrayInputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

/**
 * 宿主本地代理服务器（对齐 TVBox `RemoteServer` 的 `/proxy` 语义）。
 *
 * <p><b>为什么必须有</b>：爬虫 jar 里大量逻辑返回的是
 * `http://127.0.0.1:<port>/proxy?do=xxx` 形式的地址——</p>
 * <ul>
 *   <li>Guard 系网盘源的「云盘配置」页：`do=xxx` 回调 jar 的 `proxy(Map)`</li>
 *   <li>弹幕钩子：`do=danmu&url=<vod_id>`，GET 它会触发网盘配置对话框</li>
 *   <li>`getAddress()/getPort()` 拿不到真实端口时，这些地址直接失效</li>
 * </ul>
 *
 * <p>TVBox 的响应约定（`RemoteServer.getProxy`）：爬虫 `proxy()` 返回
 * `Object[]{ code:Int, mime:String, body:InputStream, headers:Map? }`，
 * 宿主据此构造 HTTP 响应。这里忠实实现同一契约。</p>
 *
 * <p>端口选择对齐原版：从 9978 起往上试（让出 6677–6999 给 jar 自己的服务）。</p>
 */
class LocalProxyServer(private val runtime: SpiderJarRuntime) {

    @Volatile
    var port: Int = 0
        private set

    private var serverSocket: ServerSocket? = null
    private val running = AtomicBoolean(false)
    private val pool = Executors.newCachedThreadPool()

    @Volatile
    var logger: ((String) -> Unit)? = null
    private fun log(msg: String) {
        logger?.invoke(msg)
        Log.i(TAG, msg)
    }

    /** 本地地址（爬虫 `SpiderApi.getAddress(true)` 返回它）。 */
    fun address(): String = if (port > 0) "http://127.0.0.1:$port" else ""

    fun portOrZero(): Int = port

    /**
     * 启动监听。失败返回 false（端口全被占）。
     *
     * <p>只绑 127.0.0.1：这是给本机爬虫回调用的，不需要暴露到局域网
     * （MAUI 版曾因此导致投屏/遥控不可达，但那是另一条链路的问题）。</p>
     */
    fun start(): Boolean {
        if (running.get()) return true
        BootTrace.mark("proxy.start.begin")
        for (candidate in PORT_RANGE) {
            try {
                val ss = ServerSocket(candidate, 16, InetAddress.getByName("127.0.0.1"))
                serverSocket = ss
                port = candidate
                currentPort = candidate
                running.set(true)
                SpiderJarRuntime.injectProxyPort(candidate)
                log("[proxy] 本地代理已启动：127.0.0.1:$candidate")
                BootTrace.mark("proxy.start.ok", "port=$candidate")
                pool.execute { acceptLoop(ss) }
                return true
            } catch (_: Throwable) {
                // 端口占用，试下一个
            }
        }
        log("[proxy] 启动失败：${PORT_RANGE.first}..${PORT_RANGE.last} 全部被占")
        BootTrace.mark("proxy.start.failed")
        return false
    }

    fun stop() {
        running.set(false)
        runCatching { serverSocket?.close() }
        serverSocket = null
        port = 0
        pool.shutdownNow()
    }

    private fun acceptLoop(ss: ServerSocket) {
        while (running.get()) {
            val socket = try {
                ss.accept()
            } catch (_: Throwable) {
                break
            }
            pool.execute { runCatching { handle(socket) } }
        }
    }

    private fun handle(socket: Socket) {
        socket.use { s ->
            s.soTimeout = 20_000
            val input = BufferedInputStream(s.getInputStream())
            val requestLine = readLine(input) ?: return
            // 读完请求头（这里不关心内容，但必须消费掉否则对端会等）
            val headers = mutableMapOf<String, String>()
            var totalHeader = requestLine.length
            while (true) {
                val line = readLine(input) ?: break
                if (line.isEmpty()) break
                totalHeader += line.length
                if (totalHeader > 64 * 1024) break
                val idx = line.indexOf(':')
                if (idx > 0) {
                    headers[line.substring(0, idx).trim().lowercase()] = line.substring(idx + 1).trim()
                }
            }

            val parts = requestLine.split(' ')
            if (parts.size < 2) {
                writeSimple(s, 400, "text/plain", "bad request")
                return
            }
            val path = parts[1]

            // 只处理 /proxy（以及根路径带 do/go 参数的形态，对齐原版 isProxyRequest）
            val queryIdx = path.indexOf('?')
            val fileName = if (queryIdx >= 0) path.substring(0, queryIdx) else path
            val query = parseQuery(if (queryIdx >= 0) path.substring(queryIdx + 1) else "")

            if (fileName != "/proxy" && fileName != "/") {
                writeSimple(s, 404, "text/plain", "not found")
                return
            }
            if (!query.containsKey("do") && !query.containsKey("go")) {
                writeSimple(s, 404, "text/plain", "not found")
                return
            }

            // 对齐原版：把请求头也并进参数（部分 jar 靠 header 里的 ua/referer 判断）
            val params = LinkedHashMap<String, String>()
            headers.forEach { (k, v) -> params[k] = v }
            params.putAll(query)

            val result = runtime.proxyInvoke(params)
            if (result == null) {
                writeSimple(s, 404, "text/plain", "no proxy handler")
                return
            }
            writeProxyResult(s, result)
        }
    }

    /**
     * 写爬虫 `proxy()` 的返回值。
     *
     * <p>契约（对齐 TVBox `RemoteServer.getProxy`）：</p>
     * <pre>
     *   rs[0] = HTTP code (Int)
     *   rs[1] = MIME (String)
     *   rs[2] = body (InputStream)
     *   rs[3] = headers (Map&lt;String,String&gt;)，可选
     * </pre>
     */
    private fun writeProxyResult(socket: Socket, rs: Array<Any?>) {
        if (rs.size < 3) {
            writeSimple(socket, 500, "text/plain", "invalid proxy result")
            return
        }
        val code = (rs[0] as? Int) ?: 500
        val mime = (rs[1] as? String) ?: "application/octet-stream"
        val body = rs[2] as? InputStream
        @Suppress("UNCHECKED_CAST")
        val headers = rs.getOrNull(3) as? Map<String, String>

        val bytes = if (body != null) runCatching { body.use { it.readBytes() } }.getOrNull() else ByteArray(0)
        val payload = bytes ?: ByteArray(0)

        val out = socket.getOutputStream()
        val sb = StringBuilder()
        sb.append("HTTP/1.1 ").append(code).append(' ').append(reason(code)).append("\r\n")
        sb.append("Content-Type: ").append(mime).append("\r\n")
        sb.append("Content-Length: ").append(payload.size).append("\r\n")
        sb.append("Connection: close\r\n")
        sb.append("Access-Control-Allow-Origin: *\r\n")
        headers?.forEach { (k, v) ->
            // 已经写过的头不要重复
            if (!k.equals("Content-Length", true) && !k.equals("Content-Type", true) &&
                !k.equals("Connection", true)
            ) {
                sb.append(k).append(": ").append(v).append("\r\n")
            }
        }
        sb.append("\r\n")
        out.write(sb.toString().toByteArray(Charsets.UTF_8))
        if (payload.isNotEmpty()) out.write(payload)
        out.flush()
    }

    private fun writeSimple(socket: Socket, code: Int, mime: String, text: String) {
        val payload = text.toByteArray(Charsets.UTF_8)
        val out: OutputStream = socket.getOutputStream()
        val head = "HTTP/1.1 $code ${reason(code)}\r\n" +
            "Content-Type: $mime\r\n" +
            "Content-Length: ${payload.size}\r\n" +
            "Connection: close\r\n\r\n"
        out.write(head.toByteArray(Charsets.UTF_8))
        out.write(payload)
        out.flush()
    }

    private fun reason(code: Int): String = when (code) {
        200 -> "OK"
        206 -> "Partial Content"
        301 -> "Moved Permanently"
        302 -> "Found"
        400 -> "Bad Request"
        403 -> "Forbidden"
        404 -> "Not Found"
        500 -> "Internal Server Error"
        else -> "OK"
    }

    /** 读一行（CRLF 或 LF 结尾）。 */
    private fun readLine(input: InputStream): String? {
        val sb = StringBuilder()
        while (true) {
            val b = input.read()
            if (b == -1) return if (sb.isEmpty()) null else sb.toString()
            if (b == '\n'.code) break
            if (b == '\r'.code) continue
            sb.append(b.toChar())
            if (sb.length > 8192) break
        }
        return sb.toString()
    }

    private fun parseQuery(q: String): Map<String, String> {
        if (q.isEmpty()) return emptyMap()
        val out = LinkedHashMap<String, String>()
        for (pair in q.split('&')) {
            if (pair.isEmpty()) continue
            val idx = pair.indexOf('=')
            val k = if (idx >= 0) pair.substring(0, idx) else pair
            val v = if (idx >= 0) pair.substring(idx + 1) else ""
            out[decode(k)] = decode(v)
        }
        return out
    }

    private fun decode(s: String): String = try {
        URLDecoder.decode(s, "UTF-8")
    } catch (_: Throwable) {
        s
    }

    companion object {
        private const val TAG = "CatClawProxy"

        /** 端口范围：从 9978 起（对齐原版，让出 6677–6999 给 jar 自身服务）。 */
        val PORT_RANGE = 9978..9999

        /**
         * 当前已启动的代理端口，供 [SpiderJarRuntime] 在加载 jar 时注入。
         * 0 = 未启动（爬虫会判「本地代理准备中」）。
         */
        @Volatile
        var currentPort: Int = 0
            private set
    }
}
