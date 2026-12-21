package com.catclaw.video.data.player

import android.content.Context
import com.catclaw.video.CatClawApp

/**
 * 播放轨道记忆（音轨 + 字幕轨，移植 TVBox `AudioTrackMemory` 的升级版）。
 *
 * <p>旧版按「线路 + 集名」存音轨序号：换一集就失效，字幕轨完全没记。
 * 现在按影片（`sourceKey#itemId`）记忆，同一部片切集、换线都沿用上次手选的
 * 音轨 / 字幕轨（含「关闭字幕」）；换到别的影片自然不串。</p>
 *
 * <p>存的是轨道标签 + 原组序号 / 组内序号，匹配交给 [TrackMatch.pick]：
 * 先按标签找，找不到不硬套。SharedPreferences 文件与旧版分开，旧键不影响。</p>
 */
object TrackMemory {

    private const val PREFS = "playback_track_memory"
    private const val OFF = "off"
    const val KIND_AUDIO = "audio"
    const val KIND_TEXT = "text"

    private fun sp(context: Context = CatClawApp.context()) =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    /** 影片级记忆键：站点 + 影片（切集 / 换线不换键）。 */
    fun filmKey(sourceKey: String, itemId: String): String = "$sourceKey#$itemId"

    fun save(
        context: Context,
        filmKey: String,
        kind: String,
        label: String,
        groupOrdinal: Int,
        index: Int,
    ) {
        if (filmKey.isBlank() || label.isBlank()) return
        sp(context).edit()
            .putString("$filmKey#$kind#label", label.trim())
            .putInt("$filmKey#$kind#group", groupOrdinal)
            .putInt("$filmKey#$kind#track", index)
            .apply()
    }

    /** 用户明确选了「关闭字幕」。 */
    fun saveOff(context: Context, filmKey: String, kind: String) {
        if (filmKey.isBlank()) return
        sp(context).edit()
            .putString("$filmKey#$kind#label", OFF)
            .remove("$filmKey#$kind#group")
            .remove("$filmKey#$kind#track")
            .apply()
    }

    /** 读取上次记住的轨道；`off = true` 表示用户上次明确关闭了该类轨道（目前只用于字幕）。 */
    fun load(context: Context, filmKey: String, kind: String): SavedTrack? {
        if (filmKey.isBlank()) return null
        val p = sp(context)
        val label = p.getString("$filmKey#$kind#label", null)?.takeIf { it.isNotBlank() } ?: return null
        if (label == OFF) return SavedTrack(off = true, label = "", groupOrdinal = -1, index = -1)
        val group = p.getInt("$filmKey#$kind#group", -1)
        val track = p.getInt("$filmKey#$kind#track", -1)
        if (group < 0 || track < 0) return null
        return SavedTrack(off = false, label = label, groupOrdinal = group, index = track)
    }

    data class SavedTrack(
        val off: Boolean,
        val label: String,
        val groupOrdinal: Int,
        val index: Int,
    )
}