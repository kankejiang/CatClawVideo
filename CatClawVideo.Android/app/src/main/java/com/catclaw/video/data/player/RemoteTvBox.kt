package com.catclaw.video.data.player

import com.catclaw.video.data.prefs.Prefs
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import okhttp3.FormBody
import okhttp3.OkHttpClient
import okhttp3.Request
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.URLEncoder
import java.util.Collections
import java.util.concurrent.TimeUnit

/**
 * 「附近TVBox」局域网推送（移植 TVBox `player/thirdparty/RemoteTVBox`）。
 *
 * <p>TVBox 的契约：向 `http://ip:9978/action` 表单 POST `do=push&url=<地址|请求头>`，
 * 返回 `ok` 即成功。猫爪自己的推送服务从 19978 起，所以扫描同时覆盖两种端口。</p>
 */
object RemoteTvBox {

    /** TVBox / 影视仓默认的远程控制端口。 */
    private const val TVBOX_PORT = 9978

    /** 猫爪影视推送服务的起始端口（避开本地代理占用的 9978..9999）。 */
    private const val CATCLAW_PORT = 19978

    private val SCAN_PORTS = listOf(TVBOX_PORT, CATCLAW_PORT)

    /** 推送与扫描都用短超时，避免扫描 254 个地址时卡十几秒。 */
    private val client: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(800, TimeUnit.MILLISECONDS)
            .readTimeout(800, TimeUnit.MILLISECONDS)
            .writeTimeout(800, TimeUnit.MILLISECONDS)
            .retryOnConnectionFailure(false)
            .build()
    }

    /** 已保存的设备地址，形如 `192.168.1.10:9978`。 */
    fun host(context: android.content.Context): String = Prefs.remoteTvBox(context)

    /**
     * 推送播放地址到远程设备；请求在后台线程发出（对齐 TVBox，不阻塞起播）。
     *
     * @return false = 未配置设备
     */
    fun push(
        host: String,
        url: String,
        title: String,
        headers: Map<String, String>,
    ): Boolean {
        val target = host.trim().trimEnd('/')
        if (target.isEmpty()) return false
        val payload = buildString {
            append(url)
            if (headers.isNotEmpty()) {
                append('|')
                headers.entries.forEachIndexed { i, (k, v) ->
                    if (i > 0) append('&')
                    // TVBox RemoteTVBox 对 key 和 value 都做 URL 编码
                    append(URLEncoder.encode(k, "UTF-8"))
                    append('=')
                    append(URLEncoder.encode(v, "UTF-8"))
                }
            }
        }
        val actionUrl = "http://$target/action"
        Thread {
            runCatching {
                val body = FormBody.Builder()
                    .add("do", "push")
                    .add("url", payload)
                    .add("title", title)
                    .build()
                client.newCall(Request.Builder().url(actionUrl).post(body).build()).execute()
                    .close()
            }
        }.apply { isDaemon = true }.start()
        return true
    }

    /**
     * 扫描同一网段内的 TVBox / 猫爪设备。
     *
     * @return 发现的设备列表（`ip:port`，已排序）
     */
    suspend fun scan(): List<String> = withContext(Dispatchers.IO) {
        val localIp = localIpv4() ?: return@withContext emptyList()
        val prefix = localIp.substringBeforeLast('.') + "."
        val found = Collections.synchronizedList(mutableListOf<String>())
        val permits = Semaphore(48)
        coroutineScope {
            SCAN_PORTS.flatMap { port ->
                (1..254).mapNotNull { i ->
                    val ip = prefix + i
                    if (ip == localIp) return@mapNotNull null
                    async {
                        permits.withPermit {
                            if (probe("http://$ip:$port/action")) found.add("$ip:$port")
                        }
                    }
                }
            }.awaitAll()
        }
        found.toList().sorted()
    }

    /** POST 空表单，TVBox 的 /action 会直接回 `ok`（我们的服务端也兼容）。 */
    private fun probe(actionUrl: String): Boolean = runCatching {
        val body = FormBody.Builder().build()
        client.newCall(Request.Builder().url(actionUrl).post(body).build()).execute().use { resp ->
            resp.isSuccessful && resp.body?.string()?.trim().equals("ok", ignoreCase = true)
        }
    }.getOrDefault(false)

    private fun localIpv4(): String? = runCatching {
        NetworkInterface.getNetworkInterfaces().toList()
            .flatMap { it.inetAddresses.toList() }
            .filterIsInstance<Inet4Address>()
            .firstOrNull { !it.isLoopbackAddress && it.isSiteLocalAddress }
            ?.hostAddress
    }.getOrNull()
}
