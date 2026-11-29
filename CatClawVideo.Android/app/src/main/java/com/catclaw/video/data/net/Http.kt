package com.catclaw.video.data.net

import okhttp3.Dns
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.net.InetAddress
import java.util.concurrent.TimeUnit

/**
 * 全局 HTTP 客户端。
 *
 * <p>与 MAUI 版对齐的两个要点：</p>
 * 1. **UA 必须是 `okhttp/4.x`**：饭太硬等防直连源按 UA 区分响应——无 UA 会被 302 到
 *    HTML 导航页，只有 TVBox/影视仓标准 UA 才返回带隐写配置的图片。
 * 2. **DoH 只用于取配置**：订阅/站点/EPG 这类请求容易被 DNS 污染，播放流不走。
 */
object Http {

    /** TVBox / 影视仓的标准 UA，防直连源靠它识别客户端。 */
    const val TVBOX_UA = "okhttp/4.x"

    /** 内置三家 DoH（订阅没带 doh 时的默认列表，值照抄 TVBox）。 */
    val DefaultDoh = listOf(
        DohEndpoint("腾讯", "https://doh.pub/dns-query"),
        DohEndpoint("阿里", "https://dns.alidns.com/dns-query"),
        DohEndpoint("360", "https://doh.360.cn/dns-query"),
    )

    /** 当前 DoH 选择：0 = 关闭；n>0 = 用列表第 n-1 项。 */
    @Volatile
    var dohSelector: Int = 0

    /** 订阅下发的 DoH 配置（空 = 用 [DefaultDoh]）。 */
    @Volatile
    var dohEndpoints: List<DohEndpoint> = DefaultDoh

    private val systemDns = Dns.SYSTEM

    private fun currentDns(): Dns {
        val idx = dohSelector
        if (idx <= 0) return systemDns
        val ep = dohEndpoints.getOrNull(idx - 1) ?: return systemDns
        return DohDns(ep, systemDns)
    }

    private fun baseBuilder(): OkHttpClient.Builder = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(20, TimeUnit.SECONDS)
        .writeTimeout(20, TimeUnit.SECONDS)
        .followRedirects(true)
        .followSslRedirects(true)
        .retryOnConnectionFailure(true)

    @Volatile
    private var configClient: OkHttpClient? = null

    @Volatile
    private var configClientKey: String = ""

    /** 取配置类请求用的客户端（带 DoH）。DoH 配置变化时重建。 */
    fun configClient(): OkHttpClient {
        val key = "$dohSelector|${dohEndpoints.size}"
        configClient?.let { if (configClientKey == key) return it }
        return synchronized(this) {
            configClient?.let { if (configClientKey == key) return it }
            val built = baseBuilder().dns(currentDns()).build()
            configClient = built
            configClientKey = key
            built
        }
    }

    /** 播放流用的客户端（系统 DNS，不挂 DoH——分片解析不能被外置 DNS 拖慢）。 */
    val streamClient: OkHttpClient by lazy {
        baseBuilder().dns(systemDns).build()
    }

    /** GET 一段文本（配置类请求）。 */
    fun getText(
        url: String,
        ua: String? = TVBOX_UA,
        headers: Map<String, String> = emptyMap(),
        referer: String? = null,
    ): HttpResult {
        val req = Request.Builder()
            .url(url)
            .apply {
                if (!ua.isNullOrEmpty()) header("User-Agent", ua)
                referer?.let { header("Referer", it) }
                headers.forEach { (k, v) -> header(k, v) }
            }
            .build()
        return execute(configClient(), req)
    }

    /** GET 原始字节（订阅拉取需要看响应字节，判断是否图片隐写）。 */
    fun getBytes(
        url: String,
        ua: String? = TVBOX_UA,
        headers: Map<String, String> = emptyMap(),
    ): ByteResult {
        val req = Request.Builder()
            .url(url)
            .apply {
                if (!ua.isNullOrEmpty()) header("User-Agent", ua)
                headers.forEach { (k, v) -> header(k, v) }
            }
            .build()
        return executeBytes(configClient(), req)
    }

    /** POST 表单（弹幕搜索等接口按 TVBox 约定用 form 提交）。 */
    fun postForm(
        url: String,
        params: Map<String, String>,
        ua: String? = TVBOX_UA,
    ): HttpResult {
        val body = params.entries.joinToString("&") { (k, v) ->
            "${enc(k)}=${enc(v)}"
        }
        val req = Request.Builder()
            .url(url)
            .apply {
                if (!ua.isNullOrEmpty()) header("User-Agent", ua)
            }
            .post(body.toRequestBody("application/x-www-form-urlencoded; charset=UTF-8".toMediaType()))
            .build()
        return execute(configClient(), req)
    }

    private fun enc(s: String): String = try {
        java.net.URLEncoder.encode(s, "UTF-8")
    } catch (_: Throwable) {
        s
    }

    private fun execute(client: OkHttpClient, req: Request): HttpResult = try {
        client.newCall(req).execute().use { resp ->
            HttpResult(
                ok = resp.isSuccessful,
                code = resp.code,
                body = resp.body?.string() ?: "",
                contentType = resp.header("Content-Type") ?: "",
                finalUrl = resp.request.url.toString(),
            )
        }
    } catch (t: Throwable) {
        HttpResult(
            ok = false, code = -1, body = "", contentType = "",
            finalUrl = req.url.toString(),
            error = t.message ?: t.javaClass.simpleName,
        )
    }

    private fun executeBytes(client: OkHttpClient, req: Request): ByteResult = try {
        client.newCall(req).execute().use { resp ->
            ByteResult(
                ok = resp.isSuccessful,
                code = resp.code,
                bytes = resp.body?.bytes() ?: ByteArray(0),
                contentType = resp.header("Content-Type") ?: "",
                finalUrl = resp.request.url.toString(),
            )
        }
    } catch (t: Throwable) {
        ByteResult(
            ok = false, code = -1, bytes = ByteArray(0), contentType = "",
            finalUrl = req.url.toString(),
            error = t.message ?: t.javaClass.simpleName,
        )
    }
}

data class HttpResult(
    val ok: Boolean,
    val code: Int,
    val body: String,
    val contentType: String,
    val finalUrl: String,
    val error: String? = null,
)

class ByteResult(
    val ok: Boolean,
    val code: Int,
    val bytes: ByteArray,
    val contentType: String,
    val finalUrl: String,
    val error: String? = null,
)
