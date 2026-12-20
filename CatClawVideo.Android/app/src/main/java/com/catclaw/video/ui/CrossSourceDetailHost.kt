package com.catclaw.video.ui

import android.os.SystemClock
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.video.app.AppContainer
import com.catclaw.video.data.model.VodDetail
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodPlaySource
import com.catclaw.video.data.model.VodEpisode
import com.catclaw.video.data.prefs.Prefs
import com.catclaw.video.data.provider.CrossSourceCandidate
import com.catclaw.video.data.provider.CrossSourceRules
import com.catclaw.video.ui.components.CrossSourceSearchSheet
import com.catclaw.video.ui.components.LocalSnackbar
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/**
 * 详情页的跨源找回编排层：
 * 原收藏身份始终是 originalItem；activeItem 只是当前验证可用的播放目标。
 * 这样收藏/历史不会因为换源被删掉或改死，别名保存在 source_aliases。
 */
@Composable
internal fun CrossSourceDetailHost(
    container: AppContainer,
    originalItem: VodItem,
    onBack: () -> Unit,
    onPlay: (VodItem, VodPlaySource, VodEpisode, Int, Long) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val snackbar = LocalSnackbar.current
    val originalKey = "${originalItem.sourceKey}#${originalItem.id}"

    var activeItem by remember(originalItem.sourceKey, originalItem.id) { mutableStateOf(originalItem) }
    var aliasTried by remember(originalItem.sourceKey, originalItem.id) { mutableStateOf(false) }
    var autoTried by remember(originalItem.sourceKey, originalItem.id) { mutableStateOf(false) }
    var excludedSiteKeys by remember(originalItem.sourceKey, originalItem.id) {
        mutableStateOf(setOf(originalItem.sourceKey))
    }

    var sheetOpen by remember { mutableStateOf(false) }
    var searching by remember { mutableStateOf(false) }
    var candidates by remember { mutableStateOf<List<CrossSourceCandidate>>(emptyList()) }
    var sitesTotal by remember { mutableIntStateOf(0) }
    var sitesDone by remember { mutableIntStateOf(0) }
    var validatingKey by remember { mutableStateOf<String?>(null) }
    var failedKeys by remember { mutableStateOf<Set<String>>(emptySet()) }
    var message by remember { mutableStateOf<String?>(null) }
    var autoSearch by remember { mutableStateOf(false) }
    var searchJob by remember { mutableStateOf<Job?>(null) }

    fun keyOf(item: VodItem): String = "${item.sourceKey}#${item.id}"

    suspend fun validateDetail(item: VodItem): VodDetail? {
        val site = container.sites.value.firstOrNull {
            it.key == item.sourceKey && it.playable
        } ?: return null
        return withTimeoutOrNull(6_000L) {
            runCatching { container.repo.getDetail(site, item) }.getOrNull()
        }?.takeIf { it.sources.isNotEmpty() }
    }

    suspend fun applyCandidate(candidate: CrossSourceCandidate, detail: VodDetail) {
        val target = candidate.item
        val site = container.sites.value.firstOrNull {
            it.key == target.sourceKey && it.playable
        } ?: return
        val oldHistory = withContext(Dispatchers.IO) {
            container.db.findHistory(activeItem.sourceKey, activeItem.id)
                ?: container.db.findHistory(originalItem.sourceKey, originalItem.id)
        }
        val mapped = CrossSourceRules.pickPlayback(
            sources = detail.sources,
            routeName = oldHistory?.routeName,
            episodeName = oldHistory?.episodeName,
            positionMs = oldHistory?.positionMs ?: 0L,
        )
        container.cacheDetail(keyOf(target), detail)
        withContext(Dispatchers.IO) {
            container.db.saveAlias(
                originSourceKey = originalItem.sourceKey,
                originItemId = originalItem.id,
                target = target,
                targetSiteName = site.name,
            )
            if (oldHistory != null && mapped != null) {
                container.db.upsertHistory(
                    item = target,
                    routeName = mapped.routeName,
                    episodeName = mapped.episodeName,
                    positionMs = oldHistory.positionMs.coerceAtLeast(0L),
                    durationMs = oldHistory.durationMs,
                )
                if (oldHistory.sourceKey != target.sourceKey || oldHistory.itemId != target.id) {
                    container.db.deleteHistory(oldHistory.sourceKey, oldHistory.itemId)
                }
            }
        }
        searchJob?.cancel()
        searching = false
        validatingKey = null
        sheetOpen = false
        message = null
        activeItem = target
        snackbar.show(
            if (oldHistory != null && mapped != null) {
                "已切到 ${site.name} · ${mapped.episodeName} · 进度已接续"
            } else {
                "已切到 ${site.name}"
            }
        )
    }

    fun beginSearch(auto: Boolean) {
        if (searching) return
        searchJob?.cancel()
        sheetOpen = true
        autoSearch = auto
        searching = true
        candidates = emptyList()
        sitesDone = 0
        validatingKey = null
        failedKeys = emptySet()
        message = null
        val sites = container.sites.value.filter {
            it.playable && it.declaredSearch && it.key !in excludedSiteKeys
        }
        val siteNames = sites.associate { it.key to it.name }
        sitesTotal = sites.size
        if (sites.isEmpty()) {
            searching = false
            message = "当前订阅没有其他可用的可搜站点"
            return
        }
        val queries = CrossSourceRules.titleQueries(originalItem.title)
        searchJob = scope.launch {
            val deadline = SystemClock.elapsedRealtime() + 8_000L
            try {
                for (query in queries) {
                    if (SystemClock.elapsedRealtime() >= deadline) break
                    if (candidates.any { it.exact }) break
                    sitesDone = 0
                    val remaining = (deadline - SystemClock.elapsedRealtime()).coerceAtLeast(1L)
                    withTimeoutOrNull(remaining) {
                        container.repo.searchAll(
                            sites = sites,
                            keyword = query,
                            limitPerSite = 20,
                            concurrency = 5,
                            onPartial = { part ->
                                withContext(Dispatchers.Main) {
                                    val enriched = part.map { item ->
                                        if (item.siteName.isNullOrBlank()) {
                                            item.copy(siteName = siteNames[item.sourceKey])
                                        } else {
                                            item
                                        }
                                    }
                                    val merged = (candidates.map { it.item } + enriched)
                                        .distinctBy { keyOf(it) }
                                    candidates = CrossSourceRules.rank(
                                        originalItem.title,
                                        originalItem.year,
                                        merged,
                                        originalItem.category,
                                    )
                                }
                            },
                            onSiteDone = { _, _ ->
                                withContext(Dispatchers.Main) { sitesDone += 1 }
                            },
                        )
                    }
                }
                searching = false
                if (autoSearch) {
                    val exact = candidates.filter { it.exact && keyOf(it.item) !in failedKeys }
                    if (exact.isNotEmpty()) {
                        for (candidate in exact) {
                            val candidateKey = keyOf(candidate.item)
                            validatingKey = candidateKey
                            message = "正在验证同名候选：${candidate.item.siteName ?: candidate.item.sourceKey}"
                            val detail = validateDetail(candidate.item)
                            if (detail != null) {
                                applyCandidate(candidate, detail)
                                return@launch
                            }
                            failedKeys = failedKeys + candidateKey
                        }
                        validatingKey = null
                        message = "同名候选都未能验证出可播线路，可以手动选择或重试"
                    } else if (candidates.isNotEmpty()) {
                        message = "没有同名结果；相似影片已列在下面，请手动选择"
                    } else if (message == null) {
                        message = "没有找到同名或相似影片"
                    }
                } else if (candidates.isEmpty() && message == null) {
                    message = "当前订阅里没有搜到同名或相似影片"
                }
            } catch (ce: CancellationException) {
                throw ce
            } catch (t: Throwable) {
                searching = false
                validatingKey = null
                if (message == null) message = "搜索失败：${t.message ?: t.javaClass.simpleName}"
            }
        }
    }

    fun handleDetailFailed(failedItem: VodItem, reason: String) {
        scope.launch {
            val canonicalFailed = failedItem.sourceKey == originalItem.sourceKey &&
                failedItem.id == originalItem.id
            if (canonicalFailed && !aliasTried) {
                aliasTried = true
                val alias = withContext(Dispatchers.IO) {
                    runCatching { container.db.findAlias(originalItem.sourceKey, originalItem.id) }.getOrNull()
                }
                if (alias != null) {
                    val target = alias.toVodItem()
                    val targetSite = container.sites.value.firstOrNull {
                        it.key == target.sourceKey && it.playable
                    }
                    if (targetSite != null) {
                        activeItem = target
                        return@launch
                    }
                    withContext(Dispatchers.IO) {
                        container.db.removeAlias(originalItem.sourceKey, originalItem.id)
                    }
                }
            } else if (!canonicalFailed) {
                // 旧别名目标也失效：先清掉别名，避免下次进入又在不可用目标上撞一次。
                withContext(Dispatchers.IO) {
                    container.db.removeAlias(originalItem.sourceKey, originalItem.id)
                }
                aliasTried = true
            }
            excludedSiteKeys = excludedSiteKeys + failedItem.sourceKey
            if (!autoTried && Prefs.autoCrossSource(context)) {
                autoTried = true
                beginSearch(auto = true)
            }
        }
    }

    fun pick(item: VodItem) {
        val candidate = candidates.firstOrNull { keyOf(it.item) == keyOf(item) } ?: return
        if (validatingKey != null) return
        scope.launch {
            val candidateKey = keyOf(item)
            validatingKey = candidateKey
            val detail = validateDetail(item)
            if (detail == null) {
                failedKeys = failedKeys + candidateKey
                message = "「${item.title}」未验证出可播线路，请换一个候选或重试"
                validatingKey = null
                return@launch
            }
            applyCandidate(candidate, detail)
        }
    }

    val pendingKey by container.pendingCrossSourceKey.collectAsStateWithLifecycle()
    LaunchedEffect(pendingKey, activeItem.sourceKey, activeItem.id) {
        if (pendingKey != null && (pendingKey == originalKey || pendingKey == keyOf(activeItem))) {
            container.clearCrossSourceRecovery()
            beginSearch(auto = false)
        }
    }

    key(activeItem.sourceKey, activeItem.id) {
        DetailContentScreen(
            container = container,
            item = activeItem,
            favoriteItem = originalItem,
            onBack = onBack,
            onPlay = onPlay,
            onRecover = { beginSearch(auto = false) },
            onDetailFailed = { failed, reason -> handleDetailFailed(failed, reason) },
        )
    }

    if (sheetOpen) {
        CrossSourceSearchSheet(
            title = originalItem.title,
            sitesTotal = sitesTotal,
            sitesDone = sitesDone,
            searching = searching,
            candidates = candidates,
            validatingKey = validatingKey,
            failedKeys = failedKeys,
            message = message,
            onPick = { pick(it) },
            onRetry = { beginSearch(auto = false) },
            onDismiss = {
                searchJob?.cancel()
                searching = false
                validatingKey = null
                sheetOpen = false
                message = null
            },
        )
    }
}
