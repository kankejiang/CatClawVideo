package com.catclaw.video.data.player

import androidx.media3.common.Player
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PlaybackRulesTest {

    @Test
    fun previousAndNextRespectEpisodeBoundaries() {
        assertEquals(0, PlaybackRules.stepEpisode(1, 3, -1))
        assertEquals(2, PlaybackRules.stepEpisode(1, 3, 1))
        assertNull(PlaybackRules.stepEpisode(0, 3, -1))
        assertNull(PlaybackRules.stepEpisode(2, 3, 1))
        assertNull(PlaybackRules.stepEpisode(0, 1, 1))
        assertNull(PlaybackRules.stepEpisode(0, 1, -1))
        assertNull(PlaybackRules.stepEpisode(0, 0, 1))
        assertNull(PlaybackRules.stepEpisode(-1, 3, 1))
        assertNull(PlaybackRules.stepEpisode(3, 3, -1))
    }

    @Test
    fun onlyPlayingOrBufferingPlaybackResumesAfterBackground() {
        assertTrue(PlaybackRules.shouldResumeOnReturn(true, Player.STATE_READY))
        assertTrue(PlaybackRules.shouldResumeOnReturn(true, Player.STATE_BUFFERING))
        // 用户主动暂停：即使在 READY / BUFFERING，也不能替用户播放
        assertFalse(PlaybackRules.shouldResumeOnReturn(false, Player.STATE_READY))
        assertFalse(PlaybackRules.shouldResumeOnReturn(false, Player.STATE_BUFFERING))
        // 已播完 / 空闲（含错误回到 IDLE）不自动恢复
        assertFalse(PlaybackRules.shouldResumeOnReturn(true, Player.STATE_ENDED))
        assertFalse(PlaybackRules.shouldResumeOnReturn(true, Player.STATE_IDLE))
    }

    @Test
    fun handBackOnlyForActiveInternalPreviewInDetail() {
        fun allowed(
            returnToDetail: Boolean = true,
            preview: Boolean = true,
            internal: Boolean = true,
            resolving: Boolean = false,
            error: String? = null,
            state: Int = Player.STATE_READY,
        ) = PlaybackRules.shouldHandBackPlayer(returnToDetail, preview, internal, resolving, error, state)

        assertTrue(allowed())
        assertTrue(allowed(state = Player.STATE_BUFFERING))
        // 用户暂停时播放器仍是 READY，只保留暂停状态，不重建
        assertTrue(allowed(state = Player.STATE_READY))
        assertFalse(allowed(returnToDetail = false))
        assertFalse(allowed(preview = false))
        assertFalse(allowed(internal = false))
        assertFalse(allowed(resolving = true))
        assertFalse(allowed(error = "播放失败"))
        assertFalse(allowed(state = Player.STATE_IDLE))
        assertFalse(allowed(state = Player.STATE_ENDED))
    }
}
