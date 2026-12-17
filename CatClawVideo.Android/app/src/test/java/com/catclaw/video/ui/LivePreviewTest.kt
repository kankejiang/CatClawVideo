package com.catclaw.video.ui

import org.junit.Assert.assertFalse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 列表舞台静音预览 → 播放页的交接判定。
 * 真正的 ExoPlayer 复用 / 静音转有声 / 首帧显示无法在 JVM 单测里覆盖，需真机走查。
 */
class LivePreviewTest {

    @Test
    fun `same live url is eligible for handoff`() {
        assertTrue(
            livePreviewHandoffEligible(
                previewUrl = "http://a.example/live.m3u8",
                targetUrl = "http://a.example/live.m3u8",
                failed = false,
                playerError = false,
            ),
        )
    }

    @Test
    fun `different live url is never handed off`() {
        assertFalse(
            livePreviewHandoffEligible(
                previewUrl = "http://a.example/live.m3u8",
                targetUrl = "http://b.example/live.m3u8",
                failed = false,
                playerError = false,
            ),
        )
    }

    @Test
    fun `failed preview is not handed off`() {
        assertFalse(
            livePreviewHandoffEligible(
                previewUrl = "http://a.example/live.m3u8",
                targetUrl = "http://a.example/live.m3u8",
                failed = true,
                playerError = false,
            ),
        )
    }

    @Test
    fun `preview player with an error is not handed off`() {
        assertFalse(
            livePreviewHandoffEligible(
                previewUrl = "http://a.example/live.m3u8",
                targetUrl = "http://a.example/live.m3u8",
                failed = false,
                playerError = true,
            ),
        )
    }

    @Test
    fun `missing preview or target url is not handed off`() {
        assertFalse(livePreviewHandoffEligible(null, "http://a.example/live.m3u8", false, false))
        assertFalse(livePreviewHandoffEligible("http://a.example/live.m3u8", null, false, false))
        assertFalse(livePreviewHandoffEligible(null, null, false, false))
        assertFalse(livePreviewHandoffEligible("", "", false, false))
    }

    @Test
    fun `initial source follows the selected line of a duplicate channel`() {
        val channels = listOf(
            liveChannel("东方卫视", "卫视", "http://a.example/east-1.m3u8"),
            liveChannel("东方卫视", "卫视", "http://b.example/east-2.m3u8"),
            liveChannel("东南卫视", "卫视", "http://c.example/southeast.m3u8"),
        )
        val entries = buildLiveEntries(channels)
        assertEquals(0, liveInitialSourceIndex(entries, 0, channels[0].url))
        assertEquals(1, liveInitialSourceIndex(entries, 0, channels[1].url))
        // 选中的是第二个逻辑频道，不应被同名频道线路影响
        assertEquals(0, liveInitialSourceIndex(entries, 1, channels[2].url))
    }

    @Test
    fun `initial source falls back to first line when url is unknown`() {
        val entries = buildLiveEntries(
            listOf(liveChannel("东方卫视", "卫视", "http://a.example/east.m3u8")),
        )
        assertEquals(0, liveInitialSourceIndex(entries, 0, "http://unknown.example/x.m3u8"))
        assertEquals(0, liveInitialSourceIndex(entries, 99, "http://a.example/east.m3u8"))
    }

    private fun liveChannel(name: String, group: String, url: String): LiveChannel =
        LiveChannel(name = name, group = group, logo = null, url = url)
}
