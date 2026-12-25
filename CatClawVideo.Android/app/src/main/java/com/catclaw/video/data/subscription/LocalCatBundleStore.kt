package com.catclaw.video.data.subscription

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.security.MessageDigest
import java.util.zip.ZipInputStream

/**
 * 本地猫源 bundle（Node 猫源包）。
 *
 * <p>猫源包通常是一个 zip，里面带 `index.js`、可选的 `index.config.js` 与
 * `index.js.md5`（可能多套一层目录）。导入时把它安全解压到应用私有目录，之后订阅地址存
 * `catbundle://<内容哈希>`；[com.catclaw.video.data.provider.NodeCatRuntime] 按这个地址
 * 读取本地 index / config 并交给内置 Node 运行时，不再依赖原始 zip 的位置。</p>
 */
object LocalCatBundleStore {

    const val SCHEME = "catbundle://"
    const val DIR_NAME = "local-bundles"
    private const val DEFAULT_NAME = "本地猫源"
    private val ID_RE = Regex("[a-fA-F0-9]{16,64}")

    data class Imported(val url: String, val displayName: String)

    data class Bundle(
        val dir: File,
        val index: File,
        val config: File?,
        val md5: String,
    )

    fun isUrl(url: String): Boolean =
        url.trim().substringBefore('#').startsWith(SCHEME, ignoreCase = true)

    fun url(id: String): String = "$SCHEME$id"

    fun idFromUrl(url: String): String? {
        val clean = url.trim().substringBefore('#').substringBefore('?')
        if (!clean.startsWith(SCHEME, ignoreCase = true)) return null
        return clean.substring(SCHEME.length).trim('/').takeIf { ID_RE.matches(it) }
    }

    /**
     * 从 zip 识别并导入猫源 bundle。不是猫源 zip（没有 index.js）时返回 null，
     * 由调用方继续尝试按普通订阅配置处理。
     */
    fun importZip(rootDir: File, bytes: ByteArray, displayName: String): Imported? {
        val entries = LocalZipReader.read(bytes)
        val indexEntry = entries
            .asSequence()
            .filter { it.name.substringAfterLast('/').equals("index.js", ignoreCase = true) }
            .minWithOrNull(compareBy({ depth(it.name) }, { it.name.length }, { it.name }))
            ?: return null
        val base = indexEntry.name.dropLast("index.js".length)
        val indexBytes = indexEntry.bytes
        if (indexBytes.size < 32) {
            throw IllegalArgumentException("猫源 index.js 内容为空")
        }
        val head = String(indexBytes, 0, minOf(indexBytes.size, 512), Charsets.UTF_8)
            .trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        if (head.isEmpty() || head.startsWith("<")) {
            throw IllegalArgumentException("猫源 index.js 不是有效的 JavaScript")
        }

        val md5 = md5Hex(indexBytes)
        entries.firstOrNull { it.name == base + "index.js.md5" }?.let { md5Entry ->
            val expected = String(md5Entry.bytes, Charsets.UTF_8)
                .removePrefix("\uFEFF")
                .trim()
                .lowercase()
            if (MD5_RE.matches(expected) && expected != md5) {
                throw IllegalArgumentException("猫源 index.js MD5 校验失败（期望 $expected，实际 $md5）")
            }
        }

        val id = sha256Hex(bytes).take(16)
        val bundlesRoot = File(rootDir, DIR_NAME).apply { mkdirs() }
        val target = File(bundlesRoot, id)
        val existingIndex = File(target, "index.js")
        if (existingIndex.isFile && runCatching { md5Hex(existingIndex.readBytes()) }.getOrNull() == md5) {
            return Imported(url(id), displayName.ifBlank { DEFAULT_NAME })
        }

        val tmp = File(bundlesRoot, ".tmp-$id-${System.nanoTime()}")
        try {
            if (!tmp.mkdirs()) throw IllegalStateException("无法创建本地猫源目录")
            val canonicalTmp = tmp.canonicalFile
            entries.forEach { entry ->
                if (!entry.name.startsWith(base)) return@forEach
                val relative = entry.name.removePrefix(base)
                if (relative.isBlank()) return@forEach
                val dest = File(canonicalTmp, relative).canonicalFile
                if (dest != canonicalTmp && !dest.path.startsWith(canonicalTmp.path + File.separator)) {
                    throw IllegalArgumentException("猫源压缩包包含非法路径：${entry.name}")
                }
                dest.parentFile?.mkdirs()
                dest.writeBytes(entry.bytes)
            }
            if (!File(canonicalTmp, "index.js").isFile) {
                throw IllegalArgumentException("猫源压缩包里没有 index.js")
            }
            if (target.exists()) target.deleteRecursively()
            if (!canonicalTmp.renameTo(target)) {
                canonicalTmp.copyRecursively(target, overwrite = true)
                canonicalTmp.deleteRecursively()
            }
        } catch (t: Throwable) {
            tmp.deleteRecursively()
            throw t
        }
        return Imported(url(id), displayName.ifBlank { DEFAULT_NAME })
    }

    fun load(rootDir: File, url: String): Bundle? {
        val id = idFromUrl(url) ?: return null
        val dir = File(rootDir, "$DIR_NAME/$id")
        val index = File(dir, "index.js")
        if (!index.isFile) return null
        val config = File(dir, "index.config.js").takeIf { it.isFile }
        return Bundle(dir, index, config, md5Hex(index.readBytes()))
    }

    fun delete(rootDir: File, url: String) {
        val id = idFromUrl(url) ?: return
        val dir = File(rootDir, DIR_NAME)
        val target = File(dir, id)
        val canonicalRoot = runCatching { dir.canonicalFile }.getOrNull() ?: return
        val canonicalTarget = runCatching { target.canonicalFile }.getOrNull() ?: return
        if (canonicalTarget.parentFile == canonicalRoot) {
            canonicalTarget.deleteRecursively()
        }
    }

    private fun depth(name: String): Int = name.count { it == '/' }

    private fun md5Hex(bytes: ByteArray): String = digestHex("MD5", bytes)

    private fun sha256Hex(bytes: ByteArray): String = digestHex("SHA-256", bytes)

    private fun digestHex(algorithm: String, bytes: ByteArray): String =
        MessageDigest.getInstance(algorithm).digest(bytes)
            .joinToString("") { "%02x".format(it.toInt() and 0xff) }

    private val MD5_RE = Regex("^[a-f0-9]{32}$")
}

/** zip 内的一条普通文件。路径统一成 Linux 分隔符，`..` / `__MACOSX` 在读取时过滤。 */
internal data class LocalZipEntry(val name: String, val bytes: ByteArray)

internal object LocalZipReader {

    const val MAX_ARCHIVE_BYTES = 64 * 1024 * 1024
    private const val MAX_TOTAL_BYTES = 256L * 1024 * 1024
    private const val MAX_ENTRY_BYTES = 128L * 1024 * 1024
    private const val MAX_ENTRIES = 4096

    fun isZip(bytes: ByteArray): Boolean {
        if (bytes.size < 4) return false
        if (bytes[0] != 'P'.code.toByte() || bytes[1] != 'K'.code.toByte()) return false
        return bytes[2] == 3.toByte() || bytes[2] == 5.toByte() || bytes[2] == 7.toByte()
    }

    fun read(bytes: ByteArray): List<LocalZipEntry> {
        if (bytes.size > MAX_ARCHIVE_BYTES) {
            throw IllegalArgumentException("压缩包过大（超过 ${MAX_ARCHIVE_BYTES / 1024 / 1024} MB）")
        }
        if (!isZip(bytes)) throw IllegalArgumentException("不是 zip 压缩包")
        val entries = LinkedHashMap<String, ByteArray>()
        var total = 0L
        var count = 0
        ZipInputStream(ByteArrayInputStream(bytes)).use { zip ->
            while (true) {
                val entry = zip.nextEntry ?: break
                if (entry.isDirectory) continue
                val name = normalizeName(entry.name) ?: continue
                count++
                if (count > MAX_ENTRIES) throw IllegalArgumentException("压缩包文件条目过多")
                val data = readEntry(zip)
                total += data.size
                if (total > MAX_TOTAL_BYTES) {
                    throw IllegalArgumentException("压缩包解压后过大（超过 ${MAX_TOTAL_BYTES / 1024 / 1024} MB）")
                }
                entries[name] = data
            }
        }
        return entries.map { LocalZipEntry(it.key, it.value) }
    }

    private fun normalizeName(raw: String?): String? {
        val normalized = raw?.replace('\\', '/')?.trimStart('/') ?: return null
        if (normalized.isBlank()) return null
        val parts = normalized.split('/').filter { it.isNotEmpty() }
        if (parts.isEmpty()) return null
        if (parts.any { it == ".." || it == "." }) return null
        if (parts.first().equals("__MACOSX", ignoreCase = true)) return null
        return parts.joinToString("/")
    }

    private fun readEntry(zip: ZipInputStream): ByteArray {
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(16 * 1024)
        var total = 0L
        while (true) {
            val read = zip.read(buffer)
            if (read < 0) break
            total += read
            if (total > MAX_ENTRY_BYTES) {
                throw IllegalArgumentException("压缩包内单个文件过大（超过 ${MAX_ENTRY_BYTES / 1024 / 1024} MB）")
            }
            out.write(buffer, 0, read)
        }
        return out.toByteArray()
    }
}

/** 从 TVBox / 影视仓订阅 zip 中挑出可能的配置文本条目（按路径深浅排序）。 */
object LocalZipSubscriptionCandidates {

    data class Candidate(val entryName: String, val bytes: ByteArray)

    private val BINARY_EXTENSIONS = setOf(
        "js", "mjs", "cjs", "md5", "png", "jpg", "jpeg", "webp", "gif", "ico",
        "so", "jar", "dex", "apk", "zip", "ttf", "woff", "woff2", "mp4", "mp3",
    )

    fun extract(bytes: ByteArray): List<Candidate> {
        if (!LocalZipReader.isZip(bytes)) return emptyList()
        val entries = runCatching { LocalZipReader.read(bytes) }.getOrElse { return emptyList() }
        return entries
            .asSequence()
            .filter { it.bytes.size <= LocalSubscriptionStore.MAX_BYTES }
            .filter { looksLikeConfig(it) }
            .sortedWith(compareBy({ it.name.count { ch -> ch == '/' } }, { it.name }))
            .map { Candidate(it.name, it.bytes) }
            .toList()
    }

    private fun looksLikeConfig(entry: LocalZipEntry): Boolean {
        val name = entry.name.lowercase()
        val ext = name.substringAfterLast('.', "")
        if (ext in BINARY_EXTENSIONS) return false
        if (ext in setOf("json", "txt", "conf", "bak", "cfg")) return true
        val head = String(entry.bytes, 0, minOf(entry.bytes.size, 512), Charsets.UTF_8)
            .removePrefix("\uFEFF")
            .trimStart(' ', '\t', '\r', '\n')
        return head.startsWith("{") || head.startsWith("[")
    }
}
