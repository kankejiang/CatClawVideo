package com.catclaw.video

import com.catclaw.video.data.subscription.SubscriptionDecoder
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.subscription.TvBoxConfigParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

/** sun.json / 9877 系列：`$#key#$ + AES-CBC + iv` 整体 hex 订阅信封。 */
class SubscriptionEnvelopeTest {
    private fun hex(bytes: ByteArray) = bytes.joinToString("") { "%02x".format(it) }

    private fun envelope(json: String, key: String = "1234567890123", iv: String = key): String {
        val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
        cipher.init(
            Cipher.ENCRYPT_MODE,
            SecretKeySpec(key.padEnd(16, '0').toByteArray(), "AES"),
            IvParameterSpec(iv.padEnd(16, '0').toByteArray()),
        )
        val encrypted = cipher.doFinal(json.toByteArray(Charsets.UTF_8))
        return hex("\$#$key#\$".toByteArray()) + hex(encrypted) + hex(iv.toByteArray())
    }

    @Test
    fun `decodes hex wrapped AES envelope from sun json`() {
        val json = """{"spider":"./spider.png;md5;x","sites":[{"key":"豆瓣","name":"豆瓣 • 首页","type":3,"api":"csp_Douban"}]}"""
        assertEquals(json, SubscriptionDecoder.decodeHexEnvelope(envelope(json)))
    }

    @Test
    fun `rejects plain json and malformed envelopes`() {
        assertNull(SubscriptionDecoder.decodeHexEnvelope("""{"sites":[]}"""))
        assertNull(SubscriptionDecoder.decodeHexEnvelope("2423deadbeef"))
        val valid = envelope("""{"sites":[]}""")
        assertNull(SubscriptionDecoder.decodeHexEnvelope(valid.dropLast(2)))
        assertNull(SubscriptionDecoder.decodeHexEnvelope("zz" + valid.drop(2)))
    }

    @Test
    fun `node cat config sites are classified as playable node routes`() {
        val json = """{"sites":[{"key":"cy_douban","name":"初忆┃豆瓣荐片","type":3,"api":"/spider/cy_douban/3","searchable":0}]}"""
        val parsed = TvBoxConfigParser.parse(json, "cat", "https://example.test/cat/") as TvBoxConfigParser.LoadResult.Sites
        val site = parsed.sites.single()
        assertEquals(SpiderKind.NODE, site.spiderKind)
        assertEquals(null, site.statusNote)
        assertEquals(false, site.declaredSearch)
    }
}
