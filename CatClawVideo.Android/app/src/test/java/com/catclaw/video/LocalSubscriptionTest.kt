package com.catclaw.video

import com.catclaw.video.data.subscription.LocalSubscriptionStore
import com.catclaw.video.data.subscription.SubscriptionDecoder
import com.catclaw.video.data.subscription.TvBoxConfigParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.nio.file.Files
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

/** 源配置页「从本地导入订阅」：file:// 地址、私有目录副本与本地解码校验。 */
class LocalSubscriptionTest {

    private fun hex(bytes: ByteArray) = bytes.joinToString("") { "%02x".format(it) }

    private fun envelope(json: String, key: String = "1234567890123", iv: String = key): String {
        val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
        cipher.init(
            Cipher.ENCRYPT_MODE,
            SecretKeySpec(key.padEnd(16, '0').toByteArray(), "AES"),
            IvParameterSpec(iv.padEnd(16, '0').toByteArray()),
        )
        return hex("\$#$key#\$".toByteArray()) + hex(cipher.doFinal(json.toByteArray(Charsets.UTF_8))) + hex(iv.toByteArray())
    }

    private fun withTempDir(block: (File) -> Unit) {
        val dir = Files.createTempDirectory("catclaw-local-sub").toFile()
        try {
            block(dir)
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun `local urls with line markers map back to file paths`() {
        val url = "file:///data/user/0/com.catclaw.video.kt/files/subscriptions/local-a.json#line=2"
        assertTrue(LocalSubscriptionStore.isLocalUrl(url))
        assertFalse(LocalSubscriptionStore.isLocalUrl("https://example.com/tvbox.json"))
        assertEquals(
            "/data/user/0/com.catclaw.video.kt/files/subscriptions/local-a.json",
            LocalSubscriptionStore.localPath(url),
        )
        assertNull(LocalSubscriptionStore.localPath("https://example.com/tvbox.json"))
    }

    @Test
    fun `display name strips directories and extension`() {
        assertEquals("饭太硬", LocalSubscriptionStore.displayName("饭太硬.json"))
        assertEquals("tvbox", LocalSubscriptionStore.displayName("C:\\Downloads\\tvbox.bak"))
        assertEquals("本地订阅", LocalSubscriptionStore.displayName(""))
        assertEquals("本地订阅", LocalSubscriptionStore.displayName(null))
    }

    @Test
    fun `saved local file dedupes by content and round trips through fetchLocal`() = withTempDir { dir ->
        val json = """{"sites":[{"key":"a","name":"站点A","type":0,"api":"https://example.test/api"}]}"""
        val bytes = json.toByteArray(Charsets.UTF_8)
        val first = LocalSubscriptionStore.save(dir, bytes)
        val second = LocalSubscriptionStore.save(dir, bytes.copyOf())
        assertEquals(first, second)
        assertEquals("subscriptions", first.parentFile?.name)

        val url = LocalSubscriptionStore.toUrl(first)
        assertTrue(LocalSubscriptionStore.isLocalUrl(url))
        val path = LocalSubscriptionStore.localPath(url).orEmpty()
        assertEquals(first.absolutePath.replace('\\', '/'), path.replace('\\', '/'))

        val res = SubscriptionDecoder.fetchLocal(url)
        assertTrue(res is SubscriptionDecoder.Result.Ok)
        val parsed = TvBoxConfigParser.parse((res as SubscriptionDecoder.Result.Ok).text, "本地订阅", "", 0, 0)
        assertTrue(parsed is TvBoxConfigParser.LoadResult.Sites)
        assertEquals("站点A", (parsed as TvBoxConfigParser.LoadResult.Sites).sites.single().name)
    }

    @Test
    fun `decodeLocalBytes accepts comment header utf16 bom and sun json envelope`() {
        val json = """{"sites":[{"key":"a","name":"站点A","type":0,"api":"https://example.test/api"}]}"""

        val commented = SubscriptionDecoder.decodeLocalBytes("// 饭太硬\n$json".toByteArray())
        assertTrue(commented is SubscriptionDecoder.Result.Ok && commented.text.contains("站点A"))

        // Windows 记事本「Unicode」= UTF-16LE + BOM
        val bom = byteArrayOf(0xFF.toByte(), 0xFE.toByte())
        val utf16 = SubscriptionDecoder.decodeLocalBytes(bom + json.toByteArray(Charsets.UTF_16LE))
        assertTrue(utf16 is SubscriptionDecoder.Result.Ok && utf16.text.contains("站点A"))

        val envelope = SubscriptionDecoder.decodeLocalBytes(envelope(json).toByteArray())
        assertEquals(json, (envelope as SubscriptionDecoder.Result.Ok).text)
    }

    @Test
    fun `fetchLocal rejects non subscription content and missing files`() = withTempDir { dir ->
        val bad = File(dir, "bad.txt").apply { writeText("<html>not json</html>") }
        assertTrue(SubscriptionDecoder.fetchLocal(LocalSubscriptionStore.toUrl(bad)) is SubscriptionDecoder.Result.Fail)

        val png = File(dir, "fake.png").apply {
            writeBytes(byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 1, 2, 3, 4))
        }
        assertTrue(SubscriptionDecoder.fetchLocal(LocalSubscriptionStore.toUrl(png)) is SubscriptionDecoder.Result.Fail)

        val missing = SubscriptionDecoder.fetchLocal(LocalSubscriptionStore.toUrl(File(dir, "missing.json")))
        assertTrue(missing is SubscriptionDecoder.Result.Fail && missing.message.contains("不存在"))
    }

    @Test
    fun `deleteOwnedCopy removes only copies inside subscriptions dir`() = withTempDir { dir ->
        val saved = LocalSubscriptionStore.save(dir, """{"sites":[]}""".toByteArray())
        val outside = File(dir, "original.json").apply { writeText("{}") }

        LocalSubscriptionStore.deleteOwnedCopy(dir, LocalSubscriptionStore.toUrl(outside))
        assertTrue(outside.exists())

        // 带 #line=N 的本地地址也要能定位到同一个副本
        LocalSubscriptionStore.deleteOwnedCopy(dir, LocalSubscriptionStore.toUrl(saved) + "#line=1")
        assertFalse(saved.exists())
    }
}