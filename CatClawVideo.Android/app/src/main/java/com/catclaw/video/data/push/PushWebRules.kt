package com.catclaw.video.data.push

import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/**
 * 局域网推送网页用到的纯规则：地址校验、二维码落点、接口字段解析。
 *
 * <p>单独放出来，便于 JVM 单测锁住行为；[PushServer] 本身依赖 Android / NanoHTTPD。</p>
 */
object PushWebRules {

    /** 只接受 http(s) URL；返回去掉首尾空白后的原始地址，非法时返回 null。 */
    fun normalizeHttpUrl(raw: String): String? {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) return null
        val parsed = trimmed.toHttpUrlOrNull() ?: return null
        return trimmed.takeIf { parsed.scheme == "http" || parsed.scheme == "https" }
    }

    /**
     * 订阅弹窗二维码地址：打开网页并直接落在「站点推送」标签。
     *
     * <p>`address` 是服务对外暴露的 `/push` 地址；保留 query 的写法以防以后加入其它参数。</p>
     */
    fun sourcePageUrl(address: String): String {
        val base = address.trim()
        if (base.isEmpty()) return ""
        if (base.contains("#")) return base
        val separator = if (base.contains("?")) "&" else "?"
        return "$base${separator}tab=source"
    }

    /** 缺省或非法线路下标返回 null（表示让服务端探测多仓 / 交给默认值）。 */
    fun parseLineIndex(raw: String?): Int? {
        val value = raw?.trim().orEmpty()
        if (value.isEmpty()) return null
        return value.toIntOrNull()?.takeIf { it >= 0 }
    }

    /**
     * 局域网地址选择优先级。
     *
     * <p>Android 设备可能同时存在 Wi-Fi、以太网、热点、移动数据和 VPN / 代理的虚拟网卡。
     * 二维码必须用手机真正能访问到的那个地址：优先 wlan / 以太网，避免先拿到
     * `rmnet`、`tun` 这类手机连不上的地址。</p>
     */
    fun lanInterfacePriority(name: String?): Int {
        val value = name.orEmpty().lowercase()
        return when {
            value.startsWith("wlan") || value.contains("wifi") -> 0
            value.startsWith("eth") || value.startsWith("en") -> 1
            value.startsWith("swlan") || value.startsWith("ap") || value.contains("softap") -> 2
            value.startsWith("rmnet") || value.startsWith("ccmni") || value.startsWith("pdp") ||
                value.contains("tun") || value.startsWith("ppp") || value.startsWith("dummy") ||
                value.startsWith("docker") || value.startsWith("veth") -> 100
            else -> 20
        }
    }
}
