package com.catclaw.video.data.update

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import androidx.core.content.FileProvider
import com.catclaw.video.BuildConfig
import com.google.gson.JsonParser
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.security.MessageDigest
import java.util.Locale
import java.util.concurrent.TimeUnit
import kotlin.math.roundToInt

/** 一次检查更新得到的远端 Release 信息（APK 字段可为空，此时只能打开 Releases 页）。 */
data class AppUpdateInfo(
    val tag: String,
    val latestVersion: String,
    /** 已整理成适合弹窗阅读的纯文本更新说明（只保留安卓相关部分）。 */
    val releaseNotes: String,
    val releasePageUrl: String,
    val apkName: String?,
    val apkUrl: String?,
    val apkSize: Long?,
    val sha256: String?,
) {
    fun isNewerThan(currentVersion: String): Boolean =
        AppUpdater.compareVersions(latestVersion, currentVersion) > 0

    val hasApk: Boolean get() = !apkUrl.isNullOrBlank()
    val displaySize: String get() = apkSize?.takeIf { it > 0 }?.let(AppUpdater::formatBytes) ?: "未知大小"
}

/** 下载进度：字节数、总大小、实时速度与当前命中的下载源。 */
data class AppUpdateProgress(
    val downloaded: Long,
    val total: Long,
    val bytesPerSecond: Double,
    val source: String,
) {
    val fraction: Float?
        get() = total.takeIf { it > 0 }?.let { (downloaded.toDouble() / it).toFloat().coerceIn(0f, 1f) }

    val percent: Int get() = ((fraction ?: 0f) * 100f).roundToInt()
}

/**
 * 安卓端真·检查更新（替换原来永远提示「当前已是最新版本」的假入口）。
 *
 * <p>检查走 GitHub Releases API；直连不可用时自动回退 gh-proxy / ghfast / ghproxy。
 * 下载 APK 会流式写缓存、显示真实进度与速度，并按 Release 提供的文件大小与 SHA-256 校验，
 * 校验通过后交给系统 PackageInstaller 覆盖安装；系统仍会校验证书签名，不匹配的包无法安装。</p>
 */
object AppUpdater {

    const val REPO = "kankejiang/CatClawVideo"
    const val RELEASES_PAGE = "https://github.com/$REPO/releases"
    const val LATEST_API_URL = "https://api.github.com/repos/$REPO/releases/latest"

    /** 与项目既有下载策略保持一致的多源回退（中国网络下直连 GitHub 经常超时）。 */
    private val MIRROR_PREFIXES = listOf(
        "https://gh-proxy.com/",
        "https://ghfast.top/",
        "https://ghproxy.net/",
    )

    private val API_URLS: List<String> by lazy {
        listOf(LATEST_API_URL) + MIRROR_PREFIXES.map { it + LATEST_API_URL }
    }

    private val apiClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(4, TimeUnit.SECONDS)
            .readTimeout(6, TimeUnit.SECONDS)
            .writeTimeout(6, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .retryOnConnectionFailure(false)
            .build()
    }

    private val downloadClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(15, TimeUnit.SECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .retryOnConnectionFailure(true)
            .build()
    }

    private fun userAgent(): String = "CatClawVideo-Android/${BuildConfig.VERSION_NAME}"

    // ── 版本比较（纯函数，单测覆盖）─────────────────────────────────────

    /** 去掉 v 前缀；比较时忽略 `-debug` 之类的后缀，只比较数字版本核心。 */
    fun normalizeVersion(raw: String): String =
        raw.trim().let { if (it.startsWith("v", ignoreCase = true)) it.substring(1) else it }.trim()

    private fun versionCore(raw: String): String =
        normalizeVersion(raw).substringBefore('-').substringBefore('+').trim()

    /** 返回 latest 相对 current 的差值符号：>0 表示有更新，0 表示相同，<0 表示更旧。 */
    fun compareVersions(latest: String, current: String): Int {
        val a = versionCore(latest).split('.').map { it.takeWhile(Char::isDigit).toIntOrNull() ?: 0 }
        val b = versionCore(current).split('.').map { it.takeWhile(Char::isDigit).toIntOrNull() ?: 0 }
        val count = maxOf(a.size, b.size, 3)
        for (i in 0 until count) {
            val x = a.getOrElse(i) { 0 }
            val y = b.getOrElse(i) { 0 }
            if (x != y) return x.compareTo(y)
        }
        return 0
    }

    // ── Release 解析（纯函数，单测覆盖）─────────────────────────────────

    /**
     * 从 GitHub Release JSON 解析版本、APK 资产与校验值；任何异常都抛出可展示的文案。
     *
     * <p>[preferredAbis] 按设备 ABI 优先级排序（通常是 Build.SUPPORTED_ABIS）。发布版按
     * arm64-v8a / armeabi-v7a 分开展示两个 APK，这里按顺序挑第一个匹配的资产；
     * 老版本不带 ABI 标记的通用包仍然兼容。</p>
     */
    fun parseLatestRelease(
        jsonText: String,
        preferredAbis: List<String> = emptyList(),
    ): AppUpdateInfo {
        val root = try {
            JsonParser.parseString(jsonText).asJsonObject
        } catch (t: Throwable) {
            throw IOException("更新接口返回了无法解析的数据")
        }
        val tag = root.get("tag_name")?.takeIf { !it.isJsonNull }?.asString?.trim().orEmpty()
        val latest = normalizeVersion(tag)
        if (latest.isEmpty() || latest.none(Char::isDigit)) {
            throw IOException("更新接口没有返回版本号")
        }
        val rawNotes = root.get("body")?.takeIf { !it.isJsonNull }?.asString.orEmpty()
        val page = root.get("html_url")?.takeIf { !it.isJsonNull }?.asString
            ?.takeIf { it.startsWith("http") } ?: "$RELEASES_PAGE/tag/v$latest"

        val apks = mutableListOf<com.google.gson.JsonObject>()
        val assets = root.getAsJsonArray("assets")
        assets?.forEach { el ->
            if (!el.isJsonObject) return@forEach
            val obj = el.asJsonObject
            val name = obj.get("name")?.takeIf { !it.isJsonNull }?.asString?.trim().orEmpty()
            if (!name.endsWith(".apk", ignoreCase = true)) return@forEach
            // 发布资产里的 APK 都是安卓包。以前只认文件名带 "android" 的资产，
            // 但按 flavor 打出来的 app-arm64-release.apk / app-arm32-release.apk 没有这个词。
            apks.add(obj)
        }
        val asset = pickAndroidApk(apks, preferredAbis)
        val apkName = asset?.get("name")?.takeIf { !it.isJsonNull }?.asString?.trim()?.takeIf { it.isNotEmpty() }
        val apkUrl = asset?.get("browser_download_url")?.takeIf { !it.isJsonNull }?.asString?.trim()
            ?.takeIf { it.startsWith("http") }
        val apkSize = asset?.get("size")?.takeIf { !it.isJsonNull }?.let {
            runCatching { it.asLong }.getOrNull()
        }?.takeIf { it > 0 }
        val sha = parseSha256(asset?.get("digest")?.takeIf { !it.isJsonNull }?.asString)
            ?: apkName?.let { extractSha256FromBody(rawNotes, it) }

        return AppUpdateInfo(
            tag = tag.ifEmpty { "v$latest" },
            latestVersion = latest,
            releaseNotes = formatReleaseNotes(rawNotes),
            releasePageUrl = page,
            apkName = apkName,
            apkUrl = apkUrl,
            apkSize = apkSize,
            sha256 = sha,
        )
    }

    /** 按设备 ABI 优先级挑选 APK；没有匹配项时回退旧通用包或首个 Android 资产。 */
    private fun pickAndroidApk(
        candidates: List<com.google.gson.JsonObject>,
        preferredAbis: List<String>,
    ): com.google.gson.JsonObject? {
        if (candidates.isEmpty()) return null
        fun nameOf(asset: com.google.gson.JsonObject): String =
            asset.get("name")?.takeIf { !it.isJsonNull }?.asString.orEmpty().lowercase(Locale.US)

        for (abi in preferredAbis) {
            val aliases = abiAliases(abi)
            if (aliases.isEmpty()) continue
            val hit = candidates.firstOrNull { candidate ->
                val name = nameOf(candidate)
                aliases.any { it in name }
            }
            if (hit != null) return hit
        }
        // 升级分区包之前的老 Release 只有单个通用包（无 ABI 后缀）：不要拿它跟
        // 分架构包混选，优先挑无标记的包，确实没有时再退回首个 Android 包。
        return candidates.firstOrNull { apkAbi(nameOf(it)) == null } ?: candidates.firstOrNull()
    }

    /** 把 Build.SUPPORTED_ABIS 里的 ABI 名映射成发布文件名里可能出现的写法。 */
    private fun abiAliases(abi: String): List<String> {
        val a = abi.trim().lowercase(Locale.US)
        return when {
            a.startsWith("arm64") || a == "aarch64" -> listOf("arm64-v8a", "arm64", "aarch64")
            a.startsWith("armeabi") || a == "armv7l" || a == "arm32" ->
                listOf("armeabi-v7a", "armeabi", "arm32", "v7a")
            else -> listOf(a).filter { it.isNotEmpty() }
        }
    }

    /** 从 APK 文件名识别 ABI 标记；老通用包返回 null。 */
    private fun apkAbi(name: String): String? {
        val n = name.lowercase(Locale.US)
        return when {
            "arm64" in n || "aarch64" in n -> "arm64-v8a"
            "armeabi" in n || "arm32" in n || "v7a" in n -> "armeabi-v7a"
            else -> null
        }
    }

    private fun parseSha256(digest: String?): String? {
        val d = digest?.trim().orEmpty()
        val sha = if (d.startsWith("sha256:", ignoreCase = true)) d.substringAfter(':').trim() else d
        return sha.takeIf { Regex("[0-9a-fA-F]{64}").matches(it) }?.lowercase(Locale.US)
    }

    /** 旧 Release 的 assets 没有 digest 字段时，从更新说明的下载表里找同一行的 SHA-256。 */
    fun extractSha256FromBody(body: String, apkName: String): String? {
        if (body.isBlank() || apkName.isBlank()) return null
        val regex = Regex(Regex.escape(apkName) + "[^\\n]*?`([0-9a-fA-F]{64})`")
        return regex.find(body)?.groupValues?.getOrNull(1)?.lowercase(Locale.US)
    }

    /**
     * 把 Release 的 Markdown 整理成适合手机/TV 弹窗的纯文本：
     * 优先只取安卓相关小节；去掉下载表、Windows 更新、验证记录与 Markdown 修饰符。
     */
    fun formatReleaseNotes(markdown: String): String {
        val normalized = markdown.replace("\r\n", "\n").replace('\r', '\n')
        if (normalized.isBlank()) return "该版本没有提供更新说明。"

        val sections = mutableListOf<Pair<String, List<String>>>()
        var title = ""
        var body = mutableListOf<String>()
        var inFence = false
        for (line in normalized.split('\n')) {
            val trimmed = line.trimStart()
            if (trimmed.startsWith("```")) {
                inFence = !inFence
                continue
            }
            if (!inFence && trimmed.startsWith("## ")) {
                sections.add(title to body)
                title = trimmed.removePrefix("## ").trim()
                body = mutableListOf()
                continue
            }
            if (!inFence) body.add(line)
        }
        sections.add(title to body)

        fun isExcluded(name: String): Boolean {
            val n = name.lowercase(Locale.US)
            return n.contains("下载") || n.contains("安装信息") || n.contains("验证") ||
                n.contains("windows") || n.contains("说明")
        }

        val androidSections = sections.filter { (name, _) ->
            (name.contains("android", ignoreCase = true) || name.contains("安卓")) && !isExcluded(name)
        }
        val picked = if (androidSections.any { it.second.any(String::isNotBlank) }) {
            androidSections
        } else {
            sections.filter { (name, content) -> !isExcluded(name) && content.any(String::isNotBlank) }
        }

        val out = mutableListOf<String>()
        for ((name, content) in picked) {
            if (name.isNotBlank() && (androidSections.isEmpty() || name != "Android 更新")) {
                out.add("【$name】")
            }
            var paragraph = mutableListOf<String>()
            fun flushParagraph() {
                if (paragraph.isNotEmpty()) {
                    out.add(paragraph.joinToString(""))
                    paragraph = mutableListOf()
                }
            }
            for (rawLine in content) {
                val line = rawLine.trim()
                if (line.isEmpty()) {
                    flushParagraph()
                    continue
                }
                if (line.startsWith("|")) continue
                if (line.startsWith(">")) continue
                if (line.startsWith("# ")) continue
                if (line.startsWith("### ")) {
                    flushParagraph()
                    val heading = cleanInline(line.removePrefix("### ").trim())
                    if (heading.isNotEmpty()) out.add("▸ $heading")
                    continue
                }
                if (line.startsWith("## ")) continue
                val isBullet = line.startsWith("- ") || line.startsWith("* ")
                val cleaned = cleanInline(if (isBullet) line.substring(2) else line)
                if (cleaned.isEmpty()) continue
                if (isBullet) {
                    flushParagraph()
                    out.add("• $cleaned")
                } else {
                    paragraph.add(cleaned)
                }
            }
            flushParagraph()
            out.add("")
        }
        val text = out.joinToString("\n").trim()
        if (text.isEmpty()) return "该版本没有提供更新说明。"
        val max = 2400
        return if (text.length > max) text.substring(0, max).trimEnd() + "\n…" else text
    }

    private fun cleanInline(text: String): String =
        text.replace(Regex("!\\[[^\\]]*]\\([^)]*\\)"), "")
            .replace(Regex("\\[([^\\]]+)]\\([^)]*\\)"), "$1")
            .replace("**", "")
            .replace("__", "")
            .replace("`", "")
            .trim()

    // ── 网络检查 ─────────────────────────────────────────────────────────

    private fun httpFailure(code: Int): String = when (code) {
        403, 429 -> "GitHub 接口限流（HTTP $code），请稍后再试"
        404 -> "还没有可用的 Release（HTTP 404）"
        else -> "更新接口返回 HTTP $code"
    }

    /** 依次尝试直连 GitHub API 与镜像代理，返回首个成功解析的 Release。 */
    suspend fun fetchLatestRelease(): AppUpdateInfo = withContext(Dispatchers.IO) {
        var lastError: Throwable? = null
        for (url in API_URLS) {
            currentCoroutineContext().ensureActive()
            try {
                val request = Request.Builder()
                    .url(url)
                    .header("User-Agent", userAgent())
                    .header("Accept", "application/vnd.github+json")
                    .build()
                apiClient.newCall(request).execute().use { response ->
                    if (!response.isSuccessful) throw IOException(httpFailure(response.code))
                    val text = response.body?.string().orEmpty()
                    if (text.isBlank()) throw IOException("更新接口返回为空")
                    val preferredAbis = runCatching { Build.SUPPORTED_ABIS.toList() }
                        .getOrDefault(emptyList())
                    return@withContext parseLatestRelease(text, preferredAbis)
                }
            } catch (c: CancellationException) {
                throw c
            } catch (t: Throwable) {
                lastError = t
            }
        }
        throw IOException(lastError?.message ?: "网络不可用，请检查网络连接")
    }

    // ── APK 下载：多源回退 + 流式进度 + 大小/SHA-256 校验 ───────────────

    /** 给 GitHub Release 直链补齐镜像回退地址；非 GitHub 地址原样使用。 */
    fun buildDownloadUrls(sourceUrl: String): List<String> {
        val raw = sourceUrl.trim()
        if (raw.isEmpty()) return emptyList()
        val host = runCatching { java.net.URI(raw).host?.lowercase(Locale.US) }.getOrNull().orEmpty()
        val isGithub = host == "github.com" || host.endsWith(".github.com") ||
            host == "githubusercontent.com" || host.endsWith(".githubusercontent.com")
        if (!isGithub) return listOf(raw)
        return listOf(raw) + MIRROR_PREFIXES.map { it + raw }
    }

    private fun sourceHost(url: String): String =
        runCatching { java.net.URI(url).host }.getOrNull() ?: url.substringAfter("://").substringBefore('/')

    fun formatBytes(bytes: Long): String {
        if (bytes <= 0) return "0 B"
        if (bytes < 1024) return "$bytes B"
        val kb = bytes / 1024.0
        if (kb < 1024) return String.format(Locale.US, "%.1f KB", kb)
        return String.format(Locale.US, "%.1f MB", kb / 1024.0)
    }

    fun formatSpeed(bytesPerSecond: Double): String {
        if (bytesPerSecond <= 0) return ""
        val kb = bytesPerSecond / 1024.0
        return if (kb < 1024) String.format(Locale.US, "%.0f KB/s", kb)
        else String.format(Locale.US, "%.1f MB/s", kb / 1024.0)
    }

    private fun updateCacheDir(context: Context): File =
        File(context.cacheDir, "updates").apply { mkdirs() }

    private fun targetApk(context: Context, info: AppUpdateInfo): File {
        val rawName = info.apkName?.substringAfterLast('/')?.takeIf { it.isNotBlank() }
            ?: "CatClawVideo-Android-v${info.latestVersion}.apk"
        val safe = rawName.replace(Regex("[^A-Za-z0-9._-]"), "_").let {
            if (it.endsWith(".apk", ignoreCase = true)) it else "$it.apk"
        }
        return File(updateCacheDir(context), safe)
    }

    private fun sha256Hex(file: File): String {
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buffer = ByteArray(64 * 1024)
            while (true) {
                val n = input.read(buffer)
                if (n < 0) break
                digest.update(buffer, 0, n)
            }
        }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }

    private fun verifyArtifact(file: File, info: AppUpdateInfo): String? {
        if (!file.isFile || file.length() <= 0L) return "安装包不存在"
        if (info.apkSize != null && file.length() != info.apkSize) {
            return "大小不符（${file.length()}/${info.apkSize} 字节）"
        }
        val expected = info.sha256
        if (!expected.isNullOrBlank() && !sha256Hex(file).equals(expected, ignoreCase = true)) {
            return "SHA-256 校验失败"
        }
        return null
    }

    /** 已下载过且校验通过的安装包直接复用，避免每次重下 50MB。 */
    fun cachedApk(context: Context, info: AppUpdateInfo): File? {
        val target = targetApk(context, info)
        return target.takeIf { verifyArtifact(it, info) == null }
    }

    /**
     * 下载更新 APK 到 cacheDir/updates，逐源回退并回调真实进度。
     * 必须达到 Release 声明的字节数并通过 SHA-256（若提供），坏包不会交给安装器。
     */
    suspend fun downloadApk(
        context: Context,
        info: AppUpdateInfo,
        onProgress: (AppUpdateProgress) -> Unit,
    ): File = withContext(Dispatchers.IO) {
        val url = info.apkUrl?.trim().orEmpty()
        if (url.isEmpty()) throw IOException("这个版本没有提供可下载的 APK 安装包")
        cachedApk(context, info)?.let { cached ->
            withContext(Dispatchers.Main.immediate) {
                onProgress(AppUpdateProgress(cached.length(), cached.length(), 0.0, "本地缓存"))
            }
            return@withContext cached
        }

        val target = targetApk(context, info)
        val part = File(target.parentFile, target.name + ".part")
        val errors = mutableListOf<String>()

        for (source in buildDownloadUrls(url)) {
            currentCoroutineContext().ensureActive()
            try {
                if (part.exists()) part.delete()
                val request = Request.Builder().url(source).header("User-Agent", userAgent()).build()
                downloadClient.newCall(request).execute().use { response ->
                    if (!response.isSuccessful) throw IOException("HTTP ${response.code}")
                    val body = response.body ?: throw IOException("响应为空")
                    val total = if (body.contentLength() > 0) body.contentLength() else (info.apkSize ?: -1L)
                    val startedAt = System.nanoTime()
                    var downloaded = 0L
                    var lastReport = 0L
                    body.byteStream().use { input ->
                        FileOutputStream(part).use { output ->
                            val buffer = ByteArray(64 * 1024)
                            while (true) {
                                currentCoroutineContext().ensureActive()
                                val n = input.read(buffer)
                                if (n < 0) break
                                output.write(buffer, 0, n)
                                downloaded += n
                                val now = System.nanoTime()
                                if (now - lastReport >= 120_000_000L) {
                                    val seconds = (now - startedAt) / 1_000_000_000.0
                                    val speed = if (seconds > 0) downloaded / seconds else 0.0
                                    val host = response.request.url.host
                                    withContext(Dispatchers.Main.immediate) {
                                        onProgress(AppUpdateProgress(downloaded, total, speed, host))
                                    }
                                    lastReport = now
                                }
                            }
                        }
                    }
                    if (downloaded <= 0L) throw IOException("没有收到数据")
                    if (info.apkSize != null && downloaded != info.apkSize) {
                        throw IOException("下载不完整（$downloaded/${info.apkSize} 字节）")
                    }
                    val expected = info.sha256
                    if (!expected.isNullOrBlank() && !sha256Hex(part).equals(expected, ignoreCase = true)) {
                        throw IOException("SHA-256 校验失败，已丢弃该来源的安装包")
                    }
                    if (target.exists()) target.delete()
                    if (!part.renameTo(target)) {
                        part.copyTo(target, overwrite = true)
                        part.delete()
                    }
                    val seconds = ((System.nanoTime() - startedAt) / 1_000_000_000.0).coerceAtLeast(0.001)
                    withContext(Dispatchers.Main.immediate) {
                        onProgress(AppUpdateProgress(downloaded, downloaded, downloaded / seconds, "校验通过"))
                    }
                    return@withContext target
                }
            } catch (e: IOException) {
                errors += "${sourceHost(source)}：${e.message ?: e.javaClass.simpleName}"
            }
        }
        throw IOException("下载失败（${errors.size} 个来源均不可用）" + if (errors.isNotEmpty()) "：${errors.first()}" else "")
    }

    // ── 交给系统安装器 / 打开发布页 ─────────────────────────────────────

    /** 调起系统 PackageInstaller 覆盖安装；返回 null 表示成功打开，否则返回可展示的错误。 */
    fun installApk(context: Context, file: File): String? {
        if (!file.isFile) return "安装包不存在，请重新下载"
        return try {
            val uri = FileProvider.getUriForFile(context, "${BuildConfig.APPLICATION_ID}.fileprovider", file)
            val intent = Intent(Intent.ACTION_VIEW).apply {
                setDataAndType(uri, "application/vnd.android.package-archive")
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            context.startActivity(intent)
            null
        } catch (t: Throwable) {
            "无法打开系统安装器：${t.message ?: t.javaClass.simpleName}。请在系统设置里允许本应用「安装未知应用」后重试。"
        }
    }

    fun openReleasePage(context: Context, url: String = RELEASES_PAGE): String? = try {
        val intent = Intent(Intent.ACTION_VIEW, Uri.parse(url)).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        context.startActivity(intent)
        null
    } catch (t: Throwable) {
        "没有可用的浏览器：${t.message ?: t.javaClass.simpleName}"
    }
}
