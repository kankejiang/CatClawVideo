package com.catclaw.video.data.push

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** 局域网推送网页提交的 URL / 线路参数规则。 */
class PushWebRulesTest {

    @Test
    fun `accepts http and https subscription links with ports and line markers`() {
        assertEquals(
            "https://example.com/tvbox.json",
            PushWebRules.normalizeHttpUrl("  https://example.com/tvbox.json  "),
        )
        assertEquals(
            "http://192.168.1.8:8080/tvbox.json#line=2",
            PushWebRules.normalizeHttpUrl("http://192.168.1.8:8080/tvbox.json#line=2"),
        )
        assertEquals(
            "https://example.com/tvbox.json?token=a%20b",
            PushWebRules.normalizeHttpUrl("https://example.com/tvbox.json?token=a%20b"),
        )
    }

    @Test
    fun `rejects blank malformed and non-http links`() {
        assertNull(PushWebRules.normalizeHttpUrl(""))
        assertNull(PushWebRules.normalizeHttpUrl("   "))
        assertNull(PushWebRules.normalizeHttpUrl("not a url"))
        assertNull(PushWebRules.normalizeHttpUrl("ftp://example.com/tvbox.json"))
        assertNull(PushWebRules.normalizeHttpUrl("file:///sdcard/tvbox.json"))
        assertNull(PushWebRules.normalizeHttpUrl("javascript:alert(1)"))
    }

    @Test
    fun `source qr opens the station push tab directly`() {
        assertEquals(
            "http://192.168.1.10:19978/push?tab=source",
            PushWebRules.sourcePageUrl("http://192.168.1.10:19978/push"),
        )
        assertEquals(
            "http://127.0.0.1:19978/push?token=x&tab=source",
            PushWebRules.sourcePageUrl("http://127.0.0.1:19978/push?token=x"),
        )
        assertEquals("", PushWebRules.sourcePageUrl("   "))
    }

    @Test
    fun `line index is optional but must be a non-negative number`() {
        assertNull(PushWebRules.parseLineIndex(null))
        assertNull(PushWebRules.parseLineIndex(""))
        assertNull(PushWebRules.parseLineIndex("abc"))
        assertNull(PushWebRules.parseLineIndex("-1"))
        assertEquals(0, PushWebRules.parseLineIndex("0"))
        assertEquals(12, PushWebRules.parseLineIndex(" 12 "))
    }

    @Test
    fun `qr address prefers wifi and avoids mobile or vpn interfaces`() {
        val names = listOf("rmnet_data0", "tun0", "eth0", "wlan0", "swlan0", "docker0")
        assertEquals(
            "wlan0",
            names.minByOrNull { PushWebRules.lanInterfacePriority(it) },
        )
        assertEquals(
            "eth0",
            listOf("rmnet_data0", "tun0", "eth0", "docker0").minByOrNull {
                PushWebRules.lanInterfacePriority(it)
            },
        )
        assertTrue(
            PushWebRules.lanInterfacePriority("wlan0") < PushWebRules.lanInterfacePriority("rmnet_data0")
        )
    }
}
