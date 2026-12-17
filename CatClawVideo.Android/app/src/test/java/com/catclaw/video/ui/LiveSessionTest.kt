package com.catclaw.video.ui

import com.catclaw.video.data.live.EpgItem
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 直播列表会话 / 源持久化的纯逻辑自测：
 * 上次选中的源（而非第一个）、全部源合并、返回时缓存命中、外部改源重置、滚动位置恢复。
 */
class LiveSessionTest {

    private val sourceA = "http://a.example/live.m3u"
    private val sourceB = "http://b.example/live.m3u"
    private val sourceC = "https://c.example/live.m3u"
    private val all = listOf(sourceA, sourceB, sourceC)

    private fun ch(name: String) = LiveChannel(
        name = name,
        group = "央视",
        logo = null,
        url = "http://stream.example/$name.m3u8",
    )

    @Test
    fun `first entry restores the persisted active source instead of the first one`() {
        val session = LiveSessionState()
        val changed = session.syncFromStorage(all, sourceB, storedMergeAll = false)
        assertFalse(changed)
        assertTrue(session.initialized)
        assertEquals(sourceB, session.currentUrl)
        assertFalse(session.mergeAll)
        assertTrue(session.channels.isEmpty())
        assertNull(session.loadedKey)
    }

    @Test
    fun `persisted merge choice and active source both come back`() {
        val session = LiveSessionState()
        session.syncFromStorage(all, sourceC, storedMergeAll = true)
        assertTrue(session.mergeAll)
        assertEquals(sourceC, session.currentUrl)
    }

    @Test
    fun `merge is ignored when only one source exists`() {
        val session = LiveSessionState()
        session.syncFromStorage(listOf(sourceA), sourceA, storedMergeAll = true)
        assertFalse(session.mergeAll)
        assertEquals(sourceA, session.currentUrl)
    }

    @Test
    fun `missing or stale active source falls back to first and empty sources stay clean`() {
        val stale = LiveSessionState()
        stale.syncFromStorage(all, sourceB, storedMergeAll = false)
        // 已选中的源被外部删掉：Storage 里已不在列表中 → 回到第一个
        stale.syncFromStorage(listOf(sourceA, sourceC), sourceB, storedMergeAll = false)
        assertEquals(sourceA, stale.currentUrl)

        val empty = LiveSessionState()
        empty.syncFromStorage(emptyList(), sourceA, storedMergeAll = true)
        assertNull(empty.currentUrl)
        assertFalse(empty.mergeAll)
        assertTrue(empty.channels.isEmpty())
    }

    @Test
    fun `returning with unchanged storage keeps cached channels and browsing state`() {
        val session = LiveSessionState()
        session.syncFromStorage(all, sourceB, storedMergeAll = false)
        val cachedChannels = listOf(ch("CCTV-1"), ch("CCTV-2"))
        val selected = cachedChannels[1]
        session.savePage(
            urls = all,
            currentUrl = sourceB,
            mergeAll = false,
            loadedKey = sourceB,
            channels = cachedChannels,
            selectedGroup = "央视",
            selectedChannel = selected,
            query = "CCTV",
            favoritesOnly = true,
        )
        session.saveScroll("grid:$sourceB", 14, 32)
        session.epgKey = "央视#CCTV-1#http://stream.example/CCTV-1.m3u8|tpl|0"
        session.epgItems = listOf(EpgItem("晚间新闻", 1_000L, 2_000L))

        val changed = session.syncFromStorage(all, sourceB, storedMergeAll = false)
        assertFalse(changed)
        assertEquals(sourceB, session.currentUrl)
        assertEquals(sourceB, session.loadedKey)
        assertSame(cachedChannels, session.channels)
        assertEquals("央视", session.selectedGroup)
        assertSame(selected, session.selectedChannel)
        assertEquals("CCTV", session.query)
        assertTrue(session.favoritesOnly)
        assertEquals(LiveScrollPosition(14, 32), session.scrollFor("grid:$sourceB"))
        assertEquals("央视#CCTV-1#http://stream.example/CCTV-1.m3u8|tpl|0", session.epgKey)
        assertEquals(1, session.epgItems.size)
    }

    @Test
    fun `external source change resets cache selection and scroll so the page reloads`() {
        val session = LiveSessionState()
        session.syncFromStorage(all, sourceB, storedMergeAll = false)
        session.loadedKey = sourceB
        session.channels = listOf(ch("CCTV-1"))
        session.selectedGroup = "央视"
        session.selectedChannel = ch("CCTV-1")
        session.saveScroll("grid:$sourceB", 20, 100)
        session.saveScroll("grid:$sourceC", 3, 8)
        session.epgKey = "央视#CCTV-1#http://stream.example/CCTV-1.m3u8|tpl|0"
        session.epgItems = listOf(EpgItem("晚间新闻", 1_000L, 2_000L))

        // 例如导入备份 / 在别处改了直播源：列表与选中源都变了
        val changed = session.syncFromStorage(listOf(sourceA, sourceC), sourceC, storedMergeAll = false)
        assertTrue(changed)
        assertEquals(sourceC, session.currentUrl)
        assertNull(session.loadedKey)
        assertTrue(session.channels.isEmpty())
        assertNull(session.selectedGroup)
        assertNull(session.selectedChannel)
        assertNull(session.epgKey)
        assertTrue(session.epgItems.isEmpty())
        assertEquals(LiveScrollPosition(0, 0), session.scrollFor("grid:$sourceC"))
        assertEquals(LiveScrollPosition(0, 0), session.scrollFor("grid:$sourceB"))
    }

    @Test
    fun `switching active source marks old cache stale so request key differs`() {
        val session = LiveSessionState()
        session.syncFromStorage(all, sourceA, storedMergeAll = false)
        session.loadedKey = sourceA
        session.channels = listOf(ch("CCTV-1"))

        session.syncFromStorage(all, sourceB, storedMergeAll = false)
        assertNull(session.loadedKey)
        assertTrue(session.channels.isEmpty())
        assertEquals(sourceB, session.currentUrl)
        assertTrue(liveRequestKey(session.urls, session.currentUrl, session.mergeAll) != sourceA)
    }

    @Test
    fun `request key is url for single source and merged url list for merge mode`() {
        assertEquals(sourceA, liveRequestKey(all, sourceA, mergeAll = false))
        assertEquals(
            "merge:$sourceA\u0001$sourceB\u0001$sourceC",
            liveRequestKey(all, sourceA, mergeAll = true),
        )
        assertNull(liveRequestKey(emptyList(), null, mergeAll = false))
        assertNull(liveRequestKey(emptyList(), null, mergeAll = true))
        assertNull(liveRequestKey(all, "   ", mergeAll = false))
        // 合并键与顺序有关：增删源后一定会重新加载
        assertTrue(
            liveRequestKey(listOf(sourceA, sourceB), sourceA, true) !=
                liveRequestKey(listOf(sourceA, sourceB, sourceC), sourceA, true),
        )
    }

    @Test
    fun `source label shows only current source or merged count`() {
        assertEquals("a.example", liveSourceLabel(all, sourceA, mergeAll = false))
        assertEquals("b.example", liveSourceLabel(all, sourceB, mergeAll = false))
        assertEquals("全部源 · 3", liveSourceLabel(all, sourceB, mergeAll = true))
        assertEquals("全部源 · 2", liveSourceLabel(listOf(sourceA, sourceB), sourceB, mergeAll = true))
        assertEquals("未选择", liveSourceLabel(all, null, mergeAll = false))
        assertEquals("还没有直播源", liveSourceLabel(emptyList(), null, mergeAll = false))
    }

    @Test
    fun `scroll positions are saved per request key and default to top`() {
        val session = LiveSessionState()
        assertEquals(LiveScrollPosition(0, 0), session.scrollFor(null))
        assertEquals(LiveScrollPosition(0, 0), session.scrollFor("grid:missing"))
        session.saveScroll("grid:$sourceA", -3, -9)
        assertEquals(LiveScrollPosition(0, 0), session.scrollFor("grid:$sourceA"))
        session.saveScroll("grid:$sourceB", 8, 21)
        assertEquals(LiveScrollPosition(8, 21), session.scrollFor("grid:$sourceB"))
        // null key 忽略，不会崩溃
        session.saveScroll(null, 5, 5)
        assertEquals(LiveScrollPosition(0, 0), session.scrollFor(null))
    }
}
