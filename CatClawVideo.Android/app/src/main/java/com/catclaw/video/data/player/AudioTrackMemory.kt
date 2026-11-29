package com.catclaw.video.data.player

import android.content.Context
import com.catclaw.video.CatClawApp

/**
 * 音轨记忆（移植 TVBox `AudioTrackMemory`）。
 *
 * <p>一部片选过「国语 / 粤语」等音轨后，下次进入同一集自动沿用。
 * 存的是音轨组序号 + 组内轨道序号，与 ExoPlayer 的 `Tracks` 顺序对应；
 * 同一路流重新解析时顺序稳定，换线路 / 换片会自然失效。</p>
 */
object AudioTrackMemory {

    private const val PREFS = "audio_track_memory"

    private fun sp(context: Context = CatClawApp.context()) =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    /** 记忆键：站点 + 影片 + 线路 + 集名（与原版 progressKey 的粒度一致）。 */
    fun key(sourceKey: String, itemId: String, lineName: String, episodeName: String?): String =
        "$sourceKey#$itemId#$lineName#${episodeName.orEmpty()}"

    fun save(key: String, groupIndex: Int, trackIndex: Int) {
        if (key.isBlank()) return
        sp().edit()
            .putInt("$key#group", groupIndex)
            .putInt("$key#track", trackIndex)
            .apply()
    }

    /** @return (音轨组序号, 组内轨道序号)；没有记录返回 null。 */
    fun load(key: String): Pair<Int, Int>? {
        if (key.isBlank()) return null
        val p = sp()
        val group = p.getInt("$key#group", -1)
        val track = p.getInt("$key#track", -1)
        if (group < 0 || track < 0) return null
        return group to track
    }
}
