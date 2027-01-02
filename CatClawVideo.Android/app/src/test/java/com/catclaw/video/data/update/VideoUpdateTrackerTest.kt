package com.catclaw.video.data.update

import org.junit.Assert.assertEquals
import org.junit.Test

class VideoUpdateTrackerTest {
    @Test
    fun parsesEpisodeCountsFromFavoriteRemarks() {
        assertEquals(12, VideoUpdateTracker.parseEpisodeCount("更新至12集"))
        assertEquals(24, VideoUpdateTracker.parseEpisodeCount("全24集"))
        assertEquals(30, VideoUpdateTracker.parseEpisodeCount("30集全"))
        assertEquals(16, VideoUpdateTracker.parseEpisodeCount("共16期"))
        assertEquals(8, VideoUpdateTracker.parseEpisodeCount("HD · 第8集"))
        assertEquals(0, VideoUpdateTracker.parseEpisodeCount("HD"))
        assertEquals(0, VideoUpdateTracker.parseEpisodeCount(null))
        assertEquals(0, VideoUpdateTracker.parseEpisodeCount(""))
    }
}