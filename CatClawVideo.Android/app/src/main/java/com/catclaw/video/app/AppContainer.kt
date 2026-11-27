package com.catclaw.video.app

import android.content.Context
import com.catclaw.video.data.db.VideoDatabase
import com.catclaw.video.data.model.SpiderKind
import com.catclaw.video.data.model.VodCategory
import com.catclaw.video.data.model.VodItem
import com.catclaw.video.data.model.VodSite
import com.catclaw.video.data.provider.MacCmsProvider
import com.catclaw.video.data.provider.SpiderJarRuntime
import com.catclaw.video.data.provider.VodRepository
import com.catclaw.video.data.subscription.SubscriptionDecoder
import com.catclaw.video.data.subscription.SubscriptionRef
import com.catclaw.video.data.subscription.TvBoxConfigParser
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 应用级状态容器（对应 MAUI 版 DI 里的一堆单例 Service）。
 *
 * <p>职责：持有已解析的站点列表、当前选中站点、订阅配置；对外暴露
 * Compose 可直接观察的 [StateFlow]。</p>
 *
 * <p>注意：这里是手写的轻量容器，不引入 Koin/Hilt——本版主链路只需要
 * 数据库、片源仓库、订阅三样东西，加 DI 框架是过度设计。</p>
 */
class AppContainer(context: Context) {

    val db: VideoDatabase = VideoDatabase.get(context)
    val repo: VodRepository = VodRepository(context)

    /** 本地代理（爬虫 /proxy 回调、网盘配置页、防盗链取流都依赖它）。 */
    val proxy: com.catclaw.video.data.provider.LocalProxyServer =
        com.catclaw.video.data.provider.LocalProxyServer(repo.spiderRuntime)

    private val _sites = MutableStateFlow<List<VodSite>>(emptyList())
    val sites: StateFlow<List<VodSite>> = _sites.asStateFlow()

    private val _currentSite = MutableStateFlow<VodSite?>(null)
    val currentSite: StateFlow<VodSite?> = _currentSite.asStateFlow()

    private val _categories = MutableStateFlow<List<VodCategory>>(emptyList())
    val categories: StateFlow<List<VodCategory>> = _categories.asStateFlow()

    private val _loading = MutableStateFlow(false)
    val loading: StateFlow<Boolean> = _loading.asStateFlow()

    private val _error = MutableStateFlow<String?>(null)
    val error: StateFlow<String?> = _error.asStateFlow()

    /** 剧集缓存：详情页拉过一次后播放页直接用，避免二次请求。 */
    private val playSourceCache = mutableMapOf<String, List<com.catclaw.video.data.model.VodPlaySource>>()

    /** 播放页待播参数（Compose 路由不适合传对象，用容器暂存）。 */
    var pendingPlay: com.catclaw.video.ui.PendingPlay? = null

    /** 订阅顶层 `danmaku` 模板（含 {name}/{episode} 占位符）；空 = 该订阅无弹幕。 */
    @Volatile
    var danmakuTemplate: String? = null

    /** 当前生效的订阅地址（含 `#line=N`），源配置页用来标记「使用中」。 */
    private val _activeSubscriptionUrl = MutableStateFlow<String?>(null)
    val activeSubscriptionUrl: StateFlow<String?> = _activeSubscriptionUrl.asStateFlow()

    /**
     * 已保存/加载过的订阅。
     *
     * <p>用 StateFlow 而不是「页面自己查一次库」：解析成功后要立刻反映到列表，
     * 而 [loadSubscription] 还会顺带拉分类（站点慢时可能 20s），不能让保存状态跟着等。</p>
     */
    private val _savedSubscriptions = MutableStateFlow<List<VideoDatabase.SubscriptionRow>>(emptyList())
    val savedSubscriptions: StateFlow<List<VideoDatabase.SubscriptionRow>> =
        _savedSubscriptions.asStateFlow()

    /** 首页/搜索列表里回查条目（详情页路由只带 key+id）。 */
    private val itemIndex = mutableMapOf<String, VodItem>()

    init {
        // 本地代理必须最早起来：爬虫的 getAddress()/getPort() 和网盘配置页都依赖它，
        // 晚起会让首次请求拿到空端口（表现为「云盘配置页打不开」）。
        runCatching { proxy.start() }
            .onFailure { _error.value = "本地代理启动失败：${it.message}" }
        // 启动时恢复上次的订阅：原版是重启后由订阅重放恢复的，
        // 少了这一步，重装/重启后首页永远是「还没有片源」。
        restoreLastSubscription()
        // 订阅列表要能立刻显示，不必等恢复完成
        kotlinx.coroutines.CoroutineScope(Dispatchers.IO).launch {
            runCatching { refreshSavedSubscriptions() }
        }
    }

    private fun restoreLastSubscription() {
        // 列表按 added_at DESC，第一条就是最近加载的那条
        val saved = runCatching { db.listSubscriptionRows() }.getOrDefault(emptyList())
        val latest = saved.firstOrNull() ?: return
        // 先置 loading：首页首帧就不会先闪一下「还没有片源」再跳成骨架
        _loading.value = true
        kotlinx.coroutines.CoroutineScope(Dispatchers.IO).launch {
            runCatching { loadSubscription(latest.url) }
                .onFailure { _error.value = "恢复上次订阅失败：${it.message}" }
        }
    }

    fun rememberItems(items: List<VodItem>) {
        items.forEach { itemIndex["${it.sourceKey}#${it.id}"] = it }
        // 防止无限增长：超过 2000 条时只留最近的 1000 条
        if (itemIndex.size > 2000) {
            val keep = itemIndex.entries.toList().takeLast(1000).associate { it.key to it.value }
            itemIndex.clear()
            itemIndex.putAll(keep)
        }
    }

    fun findItem(sourceKey: String, itemId: String): VodItem? = itemIndex["$sourceKey#$itemId"]

    val playableSites: List<VodSite> get() = _sites.value.filter { it.playable }

    // ── 订阅 ────────────────────────────────────────────────────

    /**
     * 加载一条订阅并解析成站点列表。支持多仓递归（`urls` → 选线 → 再加载）。
     *
     * @param lineIndex 多仓线路下标；传 -1 表示「用地址里 `#line=N` 声明的值」
     */
    suspend fun loadSubscription(rawUrl: String, lineIndex: Int = -1): Result<List<VodSite>> =
        withContext(Dispatchers.IO) {
            _loading.value = true
            _error.value = null
            try {
                val ref = SubscriptionRef.parse(rawUrl)
                val index = if (lineIndex >= 0) lineIndex else ref.lineIndex
                val result = loadSubscriptionInternal(ref.url, index, depth = 0)
                result.fold(
                    onSuccess = { sites ->
                        _sites.value = sites
                        // 先落库并广播：站点分类可能很慢，保存状态不该跟着等
                        val stored = SubscriptionRef.withLine(ref.url, index)
                        db.addSubscription(
                            stored,
                            sites.firstOrNull()?.subscriptionName ?: ref.url,
                        )
                        _activeSubscriptionUrl.value = stored
                        refreshSavedSubscriptions()
                        // 再拉分类（首页依赖它出内容）
                        sites.firstOrNull { it.playable }?.let { selectSite(it) }
                        Result.success(sites)
                    },
                    onFailure = { e ->
                        _error.value = e.message
                        Result.failure(e)
                    }
                )
            } finally {
                _loading.value = false
            }
        }

    private suspend fun loadSubscriptionInternal(
        url: String,
        lineIndex: Int,
        depth: Int,
    ): Result<List<VodSite>> {
        if (depth > 3) return Result.failure(IllegalStateException("多仓嵌套超过 3 层"))

        val decoded = when (val r = SubscriptionDecoder.fetch(url)) {
            is SubscriptionDecoder.Result.Ok -> r.text
            is SubscriptionDecoder.Result.Fail -> return Result.failure(IllegalStateException(r.message))
        }

        val baseUrl = url.substringBeforeLast('/', "").let { if (it.isEmpty()) url else "$it/" }
        val host = runCatching { java.net.URI(url).host ?: url }.getOrDefault(url)

        return when (val parsed = TvBoxConfigParser.parse(decoded, host, baseUrl, depth, lineIndex)) {
            is TvBoxConfigParser.LoadResult.Sites -> {
                // 把订阅声明的 VIP 解析器 flags 下发给爬虫运行时
                // （playerContent 第三参；缺了它很多网盘/VIP 源返回空）
                repo.spiderRuntime.vipParseFlags = parsed.vipFlags
                // 弹幕模板：订阅顶层 danmaku（Replace 见 DanmakuSource.load）
                danmakuTemplate = parsed.danmakuUrl
                Result.success(parsed.sites)
            }
            is TvBoxConfigParser.LoadResult.Lines -> {
                // 外层仓线已经选定，真正配置里不会再有 urls，重置为 0
                loadSubscriptionInternal(parsed.resolvedFrom, 0, depth + 1)
            }
            is TvBoxConfigParser.LoadResult.Fail ->
                Result.failure(IllegalStateException(parsed.message))
        }
    }

    /** 探测是不是多仓（用于 UI 先让用户选线）。 */
    suspend fun probeLines(url: String): List<TvBoxConfigParser.SubscriptionLine> =
        withContext(Dispatchers.IO) {
            val clean = SubscriptionRef.parse(url).url
            when (val r = SubscriptionDecoder.fetch(clean)) {
                is SubscriptionDecoder.Result.Ok -> TvBoxConfigParser.probeLines(r.text)
                else -> emptyList()
            }
        }

    /** 已保存/加载过的订阅（源配置页的订阅管理列表）。 */
    private suspend fun refreshSavedSubscriptions() {
        _savedSubscriptions.value = withContext(Dispatchers.IO) {
            runCatching { db.listSubscriptionRows() }.getOrDefault(emptyList())
        }
    }

    /** 从历史里移除一条订阅（不影响当前已加载的站点）。 */
    suspend fun forgetSubscription(url: String) {
        withContext(Dispatchers.IO) { runCatching { db.removeSubscription(url) } }
        refreshSavedSubscriptions()
        if (_activeSubscriptionUrl.value == url) _activeSubscriptionUrl.value = null
    }

    // ── 站点与分类 ──────────────────────────────────────────────

    suspend fun selectSite(site: VodSite) {
        _currentSite.value = site
        _loading.value = true
        _error.value = null
        try {
            val cats = repo.getCategories(site)
            _categories.value = cats
            if (cats.isEmpty()) {
                val note = repo.availabilityNote(site)
                _error.value = note ?: "该站点没有返回分类（站点可能已失效）"
            }
        } catch (t: Throwable) {
            _error.value = "拉取分类失败：${t.message}"
            _categories.value = emptyList()
        } finally {
            _loading.value = false
        }
    }

    fun cachePlaySources(key: String, sources: List<com.catclaw.video.data.model.VodPlaySource>) {
        playSourceCache[key] = sources
    }

    fun cachedPlaySources(key: String): List<com.catclaw.video.data.model.VodPlaySource>? =
        playSourceCache[key]

    // ── 观看记录（UI 用挂起函数包裹，避免在主线程直接查库） ──────────

    suspend fun recentHistory(limit: Int = 8): List<VideoDatabase.HistoryRow> =
        withContext(Dispatchers.IO) {
            runCatching { db.listHistory(limit) }.getOrDefault(emptyList())
        }

    /** 详情页「继续观看」：拿到该影片上次的集名与进度。 */
    suspend fun resumeFor(item: com.catclaw.video.data.model.VodItem): VideoDatabase.HistoryRow? =
        withContext(Dispatchers.IO) {
            runCatching { db.findHistory(item.sourceKey, item.id) }.getOrNull()
        }

    /** 参与跨源搜索的站点数（UI 上先告诉用户搜索范围）。 */
    val searchableSiteCount: Int
        get() = _sites.value.count { it.playable && it.declaredSearch }

    /** 最近一次成功加载的订阅地址（源配置页回填输入框用）。 */
    suspend fun lastSubscriptionUrl(): String? = withContext(Dispatchers.IO) {
        runCatching { db.listSubscriptionRows().firstOrNull()?.url }.getOrNull()
    }

    fun clearError() {
        _error.value = null
    }
}
