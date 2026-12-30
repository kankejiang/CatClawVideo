package com.catclaw.video.data.update

import android.content.Context
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.provider.VodRepository
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.atomic.AtomicBoolean

/**
 * 更新提醒：启动后后台扫描收藏与观看历史里的影片，比对详情接口最新集数。
 *
 * <p>基线：已有的状态记录保留 [VideoDatabase.VideoUpdateRow.knownEpisodes]；
 * 首次扫描时若收藏 remarks 能解析出集数（如「更新至12集」「全24集」），就以它为基线，
 * 否则以当前最新集数为基线。之后每次扫描只把「比已知集数多出来的集数」累加进待更新数，
 * 用户打开该影片详情后清零。</p>
 */
class VideoUpdateTracker(
    private val context: Context,
    private val db: VideoDatabase,
    private val repo: VodRepository,
    private val sitesProvider: () -> List<VodSite>,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _updates = MutableStateFlow<Map<Pair<String, String>, VideoDatabase.VideoUpdateRow>>(emptyMap())
    val updates: StateFlow<Map<Pair<String, String>, VideoDatabase.VideoUpdateRow>> = _updates.asStateFlow()
    private val started = AtomicBoolean(false)

    /** 启动时调用一次：先读本地缓存让角标立即出现，再等订阅站点恢复完成后后台扫描。 */
    fun startOnAppLaunch() {
        if (!started.compareAndSet(false, true)) return
        scope.launch {
            reload()
            // 启动时订阅恢复是异步的；等站点就绪（最多约 15 秒）再扫描，否则所有条目都会被跳过。
            var wait = 0
            while (wait < 60 && sitesProvider().none { it.playable }) {
                delay(250)
                wait++
            }
            if (sitesProvider().none { it.playable }) return@launch
            delay(800)
            scanInternal()
        }
    }

    suspend fun reload() = withContext(Dispatchers.IO) {
        val rows = runCatching { db.listVideoUpdates() }.getOrDefault(emptyList())
        _updates.value = rows.associateBy { it.sourceKey to it.itemId }
    }

    /** 手动触发一轮扫描（当前仅启动时自动调用，保留给后续入口）。 */
    fun scanNow() {
        scope.launch { scanInternal() }
    }

    private suspend fun scanInternal() {
        val favorites = runCatching { db.listFavorites() }.getOrDefault(emptyList())
        val history = runCatching {
            db.listHistory(
                200,
                Prefs.historyLimit(context),
                Prefs.historyMerge(context),
            )
        }.getOrDefault(emptyList())
        val entries = LinkedHashMap<Pair<String, String>, ScanEntry>()
        favorites.forEach { row ->
            entries[row.sourceKey to row.itemId] = ScanEntry(
                row.sourceKey, row.itemId, row.title, row.cover, row.episodeName,
            )
        }
        history.forEach { row ->
            val key = row.sourceKey to row.itemId
            if (key !in entries) {
                entries[key] = ScanEntry(row.sourceKey, row.itemId, row.title, row.cover, null)
            }
        }
        val validKeys = entries.keys
        runCatching { db.pruneVideoUpdates(validKeys) }
        reload()
        if (entries.isEmpty()) return

        val sites = sitesProvider()
        val failedSites = mutableMapOf<String, Int>()
        entries.values.forEach { entry ->
            val candidates = mutableListOf<Pair<VodSite, String>>()
            sites.firstOrNull { it.key == entry.sourceKey && it.playable }?.let {
                candidates.add(it to entry.itemId)
            }
            runCatching { db.findAlias(entry.sourceKey, entry.itemId) }.getOrNull()?.let { alias ->
                sites.firstOrNull { it.key == alias.targetSourceKey && it.playable }?.let { site ->
                    if (candidates.none { it.first.key == site.key && it.second == alias.targetItemId }) {
                        candidates.add(site to alias.targetItemId)
                    }
                }
            }
            var summary: Pair<Int, String?>? = null
            var usedSiteKey: String? = null
            for ((site, itemId) in candidates) {
                if ((failedSites[site.key] ?: 0) >= 2) continue
                val detail = withTimeoutOrNull(12_000) {
                    runCatching {
                        repo.getDetail(
                            site,
                            VodItem(
                                id = itemId,
                                sourceKey = site.key,
                                title = entry.title,
                                cover = entry.cover,
                                remarks = entry.remarks,
                            ),
                        )
                    }.getOrNull()
                }
                val best = detail?.sources?.maxByOrNull { it.episodes.size }
                if (best != null && best.episodes.isNotEmpty()) {
                    summary = best.episodes.size to best.episodes.lastOrNull()?.name
                    usedSiteKey = site.key
                    break
                }
                failedSites[site.key] = (failedSites[site.key] ?: 0) + 1
            }
            if (summary != null) {
                usedSiteKey?.let { failedSites.remove(it) }
                applyScanResult(entry, summary.first, summary.second)
            }
        }
        reload()
    }

    private fun applyScanResult(entry: ScanEntry, episodes: Int, latest: String?) {
        if (episodes <= 0) return
        val key = entry.sourceKey to entry.itemId
        val row = synchronized(this@VideoUpdateTracker) {
            val existing = runCatching { db.getVideoUpdate(entry.sourceKey, entry.itemId) }.getOrNull()
            val now = System.currentTimeMillis()
            val row = if (existing == null) {
                val baseline = parseEpisodeCount(entry.remarks)
                if (baseline > 0 && episodes > baseline) {
                    VideoDatabase.VideoUpdateRow(
                        entry.sourceKey, entry.itemId, entry.title, entry.cover,
                        episodes, episodes - baseline, latest, now,
                    )
                } else {
                    VideoDatabase.VideoUpdateRow(
                        entry.sourceKey, entry.itemId, entry.title, entry.cover,
                        episodes, 0, latest, now,
                    )
                }
            } else if (episodes > existing.knownEpisodes) {
                existing.copy(
                    title = entry.title.ifBlank { existing.title },
                    cover = entry.cover ?: existing.cover,
                    knownEpisodes = episodes,
                    newEpisodes = existing.newEpisodes + (episodes - existing.knownEpisodes),
                    latestEpisode = latest ?: existing.latestEpisode,
                    checkedAt = now,
                )
            } else {
                existing.copy(
                    title = entry.title.ifBlank { existing.title },
                    cover = entry.cover ?: existing.cover,
                    latestEpisode = latest ?: existing.latestEpisode,
                    checkedAt = now,
                )
            }
            runCatching { db.upsertVideoUpdate(row) }
            row
        }
        _updates.value = _updates.value + (key to row)
    }

    /** 用户打开某片详情：已查看过的更新清零，并把已知集数推进到当前最新。 */
    fun recordDetailSeen(
        item: VodItem,
        currentEpisodes: Int,
        latestEpisode: String?,
    ) {
        if (currentEpisodes <= 0 || item.sourceKey.isBlank() || item.id.isBlank()) return
        scope.launch {
            val key = item.sourceKey to item.id
            val row = synchronized(this@VideoUpdateTracker) {
                runCatching {
                    db.markVideoUpdateSeen(
                        item.sourceKey,
                        item.id,
                        item.title,
                        item.cover,
                        currentEpisodes,
                        latestEpisode,
                    )
                }
                runCatching { db.getVideoUpdate(item.sourceKey, item.id) }.getOrNull()
            }
            if (row != null) _updates.value = _updates.value + (key to row)
        }
    }

    /** 收藏/历史被删除或清空后，把已经不在片库里的影片记录清掉，避免角标残留。 */
    fun pruneToLibrary() {
        scope.launch {
            val favorites = runCatching { db.listFavorites() }.getOrDefault(emptyList())
            val history = runCatching {
                db.listHistory(
                    200,
                    Prefs.historyLimit(context),
                    Prefs.historyMerge(context),
                )
            }.getOrDefault(emptyList())
            val valid = (favorites.map { it.sourceKey to it.itemId } +
                history.map { it.sourceKey to it.itemId }).toSet()
            runCatching { db.pruneVideoUpdates(valid) }
            reload()
        }
    }

    private data class ScanEntry(
        val sourceKey: String,
        val itemId: String,
        val title: String,
        val cover: String?,
        val remarks: String?,
    )

    companion object {
        private val EPISODE_PATTERNS = listOf(
            Regex("全\\s*(\\d+)\\s*[集期话]"),
            Regex("更新(?:至|到)?\\s*第?\\s*(\\d+)\\s*[集期话]"),
            Regex("第?\\s*(\\d+)\\s*[集期话]\\s*全"),
            Regex("共\\s*(\\d+)\\s*[集期话]"),
            Regex("(\\d+)\\s*[集期话]"),
        )

        /** 从收藏 remarks（如「更新至12集」「全24集」「12集全」）解析集数。 */
        fun parseEpisodeCount(remarks: String?): Int {
            val text = remarks?.trim().orEmpty()
            if (text.isEmpty()) return 0
            for (pattern in EPISODE_PATTERNS) {
                val value = pattern.find(text)?.groupValues?.getOrNull(1)?.toIntOrNull()
                if (value != null && value > 0) return value
            }
            return 0
        }
    }
}