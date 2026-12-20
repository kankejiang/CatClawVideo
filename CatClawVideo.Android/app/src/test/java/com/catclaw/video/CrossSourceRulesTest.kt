package com.catclaw.video

import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.provider.CrossSourceRules
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class CrossSourceRulesTest {
    private fun item(title: String, year: String? = null, site: String = "s") = VodItem(
        id = title,
        sourceKey = site,
        title = title,
        year = year,
        siteName = site,
    )

    @Test
    fun `title queries include full cleaned base and tokens`() {
        val q = CrossSourceRules.titleQueries("【高清】庆余年 第二季 全46集")
        assertTrue(q.first().contains("【高清】"))
        assertTrue(q.any { it == "庆余年 第二季" })
        assertTrue(q.any { it == "庆余年" })
    }

    @Test
    fun `exact title ignores width case space and punctuation`() {
        assertTrue(CrossSourceRules.isExactTitle("流浪地球 2", "流浪地球2"))
        assertTrue(CrossSourceRules.isExactTitle("Ｓｅｖｅｎ", "seven"))
        assertFalse(CrossSourceRules.isExactTitle("流浪地球 2", "流浪地球"))
        assertFalse(CrossSourceRules.isExactTitle("庆余年 第二季", "庆余年"))
    }

    @Test
    fun `candidate rank prefers exact and matching year`() {
        val list = listOf(
            item("流浪地球3", "2027"),
            item("流浪地球2", "2023", "b"),
            item("流浪地球2", "2024", "c"),
            item("完全无关", "2023"),
        )
        val ranked = CrossSourceRules.rank("流浪地球2", "2023", list)
        assertEquals(2, ranked.size)
        assertTrue(ranked[0].exact)
        assertEquals("b", ranked[0].item.siteName)
        assertTrue(ranked[1].score < ranked[0].score)
    }

    @Test
    fun `season base matches as similar not exact`() {
        val c = CrossSourceRules.candidate("庆余年 第二季", "2024", item("庆余年", "2019"))
        assertNotNull(c)
        assertFalse(c!!.exact)
        assertTrue(c.score > 0)
    }

    @Test
    fun `episode matching keeps route and episode name then falls back`() {
        val sources = listOf(
            VodPlaySource("线路A", listOf(VodEpisode("第01集", "a1"), VodEpisode("第02集", "a2"))),
            VodPlaySource("线路B", listOf(VodEpisode("第01集", "b1"), VodEpisode("第02集", "b2"))),
        )
        val same = CrossSourceRules.pickPlayback(sources, "线路B", "第02集", 12345L)
        assertNotNull(same)
        assertEquals("线路B", same!!.routeName)
        assertEquals("第02集", same.episodeName)
        assertEquals(12345L, same.positionMs)
        val byName = CrossSourceRules.pickPlayback(sources, "不存在的线", "第二集", 500L)
        assertNotNull(byName)
        assertEquals("第02集", byName!!.episodeName)
        val fallback = CrossSourceRules.pickPlayback(sources, null, "不存在", 500L)
        assertEquals("第01集", fallback!!.episodeName)
    }
}
