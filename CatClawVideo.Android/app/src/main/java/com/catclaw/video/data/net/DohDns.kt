package com.catclaw.video.data.net

import okhttp3.Dns
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.net.InetAddress
import java.net.URI

/** 一条 DoH 配置（对位 TVBox `OkGoHelper.dnsConfigJson` 与订阅下发的 `doh` 数组项）。 */
data class DohEndpoint(
    val name: String,
    val url: String,
    val bootstrapIps: List<String> = emptyList(),
)

/**
 * 用 DoH 解析域名的 [Dns] 实现。
 *
 * <p>作用域与 TVBox 一致：**只给取配置的请求用，播放流用系统 DNS**。</p>
 *
 * <p>Bootstrap 问题：访问 `https://doh.pub/dns-query` 本身也得先解析 `doh.pub`。
 * 这里优先用订阅下发的 [DohEndpoint.bootstrapIps]；没有则接受用系统 DNS 解析
 * DoH 主机这一次（不递归）。</p>
 */
class DohDns(
    private val endpoint: DohEndpoint,
    private val fallback: Dns,
) : Dns {

    private val dohHost: String = runCatching { URI(endpoint.url).host ?: "" }.getOrDefault("")

    override fun lookup(hostname: String): List<InetAddress> {
        // DoH 主机自身：用 bootstrap IP 或系统 DNS，避免递归
        if (hostname == dohHost) {
            if (endpoint.bootstrapIps.isNotEmpty()) {
                val viaBootstrap = endpoint.bootstrapIps.mapNotNull { ip ->
                    runCatching { InetAddress.getByName(ip) }.getOrNull()
                }
                if (viaBootstrap.isNotEmpty()) return viaBootstrap
            }
            return fallback.lookup(hostname)
        }
        return try {
            queryDoh(hostname).ifEmpty { fallback.lookup(hostname) }
        } catch (_: Throwable) {
            fallback.lookup(hostname)
        }
    }

    /** 发一条 DNS-over-HTTPS JSON 查询（RFC 8484 的 JSON 变体，主流 DoH 服务商都支持）。 */
    private fun queryDoh(hostname: String): List<InetAddress> {
        val payload = """{"name":"$hostname","type":"A"}"""
        val req = Request.Builder()
            .url(endpoint.url)
            .post(payload.toRequestBody("application/json; charset=utf-8".toMediaType()))
            .header("Accept", "application/dns-json")
            .build()

        // 用不带本 Dns 的客户端，避免递归
        Http.streamClient.newCall(req).execute().use { resp ->
            if (!resp.isSuccessful) return emptyList()
            val text = resp.body?.string() ?: return emptyList()
            return parseAnswers(text)
        }
    }

    private fun parseAnswers(json: String): List<InetAddress> {
        val out = mutableListOf<InetAddress>()
        runCatching {
            val root = com.google.gson.JsonParser.parseString(json).asJsonObject
            val answers = root.getAsJsonArray("Answer") ?: return emptyList()
            for (el in answers) {
                val obj = el.asJsonObject
                if (obj.get("type")?.asInt != 1) continue  // 1 = A 记录
                val data = obj.get("data")?.asString ?: continue
                runCatching { InetAddress.getByName(data) }.getOrNull()?.let { out.add(it) }
            }
        }
        return out
    }
}
