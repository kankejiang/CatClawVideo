package com.catclaw.video.data.provider

import android.app.ActivityManager
import android.content.Context
import android.os.Build
import android.util.Log
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.diagnostic.BootTrace
import com.catclaw.video.data.subscription.LocalCatBundleStore
import okhttp3.Credentials
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.security.MessageDigest
import java.util.concurrent.TimeUnit

/**
 * 猫源（Node.js bundle）适配：订阅入口是 `index.js.md5`，入口 JS 由真实 Node.js
 * 运行时执行，并通过 `global.catServerFactory` 在回环地址提供 /config 和
 * /spider/<key>/<type>/{init,home,category,detail,search,play} JSON 路由。
 *
 * Android 用的是进程内嵌的 libnode（node::Start 一个进程只能调一次），所以 Node 侧是一个
 * 常驻的监督进程（catclaw-bootstrap.js）：加载/切换 bundle 走控制端口的 /reload，旧 bundle 会
 * 被 stop、关闭服务并清理模块缓存与全局变量；单个 bundle 启动失败也不会结束 Node 进程。
 */
object NodeCatRuntime {
    private const val TAG = "CatClawNode"
    private val MD5_RE = "^[a-fA-F0-9]{32}$".toRegex()
    private const val RUNTIME_TIMEOUT_MS = 45_000L
    private const val RELOAD_TIMEOUT_MS = 300_000L
    /** 可用内存闸门：低于该值直接拒绝启动，避免 libnode 把进程拖死（LMK）。 */
    private const val MIN_AVAIL_MB_32 = 320L
    private const val MIN_AVAIL_MB_64 = 256L
    /** 给系统 / Java 堆 / libnode 自身留的余量（MB），剩下的才给 V8 老生代。 */
    private const val HEADROOM_MB = 224L
    private const val CAP_MIN_MB = 192L
    private const val CAP_MAX_MB_32 = 448L
    private const val CAP_MAX_MB_64 = 512L
    private val JSON_TYPE = "application/json; charset=utf-8".toMediaType()
    private val http = OkHttpClient.Builder()
        .connectTimeout(20, TimeUnit.SECONDS)
        .readTimeout(60, TimeUnit.SECONDS)
        .writeTimeout(20, TimeUnit.SECONDS)
        .build()
    private val controlHttp = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .writeTimeout(30, TimeUnit.SECONDS)
        // 首次加载带外置壳的 bundle（如 9280.kstore.vip）时 Node 内部还要下载数 MB 真身，
        // 读超时必须足够长，否则客户端超时后监督进程仍在加载。
        .readTimeout(RELOAD_TIMEOUT_MS, TimeUnit.MILLISECONDS)
        .build()
    /** 探活专用：控制端口在本机，慢一点就等于「进程没了」，别等 10 秒。 */
    private val pingHttp = OkHttpClient.Builder()
        .connectTimeout(1200, TimeUnit.MILLISECONDS)
        .readTimeout(1500, TimeUnit.MILLISECONDS)
        .build()

    private data class Active(val md5: String, val index: File, val config: File?, val sourceUrl: String)
    private data class Session(val md5: String, val port: Int)
    private data class Runtime(val controlPort: Int)

    /** Node 进程还活着，但接口返回了 HTTP 非 2xx；不能当成 runtime 断开。 */
    private class NodeHttpException(message: String) : IOException(message)

    @Volatile private var runtime: Runtime? = null
    @Volatile private var session: Session? = null
    @Volatile private var active: Active? = null
    @Volatile private var launchAttempted = false

    fun isCatSourceUrl(url: String): Boolean =
        isConfigUrl(url) || LocalCatBundleStore.isUrl(url)

    fun isConfigUrl(url: String): Boolean {
        val clean = url.trim().substringBefore('#').substringBefore('?').lowercase()
        return clean == "index.js.md5" || clean.endsWith("/index.js.md5")
    }

    fun isNodeSite(site: VodSite): Boolean = isNodeApi(site.api)

    fun isNodeApi(api: String): Boolean {
        val clean = api.trim().lowercase()
        return clean.startsWith("/spider/") || clean.startsWith("node:")
    }

    @Synchronized
    fun loadConfigJson(context: Context, sourceUrl: String): String {
        val bundle = if (LocalCatBundleStore.isUrl(sourceUrl)) {
            prepareLocalBundle(context, sourceUrl)
        } else {
            prepareBundle(context, sourceUrl)
        }
        val loaded = ensureSession(context, bundle)
        val text = httpGet("http://127.0.0.1:${loaded.port}/config", local = true)
        val root = JSONObject(text)
        val video = root.optJSONObject("video") ?: root
        if (video.optJSONArray("sites") == null) throw IOException("猫源 /config 未返回 sites 列表")
        Log.i(TAG, "猫源配置就绪：${video.optJSONArray("sites")?.length() ?: 0} 个站点，bundle=${bundle.md5}")
        return video.toString()
    }

    @Synchronized
    fun invoke(route: String, endpoint: String, body: JSONObject): String {
        val current = session ?: throw IOException("猫源运行时尚未启动")
        val path = route.trimEnd('/') + "/" + endpoint.trimStart('/')
        // Node 跑在进程内（libnode via JNI），V8 一旦 abort 整个 App 一起没；
        // 把每个 RPC 的端点/耗时/结果写进 boot.log，崩溃后就能看出死在哪个调用上。
        val startedAt = System.currentTimeMillis()
        return try {
            val text = httpPost("http://127.0.0.1:${current.port}$path", body.toString())
            BootTrace.mark(
                "cat.invoke.ok",
                "$endpoint ${System.currentTimeMillis() - startedAt}ms ${text.length}B",
            )
            Log.d(TAG, "猫源 $path → ${text.length}B")
            text
        } catch (t: Throwable) {
            BootTrace.mark(
                "cat.invoke.fail",
                "$endpoint ${System.currentTimeMillis() - startedAt}ms ${t.javaClass.simpleName}: ${t.message}",
            )
            // 只有连接层失败（拒绝连接/超时等）才代表 :node 进程可能已经没了。
            // HTTP 404/500 是站点接口业务错误，Node 进程仍活着，清 session 会让
            // 后续所有猫源调用都误报「猫源运行时尚未启动」。
            if (t is IOException && t !is NodeHttpException) {
                runtime = null
                session = null
                launchAttempted = false
            }
            throw t
        }
    }

    private fun root(context: Context): File = File(context.filesDir, "node-runtime").apply { mkdirs() }

    private fun prepareBundle(context: Context, sourceUrl: String): Active {
        val root = root(context)
        val cache = File(root, "bundles")
        val md5Text = httpGet(sourceUrl.trim(), "okhttp/4.x").trim().lowercase()
        if (!MD5_RE.matches(md5Text)) {
            throw IOException("猫源入口不是合法 MD5 清单：${md5Text.take(80)}")
        }
        val suffixAt = sourceUrl.trim().lastIndexOf(".md5")
        val indexUrl = if (suffixAt >= 0) sourceUrl.trim().removeRange(suffixAt, suffixAt + 4) else sourceUrl.trim()
        val dir = File(cache, md5Text).apply { mkdirs() }
        val index = File(dir, "index.js")
        if (!index.isFile || md5Hex(index.readBytes()) != md5Text) {
            val bytes = httpGetBytes(indexUrl, "okhttp/4.9")
            if (bytes.size < 32) throw IOException("猫源 index.js 内容为空")
            val actual = md5Hex(bytes)
            if (actual != md5Text) throw IOException("猫源 index.js 校验失败：期望 $md5Text，实际 $actual")
            index.writeBytes(bytes)
        }
        // 部分 bundle（迷你引擎 / 快映 / 马猴）带独立 index.config.js；没有也能跑，原入口 start({})
        // 会自行建站点表。配置下载失败或拿到 HTML 兜底页时直接忽略，不能把垃圾内容写成 .js。
        val config = File(dir, "index.config.js")
        val configUrl = siblingConfigUrl(indexUrl)
        if (!config.isFile && configUrl.isNotEmpty()) {
            runCatching {
                val bytes = httpGetBytes(configUrl, "okhttp/4.9")
                if (looksLikeJavaScript(bytes)) config.writeBytes(bytes)
            }
        }
        return Active(md5Text, index, config.takeIf { it.isFile }, sourceUrl.trim())
    }

    /** 本地猫源 zip 已在 [LocalCatBundleStore] 里解压到私有目录，直接复用，不再走网络。 */
    private fun prepareLocalBundle(context: Context, sourceUrl: String): Active {
        val loaded = LocalCatBundleStore.load(root(context), sourceUrl)
            ?: throw IOException("本地猫源包不存在或已损坏，请重新选择 zip 导入")
        return Active(loaded.md5, loaded.index, loaded.config, sourceUrl.trim())
    }

    private fun siblingConfigUrl(indexUrl: String): String {
        val cut = listOf(indexUrl.indexOf('?'), indexUrl.indexOf('#'))
            .filter { it >= 0 }
            .minOrNull() ?: indexUrl.length
        val clean = indexUrl.substring(0, cut)
        val suffix = indexUrl.substring(cut)
        if (!clean.endsWith("/index.js")) return ""
        return clean.removeSuffix("index.js") + "index.config.js" + suffix
    }

    private fun looksLikeJavaScript(bytes: ByteArray): Boolean {
        if (bytes.isEmpty()) return false
        val head = String(bytes, 0, minOf(bytes.size, 512), Charsets.UTF_8)
            .trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        return head.isNotEmpty() && !head.startsWith("<")
    }

    private fun snapshot(context: Context) {
        val root = root(context)
        val bootstrap = File(root, "bootstrap.js")
        val asset = context.assets.open("nodejs/catclaw-bootstrap.js").readBytes()
        if (!bootstrap.isFile || !bootstrap.readBytes().contentEquals(asset)) bootstrap.writeBytes(asset)
    }

    /**
     * 保证 Node 监督进程已经起来：只启动一次 [NodeBridge.start]；之后切换 bundle 都通过
     * 控制端口的 /reload 完成，不再受「重启应用」限制。
     */
    @Synchronized
    private fun ensureRuntime(context: Context): Runtime {
        // 用进程真实位宽，而不是设备能力：32 位包装在 64 位电视上跑的仍是 32 位进程，
        // 加载的是 32 位 libnode，内存上限必须按 32 位那套收紧。
        val is32Bit = runCatching { !android.os.Process.is64Bit() }.getOrDefault(true)
        val mem = memorySnapshot(context)
        BootTrace.mark(
            "node.ensure.begin",
            "abi=${Build.SUPPORTED_ABIS.joinToString(",")} avail=${mem.first}MB " +
                "total=${mem.second}MB vm=${mem.third}MB",
        )
        val existing = runtime
        if (existing != null) {
            if (isControlAlive(existing)) return existing
            // 控制端口不通 = :node 进程已经没了（native 崩溃或被系统杀掉）。
            // 清干净后**继续往下走**：直接重开一个 :node 进程，用户不需要手点第二次。
            BootTrace.mark("node.runtime.dead", "controlPort=${existing.controlPort}")
            runtime = null
            session = null
            launchAttempted = false
        }
        // 两个 flavor 各带同 ABI 的 libnode / libc++_shared / libcatclawnode（arm64-v8a + armeabi-v7a）。
        if (Build.SUPPORTED_ABIS.none { it == "arm64-v8a" || it == "armeabi-v7a" }) {
            throw IOException("当前设备 ABI 不受支持，猫源内置 Node.js 运行时仅支持 arm64-v8a / armeabi-v7a")
        }
        // 32 位电视（1.5GB RAM 级别）启动 libnode 失败会直接把整个进程带走，
        // 且 Java 侧抓不到任何栈。先在 Java 侧做内存闸门：不够就不启动，给出可读提示。
        val needMb = if (is32Bit) MIN_AVAIL_MB_32 else MIN_AVAIL_MB_64
        if (mem.first < needMb) {
            BootTrace.mark("node.memory.gate", "avail=${mem.first}MB need=${needMb}MB")
            throw IOException(
                "可用内存不足（${mem.first} MB），猫源运行时需要至少 $needMb MB 空闲内存。" +
                    "请清理后台应用后重试，或改用普通 TVBox / MacCMS 订阅。",
            )
        }
        val root = root(context)
        snapshot(context)
        val data = File(root, "work").apply { mkdirs() }
        val status = File(root, "runtime-status.json")
        val errorFile = File(root, "runtime-status.json.err")
        if (!launchAttempted) {
            status.delete()
            errorFile.delete()
            runCatching {
                // supervisor.log 由 bootstrap 写在 dataRoot（即 work/）下，不是 node-runtime/ 根
                val log = File(data, "supervisor.log")
                if (log.isFile && log.length() > 256 * 1024) log.writeText("")
            }
            val bootstrap = File(root, "bootstrap.js")
            val capMb = heapCapMb(mem, is32Bit)
            val flags = nodeFlags(is32Bit, capMb)
            BootTrace.mark("node.heap.cap", "oldSpace=${capMb}MB flags=$flags")
            BootTrace.mark(
                "node.native.start.begin",
                "bootstrap=${bootstrap.length()}B process=:node",
            )
            // 不再在 UI 进程里直接 node::Start：交给 :node 独立进程，native 崩溃不再带走 App
            runCatching { NodeHostService.start(context, bootstrap, data, status, flags) }
                .onFailure { t ->
                    BootTrace.mark("node.native.error", "${t.javaClass.simpleName}: ${t.message}")
                    runCatching { errorFile.writeText(t.toString()) }
                    throw IOException("无法启动猫源宿主进程：${t.message}")
                }
            launchAttempted = true
        }
        val deadline = System.currentTimeMillis() + RUNTIME_TIMEOUT_MS
        while (System.currentTimeMillis() < deadline) {
            if (errorFile.isFile) {
                throw IOException("猫源启动失败：${errorFile.readText().take(600)}")
            }
            if (status.isFile) {
                val parsed = runCatching { JSONObject(status.readText()) }.getOrNull()
                val controlPort = parsed?.optInt("controlPort", 0) ?: 0
                if (controlPort > 0) {
                    val created = Runtime(controlPort)
                    runtime = created
                    BootTrace.mark(
                        "node.ready",
                        "controlPort=$controlPort node=${parsed?.optString("node")} pid=${parsed?.optInt("pid", 0)}",
                    )
                    Log.i(
                        TAG,
                        "Node 监督进程就绪(:node) controlPort=$controlPort node=${parsed?.optString("node")}",
                    )
                    return created
                }
            }
            try { Thread.sleep(100) } catch (_: InterruptedException) { break }
        }
        if (errorFile.isFile) {
            BootTrace.mark("node.start.failed", errorFile.takeIf { it.isFile }?.readText()?.take(300).orEmpty())
            throw IOException("猫源 Node 启动失败：" + errorFile.takeIf { it.isFile }?.readText()?.take(600).orEmpty())
        }
        BootTrace.mark("node.start.timeout")
        throw IOException("猫源 Node 启动超时，请稍后重试")
    }

    /** (可用物理内存 MB, 总物理内存 MB, 已用 Java 堆 MB)——只用于埋点与内存闸门。 */
    private fun memorySnapshot(context: Context): Triple<Long, Long, Long> {
        var avail = 0L
        var total = 0L
        runCatching {
            val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
            val info = ActivityManager.MemoryInfo()
            am?.getMemoryInfo(info)
            avail = info.availMem / (1024 * 1024)
            total = info.totalMem / (1024 * 1024)
        }
        // 注意：本类里有个同名 data class Runtime（控制端口），这里必须写全限定名
        val rt = java.lang.Runtime.getRuntime()
        val heapMb = (rt.totalMemory() - rt.freeMemory()) / (1024 * 1024)
        return Triple(avail, total, heapMb)
    }

    /**
     * V8 老生代上限：按**当次可用内存**给，而不是写死。
     *
     * <p>写死 192MB 时实测在 TCL 32 位电视上表现为「bundle 能加载、之后进程被杀」——
     * 堆一旦顶到上限，V8 直接 abort，进程内嵌的 libnode 会把整个 App 带走（Java 侧无栈）。
     * 反过来给太大又会把系统拖进 LMK。折中：可用内存减掉系统/Java 余量后取整，
     * 32 位封顶 448MB，地板 192MB。</p>
     */
    private fun heapCapMb(mem: Triple<Long, Long, Long>, is32Bit: Boolean): Long {
        if (!is32Bit) return CAP_MAX_MB_64
        val room = mem.first - mem.third - HEADROOM_MB
        return room.coerceIn(CAP_MIN_MB, CAP_MAX_MB_32)
    }

    /**
     * Node 的 V8 flags（`:node` 进程会在前面补 `node`、后面补脚本与位置参数）。
     *
     * <p>为什么必须显式限制堆：32 位 ARM 上 V8 的默认老生代上限远高于 1.5 GB 电视的
     * 实际余量。半空间压小 + `--optimize-for-size` 进一步降低峰值。</p>
     */
    private fun nodeFlags(is32Bit: Boolean, capMb: Long): List<String> {
        val args = ArrayList<String>(4)
        args += "--max-old-space-size=$capMb"
        if (is32Bit) {
            args += "--max-semi-space-size=4"
            args += "--optimize-for-size"
        } else {
            args += "--max-semi-space-size=8"
        }
        return args
    }

    /**
     * `:node` 进程是否还活着 —— 直接打控制端口的 /state。
     *
     * <p>不能靠线程/进程对象判断：Node 在别的进程里，只能靠它自己的 HTTP 服务探活。
     * 1.2 秒连不上就当死了（本机回环不该慢），避免在电视上卡住 UI。</p>
     */
    private fun isControlAlive(rt: Runtime): Boolean = runCatching {
        val request = Request.Builder()
            .url("http://127.0.0.1:${rt.controlPort}/state")
            .header("Connection", "close")
            .build()
        pingHttp.newCall(request).execute().use { it.isSuccessful }
    }.getOrDefault(false)

    @Synchronized
    private fun ensureSession(context: Context, bundle: Active): Session {
        val rt = ensureRuntime(context)
        val existing = session
        if (existing != null && existing.md5 == bundle.md5) return existing
        val previous = active?.takeIf { it.md5 != bundle.md5 }
        return try {
            val port = requestReload(rt, context, bundle)
            val created = Session(bundle.md5, port)
            session = created
            active = bundle
            saveActive(root(context), bundle)
            created
        } catch (t: Throwable) {
            session = null
            // 换源失败时把之前能用的 bundle 装回去：当前订阅的站点不能跟着新源一起挂掉。
            if (previous != null) {
                try {
                    val port = requestReload(rt, context, previous)
                    session = Session(previous.md5, port)
                    active = previous
                    Log.w(TAG, "新猫源启动失败，已回滚到 ${previous.md5.take(8)}：${t.message}")
                } catch (rollback: Throwable) {
                    Log.w(TAG, "猫源回滚失败：${rollback.message}")
                }
            }
            throw if (t is IOException) t else IOException(t.message ?: "猫源启动失败", t)
        }
    }

    private fun requestReload(rt: Runtime, context: Context, bundle: Active): Int {
        val payload = JSONObject()
            .put("index", bundle.index.absolutePath)
            .put("config", bundle.config?.absolutePath ?: "")
            .put("md5", bundle.md5)
            .put("roots", JSONArray().put(root(context).absolutePath))
        val text = httpPost(
            "http://127.0.0.1:${rt.controlPort}/reload",
            payload.toString(),
            controlHttp,
            local = true,
            timeoutMessage = "切换猫源超时",
        )
        val obj = JSONObject(text)
        if (!obj.optBoolean("ok", false)) {
            val error = obj.optString("error").take(600)
            throw IOException(error.ifBlank { "猫源启动失败" })
        }
        val port = obj.optInt("port", 0)
        if (port <= 0) throw IOException("猫源运行时没有返回有效端口")
        return port
    }

    private fun saveActive(root: File, bundle: Active) {
        val obj = JSONObject()
            .put("md5", bundle.md5)
            .put("index", bundle.index.relativeTo(root).path)
            .put("config", bundle.config?.relativeTo(root)?.path ?: "")
            .put("url", bundle.sourceUrl)
        val tmp = File(root, "active.json.tmp")
        tmp.writeText(obj.toString())
        tmp.renameTo(File(root, "active.json"))
    }

    private fun requestBuilder(url: String, ua: String? = null, local: Boolean = false): Request.Builder {
        val builder = Request.Builder().url(url)
        // OkHttp 不会自动把 URL 里的 user:pass 转成 Basic 认证头（如猫源
        // https://user:pass@catpaw.douer.me/index.js.md5），需要手工补。
        val parsed = url.toHttpUrlOrNull()
        if (parsed != null && (parsed.username.isNotEmpty() || parsed.password.isNotEmpty())) {
            builder.header("Authorization", Credentials.basic(parsed.username, parsed.password))
        }
        if (!ua.isNullOrEmpty()) builder.header("User-Agent", ua)
        // 本地回环请求（控制端口 / 当前 bundle 服务）每次换源后端口会变，不复用连接。
        if (local) builder.header("Connection", "close")
        return builder
    }

    private fun httpGet(url: String, ua: String = "okhttp/4.x", local: Boolean = false): String {
        val req = requestBuilder(url, ua, local).build()
        http.newCall(req).execute().use { resp ->
            val body = resp.body?.string().orEmpty()
            if (!resp.isSuccessful) throw IOException("HTTP ${resp.code} $url ${body.take(120)}")
            return body
        }
    }

    private fun httpGetBytes(url: String, ua: String): ByteArray {
        val req = requestBuilder(url, ua).build()
        http.newCall(req).execute().use { resp ->
            val bytes = resp.body?.bytes() ?: ByteArray(0)
            if (!resp.isSuccessful) throw IOException("HTTP ${resp.code} $url")
            return bytes
        }
    }

    private fun httpPost(
        url: String,
        json: String,
        client: OkHttpClient = http,
        local: Boolean = true,
        timeoutMessage: String = "猫源请求超时",
    ): String {
        val req = requestBuilder(url, local = local)
            .post(json.toRequestBody(JSON_TYPE))
            .build()
        try {
            client.newCall(req).execute().use { resp ->
                val body = resp.body?.string().orEmpty()
                if (!resp.isSuccessful) {
                    throw NodeHttpException("HTTP ${resp.code} $body".take(500))
                }
                return body
            }
        } catch (e: java.net.SocketTimeoutException) {
            throw IOException(timeoutMessage)
        }
    }

    private fun md5Hex(bytes: ByteArray): String =
        MessageDigest.getInstance("MD5").digest(bytes).joinToString("") { "%02x".format(it) }
}
