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
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        // 单机影视壳，升级策略取「补列」而非重建（用户历史不能丢）
        if (oldVersion < 2) {
            runCatching { db.execSQL("ALTER TABLE play_history ADD COLUMN route_name TEXT") }
            runCatching { db.execSQL("ALTER TABLE play_history ADD COLUMN episode_name TEXT") }
        }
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
            arrayOf("source_key", "item_id", "title", "cover", "episode_name", "position_ms", "duration_ms", "updated_at"),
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
            arrayOf("source_key", "item_id", "title", "cover", "episode_name", "position_ms", "duration_ms", "updated_at"),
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
            arrayOf("source_key", "item_id", "title", "cover", "remarks", "created_at"),
            null, null, null, null, "created_at DESC"
        ).use { c ->
            while (c.moveToNext()) {
                out.add(
                    HistoryRow(
                        sourceKey = c.getString(0),
                        itemId = c.getString(1),
                        title = c.getString(2),
                        cover = c.getString(3),
                        episodeName = null,
                        positionMs = 0,
                        durationMs = 0,
                        updatedAt = c.getLong(5),
                    )
                )
            }
        }
        return out
    }

    companion object {
        private const val NAME = "catclaw_video.db"
        private const val VERSION = 2

        @Volatile
        private var instance: VideoDatabase? = null

        fun get(context: Context): VideoDatabase =
            instance ?: synchronized(this) {
                instance ?: VideoDatabase(context.applicationContext).also { instance = it }
            }
    }
}
