package com.catclaw.video.data.player

/**
 * 播放轨道匹配规则（纯 Kotlin，不依赖 Android，可单测）。
 *
 * <p>手选音轨 / 字幕轨按「轨道标签」记忆：同一路流切集时轨道顺序一般不变，标签能直接对上；
 * 换到另一条线路时若标签相同也能沿用。标签对不上就返回 null（让播放器按默认规则选），
 * 不按序号硬套 —— 免得把「国语」套到「英语」轨上。</p>
 */
object TrackMatch {

    /** 当前流里的一条候选轨道。 */
    data class Candidate(
        val label: String,
        val groupOrdinal: Int,
        val index: Int,
    )

    /** 上次记住的轨道。 */
    data class Saved(
        val label: String,
        val groupOrdinal: Int,
        val index: Int,
    )

    /** 先按标签（忽略大小写与首尾空白）匹配；同名多条时优先原组序号 / 组内序号。 */
    fun pick(saved: Saved, candidates: List<Candidate>): Candidate? {
        val target = saved.label.trim()
        if (target.isEmpty()) return null
        val matches = candidates.filter { it.label.trim().equals(target, ignoreCase = true) }
        if (matches.isEmpty()) return null
        return matches.firstOrNull {
            it.groupOrdinal == saved.groupOrdinal && it.index == saved.index
        } ?: matches.first()
    }
}