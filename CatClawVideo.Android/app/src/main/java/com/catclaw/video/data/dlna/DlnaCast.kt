package com.catclaw.video.data.dlna

import android.content.Context
import android.net.wifi.WifiManager
import android.util.Xml
import java.io.StringReader
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.net.URI
import java.util.Locale
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.xmlpull.v1.XmlPullParser

/** 局域网里发现的一个 DLNA 渲染设备。 */
data class DlnaDevice(
    val name: String,
    val location: String,
    val controlUrl: String,
    val model: String? = null,
)

/**
 * 轻量 DLNA 投屏（对齐 TVBox 的 DLNACastManager）。
 *
 * <p>不引 cling：SSDP 自己发 M-SEARCH，拿到设备描述 XML 后找
 * `AVTransport` 的 controlURL，再用 SOAP 发 SetAVTransportURI + Play。
 * 只做最常用的「把当前视频地址丢给电视」，设备发现/播放/停止都够用。</p>
 */
object DlnaCast {

    private const val SSDP_ADDRESS = "239.255.255.250"
    private const val SSDP_PORT = 1900
    private const val AVT = "urn:schemas-upnp-org:service:AVTransport:1"

    private val client: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(4, TimeUnit.SECONDS)
            .readTimeout(6, TimeUnit.SECONDS)
            .build()
    }

    /** 搜索局域网内的 MediaRenderer；超时后返回已找到的设备。 */
    suspend fun discover(context: Context, timeoutMs: Long = 3500): List<DlnaDevice> =
        withContext(Dispatchers.IO) {
            val lock = runCatching {
                val wifi = context.applicationContext
                    .getSystemService(Context.WIFI_SERVICE) as? WifiManager
                wifi?.createMulticastLock("catclaw-dlna")?.apply {
                    setReferenceCounted(false)
                    acquire()
                }
            }.getOrNull()

            try {
                val locations = mutableSetOf<String>()
                DatagramSocket().use { socket ->
                    socket.soTimeout = 700
                    val message = buildString {
                        append("M-SEARCH * HTTP/1.1\r\n")
                        append("HOST: $SSDP_ADDRESS:$SSDP_PORT\r\n")
                        append("MAN: \"ssdp:discover\"\r\n")
                        append("MX: 2\r\n")
                        append("ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n")
                        append("\r\n")
                    }
                    val data = message.toByteArray()
                    val target = InetAddress.getByName(SSDP_ADDRESS)
                    runCatching {
                        socket.send(DatagramPacket(data, data.size, target, SSDP_PORT))
                    }
                    val deadline = System.currentTimeMillis() + timeoutMs
                    val buffer = ByteArray(8192)
                    while (System.currentTimeMillis() < deadline) {
                        try {
                            val packet = DatagramPacket(buffer, buffer.size)
                            socket.receive(packet)
                            val text = String(packet.data, 0, packet.length)
                            header(text, "LOCATION")?.let { locations.add(it) }
                        } catch (_: SocketTimeoutException) {
                            // 继续等到总超时
                        }
                    }
                }
                locations.mapNotNull { location ->
                    runCatching { loadDevice(location) }.getOrNull()
                }.distinctBy { it.controlUrl }
            } finally {
                runCatching { lock?.release() }
            }
        }

    /** 投屏：先 SetAVTransportURI，再 Play。返回失败原因。 */
    suspend fun cast(
        device: DlnaDevice,
        videoUrl: String,
        title: String,
    ): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            val metadata = buildMetadata(videoUrl, title)
            soap(
                device.controlUrl,
                "SetAVTransportURI",
                "<InstanceID>0</InstanceID>" +
                    "<CurrentURI>${escapeXml(videoUrl)}</CurrentURI>" +
                    "<CurrentURIMetaData>${escapeXml(metadata)}</CurrentURIMetaData>",
            ).getOrThrow()
            soap(
                device.controlUrl,
                "Play",
                "<InstanceID>0</InstanceID><Speed>1</Speed>",
            ).getOrThrow()
        }
    }

    /** 停止投屏（关闭播放页时调用，失败忽略）。 */
    suspend fun stop(device: DlnaDevice) = withContext(Dispatchers.IO) {
        runCatching { soap(device.controlUrl, "Stop", "<InstanceID>0</InstanceID>") }
        Unit
    }

    // ── 设备描述 ───────────────────────────────────────────────

    private fun loadDevice(location: String): DlnaDevice? {
        val request = Request.Builder().url(location).build()
        val xml = client.newCall(request).execute().use { response ->
            if (!response.isSuccessful) return null
            response.body?.string() ?: return null
        }
        val parser = Xml.newPullParser()
        parser.setFeature(XmlPullParser.FEATURE_PROCESS_NAMESPACES, false)
        parser.setInput(StringReader(xml))

        var friendlyName = "DLNA 设备"
        var model: String? = null
        var foundControl: String? = null
        var inService = false
        var serviceType: String? = null
        var controlUrl: String? = null

        var event = parser.eventType
        while (event != XmlPullParser.END_DOCUMENT) {
            when (event) {
                XmlPullParser.START_TAG -> when (parser.name.lowercase(Locale.ROOT)) {
                    "friendlyname" -> friendlyName =
                        runCatching { parser.nextText() }.getOrNull()?.trim().orEmpty()
                            .ifBlank { friendlyName }
                    "modelname" -> model = runCatching { parser.nextText() }.getOrNull()?.trim()
                    "service" -> {
                        inService = true
                        serviceType = null
                        controlUrl = null
                    }
                    "servicetype" -> if (inService) {
                        serviceType = runCatching { parser.nextText() }.getOrNull()?.trim()
                    }
                    "controlurl" -> if (inService) {
                        controlUrl = runCatching { parser.nextText() }.getOrNull()?.trim()
                    }
                }
                XmlPullParser.END_TAG -> if (parser.name.equals("service", ignoreCase = true)) {
                    if (foundControl == null &&
                        serviceType?.contains("AVTransport", ignoreCase = true) == true &&
                        !controlUrl.isNullOrBlank()
                    ) {
                        foundControl = resolve(location, controlUrl)
                    }
                    inService = false
                }
            }
            event = parser.next()
        }

        val control = foundControl ?: return null
        return DlnaDevice(
            name = friendlyName.ifBlank { "DLNA 设备" },
            location = location,
            controlUrl = control,
            model = model,
        )
    }

    // ── SOAP ──────────────────────────────────────────────────

    private fun soap(controlUrl: String, action: String, body: String): Result<Unit> =
        runCatching {
            val envelope = """
                <?xml version="1.0" encoding="utf-8"?>
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"
                    s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
                  <s:Body>
                    <u:$action xmlns:u="$AVT">$body</u:$action>
                  </s:Body>
                </s:Envelope>
            """.trimIndent()
            val request = Request.Builder()
                .url(controlUrl)
                .header("SOAPACTION", "\"$AVT#$action\"")
                .header("Content-Type", "text/xml; charset=\"utf-8\"")
                .post(envelope.toRequestBody("text/xml; charset=utf-8".toMediaType()))
                .build()
            client.newCall(request).execute().use { response ->
                if (!response.isSuccessful) {
                    error("设备返回 HTTP ${response.code}")
                }
            }
        }

    private fun buildMetadata(url: String, title: String): String = """
        <DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/"
            xmlns:dc="http://purl.org/dc/elements/1.1/"
            xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/">
          <item id="1" parentID="0" restricted="1">
            <dc:title>${escapeXml(title)}</dc:title>
            <upnp:class>object.item.videoItem</upnp:class>
            <res protocolInfo="http-get:*:video/*:*">${escapeXml(url)}</res>
          </item>
        </DIDL-Lite>
    """.trimIndent()

    private fun resolve(base: String, relative: String): String =
        runCatching { URI(base).resolve(relative).toString() }.getOrDefault(relative)

    private fun header(text: String, name: String): String? =
        text.lineSequence()
            .firstOrNull { it.startsWith("$name:", ignoreCase = true) }
            ?.substringAfter(':')
            ?.trim()
            ?.takeIf { it.isNotEmpty() }

    private fun escapeXml(value: String): String = value
        .replace("&", "&amp;")
        .replace("<", "&lt;")
        .replace(">", "&gt;")
        .replace("\"", "&quot;")
        .replace("'", "&apos;")
}
