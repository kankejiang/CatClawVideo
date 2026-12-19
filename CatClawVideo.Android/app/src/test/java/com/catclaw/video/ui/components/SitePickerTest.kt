package com.catclaw.video.ui.components

import com.catclaw.video.data.model.VodSite
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * 首页切换站点弹层的初始落点。
 *
 * <p>真实订阅常有 100+ 个站点；这里锁住「打开即定位到当前勾选项」，
 * 以及未选中 / 当前项被搜索过滤掉时的安全回退。</p>
 */
class SitePickerTest {

    private fun sites(count: Int): List<VodSite> = (0 until count).map { index ->
        VodSite(
            key = "site-$index",
            name = "站点 $index",
            api = "https://example.com/$index",
            type = 1,
        )
    }

    @Test
    fun `picker starts at the currently checked site instead of the first row`() {
        val all = sites(60)

        assertEquals(37, sitePickerInitialIndex(all, "site-37"))
        assertEquals(59, sitePickerInitialIndex(all, "site-59"))
    }

    @Test
    fun `picker falls back to the first row when selection is absent or missing`() {
        val all = sites(8)

        assertEquals(0, sitePickerInitialIndex(all, "site-0"))
        assertEquals(0, sitePickerInitialIndex(all, null))
        assertEquals(0, sitePickerInitialIndex(all, ""))
        assertEquals(0, sitePickerInitialIndex(all, "removed-site"))
        assertEquals(0, sitePickerInitialIndex(emptyList(), "site-3"))
    }

    @Test
    fun `filtered result keeps the checked site only when it still matches`() {
        val filtered = listOf(sites(4)[2], sites(4)[3])

        assertEquals(1, sitePickerInitialIndex(filtered, "site-3"))
        assertEquals(0, sitePickerInitialIndex(filtered, "site-0"))
    }
}
