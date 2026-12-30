package com.catclaw.video.data.db

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import com.catclaw.video.data.model.VodItem

/**
 * 本地库（对应 MAUI 版 `VideoDatabase`）。
 *
 * <p>MAUI 版用 sqlite-net 只有 4 张表；这一版先移植主链路真正需要的三张：
 * 订阅源、播放历史、收藏。原版「没有 schema 版本、逐列 ALTER TABLE 补列、
 * `SourceKey+ItemId` 查询全表扫」的问题，这里补上版本号与索引。</p>
 */
class VideoDatabase(context: Context) : SQLiteOpenHelper(context, NAME, null, VERSION) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE subscriptions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                url TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL DEFAULT '',
                added_at INTEGER NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        db.execSQL(
            """
            CREATE TABLE play_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source_key TEXT NOT NULL,
                item_id TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                cover TEXT,
                route_name TEXT,
                episode_name TEXT,
                position_ms INTEGER NOT NULL DEFAULT 0,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                updated_at INTEGER NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        // 原版按 SourceKey+ItemId 找历史是全表扫；这里建唯一索引
        db.execSQL("CREATE UNIQUE INDEX idx_history_key ON play_history(source_key, item_id)")
        db.execSQL("CREATE INDEX idx_history_updated ON play_history(updated_at DESC)")

        db.execSQL(
            """
            CREATE TABLE favorites (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source_key TEXT NOT NULL,
                item_id TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                cover TEXT,
                year TEXT,
                remarks TEXT,
                created_at INTEGER NOT NULL DEFAULT 0
            )
            """.trimIndent()
        )
        db.execSQL("CREATE UNIQUE INDEX idx_fav_key ON favorites(source_key, item_id)")
        createAliasTable(db)
        createVideoUpdateTable(db)
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        // 单机影视壳，升级策略取「补列」而非重建（用户历史不能丢）
        if (oldVersion < 2) {
            runCatching { db.execSQL("ALTER TABLE play_history ADD COLUMN route_name TEXT") }
            runCatching { db.execSQL("ALTER TABLE play_history ADD COLUMN episode_name TEXT") }
        }
        if (oldVersion < 3) {
            createAliasTable(db)
        }
        if (oldVersion < 4) {
            createVideoUpdateTable(db)
        }
    }

    private fun createVideoUpdateTable(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS video_updates (
                source_key TEXT NOT NULL,
                item_id TEXT NOT NULL,
                title TEXT NOT NULL DEFAULT '',
                cover TEXT,
                known_episodes INTEGER NOT NULL DEFAULT 0,
                new_episodes INTEGER NOT NULL DEFAULT 0,
                latest_episode TEXT,
                checked_at INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (source_key, item_id)
            )
            """.trimIndent()
        )
    }

    private fun createAliasTable(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS source_aliases (
                origin_source_key TEXT NOT NULL,
                origin_item_id TEXT NOT NULL,
                target_source_key TEXT NOT NULL,
                target_item_id TEXT NOT NULL,
                target_title TEXT NOT NULL DEFAULT '',
                target_cover TEXT,
                target_category TEXT,
                target_year TEXT,
                target_remarks TEXT,
                target_site_name TEXT,
                target_score REAL NOT NULL DEFAULT 0,
                updated_at INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (origin_source_key, origin_item_id)
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS idx_alias_target ON source_aliases(target_source_key, target_item_id)")
    }

    // ── 订阅 ────────────────────────────────────────────────────

    fun addSubscription(url: String, name: String) {
        val cv = ContentValues().apply {
            put("url", url)
            put("name", name)
            put("added_at", System.currentTimeMillis())
        }
        writableDatabase.insertWithOnConflict(
            "subscriptions", null, cv, SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    /** 当前保存的订阅名称（重新使用旧订阅时保留用户改过的名字）。 */
    fun subscriptionName(url: String): String? =
        readableDatabase.query(
            "subscriptions", arrayOf("name"), "url = ?", arrayOf(url), null, null, null
        ).use { c -> if (c.moveToFirst()) c.getString(0) else null }

    /** 只改名称，不重置 added_at（列表顺序保持稳定）。 */
    fun renameSubscription(url: String, name: String): Int {
        val cv = ContentValues().apply { put("name", name) }
        return writableDatabase.update("subscriptions", cv, "url = ?", arrayOf(url))
    }

    fun listSubscriptions(): List<Pair<String, String>> =
        listSubscriptionRows().map { it.url to it.name }

    /** 订阅行（源配置页的「已保存订阅」列表用，带添加时间做稳定排序）。 */
    data class SubscriptionRow(
        val url: String,
        val name: String,
        val addedAt: Long,
    )

    fun listSubscriptionRows(): List<SubscriptionRow> {
        val out = mutableListOf<SubscriptionRow>()
        readableDatabase.query(
            "subscriptions", arrayOf("url", "name", "added_at"), null, null, null, null, "added_at DESC"
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    SubscriptionRow(
                        url = c.getString(0),
                        name = c.getString(1),
                        addedAt = c.getLong(2),
                    )
                )
            }
        }
        return out
    }

    fun removeSubscription(url: String) {
        writableDatabase.delete("subscriptions", "url = ?", arrayOf(url))
    }

    // ── 播放历史 ────────────────────────────────────────────────

    /**
     * 按「影片」维度的 upsert：`source_key + item_id` 命中就覆盖进度，否则插入。
     * 与原版语义一致（同一部片只留最近一条进度）。
     *
     * <p>TODO TVBox `HISTORY_MERGE`：开启后插入前先删掉其它站点上同名的记录；
     * `keepMax` 为 TVBox `HISTORY_NUM` 对应的保留条数（30/50/100）。</p>
     */
    fun upsertHistory(
        item: VodItem,
        routeName: String?,
        episodeName: String?,
        positionMs: Long,
        durationMs: Long,
        keepMax: Int = 500,
        mergeSameName: Boolean = false,
    ) {
        if (mergeSameName) {
            val name = item.title.trim()
            if (name.isNotEmpty()) {
                writableDatabase.delete(
                    "play_history",
                    "title = ? AND NOT (source_key = ? AND item_id = ?)",
                    arrayOf(name, item.sourceKey, item.id),
                )
            }
        }
        val cv = ContentValues().apply {
            put("source_key", item.sourceKey)
            put("item_id", item.id)
            put("title", item.title)
            put("cover", item.cover)
            put("route_name", routeName)
            put("episode_name", episodeName)
            put("position_ms", positionMs)
            put("duration_ms", durationMs)
            put("updated_at", System.currentTimeMillis())
        }
        writableDatabase.insertWithOnConflict(
            "play_history", null, cv, SQLiteDatabase.CONFLICT_REPLACE
        )
        trimHistory(keepMax)
    }

    /** 只保留最近 [keepMax] 条记录（TVBox 的 `dao.reserver(hisNum)`）。 */
    fun trimHistory(keepMax: Int) {
        val limit = keepMax.coerceAtLeast(1)
        writableDatabase.execSQL(
            """
            DELETE FROM play_history WHERE id NOT IN (
                SELECT id FROM play_history ORDER BY updated_at DESC LIMIT $limit
            )
            """.trimIndent()
        )
    }

    data class HistoryRow(
        val sourceKey: String,
        val itemId: String,
        val title: String,
        val cover: String?,
        val episodeName: String?,
        val positionMs: Long,
        val durationMs: Long,
        val updatedAt: Long,
        val routeName: String? = null,
        val year: String? = null,
    )

    /**
     * 读取观看记录。
     *
     * <p>与 TVBox `getAllVodRecord` 一致：先按 [keepMax] 裁剪数据库，
     * 开启 [mergeSameName] 时同名影片只保留最新一条，最后按 [limit] 返回。</p>
     */
    fun listHistory(
        limit: Int = 100,
        keepMax: Int = 500,
        mergeSameName: Boolean = false,
    ): List<HistoryRow> {
        trimHistory(keepMax)
        val out = mutableListOf<HistoryRow>()
        readableDatabase.query(
            "play_history",
            arrayOf("source_key", "item_id", "title", "cover", "episode_name", "position_ms", "duration_ms", "updated_at", "route_name"),
            null, null, null, null, "updated_at DESC", keepMax.coerceAtLeast(1).toString()
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    HistoryRow(
                        sourceKey = c.getString(0),
                        itemId = c.getString(1),
                        title = c.getString(2),
                        cover = c.getString(3),
                        episodeName = c.getString(4),
                        positionMs = c.getLong(5),
                        durationMs = c.getLong(6),
                        updatedAt = c.getLong(7),
                        routeName = c.getString(8),
                    )
                )
            }
        }
        if (!mergeSameName) return out.take(limit)
        val names = mutableSetOf<String>()
        return out.filter { row ->
            val name = row.title.trim()
            name.isEmpty() || names.add(name)
        }.take(limit)
    }

    /** 打开详情页时恢复续看位置。 */
    fun findHistory(sourceKey: String, itemId: String): HistoryRow? {        readableDatabase.query(
            "play_history",
            arrayOf("source_key", "item_id", "title", "cover", "episode_name", "position_ms", "duration_ms", "updated_at", "route_name"),
            "source_key = ? AND item_id = ?", arrayOf(sourceKey, itemId),
            null, null, null, "1"
        ).use { c ->
            if (!c.moveToNext()) return null
            return HistoryRow(
                sourceKey = c.getString(0),
                itemId = c.getString(1),
                title = c.getString(2),
                cover = c.getString(3),
                episodeName = c.getString(4),
                positionMs = c.getLong(5),
                durationMs = c.getLong(6),
                updatedAt = c.getLong(7),
                routeName = c.getString(8),
            )
        }
    }

    /** 删除单条观看记录（「我的」页行内操作）。 */
    fun deleteHistory(sourceKey: String, itemId: String) {
        writableDatabase.delete(
            "play_history",
            "source_key = ? AND item_id = ?",
            arrayOf(sourceKey, itemId),
        )
    }

    /** 清空全部观看记录（确认弹窗之后调用，调用方负责二次确认）。 */
    fun clearHistory() {
        writableDatabase.delete("play_history", null, null)
    }

    // ── 收藏 ────────────────────────────────────────────────────

    fun addFavorite(item: VodItem) {
        val cv = ContentValues().apply {
            put("source_key", item.sourceKey)
            put("item_id", item.id)
            put("title", item.title)
            put("cover", item.cover)
            put("year", item.year)
            put("remarks", item.remarks)
            put("created_at", System.currentTimeMillis())
        }
        writableDatabase.insertWithOnConflict(
            "favorites", null, cv, SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    fun removeFavorite(sourceKey: String, itemId: String) {
        writableDatabase.delete("favorites", "source_key = ? AND item_id = ?", arrayOf(sourceKey, itemId))
    }

    // ── 跨源别名 ────────────────────────────────────────────────

    data class SourceAliasRow(
        val originSourceKey: String,
        val originItemId: String,
        val targetSourceKey: String,
        val targetItemId: String,
        val targetTitle: String,
        val targetCover: String?,
        val targetCategory: String?,
        val targetYear: String?,
        val targetRemarks: String?,
        val targetSiteName: String?,
        val targetScore: Double,
        val updatedAt: Long,
    ) {
        fun toVodItem(): VodItem = VodItem(
            id = targetItemId,
            sourceKey = targetSourceKey,
            title = targetTitle,
            cover = targetCover,
            category = targetCategory,
            year = targetYear,
            remarks = targetRemarks,
            score = targetScore,
            siteName = targetSiteName,
        )
    }

    /** 收藏/历史仍以 origin 为稳定身份；这条记录把当前订阅里验证过的目标源挂在它下面。 */
    fun saveAlias(originSourceKey: String, originItemId: String, target: VodItem, targetSiteName: String) {
        val cv = ContentValues().apply {
            put("origin_source_key", originSourceKey)
            put("origin_item_id", originItemId)
            put("target_source_key", target.sourceKey)
            put("target_item_id", target.id)
            put("target_title", target.title)
            put("target_cover", target.cover)
            put("target_category", target.category)
            put("target_year", target.year)
            put("target_remarks", target.remarks)
            put("target_site_name", targetSiteName)
            put("target_score", target.score)
            put("updated_at", System.currentTimeMillis())
        }
        writableDatabase.insertWithOnConflict(
            "source_aliases", null, cv, SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    fun findAlias(originSourceKey: String, originItemId: String): SourceAliasRow? =
        readableDatabase.query(
            "source_aliases",
            arrayOf(
                "origin_source_key", "origin_item_id", "target_source_key", "target_item_id",
                "target_title", "target_cover", "target_category", "target_year",
                "target_remarks", "target_site_name", "target_score", "updated_at",
            ),
            "origin_source_key = ? AND origin_item_id = ?",
            arrayOf(originSourceKey, originItemId),
            null, null, null, "1",
        ).use { c ->
            if (!c.moveToNext()) return null
            SourceAliasRow(
                originSourceKey = c.getString(0),
                originItemId = c.getString(1),
                targetSourceKey = c.getString(2),
                targetItemId = c.getString(3),
                targetTitle = c.getString(4),
                targetCover = c.getString(5),
                targetCategory = c.getString(6),
                targetYear = c.getString(7),
                targetRemarks = c.getString(8),
                targetSiteName = c.getString(9),
                targetScore = c.getDouble(10),
                updatedAt = c.getLong(11),
            )
        }

    fun removeAlias(originSourceKey: String, originItemId: String) {
        writableDatabase.delete(
            "source_aliases",
            "origin_source_key = ? AND origin_item_id = ?",
            arrayOf(originSourceKey, originItemId),
        )
    }

    fun isFavorite(sourceKey: String, itemId: String): Boolean {
        readableDatabase.query(
            "favorites", arrayOf("id"), "source_key = ? AND item_id = ?",
            arrayOf(sourceKey, itemId), null, null, null, "1"
        ).use { return it.moveToNext() }
    }

    fun listFavorites(): List<HistoryRow> {
        val out = mutableListOf<HistoryRow>()
        readableDatabase.query(
            "favorites",
            arrayOf("source_key", "item_id", "title", "cover", "remarks", "created_at", "year"),
            null, null, null, null, "created_at DESC"
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    HistoryRow(
                        sourceKey = c.getString(0),
                        itemId = c.getString(1),
                        title = c.getString(2),
                        cover = c.getString(3),
                        // 收藏表里的 remarks 存进 episodeName：列表页不展示，但配置备份与更新扫描都靠它
                        episodeName = c.getString(4),
                        positionMs = 0,
                        durationMs = 0,
                        updatedAt = c.getLong(5),
                        year = c.getString(6),
                    )
                )
            }
        }
        return out
    }

    // ── 更新提醒（收藏/历史影片的已出现集数与待看更新数） ──────────

    data class VideoUpdateRow(
        val sourceKey: String,
        val itemId: String,
        val title: String,
        val cover: String?,
        val knownEpisodes: Int,
        val newEpisodes: Int,
        val latestEpisode: String?,
        val checkedAt: Long,
    )

    fun listVideoUpdates(): List<VideoUpdateRow> {
        val out = mutableListOf<VideoUpdateRow>()
        readableDatabase.query(
            "video_updates",
            arrayOf(
                "source_key", "item_id", "title", "cover",
                "known_episodes", "new_episodes", "latest_episode", "checked_at",
            ),
            null, null, null, null, "checked_at DESC",
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    VideoUpdateRow(
                        sourceKey = c.getString(0),
                        itemId = c.getString(1),
                        title = c.getString(2),
                        cover = c.getString(3),
                        knownEpisodes = c.getInt(4),
                        newEpisodes = c.getInt(5),
                        latestEpisode = c.getString(6),
                        checkedAt = c.getLong(7),
                    )
                )
            }
        }
        return out
    }

    fun getVideoUpdate(sourceKey: String, itemId: String): VideoUpdateRow? =
        readableDatabase.query(
            "video_updates",
            arrayOf(
                "source_key", "item_id", "title", "cover",
                "known_episodes", "new_episodes", "latest_episode", "checked_at",
            ),
            "source_key = ? AND item_id = ?", arrayOf(sourceKey, itemId),
            null, null, null, "1",
        ).use { c ->
            if (!c.moveToNext()) return null
            VideoUpdateRow(
                sourceKey = c.getString(0),
                itemId = c.getString(1),
                title = c.getString(2),
                cover = c.getString(3),
                knownEpisodes = c.getInt(4),
                newEpisodes = c.getInt(5),
                latestEpisode = c.getString(6),
                checkedAt = c.getLong(7),
            )
        }

    fun upsertVideoUpdate(row: VideoUpdateRow) {
        val cv = ContentValues().apply {
            put("source_key", row.sourceKey)
            put("item_id", row.itemId)
            put("title", row.title)
            put("cover", row.cover)
            put("known_episodes", row.knownEpisodes)
            put("new_episodes", row.newEpisodes)
            put("latest_episode", row.latestEpisode)
            put("checked_at", row.checkedAt)
        }
        writableDatabase.insertWithOnConflict(
            "video_updates", null, cv, SQLiteDatabase.CONFLICT_REPLACE
        )
    }

    fun deleteVideoUpdate(sourceKey: String, itemId: String) {
        writableDatabase.delete(
            "video_updates", "source_key = ? AND item_id = ?", arrayOf(sourceKey, itemId)
        )
    }

    fun pruneVideoUpdates(validKeys: Set<Pair<String, String>>) {
        val existing = listVideoUpdates()
        existing.forEach { row ->
            if ((row.sourceKey to row.itemId) !in validKeys) {
                deleteVideoUpdate(row.sourceKey, row.itemId)
            }
        }
    }

    /** 打开详情即视为已查看更新：清掉红点并把已知集数推进到当前最新。 */
    fun markVideoUpdateSeen(
        sourceKey: String,
        itemId: String,
        title: String,
        cover: String?,
        currentEpisodes: Int,
        latestEpisode: String?,
    ) {
        if (currentEpisodes <= 0) return
        val existing = getVideoUpdate(sourceKey, itemId)
        val known = maxOf(existing?.knownEpisodes ?: 0, currentEpisodes)
        upsertVideoUpdate(
            VideoUpdateRow(
                sourceKey = sourceKey,
                itemId = itemId,
                title = title.ifBlank { existing?.title.orEmpty() },
                cover = cover ?: existing?.cover,
                knownEpisodes = known,
                newEpisodes = 0,
                latestEpisode = latestEpisode ?: existing?.latestEpisode,
                checkedAt = System.currentTimeMillis(),
            )
        )
    }

    companion object {
        private const val NAME = "catclaw_video.db"
        private const val VERSION = 4

        @Volatile
        private var instance: VideoDatabase? = null

        fun get(context: Context): VideoDatabase =
            instance ?: synchronized(this) {
                instance ?: VideoDatabase(context.applicationContext).also { instance = it }
            }
    }
}
