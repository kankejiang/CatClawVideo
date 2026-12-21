package com.catclaw.video.data.player

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class TrackMatchTest {

    private val candidates = listOf(
        TrackMatch.Candidate("国语", 0, 0),
        TrackMatch.Candidate("粤语", 0, 1),
        TrackMatch.Candidate("英语", 1, 0),
    )

    @Test
    fun picksSameLabelAcrossEpisodes() {
        val hit = TrackMatch.pick(TrackMatch.Saved("粤语", 0, 1), candidates)
        assertEquals(TrackMatch.Candidate("粤语", 0, 1), hit)
    }

    @Test
    fun labelMatchIgnoresCaseAndWhitespace() {
        val list = listOf(
            TrackMatch.Candidate("English", 0, 0),
            TrackMatch.Candidate("国语", 0, 1),
        )
        val hit = TrackMatch.pick(TrackMatch.Saved("  english ", 0, 0), list)
        assertEquals(TrackMatch.Candidate("English", 0, 0), hit)
    }

    @Test
    fun sameLabelPrefersSavedOrdinals() {
        val dup = listOf(
            TrackMatch.Candidate("中文", 0, 0),
            TrackMatch.Candidate("中文", 1, 0),
        )
        val hit = TrackMatch.pick(TrackMatch.Saved("中文", 1, 0), dup)
        assertEquals(TrackMatch.Candidate("中文", 1, 0), hit)
        // 原序号不存在时退回同标签的第一条
        val fallback = TrackMatch.pick(TrackMatch.Saved("中文", 5, 2), dup)
        assertEquals(TrackMatch.Candidate("中文", 0, 0), fallback)
    }

    @Test
    fun unknownOrBlankLabelDoesNotForceOrdinal() {
        // 标签对不上就不硬套序号，交给播放器默认规则（避免把国语套到英语轨）
        assertNull(TrackMatch.pick(TrackMatch.Saved("日语", 0, 0), candidates))
        assertNull(TrackMatch.pick(TrackMatch.Saved("  ", 0, 0), candidates))
        assertNull(TrackMatch.pick(TrackMatch.Saved("国语", 0, 0), emptyList()))
    }
}