package com.catclaw.video.data.transfer

import android.content.Context
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.prefs.Prefs
import org.json.JSONArray
import org.json.JSONObject

/**
 * 配置备份 / 恢复（JSON）。
 *
 * <p>只包含「换机后还想带走」的部分：订阅、观看记录、收藏与关键偏好。
 * 备份文件由设置页通过 SAF 写入用户选择的位置；恢复采用合并语义，
 * 已存在的订阅/记录按唯一键覆盖，不会清空现有数据。</p>
 */
object ConfigBackup {

    private const val FORMAT_VERSION = 1

    fun exportJson(context: Context): String {
        val db = VideoDatabase.get(context)
        val root = JSONObject()
        root.put("app", "CatClawVideo")
        root.put("version", FORMAT_VERSION)
        root.put("exportedAt", System.currentTimeMillis())

        root.put("prefs", JSONObject().apply {
            put("autoSwitch", Prefs.autoSwitch(context))
            put("autoNext", Prefs.autoNext(context))
            put("danmaku", Prefs.danmaku(context))
            put("danmakuApi", Prefs.danmakuApi(context))
            put("danmakuUseDefault", Prefs.danmakuUseDefault(context))
            put("danmakuBlockWords", JSONArray(Prefs.danmakuBlockWords(context)))
            put("playbackSpeed", Prefs.playbackSpeed(context).toDouble())
            put("resizeMode", Prefs.resizeMode(context))
            put("softwareDecode", Prefs.softwareDecode(context))
            put("renderTexture", Prefs.renderTexture(context))
            put("searchGridView", Prefs.searchGridView(context))
            put("showPreview", Prefs.showPreview(context))
            put("liveShowTime", Prefs.liveShowTime(context))
            put("liveShowSpeed", Prefs.liveShowSpeed(context))
            put("liveShowResolution", Prefs.liveShowResolution(context))
            put("startupLive", Prefs.startupLive(context))
            put("historyNumIndex", Prefs.historyNumIndex(context))
            put("historyMerge", Prefs.historyMerge(context))
            put("playerType", Prefs.playerType(context))
            put("deviceMode", Prefs.deviceMode(context))
            put("remoteTvBox", Prefs.remoteTvBox(context))
            put("subtitleScale", Prefs.subtitleScale(context).toDouble())
            put("subtitlePosition", Prefs.subtitlePosition(context).toDouble())
            put("subtitleStyle", Prefs.subtitleStyle(context))
            put("subtitleDelayMs", Prefs.subtitleDelayMs(context))
            put("homeRec", Prefs.homeRec(context))
            put("searchSiteKeys", JSONArray(Prefs.searchSiteKeys(context).toList()))
            put("liveLastChannel", Prefs.liveLastChannel(context))
            put("liveChannelReverse", Prefs.liveChannelReverse(context))
            put("liveCrossGroup", Prefs.liveCrossGroup(context))
            put("liveConnectTimeout", Prefs.liveConnectTimeoutIndex(context))
            Prefs.siteKey(context)?.let { put("siteKey", it) }
            put("liveUrls", JSONArray(Prefs.liveUrls(context)))
            put("liveMergeAll", Prefs.liveMergeAll(context))
            Prefs.liveActiveUrl(context)?.let { put("liveActiveUrl", it) }
            put("searchHistory", JSONArray(Prefs.searchHistory(context)))
        })

        root.put("subscriptions", JSONArray().apply {
            db.listSubscriptionRows().forEach { row ->
                put(JSONObject().apply {
                    put("url", row.url)
                    put("name", row.name)
                    put("addedAt", row.addedAt)
                })
            }
        })

        root.put("history", JSONArray().apply {
            db.listHistory(500).forEach { row ->
                put(JSONObject().apply {
                    put("sourceKey", row.sourceKey)
                    put("itemId", row.itemId)
                    put("title", row.title)
                    put("cover", row.cover ?: "")
                    put("episodeName", row.episodeName ?: "")
                    put("positionMs", row.positionMs)
                    put("durationMs", row.durationMs)
                    put("updatedAt", row.updatedAt)
                })
            }
        })

        root.put("favorites", JSONArray().apply {
            db.listFavorites().forEach { row ->
                put(JSONObject().apply {
                    put("sourceKey", row.sourceKey)
                    put("itemId", row.itemId)
                    put("title", row.title)
                    put("cover", row.cover ?: "")
                    // listFavorites 把 remarks 放在 episodeName 字段里
                    put("remarks", row.episodeName ?: "")
                    put("createdAt", row.updatedAt)
                })
            }
        })

        return root.toString(2)
    }

    /** 合并导入；返回导入的条目数（订阅 + 观看记录 + 收藏）。 */
    fun importJson(context: Context, json: String): Result<Int> = runCatching {
        val root = JSONObject(json)
        val db = VideoDatabase.get(context)
        var count = 0

        root.optJSONObject("prefs")?.let { prefs ->
            if (prefs.has("autoSwitch")) Prefs.setAutoSwitch(context, prefs.optBoolean("autoSwitch"))
            if (prefs.has("autoNext")) Prefs.setAutoNext(context, prefs.optBoolean("autoNext"))
            if (prefs.has("danmaku")) Prefs.setDanmaku(context, prefs.optBoolean("danmaku"))
            if (prefs.has("danmakuApi")) Prefs.setDanmakuApi(context, prefs.optString("danmakuApi"))
            if (prefs.has("danmakuUseDefault")) {
                Prefs.setDanmakuUseDefault(context, prefs.optBoolean("danmakuUseDefault"))
            }
            prefs.optJSONArray("danmakuBlockWords")?.let { arr ->
                Prefs.setDanmakuBlockWords(
                    context,
                    buildList { for (i in 0 until arr.length()) add(arr.optString(i)) },
                )
            }
            if (prefs.has("playbackSpeed")) {
                Prefs.setPlaybackSpeed(context, prefs.optDouble("playbackSpeed", 1.0).toFloat())
            }
            if (prefs.has("resizeMode")) Prefs.setResizeMode(context, prefs.optInt("resizeMode"))
            if (prefs.has("softwareDecode")) {
                Prefs.setSoftwareDecode(context, prefs.optBoolean("softwareDecode"))
            }
            if (prefs.has("renderTexture")) {
                Prefs.setRenderTexture(context, prefs.optBoolean("renderTexture"))
            }
            if (prefs.has("searchGridView")) {
                Prefs.setSearchGridView(context, prefs.optBoolean("searchGridView"))
            }
            if (prefs.has("showPreview")) {
                Prefs.setShowPreview(context, prefs.optBoolean("showPreview", true))
            }
            if (prefs.has("liveShowTime")) {
                Prefs.setLiveShowTime(context, prefs.optBoolean("liveShowTime"))
            }
            if (prefs.has("liveShowSpeed")) {
                Prefs.setLiveShowSpeed(context, prefs.optBoolean("liveShowSpeed"))
            }
            if (prefs.has("liveShowResolution")) {
                Prefs.setLiveShowResolution(context, prefs.optBoolean("liveShowResolution"))
            }
            if (prefs.has("startupLive")) {
                Prefs.setStartupLive(context, prefs.optBoolean("startupLive"))
            }
            if (prefs.has("historyNumIndex")) {
                Prefs.setHistoryNumIndex(context, prefs.optInt("historyNumIndex", 0))
            }
            if (prefs.has("historyMerge")) {
                Prefs.setHistoryMerge(context, prefs.optBoolean("historyMerge"))
            }
            if (prefs.has("playerType")) {
                Prefs.setPlayerType(context, prefs.optInt("playerType", 2))
            }
            if (prefs.has("deviceMode")) {
                Prefs.setDeviceMode(context, prefs.optInt("deviceMode", 0))
            }
            if (prefs.has("remoteTvBox")) {
                Prefs.setRemoteTvBox(context, prefs.optString("remoteTvBox"))
            }
            if (prefs.has("subtitleScale")) {
                Prefs.setSubtitleScale(context, prefs.optDouble("subtitleScale", 1.0).toFloat())
            }
            if (prefs.has("subtitlePosition")) {
                Prefs.setSubtitlePosition(context, prefs.optDouble("subtitlePosition", 0.0).toFloat())
            }
            if (prefs.has("subtitleStyle")) {
                Prefs.setSubtitleStyle(context, prefs.optInt("subtitleStyle", 0))
            }
            if (prefs.has("subtitleDelayMs")) {
                Prefs.setSubtitleDelayMs(context, prefs.optInt("subtitleDelayMs", 0))
            }
            if (prefs.has("homeRec")) {
                Prefs.setHomeRec(context, prefs.optInt("homeRec", 1))
            }
            prefs.optJSONArray("searchSiteKeys")?.let { arr ->
                Prefs.setSearchSiteKeys(
                    context,
                    buildSet { for (i in 0 until arr.length()) add(arr.optString(i)) },
                )
            }
            prefs.optString("siteKey", "").takeIf { it.isNotBlank() }?.let {
                Prefs.setSiteKey(context, it)
            }
            if (prefs.has("liveLastChannel")) {
                Prefs.setLiveLastChannel(context, prefs.optString("liveLastChannel"))
            }
            if (prefs.has("liveChannelReverse")) {
                Prefs.setLiveChannelReverse(context, prefs.optBoolean("liveChannelReverse"))
            }
            if (prefs.has("liveCrossGroup")) {
                Prefs.setLiveCrossGroup(context, prefs.optBoolean("liveCrossGroup"))
            }
            if (prefs.has("liveConnectTimeout")) {
                Prefs.setLiveConnectTimeoutIndex(context, prefs.optInt("liveConnectTimeout", 1))
            }

            prefs.optJSONArray("liveUrls")?.let { live ->
                // addLiveUrl 会前插并去重，倒序写入才能保持导出时的顺序
                for (i in live.length() - 1 downTo 0) {
                    Prefs.addLiveUrl(context, live.optString(i))
                }
            }
            if (prefs.has("liveMergeAll")) {
                Prefs.setLiveMergeAll(context, prefs.optBoolean("liveMergeAll"))
            }
            if (prefs.has("liveActiveUrl")) {
                val active = prefs.optString("liveActiveUrl").takeIf { it.isNotBlank() }
                Prefs.setLiveActiveUrl(context, active?.takeIf { it in Prefs.liveUrls(context) })
            }
            prefs.optJSONArray("searchHistory")?.let { search ->
                Prefs.clearSearchHistory(context)
                for (i in search.length() - 1 downTo 0) {
                    Prefs.addSearchHistory(context, search.optString(i))
                }
            }
        }

        root.optJSONArray("subscriptions")?.let { arr ->
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                val url = o.optString("url").trim()
                if (url.isEmpty()) continue
                db.addSubscription(url, o.optString("name", url))
                count++
            }
        }

        // 导出顺序是新→旧；倒序写入，最后落库的才是最新一条
        root.optJSONArray("history")?.let { arr ->
            for (i in arr.length() - 1 downTo 0) {
                val o = arr.optJSONObject(i) ?: continue
                val sourceKey = o.optString("sourceKey")
                val itemId = o.optString("itemId")
                if (sourceKey.isEmpty() || itemId.isEmpty()) continue
                db.upsertHistory(
                    item = VodItem(
                        id = itemId,
                        sourceKey = sourceKey,
                        title = o.optString("title"),
                        cover = o.optString("cover").ifBlank { null },
                    ),
                    routeName = null,
                    episodeName = o.optString("episodeName").ifBlank { null },
                    positionMs = o.optLong("positionMs"),
                    durationMs = o.optLong("durationMs"),
                )
                count++
            }
        }

        root.optJSONArray("favorites")?.let { arr ->
            for (i in arr.length() - 1 downTo 0) {
                val o = arr.optJSONObject(i) ?: continue
                val sourceKey = o.optString("sourceKey")
                val itemId = o.optString("itemId")
                if (sourceKey.isEmpty() || itemId.isEmpty()) continue
                db.addFavorite(
                    VodItem(
                        id = itemId,
                        sourceKey = sourceKey,
                        title = o.optString("title"),
                        cover = o.optString("cover").ifBlank { null },
                        remarks = o.optString("remarks").ifBlank { null },
                    )
                )
                count++
            }
        }

        count
    }
}
