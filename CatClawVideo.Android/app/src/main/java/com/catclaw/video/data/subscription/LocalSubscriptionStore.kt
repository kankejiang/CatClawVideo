package com.catclaw.video.data.subscription

import java.io.File
import java.security.MessageDigest

/** 本地导入成功后返回的订阅地址（`file://…`）与建议显示名。 */
data class LocalImportedSubscription(
    val url: String,
    val displayName: String,
    val kind: LocalImportKind = LocalImportKind.Subscription,
)

/** 本地导入的类型：普通订阅配置、本地猫源 bundle（zip），或独立 Python 爬虫。 */
enum class LocalImportKind { Subscription, CatBundle, PythonSource }

/**
 * 本地导入的订阅文件。
 *
 * <p>系统文件选择器给的 `content://` 地址只在本次授权内可读，重启后不能再用；
 * 所以导入时把原始字节复制到应用私有目录 `files/subscriptions/`，订阅地址记作
 * `file://<绝对路径>`，和网络订阅一样参与「已保存的订阅」、`#line=N` 选线与启动恢复。
 * 文件名用内容 SHA-256 前 16 位，同一份文件重复导入复用同一个地址，不会产生重复条目。</p>
 */
object LocalSubscriptionStore {

    const val DIR_NAME = "subscriptions"
    const val MAX_BYTES = 8 * 1024 * 1024
    /** 本地导入允许读取的原始文件上限（猫源 zip 往往比订阅 json 大）。 */
    const val MAX_IMPORT_BYTES = 64 * 1024 * 1024

    private const val SCHEME = "file://"
    private const val DEFAULT_NAME = "本地订阅"

    fun isLocalUrl(url: String): Boolean = url.trim().startsWith(SCHEME, ignoreCase = true)

    /** 本地订阅地址 → 本地文件路径；不是 `file://` 地址返回 null。会先剥掉 `#line=N`。 */
    fun localPath(url: String): String? {
        val clean = SubscriptionRef.parse(url).url
        if (!isLocalUrl(clean)) return null
        val viaUri = runCatching { java.net.URI(clean).path }.getOrNull()?.takeIf { it.isNotBlank() }
        if (viaUri != null) {
            // Windows 盘符路径（file:///C:/…）在 JVM 下 URI.path 是 /C:/…，去掉前导斜杠才能 File 访问（单测跑在 Windows）
            if (viaUri.length >= 3 && viaUri[0] == '/' && viaUri[1].isLetter() && viaUri[2] == ':') {
                return viaUri.substring(1)
            }
            return viaUri
        }
        return clean.substring(SCHEME.length).takeIf { it.isNotBlank() }
    }

    fun localFile(url: String): File? = localPath(url)?.let { File(it) }

    fun toUrl(file: File): String {
        val normalized = file.absolutePath.replace('\\', '/')
        return if (normalized.startsWith("/")) "$SCHEME$normalized" else "$SCHEME/$normalized"
    }

    /**
     * 建议的订阅名称：取文件名去掉目录与扩展名（`饭太硬.json` → `饭太硬`），空名回退「本地订阅」。
     */
    fun displayName(fileName: String?): String {
        val base = fileName.orEmpty().substringAfterLast('/').substringAfterLast('\\').trim()
        if (base.isEmpty()) return DEFAULT_NAME
        val dot = base.lastIndexOf('.')
        val stem = if (dot > 0) base.substring(0, dot) else base
        return stem.trim().take(60).ifEmpty { base.take(60) }.ifEmpty { DEFAULT_NAME }
    }

    /** 原始字节的 SHA-256（小写 hex）。 */
    fun sha256Hex(bytes: ByteArray): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes)
        return digest.joinToString("") { "%02x".format(it.toInt() and 0xff) }
    }

    /**
     * 把导入的字节保存到 `rootDir/subscriptions/local-<内容哈希>.json`。
     * 同一份内容已经存在时直接复用，不重复写盘。
     */
    fun save(rootDir: File, bytes: ByteArray): File {
        val dir = File(rootDir, DIR_NAME)
        if (!dir.isDirectory && !dir.mkdirs()) {
            throw IllegalStateException("无法创建订阅目录")
        }
        val file = File(dir, "local-${sha256Hex(bytes).take(16)}.json")
        if (!file.isFile || file.length() != bytes.size.toLong()) {
            file.writeBytes(bytes)
        }
        return file
    }

    /** 只删除 `rootDir/subscriptions/` 里由导入生成的副本，绝不碰用户目录里的原文件。 */
    fun deleteOwnedCopy(rootDir: File, url: String) {
        val file = localFile(url) ?: return
        val ownedDir = runCatching { File(rootDir, DIR_NAME).canonicalFile }.getOrNull() ?: return
        val target = runCatching { file.canonicalFile }.getOrNull() ?: return
        if (target.parentFile == ownedDir) {
            runCatching { target.delete() }
        }
    }
}
