package com.catclaw.video.data.subscription

import android.util.Log
import com.catclaw.video.data.net.Http
import com.catclaw.video.data.net.HttpResult
import com.catclaw.video.data.net.ByteResult
import java.net.URLEncoder

/**
 * 加密订阅三重解密通道（移植自 MAUI 版 `TvBoxSubscriptionManager`）。
 *
 * <p>饭太硬 / 影视仓生态里大量订阅地址不是明文 JSON，有三种形态：</p>
 * 1. **明文直读**：响应本身就是 JSON（最常见）。
 *    前置条件是 UA = `okhttp/4.x`，否则防直连源会 302 到 HTML 导航页。
 * 2. **图片尾部隐写**：响应 `Content-Type` 为 image 类型，真实 base64 配置附加在图片
 *    结束标记（PNG `IEND`+CRC / JPEG 尾部 `FFD9`）之后。
 * 3. **本地 AES 信封**：`$#key#$ + AES-CBC 密文 + iv` 整体转成 hex 的文本
 *    （sun.json / 9877 系，均衡保持 `okhttp/4.x` UA）。
 * 4. **官方解密接口**：其余不以 `{`/`[` 开头的文本，回退 `jiemi.php?url=<订阅地址>` 取明文。
 *
 * <p>三通道全失败才抛带**实际落地地址**的异常——用户报「无法解析」时，
 * 光说「返回的是图片」没法定位，得知道站点已被 302 到哪。</p>
 */
object SubscriptionDecoder {

    /** 判定为「二进制/图片」的魔数：JPEG FFD8 / PNG 8950 4E47 / BMP 'BM'。 */
    fun isBinary(bytes: ByteArray): Boolean {
        if (bytes.size < 4) return false
        return (bytes[0] == 0xFF.toByte() && bytes[1] == 0xD8.toByte()) ||
            (bytes[0] == 0x89.toByte() && bytes[1] == 0x50.toByte() &&
                bytes[2] == 0x4E.toByte() && bytes[3] == 0x47.toByte()) ||
            (bytes[0] == 0x42.toByte() && bytes[1] == 0x4D.toByte())
    }

    sealed class Result {
        data class Ok(val text: String, val finalUrl: String) : Result()
        data class Fail(val message: String) : Result()
    }

    /**
     * 拉取并解出明文配置文本。
     *
     * @param url 订阅地址（已剥掉 `#line=N`）
     */
    fun fetch(url: String): Result {
        val resp: ByteResult = Http.getBytes(url, ua = Http.TVBOX_UA)
        if (!resp.ok) {
            return Result.Fail("订阅拉取失败（HTTP ${resp.code}）${resp.error?.let { "：$it" } ?: ""}")
        }
        val landed = "\n内容来自：${resp.finalUrl}" +
            if (resp.contentType.isNotEmpty()) "（${resp.contentType}）" else ""

        // 通道 2：图片隐写
        // 注意：不能只看 Content-Type。部分源（王二小放牛娃等）把**明文 JSON 配置**
        // 直接挂在 image/jpeg 的 .jpg 地址上（302 到 OSS 图片名，但响应体实际是
        // `{"spider":...}`）。应按真实字节判断：只有魔数确实是 JPEG/PNG/BMP 才走
        // 图片尾部隐写；否则一律按 UTF-8 文本走明文 JSON / 官方解密通道。
        val text: String = decodeResponseText(resp.bytes)
            ?: return Result.Fail(
                "该订阅地址返回的是图片/二进制内容，且未在图片中找到隐藏配置。$landed\n" +
                    "请使用明文 TVBox json 或 MacCMS 直连地址。"
            )

        // 不少配置站会在 JSON 前加 `// box.json` 之类的注释头（clun.top 就是），
        // 直接以 `{` 判定会把合法配置误判成密文/网页。
        val cleaned = stripJsonComments(text)

        // 通道 3：先解本地 AES hex 信封，再回退官方解密接口
        val probe = cleaned.trimStart()
        if (!probe.startsWith("{") && !probe.startsWith("[")) {
            decodeHexEnvelope(probe)?.let { return Result.Ok(stripJsonComments(it), resp.finalUrl) }
            val decrypted = tryOfficialDecrypt(url)
                ?: return Result.Fail(
                    "该订阅返回的既不是 JSON 配置，也不是能通过官方通道解密的密文" +
                        "（可能是网页或被防直连处理过）。$landed\n" +
                        "可改用明文 TVBox json 或 MacCMS 直连地址。"
                )
            return Result.Ok(stripJsonComments(decrypted), resp.finalUrl)
        }
        return Result.Ok(cleaned, resp.finalUrl)
    }

    /** 是否是本地导入的订阅地址（`file://…`）。 */
    fun isLocalUrl(url: String): Boolean = LocalSubscriptionStore.isLocalUrl(url)

    /**
     * 本地订阅（`file://` 地址）：直接从本地文件读字节并解码，不发起任何网络请求。
     * 本地文件没法再走 `jiemi.php?url=` 官方解密（它要的是订阅地址），其余通道与 [fetch] 一致。
     */
    fun fetchLocal(url: String): Result {
        val path = LocalSubscriptionStore.localPath(url)
            ?: return Result.Fail("无效的本地订阅地址：$url")
        val file = java.io.File(path)
        if (!file.isFile) {
            return Result.Fail("本地订阅文件已不存在：${file.name}（可能已被清理，请重新导入）")
        }
        val bytes = try {
            file.readBytes()
        } catch (t: Throwable) {
            return Result.Fail("读取本地订阅文件失败：${t.message ?: t.javaClass.simpleName}")
        }
        return decodeLocalBytes(bytes)
    }

    /**
     * 把本地订阅文件的原始字节解成明文配置文本：
     * 明文 JSON（含 `//` 注释头 / UTF-16 BOM）、图片尾部隐写、sun.json 本地 AES hex 信封。
     */
    fun decodeLocalBytes(bytes: ByteArray): Result {
        val text = decodeLocalText(bytes) ?: return Result.Fail(
            "这个文件是图片/二进制内容，且未在图片中找到隐藏配置。请使用明文 TVBox json 或支持的加密订阅文件。"
        )
        val cleaned = stripJsonComments(text)
        val probe = cleaned.trimStart()
        if (!probe.startsWith("{") && !probe.startsWith("[")) {
            decodeHexEnvelope(probe)?.let { return Result.Ok(stripJsonComments(it), "") }
            return Result.Fail("文件内容不是有效的 TVBox 配置（需要 JSON 文本或 sun.json 加密信封）。")
        }
        return Result.Ok(cleaned, "")
    }

    /** 文本型订阅文件解码：兼容 Windows 记事本常见的 UTF-16 BOM，其余交给 [decodeResponseText]。 */
    private fun decodeLocalText(bytes: ByteArray): String? {
        if (bytes.size >= 4) {
            val b0 = bytes[0].toInt() and 0xff
            val b1 = bytes[1].toInt() and 0xff
            if (b0 == 0xff && b1 == 0xfe) return String(bytes, 2, bytes.size - 2, Charsets.UTF_16LE)
            if (b0 == 0xfe && b1 == 0xff) return String(bytes, 2, bytes.size - 2, Charsets.UTF_16BE)
        }
        return decodeResponseText(bytes)
    }

    /**
     * 解 `$#key#$ + AES/CBC/PKCS5 密文 + iv` 整体 hex 编码的订阅（sun.json）。
     * 例：`2423313233343536373839303132332324...31323334353637383930313233`。
     * key / iv 右侧补 `0` 到 16 字节；任一步不合法或解出不是 JSON 时返回 null。
     */
    internal fun decodeHexEnvelope(raw: String): String? {
        val hex = raw.trim()
        if (hex.length < 34 + 26 + 32 || hex.length % 2 != 0 || !hex.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) {
            return null
        }
        return try {
            val headerEnd = hex.indexOf("2324")
            if (headerEnd < 0) return null
            val headerHex = hex.substring(0, headerEnd + 4)
            val header = String(hexToBytes(headerHex), Charsets.UTF_8)
            if (!header.startsWith("\$#") || !header.endsWith("#\$") || header.length <= 4) return null
            val keyText = header.substring(2, header.length - 2)
            val ivText = String(hexToBytes(hex.substring(hex.length - 26)), Charsets.UTF_8)
            val cipherHex = hex.substring(headerEnd + 4, hex.length - 26)
            if (cipherHex.isEmpty() || cipherHex.length % 32 != 0) return null
            val cipherBytes = hexToBytes(cipherHex)
            val key = keyText.padEnd(16, '0').toByteArray(Charsets.UTF_8)
            val iv = ivText.padEnd(16, '0').toByteArray(Charsets.UTF_8)
            if (key.size != 16 || iv.size != 16) return null
            val cipher = javax.crypto.Cipher.getInstance("AES/CBC/PKCS5Padding")
            cipher.init(
                javax.crypto.Cipher.DECRYPT_MODE,
                javax.crypto.spec.SecretKeySpec(key, "AES"),
                javax.crypto.spec.IvParameterSpec(iv),
            )
            val plain = String(cipher.doFinal(cipherBytes), Charsets.UTF_8).removePrefix("\uFEFF").trimStart()
            if (plain.startsWith("{") || plain.startsWith("[")) plain else null
        } catch (_: Throwable) {
            null
        }
    }

    private fun hexToBytes(hex: String): ByteArray {
        val out = ByteArray(hex.length / 2)
        for (i in out.indices) {
            out[i] = hex.substring(i * 2, i * 2 + 2).toInt(16).toByte()
        }
        return out
    }

    /**
     * 按**真实字节**决定走图片隐写还是文本通道（Content-Type 不可信）。
     *
     * <p>王二小放牛娃等源把明文 TVBox JSON 直接放在 `image/jpeg` 的 `.jpg` 地址上：
     * 302 目标是 OSS 图片名、响应头也写 image，但第一个字节就是 `{`。此时必须当文本交给
     * JSON / 官方解密通道；只有 JPEG/PNG/BMP 魔数才尝试图片尾部隐写。</p>
     *
     * @return 可继续解析的 UTF-8 文本；真图片里没有配置时返回 null。
     */
    internal fun decodeResponseText(bytes: ByteArray): String? =
        if (isBinary(bytes)) tryExtractFromImage(bytes) else String(bytes, Charsets.UTF_8)

    /**
     * 去掉 JSON 里的 `//` 行注释与块注释（斜杠星号起、星号斜杠止）。
     *
     * <p>只在字符串外生效：`"api": "https://..."` 里的 `//` 不能被当成注释，
     * 否则所有 http 地址都会被截断。</p>
     */
    internal fun stripJsonComments(raw: String): String {
        val text = raw.removePrefix("\uFEFF")
        val sb = StringBuilder(text.length)
        var i = 0
        var inString = false
        var escaped = false
        var lineComment = false
        var blockComment = false
        while (i < text.length) {
            val c = text[i]
            val next = if (i + 1 < text.length) text[i + 1] else '\u0000'
            if (lineComment) {
                if (c == '\n' || c == '\r') {
                    lineComment = false
                    sb.append(c)
                }
                i++
                continue
            }
            if (blockComment) {
                if (c == '*' && next == '/') {
                    blockComment = false
                    i += 2
                } else {
                    i++
                }
                continue
            }
            if (inString) {
                sb.append(c)
                when {
                    escaped -> escaped = false
                    c == '\\' -> escaped = true
                    c == '"' -> inString = false
                }
                i++
                continue
            }
            when {
                c == '"' -> {
                    inString = true
                    sb.append(c)
                    i++
                }
                c == '/' && next == '/' -> {
                    lineComment = true
                    i += 2
                }
                c == '/' && next == '*' -> {
                    blockComment = true
                    i += 2
                }
                else -> {
                    sb.append(c)
                    i++
                }
            }
        }
        return sb.toString()
    }

    /**
     * 饭太硬官方解密通道（`jiemi.php?url=`）：返回「// 注释头 + 明文 JSON」。
     * 解密失败或结果仍非 JSON 返回 null。
     */
    private fun tryOfficialDecrypt(subscriptionUrl: String): String? {
        return try {
            val jm = "http://www.xn--sss604efuw.net/jm/jiemi.php?url=" +
                URLEncoder.encode(subscriptionUrl, "UTF-8")
            val r: HttpResult = Http.getText(jm, ua = Http.TVBOX_UA)
            if (!r.ok) return null
            val idx = r.body.indexOf('{')
            if (idx < 0) return null
            val json = r.body.substring(idx).trimStart()
            if (json.startsWith("{") || json.startsWith("[")) json else null
        } catch (_: Throwable) {
            null
        }
    }

    /**
     * 从图片尾部提取隐写配置。
     *
     * 流程：定位图片结束标记 → 清洗非 base64 字符 → 前缀可能混入干扰字符，
     * 先按 4 字符对齐逐偏移尝试；再按「盐前缀 + base64」形态用 JSON 开头的
     * 铁打标志（eyJ = `{"`、W1si = `[{"`、W3si = `[{ `）直解 —— 盐长不是 4 的倍数时
     * 对齐循环永远试不到真起点。
     */
    fun tryExtractFromImage(bytes: ByteArray): String? {
        val end = findImageEnd(bytes)
        if (end < 0 || end + 8 >= bytes.size) return null

        val tail = String(bytes, end, bytes.size - end, Charsets.US_ASCII)
        val clean = tail.replace(Regex("[^A-Za-z0-9+/]"), "")
        if (clean.length < 16) return null

        // 先按 4 字节对齐扫
        var skip = 0
        val limit = minOf(256, clean.length - 4)
        while (skip < limit) {
            decodeJsonAt(clean, skip)?.let { return it }
            skip += 4
        }

        // 再按「盐前缀」形态：直接找 JSON 的 base64 开头标志
        for (marker in listOf("eyJ", "W1si", "W3si")) {
            var at = clean.indexOf(marker)
            while (at >= 0) {
                decodeJsonAt(clean, at)?.let { return it }
                at = clean.indexOf(marker, at + marker.length)
            }
        }
        return null
    }

    /** 从 [clean] 的 [from] 位置起尝试 base64 解码，能解出 JSON 就返回。 */
    private fun decodeJsonAt(clean: String, from: Int): String? {
        if (from >= clean.length) return null
        var seg = clean.substring(from)
        val rem = seg.length % 4
        if (rem != 0) seg += "=".repeat(4 - rem)
        return try {
            // 用 java.util.Base64 而非 android.util.Base64：后者在纯 JVM 单测里不可用，
            // 而这段逻辑是纯字节处理，没有理由依赖 Android 运行时。
            val decoded = String(java.util.Base64.getDecoder().decode(seg), Charsets.UTF_8)
            val trimmed = decoded.trimStart('\u0000').trimStart()
            if (trimmed.startsWith("{") || trimmed.startsWith("[")) trimmed else null
        } catch (_: Throwable) {
            null
        }
    }

    /** 定位图片结束标记（PNG `IEND`+4 字节 CRC / JPEG 尾部 `FFD9`），未识别返回 -1。 */
    private fun findImageEnd(bytes: ByteArray): Int {
        // PNG：IEND + 4 字节 CRC
        var i = 0
        while (i + 8 <= bytes.size) {
            if (bytes[i] == 'I'.code.toByte() && bytes[i + 1] == 'E'.code.toByte() &&
                bytes[i + 2] == 'N'.code.toByte() && bytes[i + 3] == 'D'.code.toByte()
            ) {
                return i + 8
            }
            i++
        }
        // JPEG：从尾往前找 FFD9
        var j = bytes.size - 2
        while (j >= 0) {
            if (bytes[j] == 0xFF.toByte() && bytes[j + 1] == 0xD9.toByte()) return j + 2
            j--
        }
        return -1
    }
}
