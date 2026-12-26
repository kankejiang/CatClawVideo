package com.catclaw.video

import com.catclaw.video.data.subscription.LocalCatBundleStore
import com.catclaw.video.data.subscription.LocalZipImportResult
import com.catclaw.video.data.subscription.LocalZipImporter
import com.catclaw.video.data.subscription.LocalZipSubscriptionCandidates
import com.catclaw.video.data.subscription.ZipImportLimits
import com.catclaw.video.data.subscription.ZipImportTooLargeException
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.file.Files
import java.security.MessageDigest
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

class LocalCatBundleTest {

    @Test
    fun importsNestedCatBundleAndLoadsIt() {
        val root = Files.createTempDirectory("catbundle-test").toFile()
        try {
            val index = "module.exports = { start() {} };".toByteArray()
            val config = "exports.site = {};".toByteArray()
            val archive = zip(
                "彩豆猫源本地包/index.js" to index,
                "彩豆猫源本地包/index.js.md5" to md5(index).toByteArray(),
                "彩豆猫源本地包/index.config.js" to config,
            )

            val imported = LocalCatBundleStore.importZip(root, archive, "彩豆猫源本地包")
            assertNotNull(imported)
            assertEquals("彩豆猫源本地包", imported!!.displayName)
            assertNotNull(LocalCatBundleStore.idFromUrl(imported.url))

            val loaded = LocalCatBundleStore.load(root, imported.url)
            assertNotNull(loaded)
            assertEquals(md5(index), loaded!!.md5)
            assertArrayEquals(index, loaded.index.readBytes())
            assertNotNull(loaded.config)
            assertArrayEquals(config, loaded.config!!.readBytes())

            // 同一份 zip 再次导入复用同一个地址和目录
            val again = LocalCatBundleStore.importZip(root, archive.copyOf(), "彩豆猫源本地包")
            assertEquals(imported.url, again?.url)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun nonCatZipDoesNotCreateBundle() {
        val root = Files.createTempDirectory("catbundle-test").toFile()
        try {
            val archive = zip("config.json" to """{"sites":[]}""".toByteArray())
            assertNull(LocalCatBundleStore.importZip(root, archive, "普通订阅"))
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun rejectsMismatchedIndexMd5() {
        val root = Files.createTempDirectory("catbundle-test").toFile()
        try {
            val archive = zip(
                "bundle/index.js" to "module.exports = {};".toByteArray(),
                "bundle/index.js.md5" to "00000000000000000000000000000000".toByteArray(),
            )
            assertThrows(IllegalArgumentException::class.java) {
                LocalCatBundleStore.importZip(root, archive, "坏猫源")
            }
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun ignoresPathTraversalEntries() {
        val root = Files.createTempDirectory("catbundle-test").toFile()
        try {
            val archive = zip(
                "bundle/index.js" to "module.exports = { start(/* test */) {} };".toByteArray(),
                "bundle/../evil.js" to "bad".toByteArray(),
            )
            val imported = LocalCatBundleStore.importZip(root, archive, "安全测试")
            assertNotNull(imported)
            assertFalse(File(root.parentFile, "evil.js").exists())
            assertNotNull(LocalCatBundleStore.load(root, imported!!.url))
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun extractsSubscriptionCandidateFromZip() {
        val json = """{"sites":[{"key":"demo","name":"示例","type":0,"api":"https://example.com/api.php/provide/vod/"}]}"""
            .toByteArray()
        val archive = zip(
            "readme.md" to "not a config".toByteArray(),
            "订阅/config.json" to json,
            "订阅/logo.png" to byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47),
        )
        val candidates = LocalZipSubscriptionCandidates.extract(archive)
        assertEquals(1, candidates.size)
        assertEquals("订阅/config.json", candidates.single().entryName)
        assertArrayEquals(json, candidates.single().bytes)
    }

    @Test
    fun streamingImporterSkipsLargeResourceButKeepsIndex() {
        val root = Files.createTempDirectory("catbundle-stream").toFile()
        try {
            val index = "module.exports = { start() {} };".toByteArray()
            val archive = zip(
                "bundle/index.js" to index,
                "bundle/assets/huge.bin" to ByteArray(512 * 1024) { 7 },
            )
            val result = LocalZipImporter.import(
                rootDir = root,
                bytes = archive,
                displayName = "流式猫源",
                limits = ZipImportLimits(
                    maxArchiveBytes = 2L * 1024 * 1024,
                    maxTotalBytes = 2L * 1024 * 1024,
                    maxEntryBytes = 512L * 1024,
                    resourceSkipBytes = 16L * 1024,
                    maxEntries = 64,
                ),
            )
            val cat = result as LocalZipImportResult.CatBundle
            val loaded = LocalCatBundleStore.load(root, cat.imported.url)
            assertNotNull(loaded)
            assertArrayEquals(index, loaded!!.index.readBytes())
            assertFalse(File(loaded.dir, "assets/huge.bin").exists())
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun streamingImporterReturnsTvBoxCandidatesInOnePass() {
        val root = Files.createTempDirectory("catbundle-stream").toFile()
        try {
            val json = """{"sites":[{"key":"demo","name":"示例","type":0,"api":"https://example.com/"}]}"""
                .toByteArray()
            val archive = zip(
                "订阅/config.json" to json,
                "订阅/assets.bin" to ByteArray(256 * 1024) { 3 },
            )
            val result = LocalZipImporter.import(
                rootDir = root,
                bytes = archive,
                displayName = "TVBox",
                limits = ZipImportLimits(
                    maxArchiveBytes = 2L * 1024 * 1024,
                    maxTotalBytes = 2L * 1024 * 1024,
                    maxEntryBytes = 512L * 1024,
                    resourceSkipBytes = 16L * 1024,
                    maxEntries = 64,
                ),
            )
            val subscriptions = result as LocalZipImportResult.Subscription
            assertEquals(1, subscriptions.candidates.size)
            assertEquals("订阅/config.json", subscriptions.candidates.single().entryName)
            assertArrayEquals(json, subscriptions.candidates.single().bytes)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test
    fun streamingImporterRejectsOversizedNonResourceEntry() {
        val root = Files.createTempDirectory("catbundle-stream").toFile()
        try {
            val archive = zip("bundle/big.js" to ByteArray(64 * 1024) { 1 })
            assertThrows(ZipImportTooLargeException::class.java) {
                LocalZipImporter.import(
                    rootDir = root,
                    bytes = archive,
                    displayName = "过大文件",
                    limits = ZipImportLimits(
                        maxArchiveBytes = 2L * 1024 * 1024,
                        maxTotalBytes = 2L * 1024 * 1024,
                        maxEntryBytes = 16L * 1024,
                        resourceSkipBytes = 8L * 1024,
                        maxEntries = 64,
                    ),
                )
            }
        } finally {
            root.deleteRecursively()
        }
    }

    private fun zip(vararg files: Pair<String, ByteArray>): ByteArray {
        val out = ByteArrayOutputStream()
        ZipOutputStream(out).use { zip ->
            files.forEach { (name, bytes) ->
                zip.putNextEntry(ZipEntry(name).apply { time = 0L })
                zip.write(bytes)
                zip.closeEntry()
            }
        }
        return out.toByteArray()
    }

    private fun md5(bytes: ByteArray): String =
        MessageDigest.getInstance("MD5").digest(bytes)
            .joinToString("") { "%02x".format(it.toInt() and 0xff) }
}
