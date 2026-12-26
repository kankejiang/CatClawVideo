package com.catclaw.video.data.subscription

import android.app.ActivityManager
import android.content.Context
import com.catclaw.video.data.diagnostic.BootTrace
import java.io.ByteArrayInputStream
import java.io.File
import java.io.FileOutputStream
import java.security.MessageDigest
import java.util.Locale
import java.util.zip.ZipInputStream

/**
 * 低内存友好的 ZIP 导入器。
 *
 * <p>旧实现会把 ZIP 所有条目的 ByteArray 同时放进 List，2GB 电视一旦导入带大资源文件的
 * zip 就可能在几十 MB 的压缩包上瞬间申请上百 MB 堆内存。这里改成：
 * 只保留当前条目的缓冲区，其余内容直接流式写临时目录；超过单文件/总解压体积限制时立刻
 * 中止；明显的大资源文件直接跳过。猫源与 TVBox 配置共用这一遍扫描。</p>
 */
data class ZipImportLimits(
    val maxArchiveBytes: Long,
    val maxTotalBytes: Long,
    val maxEntryBytes: Long,
    val resourceSkipBytes: Long,
    val maxEntries: Int,
)

sealed interface LocalZipImportResult {
    data class CatBundle(val imported: LocalCatBundleStore.Imported) : LocalZipImportResult
    data class Subscription(val candidates: List<LocalZipSubscriptionCandidates.Candidate>) :
        LocalZipImportResult
    data object None : LocalZipImportResult
}

class ZipImportTooLargeException(message: String) : IllegalArgumentException(message)

object LocalZipImporter {

    private const val MB = 1024L * 1024L

    fun limits(context: Context): ZipImportLimits {
        val manager = context.getSystemService(ActivityManager::class.java)
        val memoryInfo = ActivityManager.MemoryInfo()
        runCatching { manager?.getMemoryInfo(memoryInfo) }
        val totalMb = memoryInfo.totalMem / MB
        val lowRam = manager?.isLowRamDevice == true ||
            (manager?.memoryClass ?: 256) <= 192 ||
            (totalMb in 1..3072)
        return if (lowRam) {
            ZipImportLimits(
                maxArchiveBytes = 32L * MB,
                maxTotalBytes = 64L * MB,
                // 猫源 index.js 本身常见 20MB 左右；仍比旧实现的 128MB 收紧很多
                maxEntryBytes = 32L * MB,
                resourceSkipBytes = 8L * MB,
                maxEntries = 2048,
            )
        } else {
            ZipImportLimits(
                maxArchiveBytes = 64L * MB,
                maxTotalBytes = 160L * MB,
                maxEntryBytes = 64L * MB,
                resourceSkipBytes = 16L * MB,
                maxEntries = 4096,
            )
        }
    }

    /**
     * 单遍扫描：先流式写入临时目录，再判断是猫源还是 TVBox 订阅。
     * 不保留 ZIP 内所有文件的字节，只保留最终选中的小配置文件。
     */
    fun import(
        rootDir: File,
        bytes: ByteArray,
        displayName: String,
        limits: ZipImportLimits,
    ): LocalZipImportResult {
        BootTrace.mark("zip.import.begin", "bytes=${bytes.size} name=${displayName.take(80)}")
        if (bytes.size > limits.maxArchiveBytes) {
            throw ZipImportTooLargeException(
                "压缩包过大（超过 ${limits.maxArchiveBytes / MB} MB），低内存电视无法安全导入",
            )
        }
        if (!LocalZipReader.isZip(bytes)) throw IllegalArgumentException("不是 zip 压缩包")

        val hash = sha256Hex(bytes).take(16)
        val bundlesRoot = File(rootDir, LocalCatBundleStore.DIR_NAME).apply { mkdirs() }
        val existing = File(bundlesRoot, hash)
        if (File(existing, "index.js").isFile) {
            BootTrace.mark("zip.import.existing_bundle", "hash=$hash")
            return LocalZipImportResult.CatBundle(
                LocalCatBundleStore.Imported(
                    url = LocalCatBundleStore.url(hash),
                    displayName = displayName.ifBlank { "本地猫源" },
                ),
            )
        }

        val staging = File(bundlesRoot, ".tmp-import-$hash-${System.nanoTime()}")
        if (!staging.mkdirs()) throw IllegalStateException("无法创建 ZIP 临时目录")
        val canonicalStaging = staging.canonicalFile
        val indexNames = ArrayList<String>()
        var totalBytes = 0L
        var entryCount = 0
        try {
            ZipInputStream(ByteArrayInputStream(bytes)).use { zip ->
                while (true) {
                    val entry = zip.nextEntry ?: break
                    if (entry.isDirectory) continue
                    val name = normalizeName(entry.name) ?: continue
                    entryCount++
                    if (entryCount > limits.maxEntries) {
                        throw ZipImportTooLargeException("压缩包文件条目过多，已停止导入")
                    }
                    val resource = isResourceName(name)
                    val declaredSize = entry.size
                    if (resource && declaredSize > limits.resourceSkipBytes) {
                        continue
                    }
                    if (!resource && declaredSize > limits.maxEntryBytes) {
                        throw ZipImportTooLargeException(
                            "压缩包内文件过大（超过 ${limits.maxEntryBytes / MB} MB）：$name",
                        )
                    }

                    val dest = File(canonicalStaging, name).canonicalFile
                    if (dest != canonicalStaging &&
                        !dest.path.startsWith(canonicalStaging.path + File.separator)
                    ) {
                        throw IllegalArgumentException("压缩包包含非法路径：${entry.name}")
                    }
                    dest.parentFile?.mkdirs()
                    val result = streamEntry(
                        zip = zip,
                        dest = dest,
                        resource = resource,
                        limits = limits,
                        alreadyTotal = totalBytes,
                    )
                    if (result.skipped) {
                        dest.delete()
                        continue
                    }
                    totalBytes = result.totalBytes
                    if (name.substringAfterLast('/').equals("index.js", ignoreCase = true)) {
                        indexNames += name
                    }
                }
            }

            if (indexNames.isNotEmpty()) {
                return importCatBundle(
                    rootDir = rootDir,
                    bundlesRoot = bundlesRoot,
                    staging = canonicalStaging,
                    indexNames = indexNames,
                    hash = hash,
                    displayName = displayName,
                )
            }

            val candidates = collectCandidates(staging)
            return if (candidates.isEmpty()) {
                LocalZipImportResult.None
            } else {
                LocalZipImportResult.Subscription(candidates)
            }
        } finally {
            runCatching { canonicalStaging.deleteRecursively() }
        }
    }

    private data class StreamResult(val totalBytes: Long, val skipped: Boolean)

    private fun streamEntry(
        zip: ZipInputStream,
        dest: File,
        resource: Boolean,
        limits: ZipImportLimits,
        alreadyTotal: Long,
    ): StreamResult {
        var entryBytes = 0L
        var total = alreadyTotal
        var skipped = false
        val buffer = ByteArray(32 * 1024)
        FileOutputStream(dest).buffered().use { out ->
            while (true) {
                val read = zip.read(buffer)
                if (read < 0) break
                entryBytes += read
                total += read
                if (total > limits.maxTotalBytes) {
                    throw ZipImportTooLargeException(
                        "压缩包解压后过大（超过 ${limits.maxTotalBytes / MB} MB），已停止导入",
                    )
                }
                if (resource && entryBytes > limits.resourceSkipBytes) {
                    skipped = true
                    break
                }
                if (entryBytes > limits.maxEntryBytes) {
                    throw ZipImportTooLargeException(
                        "压缩包内文件过大（超过 ${limits.maxEntryBytes / MB} MB）",
                    )
                }
                out.write(buffer, 0, read)
            }
        }
        return StreamResult(totalBytes = total, skipped = skipped)
    }

    private fun importCatBundle(
        rootDir: File,
        bundlesRoot: File,
        staging: File,
        indexNames: List<String>,
        hash: String,
        displayName: String,
    ): LocalZipImportResult {
        BootTrace.mark("zip.import.cat_bundle.begin", "hash=$hash")
        val indexName = indexNames.minWithOrNull(
            compareBy({ it.count { ch -> ch == '/' } }, { it.length }, { it }),
        ) ?: return LocalZipImportResult.None
        val base = indexName.dropLast("index.js".length)
        val index = File(staging, indexName)
        if (!index.isFile || index.length() < 32) {
            throw IllegalArgumentException("猫源 index.js 内容为空")
        }
        val indexBytes = index.readBytes()
        val head = String(indexBytes, 0, minOf(indexBytes.size, 512), Charsets.UTF_8)
            .trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        if (head.isEmpty() || head.startsWith("<")) {
            throw IllegalArgumentException("猫源 index.js 不是有效的 JavaScript")
        }
        val md5 = md5Hex(indexBytes)
        val md5File = File(staging, base + "index.js.md5")
        if (md5File.isFile) {
            val expected = md5File.readText().removePrefix("\uFEFF").trim().lowercase(Locale.US)
            if (expected.matches(Regex("^[a-f0-9]{32}$")) && expected != md5) {
                throw IllegalArgumentException("猫源 index.js MD5 校验失败")
            }
        }

        val target = File(bundlesRoot, hash)
        if (target.isFile) target.delete()
        if (target.exists()) target.deleteRecursively()
        if (!target.mkdirs()) throw IllegalStateException("无法创建本地猫源目录")
        val canonicalTarget = target.canonicalFile
        staging.walkTopDown()
            .filter { it.isFile }
            .forEach { file ->
                val relative = file.relativeTo(staging).invariantSeparatorsPath
                if (!relative.startsWith(base)) return@forEach
                val outRelative = relative.removePrefix(base)
                if (outRelative.isBlank()) return@forEach
                val dest = File(canonicalTarget, outRelative).canonicalFile
                if (!dest.path.startsWith(canonicalTarget.path + File.separator)) {
                    throw IllegalArgumentException("猫源包包含非法路径：$relative")
                }
                dest.parentFile?.mkdirs()
                file.copyTo(dest, overwrite = true)
            }
        if (!File(target, "index.js").isFile) {
            throw IllegalStateException("猫源包缺少 index.js")
        }
        BootTrace.mark("zip.import.cat_bundle.ok", "hash=$hash")
        return LocalZipImportResult.CatBundle(
            LocalCatBundleStore.Imported(
                url = LocalCatBundleStore.url(hash),
                displayName = displayName.ifBlank { "本地猫源" },
            ),
        )
    }

    private fun collectCandidates(staging: File): List<LocalZipSubscriptionCandidates.Candidate> {
        val candidates = ArrayList<Pair<File, String>>()
        staging.walkTopDown()
            .filter { it.isFile }
            .forEach { file ->
                val name = file.relativeTo(staging).invariantSeparatorsPath
                val ext = name.substringAfterLast('.', "").lowercase(Locale.US)
                if (ext in BINARY_EXTENSIONS) return@forEach
                if (file.length() > LocalSubscriptionStore.MAX_BYTES) return@forEach
                val likelyText = ext in CONFIG_EXTENSIONS ||
                    file.inputStream().buffered().use { input ->
                        val head = ByteArray(512)
                        val n = input.read(head)
                        val text = String(head, 0, maxOf(0, n), Charsets.UTF_8)
                            .removePrefix("\uFEFF")
                            .trimStart(' ', '\t', '\r', '\n')
                        text.startsWith("{") || text.startsWith("[")
                    }
                if (likelyText) candidates += file to name
            }
        val result = ArrayList<LocalZipSubscriptionCandidates.Candidate>()
        var keptBytes = 0L
        candidates
            .sortedWith(compareBy({ it.second.count { ch -> ch == '/' } }, { it.second }))
            .take(16)
            .forEach { (file, name) ->
                if (keptBytes + file.length() > 16L * MB) return@forEach
                runCatching {
                    LocalZipSubscriptionCandidates.Candidate(name, file.readBytes())
                }.getOrNull()?.let {
                    result += it
                    keptBytes += it.bytes.size
                }
            }
        return result
    }

    private fun normalizeName(raw: String?): String? {
        val normalized = raw?.replace('\\', '/')?.trimStart('/') ?: return null
        val parts = normalized.split('/').filter { it.isNotEmpty() }
        if (parts.isEmpty()) return null
        if (parts.any { it == ".." || it == "." }) return null
        if (parts.first().equals("__MACOSX", ignoreCase = true)) return null
        if (parts.any { it.startsWith(".") }) return null
        return parts.joinToString("/")
    }

    private fun isResourceName(name: String): Boolean {
        val ext = name.substringAfterLast('.', "").lowercase(Locale.US)
        return ext in RESOURCE_EXTENSIONS
    }

    private fun sha256Hex(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes)
            .joinToString("") { "%02x".format(it.toInt() and 0xff) }

    private fun md5Hex(bytes: ByteArray): String =
        MessageDigest.getInstance("MD5").digest(bytes)
            .joinToString("") { "%02x".format(it.toInt() and 0xff) }

    private val CONFIG_EXTENSIONS = setOf("json", "txt", "conf", "bak", "cfg", "ini")
    private val BINARY_EXTENSIONS = setOf(
        "js", "mjs", "cjs", "md5", "png", "jpg", "jpeg", "webp", "gif", "ico",
        "so", "jar", "dex", "apk", "zip", "ttf", "woff", "woff2", "mp4", "mp3",
        "bin", "dat", "pak", "img", "assetbundle",
    )
    private val RESOURCE_EXTENSIONS = setOf(
        "png", "jpg", "jpeg", "webp", "gif", "ico", "so", "jar", "dex", "apk",
        "zip", "ttf", "otf", "woff", "woff2", "mp4", "mp3", "webm", "wav",
        "bin", "dat", "pak", "img", "assetbundle",
    )
}
