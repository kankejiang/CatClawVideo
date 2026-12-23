package com.catclaw.video.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 详情页竖屏「大窗 ↔ 悬浮小窗」的判定规则。
 * 真正的滚动 / 拖动手势 / 播放器释放需要在真机上走查，这里锁住纯逻辑。
 */
class DetailMiniPlayerRulesTest {

    @Test
    fun `at top of list the player stays in the big window`() {
        assertFalse(
            DetailMiniPlayerRules.isScrolledPastPlayer(
                firstVisibleItemIndex = 0,
                firstVisibleItemScrollOffset = 0,
                playerHeightPx = 600,
            ),
        )
    }

    @Test
    fun `half-scrolled player stays docked until the threshold`() {
        assertFalse(DetailMiniPlayerRules.isScrolledPastPlayer(0, 300, 600))
        assertTrue(DetailMiniPlayerRules.isScrolledPastPlayer(0, 301, 600))
    }

    @Test
    fun `player scrolled out of the list enters mini mode`() {
        assertTrue(
            DetailMiniPlayerRules.isScrolledPastPlayer(
                firstVisibleItemIndex = 1,
                firstVisibleItemScrollOffset = 0,
                playerHeightPx = 600,
            ),
        )
        assertTrue(
            DetailMiniPlayerRules.isScrolledPastPlayer(
                firstVisibleItemIndex = 4,
                firstVisibleItemScrollOffset = 120,
                playerHeightPx = 600,
            ),
        )
    }

    @Test
    fun `unmeasured player never shrinks`() {
        assertFalse(DetailMiniPlayerRules.isScrolledPastPlayer(5, 500, 0))
        assertFalse(DetailMiniPlayerRules.isScrolledPastPlayer(5, 500, -10))
    }

    @Test
    fun `dragging past the threshold dismisses the mini window`() {
        assertFalse(DetailMiniPlayerRules.shouldDismiss(71.9f, 72f))
        assertTrue(DetailMiniPlayerRules.shouldDismiss(72f, 72f))
        assertTrue(DetailMiniPlayerRules.shouldDismiss(240f, 72f))
    }

    @Test
    fun `mini width is 44 percent of screen width clamped to 148 to 220 dp`() {
        assertEquals(148f, DetailMiniPlayerRules.miniWidthDp(320f), 0.01f)
        assertEquals(181.28f, DetailMiniPlayerRules.miniWidthDp(412f), 0.01f)
        assertEquals(220f, DetailMiniPlayerRules.miniWidthDp(600f), 0.01f)
        assertEquals(220f, DetailMiniPlayerRules.miniWidthDp(1280f), 0.01f)
    }

    @Test
    fun `mini height keeps 16 by 9 aspect ratio`() {
        val width = DetailMiniPlayerRules.miniWidthDp(412f)
        assertEquals(width * 9f / 16f, DetailMiniPlayerRules.miniHeightDp(412f), 0.01f)
    }
}