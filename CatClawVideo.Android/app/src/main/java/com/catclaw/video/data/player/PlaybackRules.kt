package com.catclaw.video.data.player

import androidx.media3.common.Player

/** 播放页的少量纯规则：前后集边界与后台回来自动续播的判定（供单测覆盖）。 */
object PlaybackRules {

    /**
     * 切到后台前本来想播且还没结束，回到前台才自动恢复。
     *
     * <p>用户主动暂停（playWhenReady=false）、已播完（ENDED）或播放器空闲/出错（IDLE）都不恢复。</p>
     */
    fun shouldResumeOnReturn(playWhenReady: Boolean, playbackState: Int): Boolean =
        playWhenReady &&
            playbackState != Player.STATE_IDLE &&
            playbackState != Player.STATE_ENDED

    /** 当前集 ± delta 的目标下标；越界或当前下标无效时返回 null（按钮禁用）。 */
    fun stepEpisode(current: Int, count: Int, delta: Int): Int? {
        if (current !in 0 until count) return null
        val target = current + delta
        return target.takeIf { it in 0 until count }
    }

    /**
     * 全屏按返回时是否能把当前内置播放器原样交还详情内嵌预览。
     *
     * <p>正在播、暂停或缓冲都可交还（保留原 playWhenReady 与位置）；解析中、出错、
     * 已播完（应走连播/重试）、外部播放器模式或详情预览关闭时不能交还。</p>
     */
    fun shouldHandBackPlayer(
        allowReturnToDetail: Boolean,
        previewEnabled: Boolean,
        internalPlayer: Boolean,
        resolving: Boolean,
        error: String?,
        playbackState: Int,
    ): Boolean =
        allowReturnToDetail &&
            previewEnabled &&
            internalPlayer &&
            !resolving &&
            error == null &&
            playbackState != Player.STATE_IDLE &&
            playbackState != Player.STATE_ENDED
}
