package com.catclaw.video.ui

import com.catclaw.video.data.live.EpgItem

/** 直播列表滚动位置的轻量快照（从播放页 / 其它 Tab 返回时恢复）。 */
internal data class LiveScrollPosition(val index: Int, val offset: Int)

/**
 * 直播列表页的进程内会话。
 *
 * <p>解决的问题：直播页在根 NavHost 的 MAIN 里，进直播播放页（或切到首页 / 搜索 / 我的）时
 * 组合会被销毁，之前用 `remember` 保存的频道列表、选中源、分组、搜索词、滚动位置全部丢失，
 * 返回后会重新拉一遍 M3U 并回到第一个源。</p>
 *
 * <p>会话由 [com.catclaw.video.app.AppContainer] 持有（进程内有效）：
 * 离开直播页时把页面快照收进来，返回时直接恢复；加载结果按 [liveRequestKey] 缓存，
 * 同一请求不会重复拉取。直播源选择另外落 `Prefs.liveActiveUrl / liveMergeAll`，
 * 进程重启后依然恢复上次选中的源。</p>
 */
internal class LiveSessionState {
    var initialized: Boolean = false
    var urls: List<String> = emptyList()
    var currentUrl: String? = null
    var mergeAll: Boolean = false

    /** 已成功加载的请求键；null = 未加载 / 加载中 / 失败。 */
    var loadedKey: String? = null
    var channels: List<LiveChannel> = emptyList()
    var selectedGroup: String? = null
    var selectedChannel: LiveChannel? = null
    var query: String = ""
    var favoritesOnly: Boolean = false

    /** 当前选中频道的今日节目单缓存：返回直播页时不必再闪一下「暂无节目单 / 加载中」。 */
    var epgKey: String? = null
    var epgItems: List<EpgItem> = emptyList()

    private val scrollPositions = mutableMapOf<String, LiveScrollPosition>()

    /**
     * 进入直播页时调用一次：首次从偏好恢复来源选择；若外部改了来源（如配置恢复 / 导入备份），
     * 清掉旧缓存；其余情况原样保留已加载结果和浏览状态。
     *
     * @return true 表示这是已初始化后的「外部变化」重置（需要重新加载）；首次初始化为 false。
     */
    fun syncFromStorage(
        storedUrls: List<String>,
        storedActiveUrl: String?,
        storedMergeAll: Boolean,
    ): Boolean {
        val desiredMerge = storedMergeAll && storedUrls.size > 1
        val desiredActive = storedActiveUrl?.takeIf { it in storedUrls } ?: storedUrls.firstOrNull()
        if (initialized && urls == storedUrls && currentUrl == desiredActive && mergeAll == desiredMerge) {
            return false
        }
        val wasInitialized = initialized
        urls = storedUrls
        currentUrl = desiredActive
        mergeAll = desiredMerge
        loadedKey = null
        channels = emptyList()
        selectedGroup = null
        selectedChannel = null
        epgKey = null
        epgItems = emptyList()
        scrollPositions.clear()
        initialized = true
        return wasInitialized
    }

    fun saveScroll(key: String?, index: Int, offset: Int) {
        if (key.isNullOrBlank()) return
        scrollPositions[key] = LiveScrollPosition(index.coerceAtLeast(0), offset.coerceAtLeast(0))
    }

    fun scrollFor(key: String?): LiveScrollPosition =
        key?.let { scrollPositions[it] } ?: LiveScrollPosition(0, 0)

    /**
     * 离开直播页时保存页面快照（由 LiveScreen 的 onDispose 调用）。
     * 频道列表与浏览状态只在同一进程内复用；直播源选择另由 Prefs 持久化。
     */
    fun savePage(
        urls: List<String>,
        currentUrl: String?,
        mergeAll: Boolean,
        loadedKey: String?,
        channels: List<LiveChannel>,
        selectedGroup: String?,
        selectedChannel: LiveChannel?,
        query: String,
        favoritesOnly: Boolean,
    ) {
        this.urls = urls
        this.currentUrl = currentUrl
        this.mergeAll = mergeAll
        this.loadedKey = loadedKey
        this.channels = channels
        this.selectedGroup = selectedGroup
        this.selectedChannel = selectedChannel
        this.query = query
        this.favoritesOnly = favoritesOnly
    }
}

/**
 * 直播列表请求键：单源 = 当前源 URL；合并全部源 = 全部 URL（顺序有关）；无源 = null。
 * 缓存命中判断与「全部源」重载都靠它。
 */
internal fun liveRequestKey(urls: List<String>, currentUrl: String?, mergeAll: Boolean): String? =
    if (mergeAll) {
        if (urls.isEmpty()) null else "merge:" + urls.joinToString("\u0001")
    } else {
        currentUrl?.takeIf { it.isNotBlank() }
    }

/** 顶部配置按钮 / 弹窗里的「当前选中源」摘要：只显示当前源或「全部源 · N」，不把多源铺开。 */
internal fun liveSourceLabel(urls: List<String>, currentUrl: String?, mergeAll: Boolean): String = when {
    urls.isEmpty() -> "还没有直播源"
    mergeAll -> "全部源 · ${urls.size}"
    else -> currentUrl?.takeIf { it.isNotBlank() }?.let { hostOf(it) } ?: "未选择"
}
