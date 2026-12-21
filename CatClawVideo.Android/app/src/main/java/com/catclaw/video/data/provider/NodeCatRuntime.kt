package com.catclaw.video.data.provider

import android.content.Context
import android.os.Build
import android.util.Log
import com.catclaw.video.data.model.VodSite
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
 */
object NodeCatRuntime {
    private const val TAG = "CatClawNode"
    private val MD5_RE = "^[a-fA-F0-9]{32}$".toRegex()
    private const val STATUS_TIMEOUT_MS = 45_000L
    private val JSON_TYPE = "application/json; charset=utf-8".toMediaType()
    private val http = OkHttpClient.Builder()
        .connectTimeout(20, TimeUnit.SECONDS)
        .readTimeout(35, TimeUnit.SECONDS)
        .writeTimeout(20, TimeUnit.SECONDS)
        .build()

    private data class Active(val md5: String, val index: File, val config: File?, val sourceUrl: String)
    private data class Session(val md5: String, val port: Int)

    @Volatile private var session: Session? = null
    @Volatile private var sessionThread: Thread? = null
    @Volatile private var active: Active? = null
    @Volatile private var initialized = false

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
        val bundle = prepareBundle(context, sourceUrl)
        val activeSession = ensureSession(context, bundle)
        val text = httpGet("http://127.0.0.1:${activeSession.port}/config")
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
        val text = httpPost("http://127.0.0.1:${current.port}$path", body.toString())
        Log.d(TAG, "猫源 $path → ${text.length}B")
        return text
    }

    private fun root(context: Context): File = File(context.filesDir, "node-runtime").apply { mkdirs() }

    private fun prepareBundle(context: Context, sourceUrl: String): Active {
        val root = root(context)
        val cache = File(root, "bundles")
        val md5Text = httpGet(sourceUrl, "okhttp/4.x").trim().lowercase()
        if (!MD5_RE.matches(md5Text)) {
            throw IOException("猫源入口不是合法 MD5 清单：${md5Text.take(80)}")
        }
        val indexUrl = sourceUrl.removeRange(
            sourceUrl.lastIndexOf(".md5"),
            sourceUrl.lastIndexOf(".md5") + 4,
        )
        val dir = File(cache, md5Text).apply { mkdirs() }
        val index = File(dir, "index.js")
        if (!index.isFile || md5Hex(index.readBytes()) != md5Text) {
            val bytes = httpGetBytes(indexUrl, "okhttp/4.9")
            if (bytes.size < 32) throw IOException("猫源 index.js 内容为空")
            val actual = md5Hex(bytes)
            if (actual != md5Text) throw IOException("猫源 index.js 校验失败：期望 $md5Text，实际 $actual")
            index.writeBytes(bytes)
        }
        // 部分 bundle（当前 CineYore gist）没有独立配置；有则附带，原入口 start({}) 可自行建站点表。
        val configUrl = sourceUrl.removeRange(
            sourceUrl.lastIndexOf(".md5"),
            sourceUrl.lastIndexOf(".md5") + 4,
        ).replace("/index.js", "/index.config.js")
        val config = File(dir, "index.config.js")
        if (!config.isFile && configUrl != indexUrl) {
            runCatching {
                val bytes = httpGetBytes(configUrl, "okhttp/4.9")
                if (bytes.isNotEmpty()) config.writeBytes(bytes)
            }
        }
        val bundle = Active(md5Text, index, config.takeIf { it.isFile }, sourceUrl)
        active = bundle
        saveActive(root, bundle)
        return bundle
    }

    private fun snapshot(context: Context, bundle: Active) {
        val root = root(context)
        val bootstrap = File(root, "bootstrap.js")
        val asset = context.assets.open("nodejs/catclaw-bootstrap.js").readBytes()
        if (!bootstrap.isFile || !bootstrap.readBytes().contentEquals(asset)) bootstrap.writeBytes(asset)
    }

    @Synchronized
    private fun ensureSession(context: Context, bundle: Active): Session {
        val existing = session
        if (existing != null && existing.md5 == bundle.md5 && sessionThread?.isAlive == true) return existing
        if (existing != null && existing.md5 != bundle.md5) {
            throw IOException("猫源运行时已加载 ${existing.md5.take(8)}，请重启应用后再切换 bundle")
        }
        if (existing != null && sessionThread?.isAlive != true) {
            session = null
            sessionThread = null
        }
        if (Build.SUPPORTED_ABIS.none { it == "arm64-v8a" }) {
            throw IOException("当前设备不是 arm64，猫源内置 Node.js 运行时仅支持 arm64-v8a")
        }
        snapshot(context, bundle)
        val root = root(context)
        val bootstrap = File(root, "bootstrap.js")
        val data = File(root, "work").apply { mkdirs() }
        val status = File(root, "runtime-status.json")
        val errorFile = File(root, "runtime-status.json.err")
        status.delete(); errorFile.delete()
        val argv = arrayOf(
            "node", bootstrap.absolutePath, bundle.index.absolutePath,
            bundle.config?.absolutePath ?: "-", data.absolutePath, status.absolutePath,
        )
        val thread = Thread({
            try {
                val code = NodeBridge.start(argv)
                Log.i(TAG, "Node 运行时退出 code=$code")
            } catch (t: Throwable) {
                Log.e(TAG, "Node 运行时启动异常", t)
                runCatching { errorFile.writeText(t.toString()) }
            }
        }, "catclaw-nodejs").apply { isDaemon = true; start() }
        sessionThread = thread
        val deadline = System.currentTimeMillis() + STATUS_TIMEOUT_MS
        while (System.currentTimeMillis() < deadline) {
            if (errorFile.isFile) throw IOException("猫源启动失败：${errorFile.readText().take(600)}")
            if (status.isFile) {
                runCatching {
                    val obj = JSONObject(status.readText())
                    val port = obj.optInt("port", 0)
                    if (port > 0) {
                        val created = Session(bundle.md5, port)
                        session = created
                        Log.i(TAG, "Node 猫源运行中 port=$port node=${obj.optString("node")}")
                        return created
                    }
                }
            }
            if (!thread.isAlive) break
            try { Thread.sleep(100) } catch (_: InterruptedException) { break }
        }
        val detail = if (errorFile.isFile) errorFile.readText().take(600) else "等待端口超时"
        throw IOException("猫源 Node 启动失败：$detail")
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

    private fun httpGet(url: String, ua: String = "okhttp/4.x"): String {
        val req = Request.Builder().url(url).header("User-Agent", ua).build()
        http.newCall(req).execute().use { resp ->
            val body = resp.body?.string().orEmpty()
            if (!resp.isSuccessful) throw IOException("HTTP ${resp.code} $url ${body.take(120)}")
            return body
        }
    }

    private fun httpGetBytes(url: String, ua: String): ByteArray {
        val req = Request.Builder().url(url).header("User-Agent", ua).build()
        http.newCall(req).execute().use { resp ->
            val bytes = resp.body?.bytes() ?: ByteArray(0)
            if (!resp.isSuccessful) throw IOException("HTTP ${resp.code} $url")
            return bytes
        }
    }

    private fun httpPost(url: String, json: String): String {
        val req = Request.Builder().url(url)
            .post(json.toRequestBody(JSON_TYPE))
            .build()
        http.newCall(req).execute().use { resp ->
            val body = resp.body?.string().orEmpty()
            if (!resp.isSuccessful) throw IOException("HTTP ${resp.code} $body".take(500))
            return body
        }
    }

    private fun md5Hex(bytes: ByteArray): String =
        MessageDigest.getInstance("MD5").digest(bytes).joinToString("") { "%02x".format(it) }
}
