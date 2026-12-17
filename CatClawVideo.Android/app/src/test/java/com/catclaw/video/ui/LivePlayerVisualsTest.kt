package com.catclaw.video.ui

import com.catclaw.video.data.live.EpgItem
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 新版直播播放页的纯逻辑自测（不依赖设备 / 模拟器）：
 * 节目卡（正在播出 / 回看 / 加载 / 暂无）、只读进度、后续节目、线路 / 频道号、
 * 分辨率 / 网速格式化、状态 pill 优先级、超时秒数与面板标题。
 */
class LivePlayerVisualsTest {

    private val minute = 60_000L
    private val now = 1_800_000_000_000L

    private fun ch(
        name: String,
        group: String,
        url: String,
        catchupSource: String? = null,
        catchupDays: Int = 0,
    ) = LiveChannel(
        name = name,
        group = group,
        logo = null,
        url = url,
        catchupSource = catchupSource,
        catchupDays = catchupDays,
    )

    private fun liveProgram(nowMs: Long = now): EpgItem = EpgItem("黄金档剧场", nowMs - 36 * minute, nowMs + 18 * minute)

    private fun nextProgram(nowMs: Long = now): EpgItem = EpgItem("晚间新闻", nowMs + 18 * minute, nowMs + 48 * minute)

    private fun laterProgram(nowMs: Long = now): EpgItem = EpgItem("焦点访谈", nowMs + 48 * minute, nowMs + 63 * minute)

    private fun todayEpg(nowMs: Long = now): List<EpgItem> = listOf(
        EpgItem("朝闻天下", nowMs - 8 * 60 * minute, nowMs - 6 * 60 * minute),
        EpgItem("今日说法", nowMs - 4 * 60 * minute, nowMs - 3 * 60 * minute),
        liveProgram(nowMs),
        nextProgram(nowMs),
        laterProgram(nowMs),
    )

    // ---------- 逻辑频道合并 ----------

    @Test
    fun `same group and name merge into one channel with multiple sources`() {
        val entries = buildLiveEntries(
            listOf(
                ch("CCTV-1 综合", "央视", "http://a/1.m3u8"),
                ch("CCTV-2 财经", "央视", "http://a/2.m3u8"),
                ch("CCTV-1 综合", "央视", "http://b/1.m3u8"),
            ),
        )
        assertEquals(2, entries.size)
        assertEquals("CCTV-1 综合", entries[0].name)
        assertEquals(2, entries[0].sources.size)
        assertEquals("http://b/1.m3u8", entries[0].sources[1].url)
        assertEquals("央视#CCTV-1 综合", entries[0].favoriteKey)
    }

    @Test
    fun `same name in different groups stays separate`() {
        val entries = buildLiveEntries(
            listOf(
                ch("综合", "央视", "http://a/1.m3u8"),
                ch("综合", "卫视", "http://b/1.m3u8"),
            ),
        )
        assertEquals(2, entries.size)
        assertTrue(entries[0].favoriteKey != entries[1].favoriteKey)
    }

    // ---------- 节目卡 ----------

    @Test
    fun `live program shows read-only progress and next programs`() {
        val program = livePlayerProgramUi(todayEpg(), epgLoading = false, replayItem = null, nowMs = now)
        assertEquals("正在播出", program.tag)
        assertEquals("黄金档剧场", program.title)
        assertFalse(program.isReplay)
        assertFalse(program.waiting)
        assertNotNull(program.progress)
        assertEquals(0.6667f, program.progress!!, 0.002f)
        assertEquals("已播 67% · 剩 18 分", program.progressText)
        assertEquals("已播 67%", program.shortText)
        assertEquals(formatEpgTime(liveProgram().startMs) + " — " + formatEpgTime(liveProgram().endMs), program.rangeText)
        assertEquals("接下来", program.nextTag)
        assertEquals(
            "${formatEpgTime(nextProgram().startMs)} 晚间新闻 · ${formatEpgTime(laterProgram().startMs)} 焦点访谈",
            program.nextText,
        )
    }

    @Test
    fun `program at exact start is live and at exact end is not`() {
        val startEpg = listOf(EpgItem("刚开播", now, now + 30 * minute))
        val atStart = livePlayerProgramUi(startEpg, epgLoading = false, replayItem = null, nowMs = now)
        assertEquals("刚开播", atStart.title)
        assertEquals(0f, atStart.progress!!, 0.0001f)
        assertEquals("已播 0% · 剩 30 分", atStart.progressText)

        val endEpg = listOf(EpgItem("刚结束", now - 30 * minute, now))
        val atEnd = livePlayerProgramUi(endEpg, epgLoading = false, replayItem = null, nowMs = now)
        assertEquals("暂无节目信息", atEnd.title)
        assertNull(atEnd.progress)
        assertTrue(atEnd.nextTag == "接下来")
    }

    @Test
    fun `program with only future items shows no live title but upcoming`() {
        val epg = listOf(nextProgram(), laterProgram())
        val program = livePlayerProgramUi(epg, epgLoading = false, replayItem = null, nowMs = now)
        assertEquals("暂无节目信息", program.title)
        assertFalse(program.waiting)
        assertNull(program.progress)
        assertEquals("接下来", program.nextTag)
        assertTrue(program.nextText.contains("晚间新闻"))
        assertTrue(program.nextText.contains("焦点访谈"))
    }

    @Test
    fun `empty epg while loading shows waiting state`() {
        val program = livePlayerProgramUi(emptyList(), epgLoading = true, replayItem = null, nowMs = now)
        assertTrue(program.waiting)
        assertEquals("正在加载节目单…", program.title)
        assertNull(program.progress)
        assertEquals("接下来", program.nextTag)
        assertEquals("—", program.nextText)
    }

    @Test
    fun `empty epg after loading shows empty title and no upcoming`() {
        val program = livePlayerProgramUi(emptyList(), epgLoading = false, replayItem = null, nowMs = now)
        assertFalse(program.waiting)
        assertEquals("暂无节目信息", program.title)
        assertEquals("暂无预告", program.nextText)
        assertTrue(program.rangeText.isBlank())
    }

    @Test
    fun `replay program hides progress and shows replay range plus live next`() {
        val replay = EpgItem("今日说法", now - 4 * 60 * minute, now - 3 * 60 * minute)
        val program = livePlayerProgramUi(
            todayEpg(),
            epgLoading = false,
            replayItem = replay,
            replayDayOffset = -1,
            nowMs = now,
        )
        assertEquals("回看中", program.tag)
        assertEquals("今日说法", program.title)
        assertTrue(program.isReplay)
        assertNull(program.progress)
        assertEquals("回看节目 · 已播完", program.progressText)
        assertEquals("回看节目 · 已播完", program.shortText)
        assertTrue(program.rangeText.startsWith("昨天 "))
        assertTrue(program.rangeText.contains(formatEpgTime(replay.startMs)))
        assertTrue(program.rangeText.contains(formatEpgTime(replay.endMs)))
        assertEquals("正在直播", program.nextTag)
        assertTrue(program.nextText.contains("黄金档剧场"))
    }

    @Test
    fun `replay range uses day label for today and another day`() {
        val replay = EpgItem("回看节目", now - 60 * minute, now - 30 * minute)
        val today = livePlayerProgramUi(todayEpg(), false, replay, 0, now)
        assertTrue(today.rangeText.startsWith("今天 "))
        val other = livePlayerProgramUi(todayEpg(), false, replay, -2, now)
        assertTrue(other.rangeText.startsWith(epgDayLabel(-2, now)))
    }

    @Test
    fun `upcoming items exclude live and past and are sorted and limited`() {
        val items = listOf(
            EpgItem("过去", now - 30 * minute, now - 10 * minute),
            liveProgram(),
            nextProgram(),
            EpgItem("更晚", now + 70 * minute, now + 90 * minute),
        )
        val upcoming = livePlayerUpcoming(items, now, limit = 2)
        assertEquals(2, upcoming.size)
        assertEquals("晚间新闻", upcoming[0].title)
        assertEquals("更晚", upcoming[1].title)
        // 相等的 startMs 不会当正在播出
        assertTrue(livePlayerUpcoming(items, now, limit = 10).none { it.title == "黄金档剧场" })
    }

    // ---------- 线路 / 频道号 / 状态 ----------

    @Test
    fun `source label and short label distinguish single and multiple lines`() {
        assertEquals("线路 1", livePlayerSourceLabel(0, 1))
        assertEquals("线路 1/2", livePlayerSourceLabel(0, 2))
        assertEquals("线路 2/2", livePlayerSourceLabel(1, 2))
        assertEquals("1", livePlayerSourceShort(0, 1))
        assertEquals("2/2", livePlayerSourceShort(1, 2))
    }

    @Test
    fun `channel number is one-based with two digits`() {
        assertEquals("CH 01", livePlayerChannelNo(0))
        assertEquals("CH 09", livePlayerChannelNo(8))
        assertEquals("CH 57", livePlayerChannelNo(56))
        assertEquals("01", livePlayerChannelShort(0))
        assertEquals("57", livePlayerChannelShort(56))
    }

    @Test
    fun `pill priority error over paused over buffering over replay over live`() {
        assertEquals(LivePlayerPillKind.ERROR, livePlayerPillKind(paused = true, buffering = true, hasError = true, isReplay = true))
        assertEquals(LivePlayerPillKind.PAUSED, livePlayerPillKind(paused = true, buffering = true, hasError = false, isReplay = true))
        assertEquals(LivePlayerPillKind.BUFFERING, livePlayerPillKind(paused = false, buffering = true, hasError = false, isReplay = true))
        assertEquals(LivePlayerPillKind.REPLAY, livePlayerPillKind(paused = false, buffering = false, hasError = false, isReplay = true))
        assertEquals(LivePlayerPillKind.LIVE, livePlayerPillKind(paused = false, buffering = false, hasError = false, isReplay = false))
        assertEquals("直播中", livePlayerPillText(LivePlayerPillKind.LIVE))
        assertEquals("回看", livePlayerPillText(LivePlayerPillKind.REPLAY))
        assertEquals("已暂停", livePlayerPillText(LivePlayerPillKind.PAUSED))
        assertEquals("缓冲中", livePlayerPillText(LivePlayerPillKind.BUFFERING))
        assertEquals("直播中断", livePlayerPillText(LivePlayerPillKind.ERROR))
    }

    @Test
    fun `ui state derives entry source favorite and pill`() {
        val entries = buildLiveEntries(listOf(ch("CCTV-1 综合", "央视", "http://a/1.m3u8"), ch("CCTV-1 综合", "央视", "http://b/1.m3u8")))
        val state = LivePlayerUiState(
            entries = entries,
            index = 0,
            sourceIndex = 1,
            favorites = setOf("央视#CCTV-1 综合"),
            nowMs = now,
            program = livePlayerProgramUi(todayEpg(), false, null, nowMs = now),
            upcoming = emptyList(),
            epgItems = emptyList(),
            epgLoading = false,
            epgDayOffset = 0,
            canReplay = false,
            paused = false,
            buffering = false,
            error = null,
            panel = null,
            controlsVisible = true,
            numberBuffer = "",
            zapEntryIndex = null,
            clock = "20:42",
            dateLabel = "12月17日 · 周四",
            showTime = true,
            showSpeed = true,
            showResolution = true,
            resolutionText = "1080P",
            speedText = "2.4 MB/s",
            timeoutIndex = 1,
            toast = null,
            isLandscape = true,
        )
        assertEquals(2, state.sourceCount)
        assertEquals("线路 2/2", state.sourceLabel)
        assertTrue(state.isFavorite)
        assertEquals("http://b/1.m3u8", state.source?.url)
        assertEquals(LivePlayerPillKind.LIVE, state.pillKind)
        assertFalse(state.canGoFullscreen)
        assertTrue(state.copy(isLandscape = false).canGoFullscreen)
    }

    // ---------- 分辨率 / 网速 / 超时 / 面板 ----------

    @Test
    fun `resolution maps video height to familiar labels`() {
        assertEquals("4K", livePlayerResolution(3840, 2160))
        assertEquals("1080P", livePlayerResolution(1920, 1080))
        assertEquals("1080P", livePlayerResolution(1080, 1920))
        assertEquals("720P", livePlayerResolution(1280, 720))
        assertEquals("480P", livePlayerResolution(640, 480))
        assertEquals("320×240", livePlayerResolution(320, 240))
        assertNull(livePlayerResolution(0, 0))
        assertNull(livePlayerResolution(1920, 0))
    }

    @Test
    fun `resolution only shown when enabled and size is known`() {
        assertTrue(livePlayerResolutionVisible(true, 1920, 1080))
        assertFalse(livePlayerResolutionVisible(false, 1920, 1080))
        assertFalse(livePlayerResolutionVisible(true, 0, 0))
    }

    @Test
    fun `speed formatting covers zero bytes kb and mb`() {
        assertEquals("0 KB/s", formatLiveSpeed(0))
        assertEquals("900 B/s", formatLiveSpeed(900))
        assertEquals("1.0 KB/s", formatLiveSpeed(1024))
        assertEquals("2.0 KB/s", formatLiveSpeed(2048))
        assertEquals("1.0 MB/s", formatLiveSpeed(1024L * 1024L))
        assertEquals("2.3 MB/s", formatLiveSpeed(2_400_000L))
    }

    @Test
    fun `timeout cycles through 5 to 30 seconds and wraps`() {
        assertEquals(5, livePlayerTimeoutSeconds(0))
        assertEquals(10, livePlayerTimeoutSeconds(1))
        assertEquals(30, livePlayerTimeoutSeconds(5))
        assertEquals(30, livePlayerTimeoutSeconds(99))
        assertEquals(5, livePlayerTimeoutSeconds(-3))
        assertEquals(1, nextLivePlayerTimeoutIndex(0))
        assertEquals(5, nextLivePlayerTimeoutIndex(4))
        assertEquals(0, nextLivePlayerTimeoutIndex(5))
        assertEquals(0, nextLivePlayerTimeoutIndex(99))
    }

    @Test
    fun `panel meta titles match the three tabs`() {
        assertEquals("切换频道", livePlayerPanelMeta(LivePlayerPanel.CHANNELS).title)
        assertEquals("节目单", livePlayerPanelMeta(LivePlayerPanel.EPG).title)
        assertEquals("播放设置", livePlayerPanelMeta(LivePlayerPanel.SETTINGS).title)
        assertEquals("LIVE CHANNELS", livePlayerPanelMeta(LivePlayerPanel.CHANNELS).eyebrow)
        assertEquals(3, LivePlayerPanel.values().size)
    }
}
