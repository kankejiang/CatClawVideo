package com.catclaw.video.data.subtitle

import android.content.Context
import com.github.junrar.Archive
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.Cookie
import okhttp3.CookieJar
import okhttp3.HttpUrl
import okhttp3.OkHttpClient
import okhttp3.Request
import org.jsoup.Jsoup
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.net.URLDecoder
import java.net.URLEncoder
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.zip.ZipInputStream

/** 一条在线字幕（搜索结果页或压缩包内的文件）。 */
data class OnlineSubtitle(
    val name: String,
    val url: String,
    /** true = 详情页（可能是压缩包），需要再拉文件列表。 */
    val isZip: Boolean,
)

/**
 * TVBox 同款 assrt 在线字幕：搜索 → 文件列表 → 下载到本地。
 *
 * <p>TVBox 的 SubtitleViewModel 直接抓 `secure.assrt.net` 的 HTML；
 * 这里保留同一套选择器，只把 OkGo 换成 OkHttp，并带 Cookie/Referer。</p>
 */
object SubtitleSearch {

    private const val UA =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/94.0.4606.54 Safari/537.36"
    private const val REFERER = "https://secure.assrt.net/"

    private val cookies = ConcurrentHashMap<String, MutableList<Cookie>>()

    private val cookieJar = object : CookieJar {
        override fun saveFromResponse(url: HttpUrl, cookieList: List<Cookie>) {
            val list = cookies.getOrPut(url.host) { mutableListOf() }
            synchronized(list) {
                list.removeAll { old -> cookieList.any { it.name == old.name && it.path == old.path } }
                list.addAll(cookieList)
            }
        }

        override fun loadForRequest(url: HttpUrl): List<Cookie> =
            cookies[url.host].orEmpty().filter { it.matches(url) }
    }

    private val client: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .cookieJar(cookieJar)
            .followRedirects(true)
            .followSslRedirects(true)
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(20, TimeUnit.SECONDS)
            .build()
    }

    /** 搜索结果页（绝大多数是字幕包详情页）。 */
    suspend fun search(title: String, page: Int = 1): List<OnlineSubtitle> =
        withContext(Dispatchers.IO) {
            val url = "https://secure.assrt.net/sub/?searchword=" +
                URLEncoder.encode(title, "UTF-8") +
                "&sort=rank&page=$page&no_redir=1"
            val html = get(url)
            val doc = Jsoup.parse(html)
            val out = mutableListOf<OnlineSubtitle>()
            for (el in doc.select(".resultcard .sublist_box_title a.introtitle")) {
                val name = el.attr("title").trim()
                val href = el.attr("href").trim()
                if (href.isEmpty() || !name.contains(title, ignoreCase = true)) continue
                out += OnlineSubtitle(
                    name = name,
                    url = absolute("https://assrt.net", href),
                    isZip = true,
                )
            }
            out
        }

    /** 详情页 → 可下载的字幕文件（压缩包内文件或单个下载链接）。 */
    suspend fun files(item: OnlineSubtitle): List<OnlineSubtitle> = withContext(Dispatchers.IO) {
        val html = get(item.url)
        val doc = Jsoup.parse(html)
        val out = mutableListOf<OnlineSubtitle>()
        val regex = Regex("onthefly\\(\"(\\d+)\",\"(\\d+)\",\"([\\s\\S]*)\"\\)")

        for (el in doc.select("#detail-filelist .waves-effect")) {
            val onclick = el.attr("onclick")
            val match = regex.find(onclick) ?: continue
            val fileName = match.groupValues[3]
            if (!supported(fileName)) continue
            val url = "https://secure.assrt.net/download/" +
                "${match.groupValues[1]}/-/${match.groupValues[2]}/${match.groupValues[3]}"
            val name = el.selectFirst("#filelist-name")?.text()?.trim()
                ?.takeIf { it.isNotEmpty() } ?: fileName
            out += OnlineSubtitle(name = name, url = url, isZip = false)
        }

        // assrt 目前限制单文件下载（HTTP 493），整包下载仍可用：
        // 有 btn_download 时优先返回整包，由本地解包并自动挑选字幕。
        val packageHref = doc.selectFirst(".download a#btn_download")?.attr("href").orEmpty()
        if (packageHref.isNotEmpty()) {
            val abs = absolute("https://assrt.net", packageHref)
            val name = runCatching {
                URLDecoder.decode(abs.substringAfterLast('/'), "UTF-8")
            }.getOrDefault(item.name)
            return@withContext listOf(OnlineSubtitle(name = name, url = abs, isZip = false))
        }
        out
    }

    /** 下载到 filesDir/online_subs；整包会自动解包并挑最匹配的文件。 */
    suspend fun download(
        context: Context,
        item: OnlineSubtitle,
        preferName: String = "",
    ): File = withContext(Dispatchers.IO) {
        val request = Request.Builder()
            .url(item.url)
            .header("User-Agent", UA)
            .header("Referer", "https://assrt.net/")
            .build()
        client.newCall(request).execute().use { response ->
            if (!response.isSuccessful) throw IOException("HTTP ${response.code}")
            val body = response.body ?: throw IOException("空响应")
            val bytes = body.bytes()
            if (bytes.isEmpty()) throw IOException("空文件")

            val packed = when {
                isZip(bytes) -> unzip(bytes)
                isRar(bytes) -> unrar(context, bytes)
                else -> emptyList()
            }
            if (packed.isNotEmpty()) {
                val picked = choose(packed, preferName)
                    ?: throw IOException("压缩包里没有字幕文件")
                return@use save(context, picked.first, picked.second)
            }

            val head = String(bytes.copyOfRange(0, minOf(bytes.size, 256)), Charsets.UTF_8).trimStart()
            if (head.startsWith("<")) throw IOException("站点返回网页，可能需要在浏览器登录 assrt")
            save(context, item.name, bytes)
        }
    }

    private fun save(context: Context, name: String, bytes: ByteArray): File {
        val ext = pickExt(name, name, bytes)
        val base = name
            .substringBeforeLast('.', name)
            .replace(Regex("[\\\\/:*?\"<>|\\s]+"), "_")
            .take(60)
            .ifBlank { "subtitle" }
        val dir = File(context.filesDir, "online_subs").apply { mkdirs() }
        val file = File(dir, "${System.currentTimeMillis()}_$base$ext")
        file.writeBytes(bytes)
        return file
    }

    private fun isZip(bytes: ByteArray): Boolean =
        bytes.size > 4 && bytes[0] == 'P'.code.toByte() && bytes[1] == 'K'.code.toByte()

    private fun isRar(bytes: ByteArray): Boolean =
        bytes.size > 4 && bytes[0] == 'R'.code.toByte() && bytes[1] == 'a'.code.toByte() &&
            bytes[2] == 'r'.code.toByte() && bytes[3] == '!'.code.toByte()

    private fun unzip(bytes: ByteArray): List<Pair<String, ByteArray>> {
        val out = mutableListOf<Pair<String, ByteArray>>()
        ZipInputStream(ByteArrayInputStream(bytes)).use { zis ->
            while (true) {
                val entry = zis.nextEntry ?: break
                if (!entry.isDirectory && supported(entry.name)) {
                    val buffer = ByteArrayOutputStream()
                    zis.copyTo(buffer)
                    out += entry.name to buffer.toByteArray()
                }
                zis.closeEntry()
            }
        }
        return out
    }

    private fun unrar(context: Context, bytes: ByteArray): List<Pair<String, ByteArray>> {
        val temp = File.createTempFile("assrt_", ".rar", context.cacheDir)
        temp.writeBytes(bytes)
        return try {
            val out = mutableListOf<Pair<String, ByteArray>>()
            Archive(temp).use { archive ->
                for (header in archive.fileHeaders) {
                    if (header.isDirectory || !supported(header.fileName)) continue
                    val buffer = ByteArrayOutputStream()
                    archive.extractFile(header, buffer)
                    out += header.fileName to buffer.toByteArray()
                }
            }
            out
        } finally {
            temp.delete()
        }
    }

    private fun choose(files: List<Pair<String, ByteArray>>, preferName: String): Pair<String, ByteArray>? {
        if (files.isEmpty()) return null
        if (preferName.isBlank()) return files.first()
        val tokens = preferName.lowercase()
            .split(Regex("[\\s._\\-\\[\\]()（）]+"))
            .filter { it.length >= 2 }
        if (tokens.isEmpty()) return files.first()
        return files.maxByOrNull { (name, _) ->
            tokens.count { name.lowercase().contains(it) }
        }
    }

    /** 结果标题清洗：去掉扩展名与括号内容（对齐 TVBox setSearchWord）。 */
    fun normalizeTitle(raw: String): String {
        var text = raw
            .replace(Regex("(?i)\\.(mp4|mkv|avi)"), " ")
            .replace(Regex("[（(\\[【]"), " ")
            .replace(Regex("[）)\\]】]"), " ")
        text = text.replace(Regex("\\s+"), " ").trim()
        return text.take(36).trim()
    }

    private fun get(url: String): String {
        val request = Request.Builder()
            .url(url)
            .header("User-Agent", UA)
            .header("Referer", REFERER)
            .build()
        client.newCall(request).execute().use { response ->
            if (!response.isSuccessful) throw IOException("HTTP ${response.code}")
            return response.body?.string().orEmpty()
        }
    }

    private fun absolute(base: String, href: String): String =
        if (href.startsWith("http", ignoreCase = true)) href else base + href

    private fun supported(fileName: String): Boolean {
        val lower = fileName.lowercase()
        return lower.endsWith(".srt") || lower.endsWith(".ass") ||
            lower.endsWith(".ssa") || lower.endsWith(".stl") || lower.endsWith(".ttml")
    }

    private fun pickExt(name: String, url: String, bytes: ByteArray): String {
        for (candidate in listOf(name, url)) {
            val lower = candidate.lowercase()
            for (ext in listOf(".srt", ".ass", ".ssa", ".vtt", ".stl", ".ttml")) {
                if (lower.contains(ext)) return ext
            }
        }
        val head = String(bytes.copyOfRange(0, minOf(bytes.size, 256)), Charsets.UTF_8)
        return when {
            head.contains("[Script Info]") -> ".ass"
            head.contains("WEBVTT") -> ".vtt"
            head.contains("-->") -> ".srt"
            else -> ".srt"
        }
    }
}
