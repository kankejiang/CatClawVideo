package com.catclaw.video.ui

import com.catclaw.video.data.live.EpgItem
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 直播页改版的纯逻辑自测（不依赖设备 / 模拟器）：
 * 布局形态选择、频道徽标拆分与配色、节目单窗口。
 */
class LiveVisualsTest {

    // ---------- 布局形态：手机竖屏 / 横屏手机 / 电视 / 窄横屏回退 ----------

    @Test
    fun `portrait phone always uses phone layout`() {
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(411f, 914f, landscape = false))
        // 竖屏平板：也是单列滚动，只是频道卡列数变多
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(800f, 1280f, landscape = false))
        // 竖屏电视（异常上报）也放不下三栏
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(540f, 960f, landscape = false))
    }

    @Test
    fun `wide landscape phone uses tv layout and narrow one falls back`() {
        // 20:9 手机横屏（约 914×411dp）：能放下三栏
        assertEquals(LiveLayoutMode.TV, liveLayoutMode(914f, 411f, landscape = true))
        // 780dp 是临界值：刚好能放三栏
        assertEquals(LiveLayoutMode.TV, liveLayoutMode(780f, 420f, landscape = true))
        // 16:9 老手机横屏（约 780×360dp）：三栏会被压扁 → 回退单列滚动
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(700f, 393f, landscape = true))
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(640f, 360f, landscape = true))
    }

    @Test
    fun `tv resolutions use three panes and ultra narrow ones fall back safely`() {
        // 1080p @ xhdpi → 960×540dp
        assertEquals(LiveLayoutMode.TV, liveLayoutMode(960f, 540f, landscape = true))
        // 800×480dp 的老电视：三栏仍能放下（中栏 348dp → 舞台约 196dp 高）
        assertEquals(LiveLayoutMode.TV, liveLayoutMode(800f, 480f, landscape = true))
        // 1080p @ mdpi → 1920×1080dp（超宽，TV 内容会做最大宽度收口）
        assertEquals(LiveLayoutMode.TV, liveLayoutMode(1920f, 1080f, landscape = true))
        // 极窄电视（720p 按 mdpi 上报只有 640dp 宽）：回退单列滚动而不是把舞台压爆
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(640f, 360f, landscape = true))
        // 分屏 / 极小高度：不硬上三栏
        assertEquals(LiveLayoutMode.PHONE, liveLayoutMode(960f, 300f, landscape = true))
    }

    @Test
    fun `landscape tablet uses tv layout`() {
        assertEquals(LiveLayoutMode.TV, liveLayoutMode(1280f, 800f, landscape = true))
    }

    // ---------- 列宽 / 列数：不同宽度不溢出 ----------

    @Test
    fun `grid columns scale with available width`() {
        assertEquals(2, liveGridColumns(288f))   // 320dp 小手机
        assertEquals(2, liveGridColumns(411f))   // 常见手机
        assertEquals(2, liveGridColumns(560f))
        assertEquals(3, liveGridColumns(600f))   // 竖屏平板
        assertEquals(3, liveGridColumns(800f))
        assertEquals(4, liveGridColumns(940f))   // 大平板
    }

    @Test
    fun `tv rail and epg widths stay within sane bounds`() {
        // 800dp 宽的老电视：频道栏不小于 220、节目单不小于 172，中栏仍剩 ~348dp
        assertEquals(220f, liveTvRailWidth(800f), 0.01f)
        assertEquals(172f, liveTvEpgWidth(800f), 0.01f)
        val center800 = 800f - 32f - liveTvRailWidth(800f) - liveTvEpgWidth(800f) - 28f
        assertTrue("800dp 宽中栏至少 330dp，实际 $center800", center800 >= 330f)

        // 960dp（1080p @ xhdpi）
        assertEquals(259.2f, liveTvRailWidth(960f), 0.01f)
        assertEquals(192f, liveTvEpgWidth(960f), 0.01f)

        // 1280dp 与 1920dp：上限收口，不会把频道栏拉得离谱
        assertEquals(320f, liveTvRailWidth(1280f), 0.01f)
        assertEquals(320f, liveTvRailWidth(1920f), 0.01f)
        assertEquals(256f, liveTvEpgWidth(1280f), 0.01f)
        assertEquals(280f, liveTvEpgWidth(1920f), 0.01f)

        // 853dp 横屏手机：频道栏 230.31、节目单 172 → 中栏仍 ≥ 390dp
        val center853 = 853f - 32f - liveTvRailWidth(853f) - liveTvEpgWidth(853f) - 28f
        assertTrue("853dp 宽中栏至少 390dp，实际 $center853", center853 >= 390f)
    }

    // ---------- 频道徽标 ----------

    @Test
    fun `cctv names map to compact number emblems`() {
        liveEmblemSpec("CCTV-1 综合", "央视").let {
            assertEquals("CCTV", it.top)
            assertEquals("1", it.main)
            assertEquals(TONE_CCTV_RED, it.toneIndex)
        }
        liveEmblemSpec("CCTV-5+ 体育赛事", "央视").let {
            assertEquals("CCTV", it.top)
            assertEquals("5+", it.main)
            assertEquals(TONE_ORANGE, it.toneIndex)
        }
        liveEmblemSpec("CCTV-13 新闻", "央视").let {
            assertEquals("CCTV", it.top)
            assertEquals("13", it.main)
        }
        liveEmblemSpec("CCTV-2 财经", "央视").let {
            assertEquals("2", it.main)
            assertEquals(TONE_AMBER, it.toneIndex)
        }
        liveEmblemSpec("CCTV-6 电影", "央视").let {
            assertEquals("6", it.main)
            assertEquals(TONE_CRIMSON, it.toneIndex)
        }
        liveEmblemSpec("CCTV-14 少儿", "央视").let {
            assertEquals("14", it.main)
            assertEquals(TONE_ROSE, it.toneIndex)
        }
    }

    @Test
    fun `cgtn cctv news cetv and plain channels get sensible emblems`() {
        liveEmblemSpec("CGTN", "央视").let {
            assertEquals("CGTN", it.top)
            assertEquals("NEWS", it.main)
            assertEquals(TONE_CGTN, it.toneIndex)
        }
        liveEmblemSpec("CGTN 纪录", "央视").let {
            assertEquals("CGTN", it.top)
            assertEquals("纪录", it.main)
            assertEquals(TONE_CGTN_DOC, it.toneIndex)
        }
        liveEmblemSpec("央视新闻", "央视").let {
            assertEquals("CCTV", it.top)
            assertEquals("新闻", it.main)
            assertEquals(TONE_CCTV_RED, it.toneIndex)
        }
        liveEmblemSpec("央视财经", "央视").let {
            assertEquals("CCTV", it.top)
            assertEquals("财经", it.main)
            assertEquals(TONE_AMBER, it.toneIndex)
        }
        liveEmblemSpec("CETV-1 中国教育", "其他").let {
            assertEquals("CETV", it.top)
            assertEquals("1", it.main)
            assertEquals(TONE_TEAL, it.toneIndex)
        }
        liveEmblemSpec("频道 1", "未分组").let {
            assertEquals("CH", it.top)
            assertEquals("1", it.main)
        }
    }

    @Test
    fun `satellite names keep 2-3 char emblems and a stable tone`() {
        liveEmblemSpec("湖南卫视", "卫视").let {
            assertNull(it.top)
            assertEquals("湖南", it.main)
            assertEquals(TONE_ORANGE, it.toneIndex)
        }
        liveEmblemSpec("浙江卫视", "卫视").let {
            assertEquals("浙江", it.main)
            assertEquals(TONE_BLUE, it.toneIndex)
        }
        liveEmblemSpec("黑龙江卫视", "卫视").let {
            assertEquals("黑龙江", it.main)
            assertTrue(it.main.length <= 3)
        }
        liveEmblemSpec("内蒙古卫视", "卫视").let { assertEquals("内蒙古", it.main) }
        liveEmblemSpec("凤凰卫视中文台", "卫视").let {
            assertEquals("凤凰", it.main)
            assertTrue(it.main.length <= 3)
        }
        // 同一个名字多次取色必须稳定；不同卫视要有多样性
        assertEquals(liveEmblemSpec("四川卫视", "卫视").toneIndex, liveEmblemSpec("四川卫视", "卫视").toneIndex)
        val tones = listOf("四川卫视", "天津卫视", "重庆卫视", "河北卫视", "辽宁卫视", "吉林卫视", "江西卫视")
            .map { liveEmblemSpec(it, "卫视").toneIndex }
            .toSet()
        assertTrue("不同卫视频道应有多样色相，实际 $tones", tones.size >= 3)
    }

    @Test
    fun `emblem main text never exceeds three characters`() {
        val names = listOf(
            "CCTV-1 综合", "CCTV-5+ 体育赛事", "CCTV-10 科教", "CGTN", "CGTN 纪录", "央视新闻",
            "湖南卫视", "黑龙江卫视", "内蒙古卫视", "CETV-1 中国教育", "凤凰卫视中文台",
            "东南卫视", "深圳卫视", "频道 12", "CCTV-17 农业农村",
        )
        names.forEach { name ->
            val spec = liveEmblemSpec(name, "卫视")
            // 中文台名最多 3 字；CGTN 的 NEWS 是 4 个拉丁字母，属于预期
            val maxLen = if (spec.main.all { it.code < 128 }) 4 else 3
            assertTrue("$name 的徽标主字过长：${spec.main}", spec.main.length in 1..maxLen)
            assertTrue("$name 的主题色越界：${spec.toneIndex}", spec.toneIndex in 0..15)
        }
    }

    // ---------- 节目单窗口 ----------

    private fun epg(startHour: Int, endHour: Int, title: String): EpgItem =
        EpgItem(
            title = title,
            startMs = startHour * 3_600_000L,
            endMs = endHour * 3_600_000L,
        )

    private val dayItems = listOf(
        epg(18, 19, "18 档"),
        epg(19, 20, "19 档"),
        epg(20, 21, "20 档"),
        epg(21, 22, "21 档"),
        epg(22, 23, "22 档"),
        epg(23, 24, "23 档"),
    )

    @Test
    fun `epg window centers on live programme`() {
        val now = 20 * 3_600_000L + 30 * 60_000L // 20:30
        val window = liveEpgWindow(dayItems, now, past = 2, future = 4)
        assertEquals(listOf("18 档", "19 档", "20 档", "21 档", "22 档", "23 档"), window.map { it.title })
        assertEquals(6, window.size)
    }

    @Test
    fun `epg window trims early history and keeps upcoming items`() {
        val items = listOf(epg(15, 16, "15 档"), epg(16, 17, "16 档")) + dayItems
        val now = 20 * 3_600_000L + 30 * 60_000L
        val window = liveEpgWindow(items, now, past = 2, future = 2)
        assertEquals(listOf("18 档", "19 档", "20 档", "21 档", "22 档"), window.map { it.title })
    }

    @Test
    fun `epg window anchors on next item when nothing is live`() {
        val items = listOf(epg(21, 22, "21 档"), epg(22, 23, "22 档"), epg(23, 24, "23 档"))
        val now = 20 * 3_600_000L // 20:00，尚未开播
        val window = liveEpgWindow(items, now, past = 1, future = 2)
        assertEquals(listOf("21 档", "22 档", "23 档"), window.map { it.title })
    }

    @Test
    fun `empty epg and now-next are safe`() {
        assertTrue(liveEpgWindow(emptyList(), 0L).isEmpty())
        val nowNext = liveNowNext(emptyList(), 0L)
        assertNull(nowNext.current)
        assertNull(nowNext.next)
    }

    @Test
    fun `now-next finds current and following programme`() {
        val now = 20 * 3_600_000L + 15 * 60_000L // 20:15
        val nowNext = liveNowNext(dayItems, now)
        assertEquals("20 档", nowNext.current?.title)
        assertEquals("21 档", nowNext.next?.title)

        // 当前没有正在播出：退化成下一档未开始
        val before = liveNowNext(dayItems, 17 * 3_600_000L)
        assertNull(before.current)
        assertEquals("18 档", before.next?.title)

        // 最后一档之后没有 next
        val after = liveNowNext(dayItems, 25 * 3_600_000L)
        assertNull(after.current)
        assertNull(after.next)
    }

    // ---------- 日期条文案 ----------

    @Test
    fun `day labels keep the familiar 今天昨天明天`() {
        val now = 20 * 3_600_000L
        assertEquals("今天", formatLiveDayLabel(0, now))
        assertEquals("昨天", formatLiveDayLabel(-1, now))
        assertEquals("明天", formatLiveDayLabel(1, now))
        // 更远的日期是 MM-dd
        assertTrue(Regex("^\\d{2}-\\d{2}$").matches(formatLiveDayLabel(3, now)))
        val title = formatLiveDateTitle(0, now)
        assertTrue("日期标题应包含月日与星期：$title", title.contains("月") && title.contains("·"))
    }
}
